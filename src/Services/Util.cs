using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using TokenBar.Models;

namespace TokenBar.Services;

internal static class Http
{
    public static readonly HttpClient Client = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    {
        Timeout = TimeSpan.FromSeconds(20),
    };

    /// <summary>Para servidores locais (Antigravity) que usam certificado autoassinado. Só aceita loopback.</summary>
    public static readonly HttpClient Loopback = new(new HttpClientHandler
    {
        ServerCertificateCustomValidationCallback = (req, _, _, _) =>
            req.RequestUri is { } u && (u.Host == "127.0.0.1" || u.Host == "localhost"),
    })
    {
        Timeout = TimeSpan.FromSeconds(4),
    };
}

internal static class Paths
{
    public static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    /// <summary>Pasta do executável (app portátil); %APPDATA%\TokenBar se ela não for gravável.</summary>
    public static string ConfigDir { get; } = PickConfigDir();

    private static string PickConfigDir()
    {
        var exeDir = AppContext.BaseDirectory;
        try
        {
            var probe = Path.Combine(exeDir, ".write-test");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return exeDir;
        }
        catch
        {
            return Dir(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TokenBar"));
        }
    }
    public static string DataDir => Dir(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TokenBar"));

    private static string Dir(string p) { Directory.CreateDirectory(p); return p; }
}

internal static class Log
{
    private static readonly object Gate = new();

    public static void Write(string msg)
    {
        try
        {
            lock (Gate)
            {
                var path = Path.Combine(Paths.DataDir, "log.txt");
                if (File.Exists(path) && new FileInfo(path).Length > 512 * 1024) File.Delete(path);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {msg}{Environment.NewLine}");
            }
        }
        catch { /* log nunca derruba o app */ }
    }
}

internal static class Json
{
    public static JsonElement? Prop(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v : null;

    public static JsonElement? Prop(this JsonElement? e, string name) => e is { } x ? x.Prop(name) : null;

    public static string? Str(this JsonElement? e, string name) => e.Prop(name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;
    public static string? Str(this JsonElement e, string name) => ((JsonElement?)e).Str(name);

    public static double? Num(this JsonElement? e, string name) => e.Prop(name) is { } v ? AsNumber(v) : null;
    public static double? Num(this JsonElement e, string name) => ((JsonElement?)e).Num(name);

    public static bool? Bool(this JsonElement? e, string name) => e.Prop(name) is { } v && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;
    public static bool? Bool(this JsonElement e, string name) => ((JsonElement?)e).Bool(name);

    public static double? AsNumber(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.Number => v.GetDouble(),
        JsonValueKind.String when double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => d,
        _ => null,
    };

    /// <summary>Aceita ISO-8601, epoch em segundos ou em milissegundos.</summary>
    public static DateTimeOffset? AsTime(JsonElement? v)
    {
        if (v is not { } e) return null;
        if (AsNumber(e) is { } n && n > 0)
            return n > 1e12 ? DateTimeOffset.FromUnixTimeMilliseconds((long)n) : DateTimeOffset.FromUnixTimeSeconds((long)n);
        if (e.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(e.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t))
            return t;
        return null;
    }
}

internal static class Fmt
{
    private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");

    public static string When(DateTimeOffset t)
    {
        var l = t.ToLocalTime().DateTime;
        var today = DateTime.Today;
        if (l.Date == today) return l.ToString("HH:mm");
        if (l.Date == today.AddDays(1)) return "amanhã " + l.ToString("HH:mm");
        if (l.Date > today && l.Date < today.AddDays(7)) return l.ToString("ddd", Pt).TrimEnd('.') + " " + l.ToString("HH:mm");
        return l.ToString("dd/MM HH:mm");
    }

    /// <summary>Tempo restante: "em 40 min", "em 16 h", "em 1 dia e 4 h".</summary>
    public static string Until(DateTimeOffset t)
    {
        var d = t - DateTimeOffset.Now;
        if (d.TotalMinutes < 60) return $"em {Math.Max(1, (int)d.TotalMinutes)} min";
        if (d.TotalHours < 24) return $"em {(int)d.TotalHours} h";
        var days = (int)d.TotalDays;
        return $"em {days} {(days == 1 ? "dia" : "dias")}" + (d.Hours > 0 ? $" e {d.Hours} h" : "");
    }

    /// <summary>Versão curta para a barra: só a hora se faltar menos de 24 h.</summary>
    public static string WhenShort(DateTimeOffset t) =>
        t - DateTimeOffset.Now < TimeSpan.FromHours(24) ? t.ToLocalTime().ToString("HH:mm") : When(t);

    public static string Reset(UsageWindow w, DateTimeOffset now) =>
        w.ResetsAt is not { } r ? "" : r <= now ? "reiniciado" : "reinicia " + When(r);

    public static string Ago(DateTimeOffset t)
    {
        var d = DateTimeOffset.Now - t;
        if (d.TotalSeconds < 60) return "agora";
        if (d.TotalMinutes < 60) return $"há {(int)d.TotalMinutes} min";
        if (d.TotalHours < 24) return $"há {(int)d.TotalHours} h";
        return "em " + t.ToLocalTime().ToString("dd/MM HH:mm");
    }

    public static string Pct(double v) => $"{Math.Round(v):0}%";

    public static string WindowLabel(double seconds) => seconds switch
    {
        18000 => "5 horas",
        604800 => "Semana",
        86400 => "Dia",
        _ when seconds % 86400 == 0 => $"{seconds / 86400:0} dias",
        _ when seconds >= 3600 => $"{seconds / 3600:0.#} horas",
        _ => $"{seconds / 60:0} min",
    };

    public static WindowKind KindFor(double seconds) =>
        seconds <= 6 * 3600 ? WindowKind.Session : seconds >= 6 * 86400 ? WindowKind.Weekly : WindowKind.Other;

    public static string Join(params string?[] parts) => string.Join(" · ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));

    public static string Title(string? s) => string.IsNullOrEmpty(s) ? "" : char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>Contagem compacta: "866", "147,4k", "866,3M", "1,02B".</summary>
    public static string Compact(long n) => n switch
    {
        < 1_000 => n.ToString(Pt),
        < 1_000_000 => (n / 1e3).ToString("0.#", Pt) + "k",
        < 1_000_000_000 => (n / 1e6).ToString("0.##", Pt) + "M",
        _ => (n / 1e9).ToString("0.##", Pt) + "B",
    };

    /// <summary>"seg", "ter"... para o gráfico; o dia de hoje vira "hoje".</summary>
    public static string Day(DateTime d) => d.ToString("ddd dd/MM", Pt).Replace(".", "");
}
