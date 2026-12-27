using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace TokenBar.Services;

internal sealed record ReleaseUpdate(Version Version, string Digest, long Size)
{
    private const string Repository = "luciano-andrade-isi/token-bar";
    internal const string Archive = "TokenBar-win-x64.zip";
    internal const string Executable = "TokenBar.exe";
    internal const string Guide = "Guia-TokenBar-New-Relic.html";
    private const long MaxSize = 160 * 1024 * 1024;
    private string DownloadUrl => $"https://github.com/{Repository}/releases/download/v{Version}/{Archive}";

    public static Version Current
    {
        get
        {
            var version = typeof(ReleaseUpdate).Assembly.GetName().Version!;
            return new Version(version.Major, version.Minor, version.Build);
        }
    }

    public static async Task<ReleaseUpdate?> CheckAsync(CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repository}/releases/latest");
        request.Headers.UserAgent.ParseAdd($"TokenBar/{Current}");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await Http.Client.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        return Parse(doc.RootElement, Current);
    }

    internal static ReleaseUpdate? Parse(JsonElement root, Version current)
    {
        var tag = root.Str("tag_name");
        if (root.Bool("draft") != false || root.Bool("prerelease") != false ||
            tag == null || !tag.StartsWith('v') || !Version.TryParse(tag[1..], out var version) ||
            version.Build < 0 || version.Revision >= 0 || tag != $"v{version}")
            throw new InvalidDataException("Versão inválida no GitHub.");
        if (version <= current) return null;

        var asset = root.GetProperty("assets").EnumerateArray().SingleOrDefault(a => a.Str("name") == Archive);
        if (asset.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("O release não inclui o pacote para Windows x64.");
        var digest = asset.Str("digest");
        var size = asset.GetProperty("size").GetInt64();
        if (digest == null || !digest.StartsWith("sha256:", StringComparison.Ordinal) || digest.Length != 71 ||
            !digest[7..].All(Uri.IsHexDigit) || size <= 0 || size > MaxSize)
            throw new InvalidDataException("O pacote não tem um SHA-256 válido.");
        var release = new ReleaseUpdate(version, digest[7..], size);
        if (asset.Str("browser_download_url") != release.DownloadUrl)
            throw new InvalidDataException("Endereço de download inesperado.");
        return release;
    }

    public async Task<string> DownloadAsync(CancellationToken ct)
    {
        var exe = Environment.ProcessPath!;
        if (!Path.GetFileName(exe).Equals(Executable, StringComparison.OrdinalIgnoreCase) ||
            File.Exists(Path.Combine(AppContext.BaseDirectory, "TokenBar.dll")))
            throw new InvalidOperationException("Use a versão portátil do TokenBar para atualizar.");
        var staging = UpdateInstaller.StagingDirectory(Path.GetDirectoryName(exe)!, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            using var response = await Http.Client.GetAsync(DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            using var input = await response.Content.ReadAsStreamAsync(ct);
            var path = Path.Combine(staging, Archive);
            using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[81920];
                while (await input.ReadAsync(buffer, ct) is var n && n > 0)
                {
                    if (file.Length + n > Size) throw new InvalidDataException("Tamanho inesperado.");
                    await file.WriteAsync(buffer.AsMemory(0, n), ct);
                }
            }
            await Task.Run(() => Extract(path, staging), ct);
            ct.ThrowIfCancellationRequested();
            await Task.Run(() => File.Copy(exe, Path.Combine(staging, Executable)), ct);
            return staging;
        }
        catch
        {
            UpdateInstaller.Cleanup(staging);
            throw;
        }
    }

    internal void Extract(string path, string staging)
    {
        using var zip = File.OpenRead(path);
        if (zip.Length != Size || !Convert.ToHexString(SHA256.HashData(zip)).Equals(Digest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("O SHA-256 do pacote não confere.");
        zip.Position = 0;
        using var archive = new ZipArchive(zip, ZipArchiveMode.Read);
        if (archive.Entries.Count != 2) throw new InvalidDataException("Conteúdo inesperado no ZIP.");
        foreach (var name in new[] { Executable, Guide })
        {
            var entry = archive.GetEntry(name);
            if (entry == null || entry.Length is <= 0 or > MaxSize)
                throw new InvalidDataException("Arquivo inválido no ZIP.");
            entry.ExtractToFile(Path.Combine(staging, name + ".new"));
        }
        if (FileVersionInfo.GetVersionInfo(Path.Combine(staging, Executable + ".new")).ProductVersion != Version.ToString())
            throw new InvalidDataException("A versão do executável difere do release.");
    }
}
