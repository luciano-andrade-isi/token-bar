using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using TokenBar.Models;
using TokenBar.Services;

namespace TokenBar.Providers;

/// <summary>
/// Lê o token OAuth do Claude Code (~/.claude/.credentials.json) e consulta o mesmo endpoint
/// que o comando /usage usa. Token vencido é renovado pelo <see cref="ClaudeTokenRefresher"/>.
/// </summary>
public sealed class ClaudeProvider : IUsageProvider
{
    internal static string ConfigDirectory
    {
        get
        {
            var dir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
            return string.IsNullOrWhiteSpace(dir) ? Path.Combine(Paths.Home, ".claude") : dir;
        }
    }

    internal static string SettingsPath => Path.Combine(ConfigDirectory, "settings.json");

    public async Task<ProviderSnapshot> FetchAsync(CancellationToken ct)
    {
        var dir = ConfigDirectory;
        var credPath = Path.Combine(dir, ".credentials.json");
        if (!File.Exists(credPath)) throw new UsageException("Claude Code não está logado (credenciais não encontradas)");

        string token, subtitle;
        bool expiring;
        using (var cred = JsonDocument.Parse(await File.ReadAllTextAsync(credPath, ct)))
        {
            var oauth = cred.RootElement.Prop("claudeAiOauth") ?? throw new UsageException("Claude Code sem login de assinatura");
            token = oauth.Str("accessToken") ?? throw new UsageException("Token do Claude Code ausente");
            subtitle = Fmt.Join(ReadModel(dir), PlanName(oauth.Str("subscriptionType"), oauth.Str("rateLimitTier")));
            expiring = IsExpiring(oauth.Num("expiresAt"));
        }

        if (expiring) token = await ClaudeTokenRefresher.RefreshAsync(credPath, token, ct);

        var res = await SendUsage(token, ct);
        if (res.StatusCode is HttpStatusCode.Unauthorized)
        {
            // Token revogado antes do prazo: renova uma vez e tenta de novo.
            res.Dispose();
            token = await ClaudeTokenRefresher.RefreshAsync(credPath, token, ct);
            res = await SendUsage(token, ct);
        }
        using var _ = res;
        if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new UsageException("Token recusado — faça login de novo no Claude Code");
        if (!res.IsSuccessStatusCode) throw new UsageException($"API do Claude respondeu {(int)res.StatusCode}");

        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        var root = doc.RootElement;
        var snap = new ProviderSnapshot { Subtitle = subtitle };
        Add(snap, root.Prop("five_hour"), "5 horas", WindowKind.Session, primary: true);
        Add(snap, root.Prop("seven_day"), "Semana", WindowKind.Weekly, primary: true);
        Add(snap, root.Prop("seven_day_opus"), "Semana · Opus", WindowKind.Weekly, primary: false);
        Add(snap, root.Prop("seven_day_sonnet"), "Semana · Sonnet", WindowKind.Weekly, primary: false);
        if (snap.Windows.Count == 0) throw new UsageException("Resposta do Claude sem dados de uso");

        if (root.Prop("extra_usage") is { } extra && extra.Bool("is_enabled") == true && extra.Num("utilization") is { } u)
            snap.Note = $"Uso extra: {Fmt.Pct(u)} do limite mensal";
        AddResetGrants(snap, root.Prop("cedar_ember"));
        return snap;
    }

    /// <summary>Expirado ou expirando nos próximos 5 min (margem igual à do Claude Code).</summary>
    internal static bool IsExpiring(double? expiresAtMs) =>
        expiresAtMs is { } exp && DateTimeOffset.FromUnixTimeMilliseconds((long)exp) < DateTimeOffset.UtcNow.AddMinutes(5);

    private static Task<HttpResponseMessage> SendUsage(string token, CancellationToken ct)
    {
        // cedar_ember=1 inclui os resets grátis ("grants"). O servidor só os devolve para o
        // cliente CLI do Claude Code, por isso o User-Agent igual ao dele.
        var req = new HttpRequestMessage(HttpMethod.Get, "https://api.anthropic.com/api/oauth/usage?cedar_ember=1&skip_spend=1");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Headers.TryAddWithoutValidation("anthropic-beta", "oauth-2025-04-20");
        req.Headers.TryAddWithoutValidation("User-Agent", "claude-cli/2.1.304 (external, cli)");
        return Http.Client.SendAsync(req, ct);
    }

    /// <summary>Resets grátis (ex.: promoção de lançamento): quantos restam e a validade mais próxima.</summary>
    private static void AddResetGrants(ProviderSnapshot snap, JsonElement? status)
    {
        if (status is not { } s || s.Bool("eligible") != true) return;
        if (s.Prop("grants") is not { ValueKind: JsonValueKind.Array } grants) return;
        var now = DateTimeOffset.Now;
        var usable = grants.EnumerateArray()
            .Where(g => g.Bool("paused") != true && (g.Num("resets_left") ?? 0) > 0)
            .Select(g => (Left: (int)g.Num("resets_left")!.Value, Ends: Json.AsTime(g.Prop("ends_at"))))
            .Where(g => g.Ends == null || g.Ends > now)
            .ToList();
        snap.ResetCredits = usable.Sum(g => g.Left);
        snap.ResetCreditsNextExpiry = usable.Select(g => g.Ends).Where(t => t != null).Min();
    }

    private static void Add(ProviderSnapshot snap, JsonElement? w, string label, WindowKind kind, bool primary)
    {
        if (w is not { } e || e.Num("utilization") is not { } used) return;
        snap.Windows.Add(new UsageWindow
        {
            Label = label,
            UsedPercent = used,
            ResetsAt = Json.AsTime(e.Prop("resets_at")),
            Kind = kind,
            Primary = primary,
        });
    }

    private static string PlanName(string? sub, string? tier)
    {
        var name = sub?.ToLowerInvariant() switch
        {
            "max" => "Max",
            "pro" => "Pro",
            "team" => "Team",
            "enterprise" => "Enterprise",
            null or "" => "",
            var other => Fmt.Title(other),
        };
        if (tier?.Contains("20x") == true) name += " 20x";
        else if (tier?.Contains("5x") == true) name += " 5x";
        return name;
    }

    private static string? ReadModel(string dir)
    {
        try
        {
            var path = Path.Combine(dir, "settings.json");
            if (!File.Exists(path)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            return Fmt.Title(doc.RootElement.Str("model"));
        }
        catch { return null; }
    }
}
