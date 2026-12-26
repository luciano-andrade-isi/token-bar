namespace TokenBar.Models;

public enum WindowKind { Session, Weekly, Other }

/// <summary>Uma janela de limite (5h, semanal, cota de modelo...).</summary>
public sealed class UsageWindow
{
    public string Label { get; set; } = "";
    public double UsedPercent { get; set; }
    public DateTimeOffset? ResetsAt { get; set; }
    public WindowKind Kind { get; set; }
    /// <summary>Linha de destaque no painel (rótulo em negrito).</summary>
    public bool Primary { get; set; }
    /// <summary>Valor exibido na barra de tarefas.</summary>
    public bool IsHeadline { get; set; }

    public bool HasReset(DateTimeOffset now) => ResetsAt is { } r && r <= now;

    /// <summary>Se o horário de reset já passou, a janela está zerada mesmo sem nova leitura.</summary>
    public double EffectivePercent(DateTimeOffset now) => HasReset(now) ? 0 : Math.Clamp(UsedPercent, 0, 100);
}

public sealed class ProviderSnapshot
{
    public string Subtitle { get; set; } = "";
    public List<UsageWindow> Windows { get; set; } = new();
    public string? Note { get; set; }
    public int? ResetCredits { get; set; }
    public DateTimeOffset? ResetCreditsNextExpiry { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;

    /// <summary>Há reset grátis que vence em menos de 2 dias (vale a pena usar antes de perder).</summary>
    public bool ResetExpiringSoon(DateTimeOffset now) =>
        ResetCredits > 0 && ResetCreditsNextExpiry is { } e && e > now && e - now < TimeSpan.FromDays(2);

    public UsageWindow? GetHeadline() =>
        Windows.FirstOrDefault(w => w.IsHeadline)
        ?? Windows.FirstOrDefault(w => w.Kind == WindowKind.Session)
        ?? Windows.FirstOrDefault(w => w.Kind == WindowKind.Weekly)
        ?? Windows.OrderByDescending(w => w.UsedPercent).FirstOrDefault();
}

/// <summary>Falha esperada (sem login, token expirado...). A mensagem é mostrada ao usuário.</summary>
public sealed class UsageException(string message) : Exception(message);
