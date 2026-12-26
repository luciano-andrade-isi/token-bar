using System.Windows.Threading;
using TokenBar.Models;
using TokenBar.Services;

namespace TokenBar.Agents;

public interface IActivitySource
{
    /// <summary>Roda fora da UI; deve ser rápido (só lê arquivos pequenos).</summary>
    List<AgentSession> Poll();
}

/// <summary>
/// Junta as sessões dos agentes a cada poucos segundos. "Concluída" fica marcada até você abrir e
/// fechar o painel do TokenBar (é o "precisa de review").
/// </summary>
public sealed class ActivityService
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly Dictionary<string, IActivitySource> _sources = new()
    {
        ["claude"] = new ClaudeActivity(),
        ["codex"] = new CodexActivity(),
    };
    private readonly Dictionary<string, ActivityState> _previous = new();
    private readonly Dictionary<string, DateTimeOffset> _finishedAt = new();
    private DateTimeOffset _seenAt = DateTimeOffset.MinValue;
    private Dictionary<string, List<AgentSession>> _raw = new();
    private string _signature = "";
    private bool _polling;
    private int _ticks;

    public Dictionary<string, List<AgentSession>> Sessions { get; private set; } = new();
    public event Action? Changed;
    /// <summary>Chamado a cada ~minuto (manutenção do notify do Codex).</summary>
    public Action? Maintenance { get; set; }

    public void Start()
    {
        _timer.Tick += async (_, _) => await PollAsync();
        _timer.Start();
        _ = PollAsync();
    }

    public List<AgentSession> For(string id) => Sessions.GetValueOrDefault(id) ?? new();

    public void MarkSeen()
    {
        _seenAt = DateTimeOffset.Now;
        Publish();
    }

    private async Task PollAsync()
    {
        if (_polling) return;
        _polling = true;
        try
        {
            if (_ticks++ % 20 == 0) Maintenance?.Invoke();
            _raw = await Task.Run(() => _sources.ToDictionary(s => s.Key, s =>
            {
                try { return s.Value.Poll(); }
                catch (Exception ex) { Log.Write($"atividade {s.Key}: {ex.Message}"); return new List<AgentSession>(); }
            }));
            Publish();
        }
        finally { _polling = false; }
    }

    private void Publish()
    {
        var now = DateTimeOffset.Now;
        var result = new Dictionary<string, List<AgentSession>>();
        foreach (var (provider, sessions) in _raw)
        {
            var visible = new List<AgentSession>();
            foreach (var s in sessions)
            {
                var key = provider + ":" + s.Id;
                var raw = s.State;
                // Claude só informa ocupado/ocioso: a passagem ocupado → ocioso vira "concluída".
                if (raw == ActivityState.Idle && _previous.GetValueOrDefault(key) == ActivityState.Running)
                    _finishedAt[key] = now;
                else if (raw != ActivityState.Idle)
                    _finishedAt.Remove(key);
                _previous[key] = raw;

                var shown = new AgentSession { Id = s.Id, Title = s.Title, Folder = s.Folder, State = raw, Detail = s.Detail, Since = s.Since };
                if (raw == ActivityState.Idle && _finishedAt.TryGetValue(key, out var done))
                    (shown.State, shown.Since) = (ActivityState.Done, done);
                if (shown.State == ActivityState.Done && shown.Since <= _seenAt) continue;
                if (shown.State == ActivityState.Idle) continue;
                visible.Add(shown);
            }
            result[provider] = visible
                .OrderBy(s => s.State switch { ActivityState.NeedsInput => 0, ActivityState.Done => 1, _ => 2 })
                .ThenByDescending(s => s.Since)
                .ToList();
        }

        var signature = string.Join("|", result.SelectMany(p => p.Value.Select(s => $"{p.Key}:{s.Id}:{s.State}:{s.Title}")));
        Sessions = result;
        if (signature == _signature) return;
        _signature = signature;
        Changed?.Invoke();
    }

    public static bool NeedsAttention(IEnumerable<AgentSession> sessions) =>
        sessions.Any(s => s.State is ActivityState.NeedsInput or ActivityState.Done);
}
