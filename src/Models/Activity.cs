namespace TokenBar.Models;

public enum ActivityState { Idle, Running, NeedsInput, Done }

/// <summary>Uma sessão/conversa de um agente e o que ela está fazendo agora.</summary>
public sealed class AgentSession
{
    public string Id { get; init; } = "";
    public string Title { get; set; } = "";
    public string? Folder { get; set; }
    public ActivityState State { get; set; }
    /// <summary>Motivo da espera, quando o agente informa (ex.: "input needed").</summary>
    public string? Detail { get; set; }
    public DateTimeOffset Since { get; set; }
}
