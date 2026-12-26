using System.Diagnostics;
using System.IO;
using System.Text.Json;
using TokenBar.Models;
using TokenBar.Services;

namespace TokenBar.Agents;

/// <summary>
/// Cada Claude Code aberto (CLI ou app desktop) mantém ~/.claude/sessions/&lt;pid&gt;.json com
/// "status": "busy" | "idle" | "waiting" e, quando esperando, "waitingFor".
/// </summary>
public sealed class ClaudeActivity : IActivitySource
{
    public List<AgentSession> Poll()
    {
        var dir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        if (string.IsNullOrWhiteSpace(dir)) dir = Path.Combine(Paths.Home, ".claude");
        var sessionsDir = Path.Combine(dir, "sessions");
        var list = new List<AgentSession>();
        if (!Directory.Exists(sessionsDir)) return list;

        foreach (var file in Directory.EnumerateFiles(sessionsDir, "*.json"))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                var e = doc.RootElement;
                if (e.Num("pid") is not { } pid || !IsAlive((int)pid, e.Str("procStart"))) continue;

                var cwd = e.Str("cwd");
                var folder = string.IsNullOrEmpty(cwd) ? null : Path.GetFileName(cwd.TrimEnd('\\', '/'));
                list.Add(new AgentSession
                {
                    Id = e.Str("sessionId") ?? pid.ToString(),
                    Title = e.Str("name") ?? folder ?? "Sessão",
                    Folder = folder,
                    State = e.Str("status") switch
                    {
                        "busy" => ActivityState.Running,
                        "waiting" => ActivityState.NeedsInput,
                        _ => ActivityState.Idle,
                    },
                    Detail = e.Str("waitingFor"),
                    Since = Json.AsTime(e.Prop("statusUpdatedAt")) ?? DateTimeOffset.Now,
                });
            }
            catch (IOException) { /* arquivo sendo regravado; pega na próxima */ }
            catch (JsonException) { }
        }
        return list;
    }

    /// <summary>O arquivo fica para trás se o processo morrer; conferimos PID e horário de início.</summary>
    private static bool IsAlive(int pid, string? procStart)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            if (p.HasExited) return false;
            if (long.TryParse(procStart, out var fileTime))
                return Math.Abs(p.StartTime.ToFileTimeUtc() - fileTime) < 20_000_000; // 2 s
            return true;
        }
        catch (ArgumentException) { return false; }
        catch { return true; } // sem permissão para ler o processo: assume vivo
    }
}
