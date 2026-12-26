using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using TokenBar.Models;
using TokenBar.Providers;

namespace TokenBar.Services;

public sealed class ProviderState
{
    public required string Id { get; init; }
    public required IUsageProvider Provider { get; set; }
    /// <summary>Última leitura bem-sucedida (mantida quando uma atualização falha).</summary>
    public ProviderSnapshot? Snapshot { get; set; }
    public string? Error { get; set; }
    /// <summary>Histórico do mês, com dados da conta quando disponíveis.</summary>
    public IHistorySource? HistorySource { get; set; }
    public TokenHistory? History { get; set; }
    public NewRelicSettings? NewRelic { get; set; }
}

public sealed class UsageService
{
    private readonly DispatcherTimer _timer = new();
    private readonly bool _demo;
    /// <summary>Mantidos entre reconfigurações: guardam o que já foi lido dos logs.</summary>
    private readonly Dictionary<string, IHistorySource?> _history = new();

    public List<ProviderState> States { get; private set; } = new();
    public bool IsRefreshing { get; private set; }
    public DateTimeOffset LastRefresh { get; private set; }
    public event Action? Changed;

    private static string CachePath => Path.Combine(Paths.DataDir, "cache.json");

    public UsageService(bool demo)
    {
        _demo = demo;
        _timer.Tick += async (_, _) => await RefreshAllAsync();
    }

    public void Configure(AppSettings settings)
    {
        var previous = States.ToDictionary(s => s.Id, s => s.Snapshot);
        var previousHistory = States.ToDictionary(s => s.Id, s => s.History);
        var cache = _demo || previous.Count > 0 ? new() : LoadCache();

        States = settings.Providers.Where(p => p.Enabled).Select(p => new ProviderState
        {
            Id = p.Id,
            Provider = Create(p),
            Snapshot = previous.GetValueOrDefault(p.Id) ?? cache.GetValueOrDefault(p.Id),
            HistorySource = HistoryFor(p),
            NewRelic = !_demo && p.Id == "claude" ? p.NewRelic : null,
            History = previousHistory.GetValueOrDefault(p.Id),
        }).ToList();

        _timer.Interval = TimeSpan.FromMinutes(settings.RefreshMinutes);
        _timer.Start();
        Changed?.Invoke();
    }

    private IUsageProvider Create(ProviderSettings p)
    {
        if (_demo) return new DemoProvider(p.Id);
        if (!string.IsNullOrWhiteSpace(p.Command) || !string.IsNullOrWhiteSpace(p.File)) return new CommandProvider(p);
        return p.Id switch
        {
            "claude" => new ClaudeProvider(),
            "codex" => new CodexProvider(),
            "antigravity" => new AntigravityProvider(),
            "grok" => new GrokProvider(p),
            "copilot" => new CopilotProvider(),
            _ => new CommandProvider(p),
        };
    }

    private IHistorySource? HistoryFor(ProviderSettings provider)
    {
        var id = provider.Id;
        if (!_demo && id == "claude" && _history.GetValueOrDefault(id) is ClaudeHistory claude &&
            claude.HistoryFolder != provider.HistoryFolder) _history.Remove(id);
        if (_history.TryGetValue(id, out var h)) return h;
        return _history[id] = _demo ? new DemoHistory(id) : id switch
        {
            "claude" => new ClaudeHistory(provider.HistoryFolder),
            "codex" => new CodexHistory(),
            "copilot" => new CopilotHistory(),
            _ => null,
        };
    }

    public async Task RefreshAllAsync()
    {
        if (IsRefreshing) return;
        IsRefreshing = true;
        Changed?.Invoke();
        try
        {
            await Task.WhenAll(States.Select(RefreshOne).Concat(States.Select(RefreshHistory)));
        }
        finally
        {
            IsRefreshing = false;
            LastRefresh = DateTimeOffset.Now;
            if (!_demo) SaveCache();
            Changed?.Invoke();
        }
    }

    private async Task RefreshOne(ProviderState st)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        try
        {
            var snap = await Task.Run(() => st.Provider.FetchAsync(cts.Token));
            if (!_demo) snap.UpdatedAt = DateTimeOffset.Now;
            st.Snapshot = snap;
            st.Error = null;
        }
        catch (UsageException ex) { st.Error = ex.Message; }
        catch (OperationCanceledException) { st.Error = "Tempo esgotado ao consultar"; }
        catch (Exception ex)
        {
            st.Error = "Falha ao consultar: " + ex.Message;
            Log.Write($"{st.Id}: {ex}");
        }
        Changed?.Invoke();
    }

    private async Task RefreshHistory(ProviderState st)
    {
        if (st.HistorySource is not { } src) return;
        var today = DateTime.Today;
        string? fallback = null;
        if (st.NewRelic is { } settings)
        {
            try
            {
                var remote = await NewRelicHistory.ReadAsync(settings, today);
                if (remote != null)
                {
                    await DailyCosts.ApplyAsync(remote, st.Id);
                    st.History = remote;
                    Changed?.Invoke();
                    return;
                }
                fallback = "New Relic · aguardando métricas";
            }
            catch (Exception ex)
            {
                Log.Write("New Relic histórico: " + ex.GetType().Name);
                fallback = "New Relic indisponível";
            }
        }
        var local = Task.Run(() => src.Read(today));
        long[]? account = null;
        if (!_demo && st.Id == "codex")
        {
            try { account = await Task.Run(() => CodexAccountHistory.ReadAsync(today)); }
            catch (Exception ex) { Log.Write("Codex histórico da conta: " + ex.Message); }
        }
        try
        {
            var history = await local;
            if (fallback != null) history.Source += " · " + fallback;
            if (!_demo && st.Id == "codex" && account == null) history.Source = "Neste PC · conta indisponível";
            if (account != null) history.AccountTokens = account;
            if (!_demo) await DailyCosts.ApplyAsync(history, st.Id);
            st.History = history;
        }
        catch (Exception ex)
        {
            Log.Write($"{st.Id} histórico: {ex}");
            if (account != null) st.History = new TokenHistory(today) { AccountTokens = account };
        }
        Changed?.Invoke();
    }

    private static Dictionary<string, ProviderSnapshot> LoadCache()
    {
        try
        {
            return File.Exists(CachePath)
                ? JsonSerializer.Deserialize<Dictionary<string, ProviderSnapshot>>(File.ReadAllText(CachePath)) ?? new()
                : new();
        }
        catch { return new(); }
    }

    private void SaveCache()
    {
        try
        {
            var data = States.Where(s => s.Snapshot != null).ToDictionary(s => s.Id, s => s.Snapshot!);
            File.WriteAllText(CachePath, JsonSerializer.Serialize(data));
        }
        catch (Exception ex) { Log.Write("cache: " + ex.Message); }
    }
}
