using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace TokenBar.Services;

public sealed class ProviderSettings
{
    public string Id { get; set; } = "";
    public bool Enabled { get; set; } = true;
    /// <summary>Comando que imprime JSON no formato do TokenBar (substitui o provedor nativo).</summary>
    public string? Command { get; set; }
    /// <summary>Arquivo JSON no formato do TokenBar (substitui o provedor nativo).</summary>
    public string? File { get; set; }
    /// <summary>Grok (experimental): cookie de sessão do grok.com.</summary>
    public string? Cookie { get; set; }
    /// <summary>Grok (experimental): modelo consultado em /rest/rate-limits.</summary>
    public string? Model { get; set; }
    /// <summary>Claude: pasta compartilhada de registros de consumo entre computadores.</summary>
    public string? HistoryFolder { get; set; }
    public NewRelicSettings? NewRelic { get; set; }
}

public sealed class NewRelicSettings
{
    public int AccountId { get; set; }
    public bool Europe { get; set; }
    public string? ProtectedUserKey { get; set; }

    public void SetUserKey(string key)
    {
        ProtectedUserKey = string.IsNullOrWhiteSpace(key) ? null : Convert.ToBase64String(
            ProtectedData.Protect(Encoding.UTF8.GetBytes(key.Trim()), null, DataProtectionScope.CurrentUser));
    }

    public string ReadUserKey()
    {
        if (ProtectedUserKey == null) return "";
        var bytes = Convert.FromBase64String(ProtectedUserKey);
        return Encoding.UTF8.GetString(ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser));
    }
}

public sealed class AppSettings
{
    public int RefreshMinutes { get; set; } = 5;
    /// <summary>
    /// A partir de onde o Offset é medido: "Tray" (início da bandeja, acompanha ícones novos),
    /// "Left" ou "Right" (bordas da barra de tarefas).
    /// </summary>
    public string Anchor { get; set; } = "Left";
    /// <summary>Distância (em pixels lógicos) da borda escolhida. Ajustável arrastando o widget.</summary>
    public double Offset { get; set; } = 12;
    /// <summary>Na próxima abertura, procura um espaço livre na barra (desviando de outros widgets).</summary>
    public bool AutoPlace { get; set; } = true;
    /// <summary>Opacidade da tonalidade do painel (0 = só o desfoque, 100 = sólido), com transparência do Windows ligada.</summary>
    public int FlyoutOpacity { get; set; } = 60;
    /// <summary>Encaixa o TokenBar no "notify" do ~/.codex/config.toml (mantendo o programa que já estava lá).</summary>
    public bool CodexNotify { get; set; } = true;
    public List<ProviderSettings> Providers { get; set; } = new();

    [JsonIgnore] public bool AnchorTray => string.Equals(Anchor, "Tray", StringComparison.OrdinalIgnoreCase);
    /// <summary>Medido para a esquerda (borda direita ou bandeja): arrastar para a direita diminui o Offset.</summary>
    [JsonIgnore] public bool AnchorRight => AnchorTray || string.Equals(Anchor, "Right", StringComparison.OrdinalIgnoreCase);

    public static string FilePath => Path.Combine(Paths.ConfigDir, "settings.json");

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static AppSettings Load(bool preserveFile = false)
    {
        AppSettings s;
        try
        {
            // Versões anteriores guardavam em %APPDATA%\TokenBar.
            var legacy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TokenBar", "settings.json");
            if (!System.IO.File.Exists(FilePath) && System.IO.File.Exists(legacy) && legacy != FilePath)
                System.IO.File.Copy(legacy, FilePath);

            s = System.IO.File.Exists(FilePath)
                ? JsonSerializer.Deserialize<AppSettings>(System.IO.File.ReadAllText(FilePath), Options) ?? new()
                : FirstRun();
        }
        catch (Exception ex)
        {
            Log.Write("settings inválido: " + ex.Message);
            s = new AppSettings();
        }

        foreach (var id in new[] { "claude", "codex", "grok", "antigravity", "copilot" })
            if (!s.Providers.Any(p => p.Id == id)) s.Providers.Add(new ProviderSettings { Id = id });
        s.RefreshMinutes = Math.Clamp(s.RefreshMinutes, 1, 120);
        s.FlyoutOpacity = Math.Clamp(s.FlyoutOpacity, 0, 100);
        if (!preserveFile) s.Save();
        return s;
    }

    public bool Save()
    {
        try
        {
            System.IO.File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Options));
            return true;
        }
        catch (Exception ex)
        {
            Log.Write("falha ao salvar settings: " + ex.Message);
            return false;
        }
    }

    /// <summary>Cópia independente, para editar sem mexer nas configurações em uso.</summary>
    public AppSettings Clone() => JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this, Options), Options)!;

    internal bool Matches(AppSettings other) =>
        JsonSerializer.Serialize(this, Options) == JsonSerializer.Serialize(other, Options);

    /// <summary>Escolhe uma posição inicial que não fique em cima do botão de Widgets do Windows.</summary>
    private static AppSettings FirstRun()
    {
        var s = new AppSettings();
        using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced");
        var leftAligned = k?.GetValue("TaskbarAl") is int al && al == 0;
        var widgetsOn = k?.GetValue("TaskbarDa") is not int da || da != 0;
        if (leftAligned) { s.Anchor = "Tray"; s.Offset = 10; }
        else if (widgetsOn) s.Offset = 220;
        return s;
    }
}

internal static class Startup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "TokenBar";

    public static bool IsEnabled
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey);
            return k?.GetValue(Name) is string;
        }
    }

    public static void Set(bool on)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) k.SetValue(Name, $"\"{Environment.ProcessPath}\"");
        else k.DeleteValue(Name, false);
    }
}
