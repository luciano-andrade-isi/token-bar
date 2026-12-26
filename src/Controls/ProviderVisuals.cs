using System.Windows;
using System.Windows.Media;

namespace TokenBar.Controls;

/// <summary>Nome, cor e glifo (24×24) de cada provedor.</summary>
public static class ProviderVisuals
{
    public static string Name(string id) => id switch
    {
        "claude" => "Claude",
        "codex" => "Codex",
        "grok" => "Grok",
        "antigravity" => "Antigravity",
        "copilot" => "Copilot",
        _ => id.Length > 0 ? char.ToUpperInvariant(id[0]) + id[1..] : id,
    };

    /// <summary>Fonte de ícones do Windows 11 (com fallback para a do Windows 10).</summary>
    public static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    public const string WarningGlyph = "";
    /// <summary>Seta circular ("reset"), usada na barra quando um reset grátis está para vencer.</summary>
    public const string ResetGlyph = "";

    private static readonly Brush ClaudeBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xD9, 0x77, 0x57)));

    private static readonly Brush GeminiBrush = Frozen(new LinearGradientBrush(
        new GradientStopCollection
        {
            new(Color.FromRgb(0x4A, 0x90, 0xF7), 0),
            new(Color.FromRgb(0x8C, 0x7B, 0xF5), 0.6),
            new(Color.FromRgb(0xB4, 0x72, 0xF0), 1),
        }, new Point(0, 0), new Point(1, 1)));

    /// <summary>Cor da barra de progresso; null = cor do texto (como no visual de referência).</summary>
    public static Brush? Accent(string id) => id switch
    {
        "claude" => ClaudeBrush,
        "antigravity" => Frozen(new LinearGradientBrush(
            Color.FromRgb(0x4A, 0x90, 0xF7), Color.FromRgb(0xB4, 0x72, 0xF0), 0)),
        _ => null,
    };

    public static void Draw(DrawingContext dc, string id, Brush foreground)
    {
        switch (id)
        {
            case "claude":
                dc.DrawGeometry(ClaudeBrush, null, ClaudeGeo);
                break;
            case "codex":
                dc.DrawGeometry(null, new Pen(foreground, 1.65), CodexGeo);
                break;
            case "grok":
                dc.DrawGeometry(null, new Pen(foreground, 2.3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, GrokGeo);
                break;
            case "antigravity":
                dc.DrawGeometry(GeminiBrush, null, SparkleGeo);
                break;
            case "copilot":
                dc.DrawGeometry(null, new Pen(foreground, 1.6) { LineJoin = PenLineJoin.Round }, CopilotGeo);
                dc.DrawGeometry(foreground, null, CopilotEyes);
                break;
            default:
                dc.DrawEllipse(foreground, null, new Point(12, 12), 8, 8);
                break;
        }
    }

    // Raios irregulares, lembrando a "faísca" do Claude.
    private static readonly Geometry ClaudeGeo = BuildClaude();
    // Seis cápsulas entrelaçadas, lembrando o nó do OpenAI.
    private static readonly Geometry CodexGeo = BuildCodex();
    private static readonly Geometry GrokGeo = Frozen(Geometry.Parse("M4.5,20 L17,3.5 M4.5,3.8 L12.6,14.4 M19.8,3.5 L19.8,20.5"));
    private static readonly Geometry SparkleGeo = Frozen(Geometry.Parse(
        "M12,1.5 C12.9,7.2 16.8,11.1 22.5,12 C16.8,12.9 12.9,16.8 12,22.5 C11.1,16.8 7.2,12.9 1.5,12 C7.2,11.1 11.1,7.2 12,1.5 Z"));

    // Cabeça com óculos, lembrando o mascote do Copilot.
    private static readonly Geometry CopilotGeo = Frozen(Geometry.Parse(
        "M3.5,12.5 C3.5,7.5 7,4.5 12,4.5 C17,4.5 20.5,7.5 20.5,12.5 L20.5,16.5 C20.5,18.8 16.8,20.5 12,20.5 C7.2,20.5 3.5,18.8 3.5,16.5 Z " +
        "M6.5,9.3 C6.5,8 7.3,7.5 8.8,7.5 C10.4,7.5 11.2,8.2 11.2,9.8 C11.2,11.4 10.2,12.2 8.8,12.2 C7.3,12.2 6.5,11.2 6.5,9.3 Z " +
        "M17.5,9.3 C17.5,8 16.7,7.5 15.2,7.5 C13.6,7.5 12.8,8.2 12.8,9.8 C12.8,11.4 13.8,12.2 15.2,12.2 C16.7,12.2 17.5,11.2 17.5,9.3 Z"));
    private static readonly Geometry CopilotEyes = Frozen(Geometry.Parse(
        "M9.2,14.6 L10.8,14.6 L10.8,17.2 L9.2,17.2 Z M13.2,14.6 L14.8,14.6 L14.8,17.2 L13.2,17.2 Z"));

    private static Geometry BuildClaude()
    {
        var g = new StreamGeometry { FillRule = FillRule.Nonzero };
        var center = new Point(12, 12);
        double[] lengths = { 11, 8.2, 10.2, 9, 11.2, 8.4, 10.6, 8.8, 11, 8.6, 10, 9.2 };
        using (var c = g.Open())
        {
            for (int i = 0; i < 12; i++)
            {
                double a = i * Math.PI / 6 + 0.13;
                var dir = new Vector(Math.Cos(a), Math.Sin(a));
                var n = new Vector(-dir.Y, dir.X);
                c.BeginFigure(center + dir * 0.6 + n * 1.35, true, true);
                c.PolyLineTo(new[]
                {
                    center + dir * lengths[i] + n * 0.55,
                    center + dir * lengths[i] - n * 0.55,
                    center + dir * 0.6 - n * 1.35,
                }, true, true);
            }
        }
        g.Freeze();
        return g;
    }

    private static Geometry BuildCodex()
    {
        var group = new GeometryGroup();
        for (int i = 0; i < 6; i++)
        {
            var capsule = new RectangleGeometry(new Rect(6.6, 2.3, 6.2, 11.6), 3.1, 3.1)
            {
                Transform = new RotateTransform(i * 60, 12, 12),
            };
            group.Children.Add(capsule);
        }
        group.Freeze();
        return group;
    }

    private static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }
}

public sealed class ProviderIcon : FrameworkElement
{
    public static readonly DependencyProperty ProviderIdProperty = DependencyProperty.Register(
        nameof(ProviderId), typeof(string), typeof(ProviderIcon), new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ForegroundProperty = DependencyProperty.Register(
        nameof(Foreground), typeof(Brush), typeof(ProviderIcon), new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

    public string ProviderId { get => (string)GetValue(ProviderIdProperty); set => SetValue(ProviderIdProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        double s = Math.Min(ActualWidth, ActualHeight) / 24.0;
        if (s <= 0) return;
        dc.PushTransform(new TranslateTransform((ActualWidth - 24 * s) / 2, (ActualHeight - 24 * s) / 2));
        dc.PushTransform(new ScaleTransform(s, s));
        ProviderVisuals.Draw(dc, ProviderId, Foreground);
        dc.Pop();
        dc.Pop();
    }
}

/// <summary>Barra de uso arredondada; perto de 0% vira um ponto, como no visual de referência.</summary>
public sealed class UsageBar : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(UsageBar), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        nameof(Fill), typeof(Brush), typeof(UsageBar), new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrackProperty = DependencyProperty.Register(
        nameof(Track), typeof(Brush), typeof(UsageBar), new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public Brush Fill { get => (Brush)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public Brush Track { get => (Brush)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }

    protected override Size MeasureOverride(Size available) => new(0, 6);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, r = h / 2;
        if (w <= 0 || h <= 0) return;
        dc.DrawRoundedRectangle(Track, null, new Rect(0, 0, w, h), r, r);
        double fill = Math.Max(h, w * Math.Clamp(Value, 0, 100) / 100);
        dc.DrawRoundedRectangle(Fill, null, new Rect(0, 0, fill, h), r, r);
    }
}
