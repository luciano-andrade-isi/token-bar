using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TokenBar.Services;

namespace TokenBar.Agents;

public sealed record NotifyEvent(string Type, DateTimeOffset Time, string? Cwd, string? Prompt);

/// <summary>
/// Integração com o "notify" do Codex (config.toml). O Codex chama um único programa e acrescenta
/// o evento em JSON como último argumento. Como o app do Codex já usa esse campo (computer-use),
/// o TokenBar entra na frente e repassa a chamada:
///   notify = ["TokenBar.exe", "--codex-notify", "--then", "&lt;programa original&gt;", "&lt;args originais&gt;"...]
/// </summary>
public static class CodexNotify
{
    public const string Flag = "--codex-notify";
    private const string Then = "--then";

    private static string EventsPath => Path.Combine(Paths.DataDir, "codex-events.jsonl");
    private static string ConfigPath => Path.Combine(CodexActivity.Home, "config.toml");

    /// <summary>Modo "chamado pelo Codex": grava o evento, repassa ao programa original e sai.</summary>
    public static void Handle(string[] args)
    {
        var payload = args.Length > 1 ? args[^1] : "";
        try
        {
            string line;
            try
            {
                using var doc = JsonDocument.Parse(payload);
                line = JsonSerializer.Serialize(new { t = DateTimeOffset.Now, p = doc.RootElement });
            }
            catch (JsonException)
            {
                line = JsonSerializer.Serialize(new { t = DateTimeOffset.Now, p = payload });
            }
            using (var mutex = new Mutex(false, @"Local\TokenBar.CodexEvents"))
            {
                bool owned;
                try { owned = mutex.WaitOne(2000); }
                catch (AbandonedMutexException) { owned = true; }
                try
                {
                    Trim();
                    File.AppendAllText(EventsPath, line + "\n");
                }
                finally { if (owned) mutex.ReleaseMutex(); }
            }
        }
        catch (Exception ex) { Log.Write("codex-notify: " + ex.Message); }

        var then = Array.IndexOf(args, Then);
        if (then < 0 || then + 1 >= args.Length) return;
        try
        {
            var psi = new ProcessStartInfo(args[then + 1]) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in args[(then + 2)..]) psi.ArgumentList.Add(a); // inclui o JSON do evento
            Process.Start(psi)?.Dispose();
        }
        catch (Exception ex) { Log.Write("codex-notify repasse: " + ex.Message); }
    }

    private static void Trim()
    {
        var f = new FileInfo(EventsPath);
        if (!f.Exists || f.Length < 1024 * 1024) return;
        var lines = File.ReadAllLines(EventsPath);
        File.WriteAllLines(EventsPath, lines[^Math.Min(lines.Length, 300)..]);
    }

    /// <summary>Último evento de cada conversa desde <paramref name="since"/>.</summary>
    public static Dictionary<string, NotifyEvent> ReadEvents(DateTimeOffset since)
    {
        var map = new Dictionary<string, NotifyEvent>();
        if (!File.Exists(EventsPath)) return map;
        string[] lines;
        try
        {
            using var fs = new FileStream(EventsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(fs);
            lines = reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        }
        catch (IOException) { return map; }

        foreach (var line in lines)
        {
            try
            {
                using var doc = JsonDocument.Parse(line);
                var r = doc.RootElement;
                if (Json.AsTime(r.Prop("t")) is not { } t || t < since) continue;
                if (r.Prop("p") is not { ValueKind: JsonValueKind.Object } p) continue;
                var id = p.Str("thread-id") ?? p.Str("thread_id") ?? p.Str("conversation-id") ?? p.Str("session-id");
                if (id == null) continue;
                string? prompt = null;
                if (p.Prop("input-messages") is { ValueKind: JsonValueKind.Array } msgs && msgs.GetArrayLength() > 0
                    && msgs[0].ValueKind == JsonValueKind.String)
                    prompt = Shorten(msgs[0].GetString());
                map[id] = new NotifyEvent(p.Str("type") ?? "", t, p.Str("cwd"), prompt);
            }
            catch (JsonException) { }
        }
        return map;
    }

    private static string? Shorten(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = Regex.Replace(s, @"\s+", " ").Trim();
        return s.Length > 60 ? s[..57] + "…" : s;
    }

    // ---------- config.toml ----------

    // Os itens podem conter "]" dentro de strings (o computer-use embute JSON em --previous-notify).
    private static readonly Regex NotifyLine = new(
        @"^[ \t]*notify[ \t]*=[ \t]*\[(?<items>(?:""(?:[^""\\]|\\.)*""|'[^']*'|[^\]""'])*)\][ \t]*\r?$",
        RegexOptions.Multiline);

    private static bool IsOurs(List<string> items) =>
        items.Count > 0 && items[0].EndsWith("TokenBar.exe", StringComparison.OrdinalIgnoreCase);

    private static bool IncludesOursAsPrevious(List<string> items)
    {
        var index = items.IndexOf("--previous-notify");
        if (index < 0 || index + 1 >= items.Count) return false;
        try
        {
            var previous = JsonSerializer.Deserialize<List<string>>(items[index + 1]);
            return previous != null && IsOurs(previous) && previous.Contains(Flag);
        }
        catch (JsonException) { return false; }
    }

    // Um notify recursivo pode crescer exponencialmente e fazer o regex consumir gigabytes.
    private const long MaxConfigBytes = 1024 * 1024;
    private static bool _oversizedConfigReported;

    /// <summary>
    /// Garante que o notify passa pelo TokenBar, com uma única chave "notify" (TOML não aceita duplicada).
    /// Chamado ao iniciar e periodicamente, porque o app do Codex reescreve esse campo.
    /// </summary>
    public static void EnsureInstalled(bool enabled)
    {
        try
        {
            if (!File.Exists(ConfigPath)) return;
            if (new FileInfo(ConfigPath).Length > MaxConfigBytes)
            {
                if (!_oversizedConfigReported)
                    Log.Write("codex config.toml: manutenção do notify suspensa: arquivo acima de 1 MiB");
                _oversizedConfigReported = true;
                return;
            }
            _oversizedConfigReported = false;
            var text = File.ReadAllText(ConfigPath);
            var topEnd = Regex.Match(text, @"^[ \t]*\[", RegexOptions.Multiline) is { Success: true } sec ? sec.Index : text.Length;
            var found = NotifyLine.Matches(text[..topEnd]).Cast<Match>().ToList();
            var parsed = found.Select(x => ParseArray(x.Groups["items"].Value)).ToList();

            // Original = o notify mais recente que não é nosso (o Codex acrescenta o dele); senão, o que vem depois do --then.
            var foreign = parsed.LastOrDefault(x => !IsOurs(x));
            List<string> original;
            if (foreign != null) original = foreign;
            else
            {
                var ours = parsed.FirstOrDefault(x => x.IndexOf(Then) >= 0);
                original = ours != null ? ours[(ours.IndexOf(Then) + 1)..] : new List<string>();
            }

            List<string>? desired;
            if (enabled)
            {
                // O computer-use já repassa para o TokenBar: envolvê-lo de novo cria uma cadeia recursiva.
                if (IncludesOursAsPrevious(original)) desired = original;
                else
                {
                    desired = new List<string> { Environment.ProcessPath!, Flag };
                    if (original.Count > 0) { desired.Add(Then); desired.AddRange(original); }
                }
            }
            else desired = original.Count > 0 ? original : null;

            if (found.Count == 1 && desired != null && parsed[0].SequenceEqual(desired)) return;
            if (found.Count == 0 && desired == null) return;

            var newLine = desired == null ? "" : "notify = [ " + string.Join(", ", desired.Select(Quote)) + " ]";
            var sb = new StringBuilder(text);
            // De trás para frente: remove as duplicatas e grava a linha final na posição da primeira.
            for (int k = found.Count - 1; k >= 0; k--)
            {
                var m = found[k];
                var len = m.Length;
                if (k > 0)
                {
                    if (m.Index + len < sb.Length && sb[m.Index + len] == '\n') len++; // não deixa linha em branco
                    sb.Remove(m.Index, len);
                }
                else sb.Remove(m.Index, len).Insert(m.Index, newLine);
            }
            if (found.Count == 0) sb.Insert(0, newLine + Environment.NewLine);

            var backup = ConfigPath + ".tokenbar-backup";
            if (!File.Exists(backup)) File.Copy(ConfigPath, backup);
            File.WriteAllText(ConfigPath, sb.ToString(), new UTF8Encoding(false));
            Log.Write($"codex config.toml: notify {(enabled ? "instalado" : "restaurado")}");
        }
        catch (Exception ex) { Log.Write("codex config.toml: " + ex.Message); }
    }

    private static List<string> ParseArray(string items)
    {
        var list = new List<string>();
        foreach (Match s in Regex.Matches(items, @"""((?:[^""\\]|\\.)*)""|'([^']*)'"))
            list.Add(s.Groups[1].Success ? Regex.Replace(s.Groups[1].Value, @"\\(.)", "$1") : s.Groups[2].Value);
        return list;
    }

    private static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
}
