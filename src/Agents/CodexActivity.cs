using System.IO;
using System.Text.Json;
using TokenBar.Models;
using TokenBar.Services;

namespace TokenBar.Agents;

/// <summary>
/// Codex não tem arquivo de status. Combinamos duas pistas:
/// - o log da conversa (~/.codex/sessions/**/rollout-*-&lt;id&gt;.jsonl) sendo escrito agora = rodando;
/// - eventos do "notify" do Codex (gravados por TokenBar.exe --codex-notify): fim de turno = concluída,
///   pedido de aprovação/pergunta = aguardando você.
/// </summary>
public sealed class CodexActivity : IActivitySource
{
    private static readonly TimeSpan RunningWindow = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan EventWindow = TimeSpan.FromHours(12);

    private readonly Dictionary<string, string?> _folders = new();
    private Dictionary<string, string> _titles = new();
    private DateTime _indexStamp;

    public static string Home
    {
        get
        {
            var home = Environment.GetEnvironmentVariable("CODEX_HOME");
            return string.IsNullOrWhiteSpace(home) ? Path.Combine(Paths.Home, ".codex") : home;
        }
    }

    public List<AgentSession> Poll()
    {
        var now = DateTimeOffset.Now;
        var writes = RolloutWrites();
        var events = CodexNotify.ReadEvents(now - EventWindow);
        LoadTitles();

        var ids = writes.Where(w => now - w.Value.Time < RunningWindow).Select(w => w.Key)
            .Concat(events.Keys).Distinct();
        var list = new List<AgentSession>();
        foreach (var id in ids)
        {
            writes.TryGetValue(id, out var w);
            events.TryGetValue(id, out var ev);
            var lastWrite = w.Time;

            ActivityState state;
            DateTimeOffset since;
            // Escrita depois do último evento = o agente voltou a trabalhar.
            if (now - lastWrite < RunningWindow && (ev == null || lastWrite > ev.Time.AddSeconds(3)))
                (state, since) = (ActivityState.Running, lastWrite);
            else if (ev != null)
                (state, since) = (ev.Type == "agent-turn-complete" ? ActivityState.Done : ActivityState.NeedsInput, ev.Time);
            else continue;

            var folder = ev?.Cwd is { Length: > 0 } cwd ? Path.GetFileName(cwd.TrimEnd('\\', '/')) : FolderOf(id, w.Path);
            list.Add(new AgentSession
            {
                Id = id,
                Title = _titles.GetValueOrDefault(id) ?? ev?.Prompt ?? folder ?? "Conversa",
                Folder = folder,
                State = state,
                Detail = state == ActivityState.NeedsInput ? ev?.Type : null,
                Since = since,
            });
        }
        return list;
    }

    private static Dictionary<string, (DateTimeOffset Time, string Path)> RolloutWrites()
    {
        var map = new Dictionary<string, (DateTimeOffset, string)>();
        var dir = new DirectoryInfo(Path.Combine(Home, "sessions"));
        if (!dir.Exists) return map;
        foreach (var f in dir.EnumerateFiles("rollout-*.jsonl", SearchOption.AllDirectories))
        {
            var name = Path.GetFileNameWithoutExtension(f.Name);
            if (name.Length < 36) continue;
            map[name[^36..]] = (new DateTimeOffset(f.LastWriteTimeUtc, TimeSpan.Zero).ToLocalTime(), f.FullName);
        }
        return map;
    }

    /// <summary>Nomes das conversas (os mesmos da lista do app) vêm de session_index.jsonl.</summary>
    private void LoadTitles()
    {
        var path = Path.Combine(Home, "session_index.jsonl");
        try
        {
            var stamp = File.GetLastWriteTimeUtc(path);
            if (stamp == _indexStamp) return;
            var titles = new Dictionary<string, string>();
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(fs);
            while (reader.ReadLine() is { } line)
            {
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    if (doc.RootElement.Str("id") is { } id && doc.RootElement.Str("thread_name") is { Length: > 0 } t)
                        titles[id] = t;
                }
                catch (JsonException) { }
            }
            _titles = titles;
            _indexStamp = stamp;
        }
        catch (IOException) { }
    }

    private string? FolderOf(string id, string? rollout)
    {
        if (_folders.TryGetValue(id, out var cached)) return cached;
        string? folder = null;
        try
        {
            if (rollout != null)
            {
                using var fs = new FileStream(rollout, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(fs);
                if (reader.ReadLine() is { } first)
                {
                    using var doc = JsonDocument.Parse(first);
                    if (doc.RootElement.Prop("payload").Str("cwd") is { Length: > 0 } cwd)
                        folder = Path.GetFileName(cwd.TrimEnd('\\', '/'));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException) { }
        _folders[id] = folder;
        return folder;
    }
}
