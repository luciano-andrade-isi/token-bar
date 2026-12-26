using System.Diagnostics;

namespace TokenBar.Services;

/// <summary>Contenção para consumo residente alto e persistente, não um diagnóstico de vazamento.</summary>
internal sealed class MemoryGuard
{
    internal const string RestartFlag = "--memory-restart-after";
    internal const long LimitBytes = 1024L * 1024 * 1024;
    private static readonly TimeSpan MinimumUptime = TimeSpan.FromMinutes(10);
    private readonly Stopwatch _uptime = Stopwatch.StartNew();
    private int _highSamples;

    internal bool Observe(long workingSet, TimeSpan uptime)
    {
        if (uptime < MinimumUptime || workingSet < LimitBytes)
        {
            _highSamples = 0;
            return false;
        }
        return ++_highSamples >= 3;
    }

    public bool CheckAndRestart(string[] args)
    {
        try
        {
            using var current = Process.GetCurrentProcess();
            current.Refresh();
            var workingSet = current.WorkingSet64;
            if (!Observe(workingSet, _uptime.Elapsed)) return false;

            var path = Environment.ProcessPath ?? throw new InvalidOperationException("Executável não encontrado");
            var start = new ProcessStartInfo(path) { UseShellExecute = false };
            start.ArgumentList.Add(RestartFlag);
            start.ArgumentList.Add(Environment.ProcessId.ToString());
            foreach (var arg in args) start.ArgumentList.Add(arg);
            using var helper = Process.Start(start) ?? throw new InvalidOperationException("Auxiliar não iniciado");
            Log.Write($"memória: {workingSet / 1024 / 1024} MiB residentes; reinício preventivo solicitado");
            return true;
        }
        catch (Exception ex)
        {
            _highSamples = 0;
            Log.Write("memória: falha ao iniciar reinício preventivo: " + ex.Message);
            return false;
        }
    }

    // Executado em um processo separado, antes do mutex: aguarda a saída para não disputar a instância única.
    public static void CompleteRestart(string[] args)
    {
        try
        {
            if (!int.TryParse(args[1], out var pid)) throw new ArgumentException("PID inválido");
            try
            {
                using var parent = Process.GetProcessById(pid);
                if (!parent.WaitForExit(30000)) throw new TimeoutException("Processo anterior não encerrou");
            }
            catch (ArgumentException) { /* O processo já terminou. */ }

            var path = Environment.ProcessPath ?? throw new InvalidOperationException("Executável não encontrado");
            var start = new ProcessStartInfo(path) { UseShellExecute = false };
            foreach (var arg in args.Skip(2)) start.ArgumentList.Add(arg);
            using var replacement = Process.Start(start) ?? throw new InvalidOperationException("Nova instância não iniciada");
        }
        catch (Exception ex) { Log.Write("memória: falha no reinício preventivo: " + ex.Message); }
    }
}
