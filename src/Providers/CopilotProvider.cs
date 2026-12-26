using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using TokenBar.Models;
using TokenBar.Services;

namespace TokenBar.Providers;

/// <summary>
/// GitHub Copilot (app desktop e CLI usam o mesmo login): o token fica no Gerenciador de
/// Credenciais como "copilot-cli/https://github.com:&lt;usuário&gt;". A cota mensal de premium
/// requests vem de api.github.com/copilot_internal/user, o mesmo endpoint que o app consulta.
/// </summary>
public sealed class CopilotProvider : IUsageProvider
{
    public async Task<ProviderSnapshot> FetchAsync(CancellationToken ct)
    {
        var (token, user) = ReadToken() ?? throw new UsageException("GitHub Copilot não está logado (credencial não encontrada)");

        using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/copilot_internal/user");
        req.Headers.Authorization = new AuthenticationHeaderValue("token", token);
        req.Headers.TryAddWithoutValidation("Accept", "application/json");
        req.Headers.TryAddWithoutValidation("User-Agent", "TokenBar");
        req.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2025-04-01");
        using var res = await Http.Client.SendAsync(req, ct);
        if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new UsageException("Token recusado — faça login de novo no GitHub Copilot");
        if (!res.IsSuccessStatusCode) throw new UsageException($"API do GitHub respondeu {(int)res.StatusCode}");

        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        var root = doc.RootElement;
        var snap = new ProviderSnapshot { Subtitle = Fmt.Join(user, PlanName(root.Str("copilot_plan") ?? root.Str("access_type_sku"))) };
        var resets = Json.AsTime(root.Prop("quota_reset_date_utc")) ?? Json.AsTime(root.Prop("quota_reset_date"))
                     ?? Json.AsTime(root.Prop("limited_user_reset_date"));

        if (root.Prop("quota_snapshots") is { } q)
        {
            Add(snap, q.Prop("premium_interactions"), "Premium requests · mês", resets, primary: true);
            Add(snap, q.Prop("chat"), "Chat · mês", resets, primary: false);
            Add(snap, q.Prop("completions"), "Completions · mês", resets, primary: false);
        }
        else if (root.Prop("monthly_quotas") is { } total && root.Prop("limited_user_quotas") is { } left)
        {
            // Plano Free: cota total e quanto resta, sem porcentagem pronta.
            foreach (var (key, label) in new[] { ("chat", "Chat · mês"), ("completions", "Completions · mês") })
                if (total.Num(key) is { } t && t > 0 && left.Num(key) is { } l)
                    snap.Windows.Add(new UsageWindow
                    {
                        Label = label, UsedPercent = 100 * (t - l) / t, ResetsAt = resets,
                        Kind = WindowKind.Other, Primary = key == "chat",
                    });
        }
        if (snap.Windows.Count == 0) throw new UsageException("Resposta do Copilot sem dados de cota");
        snap.Windows[0].IsHeadline = true;
        return snap;
    }

    private static void Add(ProviderSnapshot snap, JsonElement? quota, string label, DateTimeOffset? resets, bool primary)
    {
        if (quota is not { } e || e.Bool("unlimited") == true) return;
        double? used = e.Num("percent_remaining") is { } pr ? 100 - pr
            : e.Num("entitlement") is { } t && t > 0 && e.Num("remaining") is { } r ? 100 * (t - r) / t : null;
        if (used is not { } u) return;
        snap.Windows.Add(new UsageWindow { Label = label, UsedPercent = u, ResetsAt = resets, Kind = WindowKind.Other, Primary = primary });
    }

    private static string PlanName(string? plan) => plan?.ToLowerInvariant() switch
    {
        null or "" => "",
        "free" or "free_limited_copilot" => "Free",
        "individual" or "individual_pro" => "Pro",
        "individual_pro_plus" or "pro_plus" => "Pro+",
        "business" => "Business",
        "enterprise" => "Enterprise",
        var p => Fmt.Title(p.Replace('_', ' ')),
    };

    /// <summary>Primeira credencial "copilot-cli/*"; o blob é o token (texto) ou um JSON com ele.</summary>
    private static (string Token, string? User)? ReadToken()
    {
        if (!CredEnumerate("copilot-cli/*", 0, out var count, out var list)) return null;
        try
        {
            for (int i = 0; i < count; i++)
            {
                var c = Marshal.PtrToStructure<CREDENTIAL>(Marshal.ReadIntPtr(list, i * IntPtr.Size));
                if (c.CredentialBlobSize <= 0) continue;
                var bytes = new byte[c.CredentialBlobSize];
                Marshal.Copy(c.CredentialBlob, bytes, 0, bytes.Length);
                var blob = Decode(bytes).Trim();
                if (blob.StartsWith('{'))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(blob);
                        blob = doc.RootElement.Str("token") ?? doc.RootElement.Str("access_token") ?? doc.RootElement.Str("oauth_token") ?? "";
                    }
                    catch (JsonException) { continue; }
                }
                if (blob.Length == 0) continue;
                var target = c.TargetName ?? "";
                var user = target.LastIndexOf(':') is var k and > 0 ? target[(k + 1)..] : null;
                return (blob, user);
            }
            return null;
        }
        finally { CredFree(list); }
    }

    /// <summary>Credenciais genéricas podem estar em UTF-8 ou UTF-16.</summary>
    private static string Decode(byte[] b) =>
        b.Length >= 2 && b.Length % 2 == 0 && b[1] == 0 ? Encoding.Unicode.GetString(b) : Encoding.UTF8.GetString(b);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CREDENTIAL
    {
        public int Flags;
        public int Type;
        public string? TargetName;
        public string? Comment;
        public long LastWritten;
        public int CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist;
        public int AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredEnumerateW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredEnumerate(string filter, int flags, out int count, out IntPtr credentials);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr buffer);
}
