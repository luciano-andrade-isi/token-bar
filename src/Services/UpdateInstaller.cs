using System.Diagnostics;
using System.IO;

namespace TokenBar.Services;

/// <summary>O Windows mantém o executável bloqueado até o processo encerrar.</summary>
internal static class UpdateInstaller
{
    internal const string ApplyFlag = "--apply-update";
    internal const string ReadyFlag = "--update-ready";
    private const string Prefix = ".tokenbar-update-";
    private static readonly string[] Files = [ReleaseUpdate.Executable, ReleaseUpdate.Guide];

    private static string EventName(string id, string phase) => $@"Local\TokenBar.{id}.{phase}";
    internal static string StagingDirectory(string root, string id) => Path.Combine(root, Prefix + id);

    internal static async Task StartAsync(string staging, bool demo, CancellationToken ct)
    {
        var id = Path.GetFileName(staging)[Prefix.Length..];
        using var ready = new EventWaitHandle(false, EventResetMode.AutoReset, EventName(id, "helper"));
        var start = new ProcessStartInfo(Path.Combine(staging, ReleaseUpdate.Executable)) { UseShellExecute = false };
        start.ArgumentList.Add(ApplyFlag);
        start.ArgumentList.Add(Environment.ProcessId.ToString());
        if (demo) start.ArgumentList.Add("--demo");
        using var helper = Process.Start(start) ?? throw new IOException("Falha ao iniciar o instalador.");
        var signal = await Task.Run(() => WaitHandle.WaitAny([ready, ct.WaitHandle], TimeSpan.FromSeconds(15)));
        ct.ThrowIfCancellationRequested();
        if (signal != 0) throw new IOException("O instalador não respondeu.");
    }

    internal static void Apply(string[] args)
    {
        var staging = Path.GetDirectoryName(Environment.ProcessPath!)!;
        var folder = Path.GetFileName(staging);
        if (!folder.StartsWith(Prefix, StringComparison.Ordinal) ||
            !Guid.TryParseExact(folder[Prefix.Length..], "N", out _) ||
            args.Length < 2 || !int.TryParse(args[1], out int pid)) return;

        var id = folder[Prefix.Length..];
        var root = Path.GetDirectoryName(staging)!;
        var exe = Path.Combine(root, ReleaseUpdate.Executable);
        try
        {
            using var parent = Process.GetProcessById(pid);
            if (!string.Equals(parent.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase)) return;
            using var helper = EventWaitHandle.OpenExisting(EventName(id, "helper"));
            helper.Set();
            if (!parent.WaitForExit(30000)) throw new TimeoutException("O TokenBar não encerrou.");
            Install(root, staging, id, args.Contains("--demo"));
        }
        catch (Exception ex) { Log.Write("Atualização: " + ex.Message); }
    }

    private static void Install(string root, string staging, string id, bool demo)
    {
        var replaced = new List<string>();
        var exe = Path.Combine(root, ReleaseUpdate.Executable);
        try
        {
            foreach (var name in Files)
            {
                var target = Path.Combine(root, name);
                var next = Path.Combine(staging, name + ".new");
                if (File.Exists(target)) File.Replace(next, target, Path.Combine(staging, name + ".old"));
                else File.Move(next, target);
                replaced.Add(name);
            }
            using var ready = new EventWaitHandle(false, EventResetMode.AutoReset, EventName(id, "started"));
            using var updated = Launch(exe, demo, id);
            var limit = Stopwatch.StartNew();
            while (!ready.WaitOne(200))
            {
                if (updated.HasExited) throw new IOException("A nova versão encerrou durante a inicialização.");
                if (limit.Elapsed < TimeSpan.FromSeconds(30)) continue;
                updated.Kill();
                updated.WaitForExit();
                throw new TimeoutException("A nova versão não iniciou.");
            }
            Log.Write("Atualização concluída.");
        }
        catch (Exception ex)
        {
            Log.Write("Falha na atualização: " + ex.Message);
            foreach (var name in replaced.AsEnumerable().Reverse())
            {
                var target = Path.Combine(root, name);
                var backup = Path.Combine(staging, name + ".old");
                if (File.Exists(backup)) File.Move(backup, target, true);
                else File.Delete(target);
            }
            using var previous = Launch(exe, demo, id);
            Log.Write("Versão anterior restaurada.");
        }
    }

    private static Process Launch(string exe, bool demo, string? id)
    {
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) };
        if (demo) start.ArgumentList.Add("--demo");
        if (id != null)
        {
            start.ArgumentList.Add(ReadyFlag);
            start.ArgumentList.Add(id);
        }
        return Process.Start(start) ?? throw new IOException("Não foi possível iniciar o TokenBar.");
    }

    internal static void ConfirmStartup(string[] args)
    {
        int index = Array.IndexOf(args, ReadyFlag);
        if (index < 0 || index + 1 >= args.Length || !Guid.TryParseExact(args[index + 1], "N", out _)) return;
        var id = args[index + 1];
        if (EventWaitHandle.TryOpenExisting(EventName(id, "started"), out var ready))
            using (ready) ready.Set();
        var staging = StagingDirectory(AppContext.BaseDirectory, id);
        _ = Task.Run(async () =>
        {
            // O instalador ainda pode estar encerrando quando o widget fica pronto.
            for (int i = 0; i < 10 && Directory.Exists(staging); i++)
            {
                await Task.Delay(500);
                Cleanup(staging);
            }
        });
    }

    internal static void Cleanup(string staging)
    {
        try
        {
            foreach (var name in Files)
            {
                File.Delete(Path.Combine(staging, name + ".new"));
                File.Delete(Path.Combine(staging, name + ".old"));
            }
            File.Delete(Path.Combine(staging, ReleaseUpdate.Archive));
            File.Delete(Path.Combine(staging, ReleaseUpdate.Executable));
            Directory.Delete(staging);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
