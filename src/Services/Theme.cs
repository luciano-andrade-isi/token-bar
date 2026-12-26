using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace TokenBar.Services;

/// <summary>
/// Cores seguem o Windows: a barra de tarefas usa o tema do sistema ("SystemUsesLightTheme")
/// e o painel usa o tema dos apps ("AppsUseLightTheme"), como os flyouts nativos.
/// </summary>
internal static class Theme
{
    public static bool TaskbarLight { get; private set; }
    public static bool AppsLight { get; private set; }
    public static bool Transparency { get; private set; }

    public static void Apply()
    {
        using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
        {
            TaskbarLight = k?.GetValue("SystemUsesLightTheme") is int s && s != 0;
            AppsLight = k?.GetValue("AppsUseLightTheme") is int a && a != 0;
            Transparency = k?.GetValue("EnableTransparency") is not int t || t != 0;
        }

        var r = Application.Current.Resources;
        r["TbFg"] = B(TaskbarLight ? "#1A1A1A" : "#FFFFFF");
        r["TbHover"] = B(TaskbarLight ? "#12000000" : "#16FFFFFF");
        r["TbPressed"] = B(TaskbarLight ? "#0A000000" : "#0EFFFFFF");
        r["TbActRunning"] = B(TaskbarLight ? "#0067C0" : "#4CC2FF");
        r["TbActAttention"] = B(TaskbarLight ? "#B86E00" : "#F2B54A");
        r["ActRunning"] = B(AppsLight ? "#0067C0" : "#4CC2FF");
        r["ActAttention"] = B(AppsLight ? "#B86E00" : "#F2B54A");

        r["Fg"] = B(AppsLight ? "#1B1B1B" : "#FFFFFF");
        r["FgSecondary"] = B(AppsLight ? "#5C5C5C" : "#C8C8C8");
        r["FgTertiary"] = B(AppsLight ? "#808080" : "#8E8E8E");
        r["Track"] = B(AppsLight ? "#1A000000" : "#2BFFFFFF");
        r["Divider"] = B(AppsLight ? "#14000000" : "#17FFFFFF");
        // Com "Efeitos de transparência" ligados a tonalidade vem do desfoque (FlyoutWindow.ApplyBackdrop).
        r["FlyoutTint"] = B(Transparency ? "#00000000" : AppsLight ? "#FFF3F3F3" : "#FF202020");
        r["FlyoutBorder"] = B(AppsLight ? "#18000000" : "#22FFFFFF");
        r["FooterBg"] = B(AppsLight ? "#08000000" : "#0AFFFFFF");
        // Tooltip é uma janela própria, sem o desfoque do painel: fundo sólido.
        r["TipBg"] = B(AppsLight ? "#F9F9F9" : "#2C2C2C");
        r["TipBorder"] = B(AppsLight ? "#1F000000" : "#33FFFFFF");
        r["TipCloud"] = B(AppsLight ? "#7447B6" : "#BA9BFF");
        r["TipRead"] = B(AppsLight ? "#426FBB" : "#7CB2FC");
        r["TipWrite"] = B(AppsLight ? "#087B62" : "#58D7B4");
        r["FieldBg"] = B(AppsLight ? "#B3FFFFFF" : "#14FFFFFF");
        r["LinkHover"] = B(AppsLight ? "#0F000000" : "#14FFFFFF");
        r["Warning"] = B(AppsLight ? "#9D5D00" : "#F2B54A");
        r["Accent"] = new SolidColorBrush(AccentColor());
        r["AccentFg"] = B(AppsLight ? "#FFFFFF" : "#000000");
    }

    private static Color AccentColor()
    {
        using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
        if (k?.GetValue("AccentColor") is int abgr)
        {
            var c = Color.FromRgb((byte)abgr, (byte)(abgr >> 8), (byte)(abgr >> 16));
            // No tema escuro o Windows usa uma variação mais clara do acento.
            return AppsLight ? c : Lerp(c, Colors.White, 0.35);
        }
        return AppsLight ? Color.FromRgb(0x00, 0x5F, 0xB8) : Color.FromRgb(0x60, 0xCD, 0xFF);
    }

    private static Color Lerp(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    private static SolidColorBrush B(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }
}
