using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using TokenBar.Models;
using TokenBar.Services;

namespace TokenBar.Providers;

public interface IUsageProvider
{
    Task<ProviderSnapshot> FetchAsync(CancellationToken ct);
}

/// <summary>
/// Fonte genérica: um comando (stdout) ou arquivo com JSON no formato:
/// { "subtitle": "...", "note": "...", "resetCredits": 3, "resetCreditsExpireAt": "...",
///   "windows": [ { "label": "Semana", "usedPercent": 12, "resetsAt": "...", "kind": "weekly", "primary": true } ] }
/// </summary>
public sealed class CommandProvider(ProviderSettings settings) : IUsageProvider
{
    public async Task<ProviderSnapshot> FetchAsync(CancellationToken ct)
    {
        string json;
        if (!string.IsNullOrWhiteSpace(settings.Command)) json = await Run(settings.Command, ct);
        else if (!string.IsNullOrWhiteSpace(settings.File))
        {
            var path = Environment.ExpandEnvironmentVariables(settings.File);
            if (!File.Exists(path)) throw new UsageException($"Arquivo não encontrado: {path}");
            json = await File.ReadAllTextAsync(path, ct);
        }
        else throw new UsageException("Sem fonte de dados configurada");

        try { return Parse(json); }
        catch (JsonException ex) { throw new UsageException("JSON inválido: " + ex.Message); }
    }

    public static ProviderSnapshot Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        var snap = new ProviderSnapshot
        {
            Subtitle = r.Str("subtitle") ?? "",
            Note = r.Str("note"),
            ResetCredits = (int?)r.Num("resetCredits"),
            ResetCreditsNextExpiry = Json.AsTime(r.Prop("resetCreditsExpireAt")),
        };
        if (r.Prop("windows") is { ValueKind: JsonValueKind.Array } ws)
        {
            foreach (var w in ws.EnumerateArray())
            {
                snap.Windows.Add(new UsageWindow
                {
                    Label = w.Str("label") ?? "Uso",
                    UsedPercent = w.Num("usedPercent") ?? 0,
                    ResetsAt = Json.AsTime(w.Prop("resetsAt")),
                    Kind = w.Str("kind")?.ToLowerInvariant() switch
                    {
                        "session" or "5h" => WindowKind.Session,
                        "weekly" or "week" => WindowKind.Weekly,
                        _ => WindowKind.Other,
                    },
                    Primary = w.Prop("primary")?.ValueKind == JsonValueKind.True,
                    IsHeadline = w.Prop("headline")?.ValueKind == JsonValueKind.True,
                });
            }
        }
        if (snap.Windows.Count == 0) throw new UsageException("JSON sem \"windows\"");
        return snap;
    }

    private static async Task<string> Run(string command, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("cmd.exe", "/d /s /c \"" + command + "\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        using var p = Process.Start(psi) ?? throw new UsageException("Não foi possível iniciar o comando");
        var stdout = p.StandardOutput.ReadToEndAsync(ct);
        var stderr = p.StandardError.ReadToEndAsync(ct);
        try { await p.WaitForExitAsync(ct); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } throw; }
        if (p.ExitCode != 0) throw new UsageException($"Comando saiu com código {p.ExitCode}: {(await stderr).Trim()}");
        return await stdout;
    }
}

/// <summary>
/// Grok não guarda uso localmente. Experimental: com o cookie de sessão do grok.com,
/// consulta /rest/rate-limits (endpoint usado pelo site). Sem cookie, orienta a configurar.
/// </summary>
public sealed class GrokProvider(ProviderSettings settings) : IUsageProvider
{
    public async Task<ProviderSnapshot> FetchAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(settings.Cookie))
            throw new UsageException("Grok não expõe uso localmente — configure \"command\", \"file\" ou \"cookie\" no settings.json");

        var model = settings.Model ?? "grok-4";
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://grok.com/rest/rate-limits")
        {
            Content = new StringContent(JsonSerializer.Serialize(new { requestKind = "DEFAULT", modelName = model }), Encoding.UTF8, "application/json"),
        };
        req.Headers.TryAddWithoutValidation("Cookie", settings.Cookie);
        req.Headers.TryAddWithoutValidation("Origin", "https://grok.com");
        req.Headers.TryAddWithoutValidation("Referer", "https://grok.com/");
        req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0 Safari/537.36");

        using var res = await Http.Client.SendAsync(req, ct);
        if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new UsageException("Cookie do Grok recusado ou expirado");
        if (!res.IsSuccessStatusCode) throw new UsageException($"grok.com respondeu {(int)res.StatusCode}");

        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        var r = doc.RootElement;
        var total = r.Num("totalQueries") ?? r.Num("totalTokens");
        var left = r.Num("remainingQueries") ?? r.Num("remainingTokens");
        if (total is not > 0 || left == null) throw new UsageException("Resposta do Grok sem limites");

        var seconds = r.Num("windowSizeSeconds") ?? 0;
        var wait = r.Num("waitTimeSeconds");
        return new ProviderSnapshot
        {
            Subtitle = Fmt.Join(model, "grok.com"),
            Windows =
            {
                new UsageWindow
                {
                    Label = seconds > 0 ? Fmt.WindowLabel(seconds) : "Limite",
                    UsedPercent = (1 - left.Value / total.Value) * 100,
                    ResetsAt = wait is > 0 ? DateTimeOffset.Now.AddSeconds(wait.Value) : null,
                    Kind = seconds > 0 ? Fmt.KindFor(seconds) : WindowKind.Other,
                    Primary = true,
                },
            },
            Note = $"{left:0} de {total:0} restantes",
        };
    }
}

/// <summary>Dados fictícios (tokenbar.exe --demo) para ver o visual sem depender de login.</summary>
public sealed class DemoProvider(string id) : IUsageProvider
{
    public Task<ProviderSnapshot> FetchAsync(CancellationToken ct)
    {
        var now = DateTimeOffset.Now;
        DateTimeOffset At(double hours) => now.AddHours(hours);
        var snap = id switch
        {
            "claude" => new ProviderSnapshot
            {
                Subtitle = "Opus · Max",
                Windows =
                {
                    new() { Label = "5 horas", UsedPercent = 16, ResetsAt = At(2.6), Kind = WindowKind.Session, Primary = true },
                    new() { Label = "Semana", UsedPercent = 32, ResetsAt = At(76), Kind = WindowKind.Weekly, Primary = true },
                },
            },
            "codex" => new ProviderSnapshot
            {
                Subtitle = "gpt-6-astra · ChatGPT Plus",
                Windows =
                {
                    new() { Label = "5 horas", UsedPercent = 3, ResetsAt = At(3.5), Kind = WindowKind.Session, Primary = true },
                    new() { Label = "Semana", UsedPercent = 3, ResetsAt = At(140), Kind = WindowKind.Weekly, Primary = true },
                },
                ResetCredits = 3,
                ResetCreditsNextExpiry = At(22),
            },
            "grok" => new ProviderSnapshot
            {
                Subtitle = "Grok 4.7 · X Premium+",
                Windows = { new() { Label = "Créditos semanais", UsedPercent = 2, ResetsAt = At(140), Kind = WindowKind.Weekly, Primary = true } },
                Note = "Sem janela de 5 horas neste plano",
            },
            "copilot" => new ProviderSnapshot
            {
                Subtitle = "octocat · Pro",
                Windows =
                {
                    new() { Label = "Premium requests · mês", UsedPercent = 42, ResetsAt = At(60), Kind = WindowKind.Other, Primary = true, IsHeadline = true },
                },
            },
            _ => new ProviderSnapshot
            {
                Subtitle = "Antigravity · Google AI Pro",
                Windows =
                {
                    new() { Label = "Gemini 4 Argon", UsedPercent = 81, ResetsAt = At(91), Kind = WindowKind.Weekly, Primary = true, IsHeadline = true },
                    new() { Label = "Gemini pool · semana", UsedPercent = 0, ResetsAt = At(165), Kind = WindowKind.Weekly },
                    new() { Label = "Gemini pool · 5 horas", UsedPercent = 0, ResetsAt = At(4.2), Kind = WindowKind.Session },
                },
            },
        };
        snap.UpdatedAt = now.AddMinutes(id == "claude" ? -5 : -2);
        return Task.FromResult(snap);
    }
}
