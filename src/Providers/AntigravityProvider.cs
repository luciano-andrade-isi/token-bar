using System.Management;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TokenBar.Models;
using TokenBar.Native;
using TokenBar.Services;

namespace TokenBar.Providers;

/// <summary>
/// O Antigravity roda um "language server" local que expõe as cotas por modelo.
/// Achamos o processo, lemos o token CSRF da linha de comando e consultamos GetUserStatus
/// nas portas em que ele escuta. Só funciona com o Antigravity aberto.
/// </summary>
public sealed class AntigravityProvider : IUsageProvider
{
    private const string StatusPath = "/exa.language_server_pb.LanguageServerService/GetUserStatus";
    private (int Pid, string BaseUrl)? _cached;

    public async Task<ProviderSnapshot> FetchAsync(CancellationToken ct)
    {
        var procs = FindServers();
        if (procs.Count == 0) throw new UsageException("Antigravity não está aberto");

        foreach (var (pid, cmd) in procs)
        {
            var csrf = Arg(cmd, "csrf_token");
            if (csrf == null) continue;

            var urls = new List<string>();
            if (_cached is { } c && c.Pid == pid) urls.Add(c.BaseUrl);
            var ports = Win32.ListeningPorts(pid).ToList();
            foreach (var name in new[] { "server_port", "https_server_port", "extension_server_port" })
                if (int.TryParse(Arg(cmd, name), out var p) && !ports.Contains(p)) ports.Add(p);
            foreach (var p in ports) { urls.Add($"https://127.0.0.1:{p}"); urls.Add($"http://127.0.0.1:{p}"); }

            foreach (var url in urls.Distinct())
            {
                var json = await TryStatus(url, csrf, ct);
                if (json == null) continue;
                _cached = (pid, url);
                return Parse(json);
            }
        }
        _cached = null;
        throw new UsageException("Antigravity aberto, mas o servidor local não respondeu");
    }

    private static async Task<string?> TryStatus(string baseUrl, string csrf, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, baseUrl + StatusPath)
            {
                Content = new StringContent(
                    """{"metadata":{"ideName":"antigravity","extensionName":"antigravity","locale":"en"}}""",
                    Encoding.UTF8, "application/json"),
            };
            req.Headers.TryAddWithoutValidation("X-Codeium-Csrf-Token", csrf);
            req.Headers.TryAddWithoutValidation("Connect-Protocol-Version", "1");
            using var res = await Http.Loopback.SendAsync(req, ct);
            if (!res.IsSuccessStatusCode) return null;
            var body = await res.Content.ReadAsStringAsync(ct);
            return body.Contains("userStatus") || body.Contains("clientModelConfigs") ? body : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private static ProviderSnapshot Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var status = doc.RootElement.Prop("userStatus") ?? doc.RootElement;
        var plan = status.Prop("planStatus").Prop("planInfo").Str("planName")
                   ?? status.Prop("userTier").Str("name")
                   ?? status.Prop("planStatus").Str("planName");

        var snap = new ProviderSnapshot { Subtitle = Fmt.Join("Antigravity", plan) };
        var now = DateTimeOffset.Now;

        if (status.Prop("cascadeModelConfigData").Prop("clientModelConfigs") is { ValueKind: JsonValueKind.Array } models)
        {
            foreach (var m in models.EnumerateArray())
            {
                var quota = m.Prop("quotaInfo");
                if (quota == null) continue;
                var label = m.Str("label") ?? m.Prop("modelOrAlias").Str("model") ?? "Modelo";
                if (snap.Windows.Any(w => w.Label == label)) continue;
                var remaining = quota.Num("remainingFraction") ?? 0;
                var resets = Json.AsTime(quota.Prop("resetTime"));
                var untilReset = resets is { } r ? (r - now).TotalSeconds : 0;
                snap.Windows.Add(new UsageWindow
                {
                    Label = label,
                    UsedPercent = (1 - Math.Clamp(remaining, 0, 1)) * 100,
                    ResetsAt = resets,
                    // A API não informa o tamanho da janela; inferimos pelo tempo até o reset.
                    Kind = untilReset > 6 * 3600 ? WindowKind.Weekly : WindowKind.Session,
                });
            }
        }
        if (snap.Windows.Count == 0) throw new UsageException("Antigravity não retornou cotas");

        // Na barra mostramos o modelo mais apertado; no painel ele aparece em destaque.
        var worst = snap.Windows.OrderByDescending(w => w.UsedPercent).First();
        worst.IsHeadline = true;
        worst.Primary = true;
        snap.Windows = snap.Windows.OrderByDescending(w => w.IsHeadline).ThenBy(w => w.Label).Take(8).ToList();
        return snap;
    }

    private static List<(int Pid, string Cmd)> FindServers()
    {
        var list = new List<(int, string)>();
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT ProcessId, CommandLine, ExecutablePath FROM Win32_Process WHERE Name LIKE 'language_server%'");
            foreach (ManagementObject o in searcher.Get())
            {
                var cmd = o["CommandLine"] as string ?? "";
                var exe = o["ExecutablePath"] as string ?? "";
                if (cmd.Contains("antigravity", StringComparison.OrdinalIgnoreCase) || exe.Contains("antigravity", StringComparison.OrdinalIgnoreCase))
                    list.Add((Convert.ToInt32(o["ProcessId"]), cmd));
            }
        }
        catch (Exception ex) { Log.Write("WMI: " + ex.Message); }
        return list;
    }

    private static string? Arg(string cmd, string name)
    {
        var m = Regex.Match(cmd, $@"--{Regex.Escape(name)}(?:=|\s+)""?([^\s""]+)");
        return m.Success ? m.Groups[1].Value : null;
    }
}
