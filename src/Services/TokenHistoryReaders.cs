using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TokenBar.Agents;
using TokenBar.Models;

namespace TokenBar.Services;

public interface IHistorySource
{
    TokenHistory Read(DateTime today);
}

/// <summary>
/// Lê os .jsonl que os agentes gravam a cada resposta (o app desktop e o CLI usam os mesmos
/// arquivos), de forma incremental: só as linhas novas desde a última leitura são processadas.
/// </summary>
public abstract class JsonlHistory : IHistorySource
{
    protected sealed record Call(string? Id, DateTimeOffset Time, string Model, TokenCounts Usage)
    {
        [System.Text.Json.Serialization.JsonIgnore]
        public string Origin { get; init; } = "Neste PC";
    }

    protected sealed class FileState
    {
        public long Offset;
        public readonly List<Call> Calls = new();
        /// <summary>Chamadas de fallback (formato antigo), usadas só se o arquivo não tiver o formato novo.</summary>
        public readonly List<Call> Fallback = new();
        public string? Model;
        public readonly Dictionary<string, string> TurnModels = new();
        public long LastTotal;
        /// <summary>Copilot: chamadas (índices em Calls) ainda sem o total do encerramento, por modelo.</summary>
        public readonly Dictionary<string, List<int>> Pending = new();
        /// <summary>Copilot: último total acumulado de tokens por modelo.</summary>
        public readonly Dictionary<string, TokenCounts> ModelTotals = new();
    }

    private readonly Dictionary<string, FileState> _files = new(StringComparer.OrdinalIgnoreCase);

    protected abstract IEnumerable<string> Roots();
    /// <summary>Linhas sem nenhum destes marcadores nem são decodificadas.</summary>
    protected abstract byte[][] Markers { get; }
    protected abstract void Parse(JsonElement root, FileState st);

    public TokenHistory Read(DateTime today)
    {
        var h = new TokenHistory(today);
        var start = h.Start;
        var since = new DateTimeOffset(start);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in Roots().Where(Directory.Exists))
        {
            IEnumerable<FileInfo> files;
            try { files = new DirectoryInfo(root).EnumerateFiles("*.jsonl", SearchOption.AllDirectories).ToList(); }
            catch (IOException) { continue; }
            foreach (var f in files)
            {
                if (f.LastWriteTime < start) continue;
                seen.Add(f.FullName);
                if (!_files.TryGetValue(f.FullName, out var st) || f.Length < st.Offset)
                    _files[f.FullName] = st = new FileState();
                if (f.Length > st.Offset) ReadNew(f.FullName, st);
            }
        }
        foreach (var gone in _files.Keys.Where(k => !seen.Contains(k)).ToList()) _files.Remove(gone);

        var ids = new HashSet<string>();
        var calls = _files.Values.SelectMany(st => st.Calls.Count > 0 ? st.Calls : st.Fallback)
            .Where(c => c.Time >= since && c.Time.LocalDateTime.Date <= today.Date);
        foreach (var c in IncludeOtherDevices(h, calls))
        {
            int day = (int)(c.Time.LocalDateTime.Date - start).TotalDays;
            if (day < 0 || day >= h.Daily.Length || (c.Id != null && !ids.Add(c.Id))) continue;
            h.AddUsage(day, c.Model, c.Usage, 1, c.Origin);
        }
        h.SortModels();
        return h;
    }

    protected virtual IEnumerable<Call> IncludeOtherDevices(TokenHistory history, IEnumerable<Call> local) => local;

    private void ReadNew(string path, FileState st)
    {
        byte[] buf;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            fs.Seek(st.Offset, SeekOrigin.Begin);
            buf = new byte[fs.Length - st.Offset];
            int read = 0;
            while (read < buf.Length && fs.Read(buf, read, buf.Length - read) is > 0 and var n) read += n;
            if (read < buf.Length) Array.Resize(ref buf, read);
        }
        catch (IOException) { return; }
        catch (UnauthorizedAccessException) { return; }

        // Só até a última quebra de linha: a linha final pode estar sendo escrita agora.
        int end = Array.LastIndexOf(buf, (byte)'\n');
        if (end < 0) return;
        var span = buf.AsSpan(0, end + 1);
        st.Offset += end + 1;

        while (span.Length > 0)
        {
            int nl = span.IndexOf((byte)'\n');
            var line = span[..nl];
            span = span[(nl + 1)..];
            if (!HasMarker(line)) continue;
            try
            {
                using var doc = JsonDocument.Parse(line.ToArray());
                Parse(doc.RootElement, st);
            }
            catch (JsonException) { }
        }
    }

    private bool HasMarker(ReadOnlySpan<byte> line)
    {
        foreach (var m in Markers)
            if (line.IndexOf(m) >= 0) return true;
        return false;
    }

    protected static byte[] U(string s) => Encoding.UTF8.GetBytes(s);

    protected static long Tok(JsonElement? e, string name) => (long)(e.Num(name) ?? 0);
}

/// <summary>Claude Code (app desktop ou CLI): ~/.claude/projects/**/&lt;sessão&gt;.jsonl, uma linha por bloco de resposta.</summary>
public sealed class ClaudeHistory(string? historyFolder = null) : JsonlHistory
{
    public string? HistoryFolder => historyFolder;
    private static readonly byte[][] M = { U("\"usage\"") };
    protected override byte[][] Markers => M;

    protected override IEnumerable<Call> IncludeOtherDevices(TokenHistory history, IEnumerable<Call> local)
    {
        if (string.IsNullOrWhiteSpace(historyFolder)) return local;
        var calls = local.ToList();
        try
        {
            var folder = Environment.ExpandEnvironmentVariables(historyFolder);
            if (!Path.IsPathFullyQualified(folder) || !Directory.Exists(folder))
                throw new IOException("Pasta de histórico indisponível");

            // Cada PC publica apenas as respostas locais. A chave permite deduplicar sessões copiadas.
            var prefix = $"claude-{history.Start:yyyy-MM}-";
            var file = Path.Combine(folder, prefix + Hash(Environment.MachineName) + ".json");
            var records = calls.Where(c => c.Id != null).DistinctBy(c => c.Id).ToArray();
            var data = JsonSerializer.SerializeToUtf8Bytes(records);
            if (!File.Exists(file) || !File.ReadAllBytes(file).AsSpan().SequenceEqual(data))
            {
                var temp = file + ".tmp";
                File.WriteAllBytes(temp, data);
                File.Move(temp, file, true);
            }

            int devices = 1;
            foreach (var other in Directory.EnumerateFiles(folder, prefix + "*.json"))
            {
                if (string.Equals(file, other, StringComparison.OrdinalIgnoreCase)) continue;
                var remote = JsonSerializer.Deserialize<Call[]>(File.ReadAllBytes(other)) ?? throw new JsonException();
                if (remote.Any(c => c == null || string.IsNullOrEmpty(c.Id) || string.IsNullOrEmpty(c.Model) ||
                    c.Usage.Tokens < 0 || c.Usage.CacheRead < 0 || c.Usage.CacheWrite < 0 ||
                    c.Usage.Input < 0 || c.Usage.Output < 0)) throw new JsonException();
                var device = Path.GetFileNameWithoutExtension(other)[prefix.Length..];
                var origin = "PC remoto · " + device[..Math.Min(6, device.Length)];
                calls.AddRange(remote.Select(c => c with { Origin = origin }));
                devices++;
            }
            history.Source = devices == 1 ? "Neste PC · aguardando outros PCs" : $"{devices} PCs · Claude Code";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            Log.Write("Claude histórico compartilhado: " + ex.Message);
            history.Source = "Neste PC · sincronização indisponível";
            return local;
        }
        return calls;
    }

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    protected override IEnumerable<string> Roots()
    {
        var dir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        if (!string.IsNullOrWhiteSpace(dir)) yield return Path.Combine(dir, "projects");
        yield return Path.Combine(Paths.Home, ".claude", "projects");
        yield return Path.Combine(Paths.Home, ".config", "claude", "projects");
    }

    protected override void Parse(JsonElement root, FileState st)
    {
        if (root.Str("type") != "assistant") return;
        var msg = root.Prop("message");
        if (msg.Prop("usage") is not { } u) return;
        var model = msg.Str("model");
        if (string.IsNullOrEmpty(model) || model.StartsWith('<')) return; // "<synthetic>"
        if (Json.AsTime(root.Prop("timestamp")) is not { } time) return;

        // O Claude informa a criação de cache separadamente da entrada.
        long? write = (long?)u.Num("cache_creation_input_tokens");
        long? input = (long?)u.Num("input_tokens");
        long? output = (long?)u.Num("output_tokens");
        long tokens = (input ?? 0) + (write ?? 0) + (output ?? 0);
        var usage = new TokenCounts(tokens, (long?)u.Num("cache_read_input_tokens"), write, input, output);
        // Uma resposta com vários blocos (texto + ferramentas) vira várias linhas com o mesmo id.
        var id = msg.Str("id") is { } mid ? Hash(mid + ":" + root.Str("requestId")) : null;
        st.Calls.Add(new Call(id, time, model, usage));
    }
}

/// <summary>Codex (app desktop ou CLI): ~/.codex/sessions/**/rollout-*.jsonl.</summary>
public sealed class CodexHistory : JsonlHistory
{
    private static readonly byte[][] M = { U("token_usage_record"), U("\"turn_context\""), U("\"token_count\"") };
    protected override byte[][] Markers => M;

    protected override IEnumerable<string> Roots()
    {
        yield return Path.Combine(CodexActivity.Home, "sessions");
        yield return Path.Combine(CodexActivity.Home, "archived_sessions");
    }

    protected override void Parse(JsonElement root, FileState st)
    {
        var p = root.Prop("payload");
        switch (root.Str("type"))
        {
            case "turn_context":
                if (p.Str("model") is { Length: > 0 } model)
                {
                    st.Model = model;
                    if (p.Str("turn_id") is { } turn) st.TurnModels[turn] = model;
                }
                break;

            case "token_usage_record":
                if (Json.AsTime(root.Prop("timestamp")) is not { } time) return;
                var m = p.Str("model") ?? (p.Str("turn_id") is { } t ? st.TurnModels.GetValueOrDefault(t) : null) ?? st.Model ?? "codex";
                st.Calls.Add(new Call(p.Str("response_id"), time, m, Usage(p.Prop("usage"))));
                break;

            case "event_msg" when p.Str("type") == "token_count":
                // Formato antigo: o evento se repete; só conta quando o total da conversa cresce.
                var info = p.Prop("info");
                long total = Total(info.Prop("total_token_usage"));
                if (total <= st.LastTotal || Json.AsTime(root.Prop("timestamp")) is not { } at) return;
                st.LastTotal = total;
                st.Fallback.Add(new Call(null, at, st.Model ?? "codex", Usage(info.Prop("last_token_usage"))));
                break;
        }
    }

    private static long Total(JsonElement? u) =>
        u.Num("total_tokens") is { } t ? (long)t : Tok(u, "input_tokens") + Tok(u, "output_tokens");

    private static TokenCounts Usage(JsonElement? u)
    {
        // A entrada do Codex já inclui leitura e escrita de cache.
        long? read = (long?)u.Num("cached_input_tokens");
        long? write = (long?)u.Num("cache_write_input_tokens");
        long? input = (long?)u.Num("input_tokens") - read - write;
        long? output = (long?)u.Num("output_tokens");
        return new TokenCounts(Math.Max(0, Total(u) - (read ?? 0)), read, write, input >= 0 ? input : null, output);
    }
}

/// <summary>
/// GitHub Copilot (app desktop ou CLI): ~/.copilot/session-state/&lt;sessão&gt;/events.jsonl.
/// Usa o registro por chamada. Nos logs antigos, distribui a diferença entre encerramentos
/// pelas respostas do trecho. Sessão antiga ainda aberta conta só a saída até fechar.
/// </summary>
public sealed class CopilotHistory : JsonlHistory
{
    private static readonly byte[][] M = { U("\"session.usage_record\""), U("\"assistant.message\""), U("\"session.shutdown\""), U("\"session.start\""), U("\"session.resume\"") };
    protected override byte[][] Markers => M;

    protected override IEnumerable<string> Roots()
    {
        var home = Environment.GetEnvironmentVariable("COPILOT_HOME");
        yield return Path.Combine(string.IsNullOrWhiteSpace(home) ? Path.Combine(Paths.Home, ".copilot") : home, "session-state");
    }

    protected override void Parse(JsonElement root, FileState st)
    {
        var d = root.Prop("data");
        switch (root.Str("type"))
        {
            case "session.usage_record":
                var usage = d.Prop("usage");
                if (usage.Str("model") is not { Length: > 0 } usedModel || Json.AsTime(root.Prop("timestamp")) is not { } at) return;
                var id = usage.Prop("accounting").Str("usageId") ?? usage.Str("apiCallId");
                st.Calls.Add(new Call(id, at, usedModel, Usage(usage)));
                break;

            case "session.start":
            case "session.resume":
                st.Pending.Clear();
                break;

            case "assistant.message":
                if (d.Str("model") is not { Length: > 0 } model || Json.AsTime(root.Prop("timestamp")) is not { } time) return;
                if (!st.Pending.TryGetValue(model, out var pending)) st.Pending[model] = pending = new();
                pending.Add(st.Fallback.Count);
                long? output = (long?)d.Num("outputTokens");
                st.Fallback.Add(new Call(d.Str("messageId"), time, model, new TokenCounts(output ?? 0, null, null, null, output)));
                break;

            case "session.shutdown":
                if (d.Prop("modelMetrics") is { ValueKind: JsonValueKind.Object } metrics)
                    foreach (var m in metrics.EnumerateObject())
                    {
                        Distribute(st, m.Name, Usage(m.Value.Prop("usage")));
                    }
                st.Pending.Clear();
                break;
        }
    }

    private static TokenCounts Usage(JsonElement? u)
    {
        long? read = (long?)u.Num("cacheReadTokens");
        long input = Math.Max(0, Tok(u, "inputTokens") - (read ?? 0));
        long? write = (long?)u.Num("cacheWriteTokens");
        long? output = (long?)u.Num("outputTokens");
        long? fresh = (long?)u.Num("inputTokens") - read - write;
        return new TokenCounts(input + (output ?? 0), read, write, fresh >= 0 ? fresh : null, output);
    }

    private static void Distribute(FileState st, string model, TokenCounts total)
    {
        var previous = st.ModelTotals.GetValueOrDefault(model, TokenCounts.Zero);
        st.ModelTotals[model] = total;
        if (!st.Pending.TryGetValue(model, out var calls) || calls.Count == 0) return;

        // Os acumuladores podem reiniciar ao retomar a sessão.
        if (total.Tokens < previous.Tokens || total.CacheRead < previous.CacheRead || total.CacheWrite < previous.CacheWrite)
            previous = TokenCounts.Zero;
        long extra = Math.Max(0, total.Tokens - previous.Tokens - calls.Sum(i => st.Fallback[i].Usage.Tokens));
        long? read = total.CacheRead - previous.CacheRead;
        long? write = total.CacheWrite - previous.CacheWrite;
        long? input = total.Input - previous.Input;
        for (int i = 0; i < calls.Count; i++)
        {
            var call = st.Fallback[calls[i]];
            var usage = new TokenCounts(call.Usage.Tokens + Portion(extra, i, calls.Count),
                Portion(read, i, calls.Count), Portion(write, i, calls.Count),
                Portion(input, i, calls.Count), call.Usage.Output);
            st.Fallback[calls[i]] = call with { Usage = usage };
        }
    }

    private static long Portion(long total, int index, int count) =>
        total / count + (index < total % count ? 1 : 0);

    private static long? Portion(long? total, int index, int count) =>
        total is { } value ? Portion(value, index, count) : null;
}

public sealed class DemoHistory(string id) : IHistorySource
{
    public TokenHistory Read(DateTime today)
    {
        var (days, models) = id switch
        {
            "claude" => (new long[] { 158_000_000, 162_000_000, 54_000_000, 238_000_000, 170_000_000, 160_000_000, 16_000_000 },
                new[] { ("claude-opus-5-5", 866_300_000L, 3736), ("claude-sonnet-5-5", 150_300_000L, 3430), ("claude-fable-5-1", 147_400L, 4) }),
            "codex" => (new long[] { 3_100_000, 2_800_000, 120_000, 2_900_000, 1_800_000, 2_100_000, 200_000 },
                new[] { ("gpt-6.1-sol", 13_400_000L, 329), ("gpt-6-astra", 876_900L, 26), ("gpt-6.1-terra", 397_900L, 13) }),
            "antigravity" => (new long[] { 0, 0, 40_000, 2_200_000, 1_400_000, 700_000, 90_000 },
                new[] { ("gemini-4-argon", 4_670_000L, 134) }),
            "copilot" => (new long[] { 400_000, 0, 0, 1_900_000, 2_600_000, 800_000, 300_000 },
                new[] { ("claude-sonnet-5", 4_100_000L, 212), ("gpt-6.1-terra", 1_900_000L, 88) }),
            _ => (new long[] { 2_900_000, 2_800_000, 60_000, 4_200_000, 90_000, 80_000, 0 },
                new[] { ("grok-4.7-build", 10_740_000L, 241) }),
        };
        var h = new TokenHistory(today);
        int calls = models.Sum(m => m.Item3);
        long total = days.Sum();
        for (int i = 0; i < h.Daily.Length; i++)
        {
            long d = days[i % days.Length];
            h.DayModels[i] = models
                .Select(m => new ModelTokens { Model = m.Item1, Usage = DemoUsage(d * m.Item2 / total), Calls = (int)(d * m.Item3 / total) })
                .Where(m => m.Tokens > 0).ToList();
            foreach (var model in h.DayModels[i])
            {
                h.Daily[i].Usage += model.Usage;
                h.Daily[i].Calls += model.Calls;
            }
        }
        h.SortModels();
        if (id == "codex") h.AccountTokens = h.Daily.Select(d => d.Tokens * 2).ToArray();
        return h;
    }

    private static TokenCounts DemoUsage(long tokens) =>
        new(tokens, tokens * 8, tokens / 2, tokens - tokens / 2 - tokens / 4, tokens / 4);
}
