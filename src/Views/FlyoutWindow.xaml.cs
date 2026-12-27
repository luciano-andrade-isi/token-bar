using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using TokenBar.Agents;
using TokenBar.Controls;
using TokenBar.Models;
using TokenBar.Native;
using TokenBar.Services;

namespace TokenBar.Views;

/// <summary>Painel de detalhes no estilo dos flyouts do Windows 11 (acrílico, cantos arredondados).</summary>
public partial class FlyoutWindow : Window
{
    private readonly App _app;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(30) };
    private IntPtr _hwnd;
    private Win32.RECT _anchor;
    private bool _syncingToggle;

    public IntPtr Handle => _hwnd;
    public DateTime HiddenAt { get; private set; }

    public FlyoutWindow(App app)
    {
        _app = app;
        InitializeComponent();

        RefreshButton.Click += async (_, _) => await _app.Usage.RefreshAllAsync();
        QuitButton.Click += (_, _) => _app.Quit();
        ConfigButton.Click += (_, _) => BeginEdit();
        CancelButton.Click += (_, _) => EndEdit();
        SaveButton.Click += async (_, _) => await SaveEdit();
        StartupToggle.Checked += (_, _) => SetStartup(true);
        StartupToggle.Unchecked += (_, _) => SetStartup(false);
        Deactivated += (_, _) => HideFlyout();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            if (_editing) EndEdit(); else HideFlyout();
        };
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(Place, DispatcherPriority.Loaded);
        _clock.Tick += (_, _) => Refresh();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        Win32.AddExStyle(_hwnd, Win32.WS_EX_TOOLWINDOW, Win32.WS_EX_APPWINDOW);
        HwndSource.FromHwnd(_hwnd)!.CompositionTarget!.BackgroundColor = Colors.Transparent;
        ApplyBackdrop();
    }

    public void ApplyBackdrop()
    {
        if (_hwnd == IntPtr.Zero) return;
        Win32.SetDwm(_hwnd, Win32.DWMWA_USE_IMMERSIVE_DARK_MODE, Theme.AppsLight ? 0 : 1);
        Win32.SetDwm(_hwnd, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, 2); // arredondado
        if (Theme.Transparency)
        {
            // O acrílico "transitório" do DWM é quase opaco; a barra de tarefas é bem mais translúcida.
            Win32.SetDwm(_hwnd, Win32.DWMWA_SYSTEMBACKDROP_TYPE, 1); // nenhum: o desfoque vem do accent
            uint alpha = (uint)Math.Round(_app.Settings.FlyoutOpacity * 2.55);
            Win32.SetAcrylicBlur(_hwnd, (alpha << 24) | (Theme.AppsLight ? 0xF3F3F3u : 0x1C1C1Cu));
        }
        else
        {
            Win32.SetAcrylicBlur(_hwnd, null);
            Win32.SetDwm(_hwnd, Win32.DWMWA_SYSTEMBACKDROP_TYPE, 3);
        }
    }

    internal void ShowNear(Win32.RECT anchor)
    {
        _anchor = anchor;
        Build();
        Root.Opacity = 0;
        Show();
        Place();
        Activate();
        Win32.SetForegroundWindow(_hwnd);

        var ease = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 6 };
        Slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(18, 0, TimeSpan.FromMilliseconds(320)) { EasingFunction = ease });
        Root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
        _clock.Start();
    }

    public void HideFlyout()
    {
        if (!IsVisible) return;
        HiddenAt = DateTime.Now;
        _clock.Stop();
        Hide();
        if (!_returnFromExternalFile)
        {
            _updateRequest?.Cancel();
            _editing = false;
        }
        _returnFromExternalFile = false;
        _app.Activity.MarkSeen(); // o que estava "concluída" já foi visto
    }

    /// <summary>Reconstrói com dados novos mantendo a borda inferior no lugar.</summary>
    public void Refresh()
    {
        if (!IsVisible) return;
        Build();
        Place();
    }

    private void Place()
    {
        if (_hwnd == IntPtr.Zero || !IsVisible) return;
        // O widget e a bandeja ficam sempre na barra principal.
        var tb = Win32.FindWindow("Shell_TrayWnd", null);
        var mi = Win32.Monitor(tb != IntPtr.Zero ? tb : _hwnd);
        var work = mi.rcWork;
        double scale = Win32.GetDpiForWindow(_hwnd) / 96.0;

        MaxHeight = Math.Max(200, work.Height / scale - 24);
        MaxWidth = Math.Max(ColumnWidth, work.Width / scale - 24);
        UpdateLayout();

        int w = (int)Math.Ceiling(ActualWidth * scale);
        int h = (int)Math.Ceiling(ActualHeight * scale);
        int m = (int)Math.Round(12 * scale);
        int x = Math.Clamp((_anchor.Left + _anchor.Right) / 2 - w / 2, work.Left + m, Math.Max(work.Left + m, work.Right - m - w));
        bool taskbarOnTop = work.Top > mi.rcMonitor.Top;
        int y = taskbarOnTop ? work.Top + m : work.Bottom - m - h;
        Win32.SetWindowPos(_hwnd, Win32.HWND_TOPMOST, x, y, 0, 0, Win32.SWP_NOSIZE);
    }

    private void SetStartup(bool on)
    {
        if (_syncingToggle) return;
        try { Startup.Set(on); }
        catch (Exception ex) { Log.Write("startup: " + ex.Message); }
    }

    private Brush Res(string key) => (Brush)FindResource(key);

    private void Build()
    {
        _syncingToggle = true;
        StartupToggle.IsChecked = Startup.IsEnabled;
        _syncingToggle = false;

        var refreshing = _app.Usage.IsRefreshing;
        RefreshButton.Content = refreshing ? "Atualizando…" : "Atualizar";
        RefreshButton.IsEnabled = !refreshing && !_editing;
        RefreshButton.Visibility = _editing ? Visibility.Hidden : Visibility.Visible;
        ConfigButton.Visibility = QuitButton.Visibility = _editing ? Visibility.Collapsed : Visibility.Visible;
        CancelButton.Visibility = SaveButton.Visibility = _editing ? Visibility.Visible : Visibility.Collapsed;
        if (_editing) return; // o formulário não é refeito a cada atualização

        Sections.Children.Clear();
        var now = DateTimeOffset.Now;
        foreach (var st in _app.Usage.States)
            Sections.Children.Add(BuildSection(st, Sections.Children.Count == 0, now));

        if (Sections.Children.Count == 0)
            Sections.Children.Add(new TextBlock
            {
                Text = "Nenhum provedor ativo. Ative algum em Configurar.",
                Foreground = Res("FgSecondary"), Margin = new Thickness(18), TextWrapping = TextWrapping.Wrap,
                Width = ColumnWidth - 36,
            });
    }

    /// <summary>Largura de cada coluna (um provedor por coluna).</summary>
    private const double ColumnWidth = 340;

    private UIElement BuildSection(ProviderState st, bool first, DateTimeOffset now)
    {
        var fg = Res("Fg");
        var fg2 = Res("FgSecondary");
        var fg3 = Res("FgTertiary");
        var snap = st.Snapshot;
        var panel = new StackPanel();

        // Cabeçalho: ícone, nome, "atualizado há X".
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new ProviderIcon
        {
            ProviderId = st.Id, Width = 20, Height = 20, Foreground = fg,
            Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center,
        });
        header.Children.Add(Cell(new TextBlock
        {
            Text = ProviderVisuals.Name(st.Id), FontSize = 16, FontWeight = FontWeights.SemiBold,
            Foreground = fg, VerticalAlignment = VerticalAlignment.Center,
        }, 1));
        if (snap != null)
            header.Children.Add(Cell(new TextBlock
            {
                Text = "atualizado " + Fmt.Ago(snap.UpdatedAt), FontSize = 12,
                Foreground = fg3, VerticalAlignment = VerticalAlignment.Center,
            }, 2));
        panel.Children.Add(header);

        if (!string.IsNullOrWhiteSpace(snap?.Subtitle))
            panel.Children.Add(new TextBlock
            {
                Text = snap.Subtitle, FontSize = 12.5, Foreground = fg2,
                Margin = new Thickness(30, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis,
            });

        var accent = ProviderVisuals.Accent(st.Id) ?? fg;
        foreach (var w in snap?.Windows ?? new List<UsageWindow>())
        {
            var pct = w.EffectivePercent(now);
            var row = new Grid { Margin = new Thickness(0, 12, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(54) });

            var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            labels.Children.Add(new TextBlock
            {
                Text = w.Label, FontSize = 14,
                FontWeight = w.Primary ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = w.Primary ? fg : fg2, TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var reset = Fmt.Reset(w, now);
            if (reset.Length > 0)
                labels.Children.Add(new TextBlock { Text = reset, FontSize = 12, Foreground = fg3, Margin = new Thickness(0, 1, 0, 0) });
            row.Children.Add(labels);

            row.Children.Add(Cell(new UsageBar
            {
                Value = pct, Height = 6, Fill = accent, Track = Res("Track"),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0),
            }, 1));
            row.Children.Add(Cell(new TextBlock
            {
                Text = Fmt.Pct(pct), FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = fg,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            }, 2));
            panel.Children.Add(row);
        }

        if (st.Error != null)
            panel.Children.Add(new TextBlock
            {
                Text = (snap != null ? "Não foi possível atualizar: " : "") + st.Error,
                FontSize = 12.5, Foreground = Res("Warning"), TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(snap == null ? 30 : 0, snap == null ? 4 : 12, 0, 0),
            });
        else if (snap == null)
            panel.Children.Add(new TextBlock
            {
                Text = "Consultando…", FontSize = 12.5, Foreground = fg3, Margin = new Thickness(30, 4, 0, 0),
            });

        // Resets grátis, notas e sessões ficam abaixo do gráfico.
        var rest = new StackPanel();
        if (snap?.ResetCredits is { } n)
        {
            var credits = n switch
            {
                0 => "Nenhum reset grátis disponível",
                1 => "1 reset grátis disponível",
                _ => $"{n} resets grátis disponíveis",
            };
            if (n > 0 && snap.ResetCreditsNextExpiry is { } exp) credits += " · expira " + Fmt.When(exp);
            var line = new TextBlock { FontSize = 12.5, Foreground = fg3, Margin = new Thickness(0, 12, 0, 0), TextWrapping = TextWrapping.Wrap };
            if (snap.ResetExpiringSoon(now))
            {
                // Vence em menos de 2 dias: destaque em âmbar, com o tempo restante.
                line.SetResourceReference(TextBlock.ForegroundProperty, "ActAttention");
                line.Inlines.Add(new Run(ProviderVisuals.WarningGlyph + "  ") { FontFamily = ProviderVisuals.IconFont, FontSize = 12 });
                credits += $" ({Fmt.Until(snap.ResetCreditsNextExpiry!.Value)})";
            }
            line.Inlines.Add(new Run(credits));
            rest.Children.Add(line);
        }
        if (!string.IsNullOrWhiteSpace(snap?.Note))
            rest.Children.Add(new TextBlock
            {
                Text = snap.Note, FontSize = 12.5, Foreground = fg3, Margin = new Thickness(0, 12, 0, 0), TextWrapping = TextWrapping.Wrap,
            });

        var sessions = _app.Activity.For(st.Id);
        if (sessions.Count > 0) rest.Children.Add(BuildSessions(sessions, now));

        // Linhas com altura compartilhada entre as colunas (Sections é o escopo): o gráfico de
        // Alinha o histórico entre provedores com números diferentes de janelas.
        var column = new Grid { Margin = new Thickness(18, 14, 18, 16) };
        column.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, SharedSizeGroup = "Limits" });
        column.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, SharedSizeGroup = "History" });
        column.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        column.Children.Add(panel);
        if (st.History is { } history)
        {
            var chart = BuildHistory(history, accent);
            Grid.SetRow(chart, 1);
            column.Children.Add(chart);
        }
        Grid.SetRow(rest, 2);
        column.Children.Add(rest);

        return new Border
        {
            Child = column,
            Width = ColumnWidth,
            BorderBrush = Res("Divider"),
            BorderThickness = new Thickness(first ? 0 : 1, 0, 0, 0),
        };
    }

    /// <summary>Tokens por dia do mês e modelos mais usados nos registros disponíveis.</summary>
    private UIElement BuildHistory(TokenHistory h, Brush accent)
    {
        const double ChartHeight = 52;
        const int MaxModels = 6;
        var fg = Res("Fg");
        var fg2 = Res("FgSecondary");
        var fg3 = Res("FgTertiary");
        var box = new StackPanel { Margin = new Thickness(0, 16, 0, 0) };
        var month = h.Daily.Aggregate(TokenCounts.Zero, (sum, day) => sum + day.Usage);
        bool accountOnly = h.Models.Count == 0 && h.AccountTokens?.Sum() > 0;
        var daily = h.Daily.Select(d => d.Usage).ToArray();
        var read = Res("TipRead");
        var write = Res("TipWrite");

        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(new TextBlock
        {
            Text = Fmt.Title(h.Start.ToString("MMMM yyyy", Pt)), FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = fg3,
            VerticalAlignment = VerticalAlignment.Bottom,
        });
        head.Children.Add(Cell(new TextBlock
        {
            Text = accountOnly ? "—" : TokenCount(month.Uncached),
            FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = fg,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
        }, 1));
        box.Children.Add(head);
        box.Children.Add(new TextBlock
        {
            Text = $"{h.Source} · Tokens sem cache",
            FontSize = 11.5, Foreground = fg3, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap,
        });

        var split = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        var output = DayTotal(accountOnly ? null : month.Output, "escrita", HorizontalAlignment.Right, write);
        DockPanel.SetDock(output, Dock.Right);
        split.Children.Add(output);
        split.Children.Add(DayTotal(accountOnly ? null : month.Input, "leitura", HorizontalAlignment.Left, read));
        box.Children.Add(split);

        var chart = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        chart.RowDefinitions.Add(new RowDefinition { Height = new GridLength(ChartHeight) });
        chart.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        long max = Math.Max(1, daily.Max(d => d.Uncached ?? 0));
        for (int i = 0; i < daily.Length; i++)
        {
            chart.ColumnDefinitions.Add(new ColumnDefinition());
            var usage = daily[i];
            long tokens = usage.Uncached ?? 0;
            var bar = new Border
            {
                // Dia sem uso fica com um traço, para o eixo não sumir.
                Height = tokens == 0 ? 2 : Math.Max(3, ChartHeight * tokens / max),
                Background = tokens == 0 ? Res("Track") : read,
                CornerRadius = new CornerRadius(3, 3, 1, 1),
                Margin = new Thickness(1.5, 0, 1.5, 0),
                VerticalAlignment = VerticalAlignment.Bottom,
            };
            if (tokens > 0 && usage.Output > 0)
            {
                var ratio = (double)usage.Output.Value / tokens;
                bar.Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0), EndPoint = new Point(0, 1),
                    GradientStops = new GradientStopCollection
                    {
                        new(((SolidColorBrush)write).Color, 0),
                        new(((SolidColorBrush)write).Color, ratio),
                        new(((SolidColorBrush)read).Color, ratio),
                        new(((SolidColorBrush)read).Color, 1),
                    },
                };
            }
            var cell = new Border { Child = bar, Background = Brushes.Transparent, ToolTip = DayTip(h, i, accent) };
            ToolTipService.SetInitialShowDelay(cell, 120);
            ToolTipService.SetShowDuration(cell, 60_000);
            ToolTipService.SetPlacement(cell, PlacementMode.Top);
            // Destaque da barra sob o mouse: as outras ficam um pouco apagadas.
            bar.Opacity = 0.85;
            cell.MouseEnter += (_, _) => bar.Opacity = 1;
            cell.MouseLeave += (_, _) => bar.Opacity = 0.85;
            chart.Children.Add(Cell(cell, i));
            bool last = i == daily.Length - 1;
            if (!last && (daily.Length - i < 4 || (i != 0 && (i + 1) % 5 != 0))) continue;
            var label = new TextBlock
            {
                Text = (i + 1).ToString(), FontSize = 11, Foreground = last ? fg : fg3,
                FontWeight = last ? FontWeights.SemiBold : FontWeights.Normal,
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0),
            };
            Grid.SetRow(label, 1);
            int first = Math.Max(0, i - 1);
            Grid.SetColumnSpan(label, Math.Min(3, daily.Length - first));
            chart.Children.Add(Cell(label, first));
        }
        box.Children.Add(chart);

        if (h.Models.Count == 0)
        {
            box.Children.Add(new TextBlock
            {
                Text = accountOnly ? "Sem registros locais para detalhar o uso da conta."
                    : "Nenhum uso registrado neste período",
                FontSize = 12.5, Foreground = fg3, Margin = new Thickness(0, 10, 0, 0),
                TextWrapping = TextWrapping.Wrap,
            });
            return box;
        }

        var list = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        list.ColumnDefinitions.Add(new ColumnDefinition());
        for (int i = 0; i < 3; i++)
            list.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });
        list.RowDefinitions.Add(new RowDefinition());
        var headings = new[] { "Modelo", "Leitura", "Escrita", "Cache" };
        for (int i = 0; i < headings.Length; i++)
            list.Children.Add(Cell(new TextBlock
            {
                Text = headings[i], FontSize = 11.5, Foreground = fg3,
                HorizontalAlignment = i == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right,
            }, i));
        foreach (var m in h.Models.Take(MaxModels))
        {
            int row = list.RowDefinitions.Count;
            list.RowDefinitions.Add(new RowDefinition());
            var name = new TextBlock
            {
                Text = m.Model, FontSize = 12.5, Foreground = fg2, TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 5, 4, 0),
            };
            var modelTip = new ToolTip
            {
                Content = $"{m.Model}\n{CacheDetails(m.Usage)}", Style = (Style)FindResource("RichTip"),
            };
            name.ToolTip = modelTip;
            Grid.SetRow(name, row);
            list.Children.Add(name);
            var values = new[] { m.Usage.Input, m.Usage.Output, m.Usage.Cache };
            for (int i = 0; i < values.Length; i++)
            {
                var value = new TextBlock
                {
                    Text = values[i] is { } count ? Fmt.Compact(count) : "—",
                    FontSize = 12.5, FontWeight = i == 2 ? FontWeights.Normal : FontWeights.SemiBold,
                    Foreground = i == 2 ? fg2 : fg, HorizontalAlignment = HorizontalAlignment.Right,
                    Margin = new Thickness(0, 5, 0, 0), ToolTip = modelTip,
                };
                Grid.SetRow(value, row);
                list.Children.Add(Cell(value, i + 1));
            }
        }
        box.Children.Add(list);
        if (h.Models.Count > MaxModels)
            box.Children.Add(new TextBlock
            {
                Text = $"+{h.Models.Count - MaxModels} outros", FontSize = 12, Foreground = fg3, Margin = new Thickness(0, 4, 0, 0),
            });
        return box;
    }

    private static string TokenCount(long? value) => value.HasValue ? Fmt.Compact(value.Value) : "indisponível";

    private static string CacheDetails(TokenCounts usage) =>
        $"Cache (tokens)  {TokenCount(usage.Cache)}\n" +
        $"Leitura  {TokenCount(usage.CacheRead)}\nEscrita  {TokenCount(usage.CacheWrite)}";

    private TextBlock DayTotal(long? count, string label, HorizontalAlignment alignment, Brush? color = null)
    {
        var text = new TextBlock { HorizontalAlignment = alignment };
        text.Inlines.Add(new Run(TokenCount(count))
        {
            FontSize = count.HasValue ? 19 : 12, FontWeight = FontWeights.SemiBold, Foreground = color ?? Res("Fg"),
        });
        text.Inlines.Add(new Run($"  {label}") { FontSize = 12, Foreground = Res("FgSecondary") });
        return text;
    }

    private ToolTip DayTip(TokenHistory h, int i, Brush accent)
    {
        var day = h.Start.AddDays(i);
        var models = h.DayModels[i];
        var box = new StackPanel { Width = 322 };
        var title = Fmt.Title(day.ToString("dddd, d 'de' MMMM", Pt));
        if (day == DateTime.Today) title += " · hoje";
        var header = new DockPanel();
        if (h.DailyCostBrl[i] is { } cost)
        {
            var estimate = new TextBlock
            {
                Text = $"≈ R$ {cost.ToString("N2", Pt)}", FontSize = 12, Foreground = Res("FgTertiary"),
                Margin = new Thickness(8, 0, 0, 0),
            };
            DockPanel.SetDock(estimate, Dock.Right);
            header.Children.Add(estimate);
        }
        header.Children.Add(new TextBlock { Text = title, FontSize = 12, Foreground = Res("FgSecondary") });
        box.Children.Add(header);

        if (models.Count > 0)
        {
            var usage = h.Daily[i].Usage;
            var summary = new Grid { Margin = new Thickness(0, 2, 0, 0) };
            summary.ColumnDefinitions.Add(new ColumnDefinition());
            summary.ColumnDefinitions.Add(new ColumnDefinition());
            summary.Children.Add(DayTotal(usage.Input, "leitura", HorizontalAlignment.Left));
            summary.Children.Add(Cell(DayTotal(usage.Output, "escrita", HorizontalAlignment.Right), 1));
            box.Children.Add(summary);
        }
        else
        {
            box.Children.Add(new TextBlock
            {
                Text = h.AccountTokens?[i] > 0 ? "Leitura e escrita indisponíveis neste PC" : "Sem uso neste dia",
                FontSize = 13, Foreground = Res("FgSecondary"),
                Margin = new Thickness(0, 4, 0, 0),
            });
        }

        foreach (var model in models)
        {
            box.Children.Add(new Border
            {
                Height = 1, Background = Res("TipBorder"), Margin = new Thickness(0, 10, 0, 8),
            });
            box.Children.Add(ModelDayDetails(model, accent, h.HasCallCounts));
        }
        return new ToolTip { Content = box, Style = (Style)FindResource("RichTip") };
    }

    private StackPanel ModelDayDetails(ModelTokens model, Brush accent, bool showCalls)
    {
        var panel = new StackPanel();
        var fg = Res("Fg");
        var secondary = Res("FgSecondary");
        var origin = model.Origin;
        bool cloud = origin.Equals("Nuvem", StringComparison.OrdinalIgnoreCase);
        var marker = cloud ? Res("TipCloud") : accent;

        var heading = new DockPanel { LastChildFill = true };
        var tag = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        tag.Children.Add(new Ellipse
        {
            Width = 7, Height = 7, Fill = marker, Margin = new Thickness(0, 0, 5, 0),
        });
        tag.Children.Add(new TextBlock
        {
            Text = origin, FontSize = 12, Foreground = secondary, FontWeight = FontWeights.SemiBold,
            MaxWidth = 106, TextTrimming = TextTrimming.CharacterEllipsis,
        });
        DockPanel.SetDock(tag, Dock.Right);
        heading.Children.Add(tag);
        heading.Children.Add(new TextBlock
        {
            Text = model.Model, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = fg,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 8, 0),
        });
        panel.Children.Add(heading);

        var usage = model.Usage;
        var totals = new DockPanel { Margin = new Thickness(0, 1, 0, 6) };
        var cache = new TextBlock
        {
            Text = $"{TokenCount(usage.Cache)} Cache total",
            FontSize = 12, Foreground = secondary, Margin = new Thickness(8, 0, 0, 0),
        };
        DockPanel.SetDock(cache, Dock.Right);
        totals.Children.Add(cache);
        var tokens = new TextBlock
        {
            Text = $"{Fmt.Compact(model.Tokens)} tokens",
            FontSize = 12, Foreground = secondary, TextWrapping = TextWrapping.Wrap,
        };
        if (showCalls)
            tokens.Text += $" · {Fmt.Compact(model.Calls)} {(model.Calls == 1 ? "chamada" : "chamadas")}";
        totals.Children.Add(tokens);
        panel.Children.Add(totals);

        var read = Res("TipRead");
        var write = Res("TipWrite");
        var track = Res("Track");
        var rows = new Grid();
        rows.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rows.ColumnDefinitions.Add(new ColumnDefinition());
        rows.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        void AddRow(string label, long? count, UIElement? bar)
        {
            int row = rows.RowDefinitions.Count;
            rows.RowDefinitions.Add(new RowDefinition());
            var caption = new TextBlock
            {
                Text = label, Foreground = secondary, FontSize = 12.5,
                Margin = new Thickness(0, 1, 0, 1),
            };
            var value = new TextBlock
            {
                Text = TokenCount(count), FontSize = 13, Foreground = fg, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 1, 0, 1),
            };
            Grid.SetRow(caption, row);
            Grid.SetRow(value, row);
            rows.Children.Add(caption);
            rows.Children.Add(Cell(value, 2));
            if (bar != null)
            {
                Grid.SetRow(bar, row);
                rows.Children.Add(Cell(bar, 1));
            }
        }

        long? direct = usage.Uncached;
        UsageBar? DirectBar(long? count, Brush color) => direct > 0 && count.HasValue
            ? new UsageBar
            {
                Value = 100.0 * count.Value / direct.Value,
                Fill = count.Value == 0 ? Brushes.Transparent : color, Track = track,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0), Height = 5,
            }
            : null;

        AddRow("Leitura", usage.Input, DirectBar(usage.Input, read));
        AddRow("Escrita", usage.Output, DirectBar(usage.Output, write));
        panel.Children.Add(rows);
        return panel;
    }

    private static readonly System.Globalization.CultureInfo Pt = System.Globalization.CultureInfo.GetCultureInfo("pt-BR");

    private UIElement BuildSessions(List<AgentSession> sessions, DateTimeOffset now)
    {
        const int Max = 6;
        var list = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        list.Children.Add(new TextBlock
        {
            Text = "Sessões", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Res("FgTertiary"),
        });
        foreach (var s in sessions.Take(Max))
        {
            var (label, brushKey) = s.State switch
            {
                ActivityState.NeedsInput => (WaitingLabel(s.Detail), "ActAttention"),
                ActivityState.Done => ("concluída " + Fmt.Ago(s.Since), "ActAttention"),
                _ => ("rodando", "ActRunning"),
            };
            var row = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var dot = new Ellipse { Width = 8, Height = 8, Margin = new Thickness(2, 5, 10, 0), VerticalAlignment = VerticalAlignment.Top };
            dot.SetResourceReference(Shape.FillProperty, brushKey);
            row.Children.Add(dot);

            var text = new StackPanel();
            text.Children.Add(new TextBlock
            {
                Text = s.Title, FontSize = 13, Foreground = Res("Fg"), TextTrimming = TextTrimming.CharacterEllipsis,
            });
            if (!string.IsNullOrEmpty(s.Folder) && s.Folder != s.Title)
                text.Children.Add(new TextBlock
                {
                    Text = s.Folder, FontSize = 11.5, Foreground = Res("FgTertiary"), TextTrimming = TextTrimming.CharacterEllipsis,
                });
            row.Children.Add(Cell(text, 1));

            var state = new TextBlock { Text = label, FontSize = 12, Margin = new Thickness(10, 1, 0, 0), VerticalAlignment = VerticalAlignment.Top };
            state.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
            row.Children.Add(Cell(state, 2));
            list.Children.Add(row);
        }
        if (sessions.Count > Max)
            list.Children.Add(new TextBlock
            {
                Text = $"+{sessions.Count - Max} outras", FontSize = 12, Foreground = Res("FgTertiary"), Margin = new Thickness(20, 6, 0, 0),
            });
        return list;
    }

    private static string WaitingLabel(string? detail) => detail switch
    {
        "input needed" or "async-question" => "pergunta para você",
        "dialog open" or "approval-requested" => "aguardando aprovação",
        "plan-mode-prompt" => "plano para aprovar",
        _ => "aguardando você",
    };

    private static UIElement Cell(UIElement e, int column)
    {
        Grid.SetColumn(e, column);
        return e;
    }
}
