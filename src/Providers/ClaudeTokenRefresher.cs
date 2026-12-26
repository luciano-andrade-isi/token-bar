using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using TokenBar.Models;
using TokenBar.Services;

namespace TokenBar.Providers;

/// <summary>
/// Renova o token OAuth do Claude Code com o refresh token, do mesmo jeito que o próprio CLI faz,
/// e grava o resultado de volta em .credentials.json (preservando os demais campos) para que o
/// Claude Code continue usando o token novo — o refresh token é rotacionado a cada renovação.
/// </summary>
internal static class ClaudeTokenRefresher
{
    private const string TokenUrl = "https://platform.claude.com/v1/oauth/token";
    private const string ClientId = "9d1c250a-e61b-44d9-88ed-5944d1962f5e";
    private const string LoginAgain = "Login do Claude expirou — rode `claude` e faça /login";

    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>Devolve um access token válido. <paramref name="staleToken"/> é o que acabou de falhar/vencer.</summary>
    public static async Task<string> RefreshAsync(string credPath, string staleToken, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var (root, oauth) = await Load(credPath, ct);
            // O Claude Code (ou outra chamada) pode ter renovado enquanto isso.
            if (Fresh(oauth, staleToken) is { } current) return current;

            var refresh = (string?)oauth["refreshToken"] ?? throw new UsageException(LoginAgain);
            var scopes = oauth["scopes"] is JsonArray arr ? string.Join(' ', arr.Select(s => (string?)s)) : null;

            using var res = await Http.Client.PostAsJsonAsync(TokenUrl, new Dictionary<string, string?>
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = refresh,
                ["client_id"] = ClientId,
                ["scope"] = scopes,
            }, ct);

            if (!res.IsSuccessStatusCode)
            {
                // Corrida com o Claude Code usando o mesmo refresh token: vale o que ele gravou.
                (_, oauth) = await Load(credPath, ct);
                if (Fresh(oauth, staleToken) is { } other) return other;
                throw new UsageException((int)res.StatusCode is 400 or 401 or 403
                    ? LoginAgain
                    : $"Falha ao renovar token do Claude ({(int)res.StatusCode})");
            }

            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            var r = doc.RootElement;
            var access = r.Str("access_token") ?? throw new UsageException("Resposta de renovação sem access_token");
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            // Relê logo antes de gravar para não sobrescrever outra alteração no arquivo.
            (root, oauth) = await Load(credPath, ct);
            oauth["accessToken"] = access;
            oauth["refreshToken"] = r.Str("refresh_token") ?? refresh;
            if (r.Num("expires_in") is { } exp) oauth["expiresAt"] = now + (long)(exp * 1000);
            if (r.Num("refresh_token_expires_in") is { } rexp) oauth["refreshTokenExpiresAt"] = now + (long)(rexp * 1000);

            var tmp = credPath + ".tokenbar.tmp";
            await File.WriteAllTextAsync(tmp, root.ToJsonString(), ct);
            File.Move(tmp, credPath, overwrite: true);
            return access;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static string? Fresh(JsonObject oauth, string staleToken)
    {
        var token = (string?)oauth["accessToken"];
        var exp = oauth["expiresAt"] is JsonValue v && v.TryGetValue<double>(out var d) ? d : (double?)null;
        return token != null && token != staleToken && !ClaudeProvider.IsExpiring(exp) ? token : null;
    }

    private static async Task<(JsonObject Root, JsonObject OAuth)> Load(string credPath, CancellationToken ct)
    {
        var root = JsonNode.Parse(await File.ReadAllTextAsync(credPath, ct)) as JsonObject
                   ?? throw new UsageException("Credenciais do Claude Code ilegíveis");
        var oauth = root["claudeAiOauth"] as JsonObject ?? throw new UsageException("Claude Code sem login de assinatura");
        return (root, oauth);
    }
}
