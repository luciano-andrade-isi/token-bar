using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using TokenBar.Models;
using TokenBar.Services;

namespace TokenBar.Providers;

/// <summary>
/// Usa o login do Codex CLI/App (~/.codex/auth.json) e o endpoint de limites do ChatGPT
/// (o mesmo que alimenta o /status do Codex).
/// </summary>
public sealed class CodexProvider : IUsageProvider
{
    public async Task<ProviderSnapshot> FetchAsync(CancellationToken ct)
    {
        var home = Environment.GetEnvironmentVariable("CODEX_HOME");
        if (string.IsNullOrWhiteSpace(home)) home = Path.Combine(Paths.Home, ".codex");
        var authPath = Path.Combine(home, "auth.json");
        if (!File.Exists(authPath)) throw new UsageException("Codex não está logado (auth.json não encontrado)");

        using var auth = JsonDocument.Parse(await File.ReadAllTextAsync(authPath, ct));
        var tokens = auth.RootElement.Prop("tokens");
        var token = tokens.Str("access_token")
            ?? throw new UsageException("Codex logado com API key — não há limites de assinatura");
        var account = tokens.Str("account_id");

        using var doc = JsonDocument.Parse(await Get("usage", token, account, ct));
        var root = doc.RootElement;

        var snap = new ProviderSnapshot
        {
            Subtitle = Fmt.Join(ReadModel(home), PlanName(root.Str("plan_type"))),
        };

        var rl = root.Prop("rate_limit");
        AddWindow(snap, rl.Prop("primary_window"), null, primary: true);
        AddWindow(snap, rl.Prop("secondary_window"), null, primary: true);

        // Limites extras (por modelo/recurso) quando existirem.
        if (root.Prop("additional_rate_limits") is { ValueKind: JsonValueKind.Array } extras)
        {
            foreach (var item in extras.EnumerateArray())
            {
                var name = item.Str("limit_name") ?? item.Str("name") ?? item.Str("limit_id");
                var limits = item.Prop("rate_limit") ?? item;
                AddWindow(snap, limits.Prop("primary_window"), name, primary: false);
                AddWindow(snap, limits.Prop("secondary_window"), name, primary: false);
            }
        }
        if (snap.Windows.Count == 0) throw new UsageException("Resposta do Codex sem janelas de limite");

        // "applicable_available_count" cai para 0 fora do limite (o reset só pode ser usado quando o
        // limite é atingido); o que o usuário tem de fato é "available_count".
        if (root.Prop("rate_limit_reset_credits") is { } credits)
            snap.ResetCredits = (int?)credits.Num("available_count");
        if (snap.ResetCredits is > 0)
            await AddCreditExpiry(snap, token, account, ct);

        if (rl.Bool("limit_reached") == true) snap.Note = "Limite atingido";
        return snap;
    }

    /// <summary>Lista dos resets grátis (a mesma que o app do Codex mostra); usamos a validade mais próxima.</summary>
    private static async Task AddCreditExpiry(ProviderSnapshot snap, string token, string? account, CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(await Get("rate-limit-reset-credits", token, account, ct));
            if (doc.RootElement.Prop("credits") is not { ValueKind: JsonValueKind.Array } list) return;
            var now = DateTimeOffset.Now;
            var available = list.EnumerateArray()
                .Where(c => c.Str("status") == "available" && c.Prop("is_supported_by_plan")?.ValueKind != JsonValueKind.False)
                .Select(c => Json.AsTime(c.Prop("expires_at")))
                .ToList();
            snap.ResetCredits = available.Count;
            snap.ResetCreditsNextExpiry = available.Where(t => t > now).Min();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Write("codex reset credits: " + ex.Message); // sem validade, mas o resto da leitura vale
        }
    }

    private static async Task<string> Get(string path, string token, string? account, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "https://chatgpt.com/backend-api/wham/" + path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (account != null) req.Headers.TryAddWithoutValidation("chatgpt-account-id", account);
        req.Headers.TryAddWithoutValidation("User-Agent", "codex_cli_rs (TokenBar)");

        using var res = await Http.Client.SendAsync(req, ct);
        if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new UsageException("Token recusado — abra o Codex para renovar o login");
        if (!res.IsSuccessStatusCode) throw new UsageException($"API do ChatGPT respondeu {(int)res.StatusCode}");
        return await res.Content.ReadAsStringAsync(ct);
    }

    private static void AddWindow(ProviderSnapshot snap, JsonElement? w, string? prefix, bool primary)
    {
        if (w is not { } e || e.Num("used_percent") is not { } used) return;
        var seconds = e.Num("limit_window_seconds") ?? 0;
        var resets = Json.AsTime(e.Prop("reset_at"));
        if (resets == null && e.Num("reset_after_seconds") is { } after) resets = DateTimeOffset.Now.AddSeconds(after);
        var label = seconds > 0 ? Fmt.WindowLabel(seconds) : "Limite";
        snap.Windows.Add(new UsageWindow
        {
            Label = prefix != null ? $"{prefix} · {label}" : label,
            UsedPercent = used,
            ResetsAt = resets,
            Kind = seconds > 0 ? Fmt.KindFor(seconds) : WindowKind.Other,
            Primary = primary,
        });
    }

    private static string PlanName(string? plan) => plan?.ToLowerInvariant() switch
    {
        null or "" => "",
        "plus" => "ChatGPT Plus",
        "pro" => "ChatGPT Pro",
        "team" => "ChatGPT Team",
        "business" => "ChatGPT Business",
        "enterprise" => "ChatGPT Enterprise",
        "free" => "ChatGPT Free",
        var other => "ChatGPT " + Fmt.Title(other),
    };

    private static string? ReadModel(string home)
    {
        try
        {
            var path = Path.Combine(home, "config.toml");
            if (!File.Exists(path)) return null;
            // Não carregar configurações excepcionalmente grandes só para exibir o modelo.
            if (new FileInfo(path).Length > 1024 * 1024) return null;
            // Só a parte de nível superior (antes da primeira [seção]).
            var top = Regex.Split(File.ReadAllText(path), @"^\s*\[", RegexOptions.Multiline)[0];
            var m = Regex.Match(top, @"^\s*model\s*=\s*""([^""]+)""", RegexOptions.Multiline);
            return m.Success ? m.Groups[1].Value : null;
        }
        catch { return null; }
    }
}
