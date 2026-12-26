using System.Windows;
using System.Windows.Controls;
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

/// <summary>
/// Janela sem borda, "sempre no topo", posicionada por cima da barra de tarefas.
/// O Windows 11 não permite mais embutir controles na barra (deskbands), então fazemos como
/// os widgets de música: sobrepomos e reafirmamos o topo quando o foco muda.
/// </summary>
public partial class TaskbarWidget : Window
{
    private readonly App _app;
    private readonly DispatcherTimer _keepOnTop = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private Win32.WinEventProc? _hookProc;
    private IntPtr _hook, _hwnd;
    private uint _taskbarCreatedMsg;

    private bool _pressed, _dragging;
    private Win32.POINT _pressPoint;
    private double _pressOffset;

    public IntPtr Handle => _hwnd;

    public TaskbarWidget(App app)
    {
        _app = app;
        InitializeComponent();

        Host.MouseEnter += (_, _) => Chip.SetResourceReference(Border.BackgroundProperty, "TbHover");
        Host.MouseLeave += (_, _) => { if (!_pressed) Chip.Background = Brushes.Transparent; };
        Host.MouseLeftButtonDown += OnPress;
        Host.MouseMove += OnDrag;
        Host.MouseLeftButtonUp += OnRelease;
        Host.LostMouseCapture += (_, _) => { _pressed = false; _dragging = false; };
        Host.MouseRightButtonUp += (_, e) => { _app.ShowMenu(); e.Handled = true; };

        SizeChanged += (_, _) => Reposition();
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(Reposition, DispatcherPriority.Loaded);
        _keepOnTop.Tick += (_, _) => KeepOnTop();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        // Fora do Alt+Tab e sem roubar o foco ao clicar.
        Win32.AddExStyle(_hwnd, Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE, Win32.WS_EX_APPWINDOW);

        _taskbarCreatedMsg = Win32.RegisterWindowMessage("TaskbarCreated");
        HwndSource.FromHwnd(_hwnd)!.AddHook(WndProc);
        AttachToTaskbar();

        _hookProc = (_, _, _, _, _, _, _) => KeepOnTop();
        _hook = Win32.SetWinEventHook(Win32.EVENT_SYSTEM_FOREGROUND, Win32.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero, _hookProc, 0, 0, Win32.WINEVENT_OUTOFCONTEXT);
        _keepOnTop.Start();
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_hook != IntPtr.Zero) Win32.UnhookWinEvent(_hook);
        _keepOnTop.Stop();
        base.OnClosed(e);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        // Explorer reiniciou: a barra mudou de handle/posição.
        if (msg == _taskbarCreatedMsg) Dispatcher.BeginInvoke(() => { AttachToTaskbar(); Reposition(); }, DispatcherPriority.Background);
        return IntPtr.Zero;
    }

    /// <summary>
    /// Torna a barra dona do widget: janelas possuídas ficam sempre acima da dona, então quando o
    /// Iniciar/Pesquisa trazem a barra para frente o widget sobe junto (só TOPMOST não basta).
    /// </summary>
    private void AttachToTaskbar()
    {
        var tb = Win32.FindWindow("Shell_TrayWnd", null);
        if (tb == IntPtr.Zero || Win32.GetWindowLongPtr(_hwnd, Win32.GWLP_HWNDPARENT) == tb) return;
        Win32.SetWindowLongPtr(_hwnd, Win32.GWLP_HWNDPARENT, tb);
        Log.Write("widget preso à barra de tarefas");
    }


    public void Render()
    {
        Items.Children.Clear();
        var now = DateTimeOffset.Now;
        var fg = (Brush)FindResource("TbFg");
        // Na barra só entram provedores com leitura ou atividade; o painel continua mostrando todos.
        foreach (var st in _app.Usage.States)
        {
            var sessions = _app.Activity.For(st.Id);
            if (st.Snapshot?.GetHeadline() == null && sessions.Count == 0) continue;
            var (text, suffix, dim, resetAt) = Headline(st, now);
            var item = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(Items.Children.Count == 0 ? 0 : 11, 0, 0, 0),
                Opacity = dim ? 0.45 : 1,
            };
            var icon = new Grid { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) };
            icon.Children.Add(new ProviderIcon { ProviderId = st.Id, Width = 15, Height = 15, Foreground = fg });
            if (sessions.Count > 0) icon.Children.Add(ActivityDot(sessions));
            item.Children.Add(icon);
            item.Children.Add(new TextBlock
            {
                Text = text, Foreground = fg, FontSize = 13, FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
            });
            if (suffix != null)
            {
                item.Children.Add(new TextBlock
                {
                    Text = suffix, Foreground = fg, FontSize = 9, FontWeight = FontWeights.SemiBold, Opacity = 0.8,
                    VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(1, -1, 0, 0),
                });
            }
            if (resetAt != null)
            {
                item.Children.Add(new TextBlock
                {
                    Text = $"({resetAt})", Foreground = fg, FontSize = 11.5, Opacity = 0.55,
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 1, 0, 0),
                });
            }
            if (st.Snapshot?.ResetExpiringSoon(now) == true)
            {
                // Reset grátis vencendo em menos de 2 dias.
                var glyph = new TextBlock
                {
                    Text = ProviderVisuals.ResetGlyph, FontFamily = ProviderVisuals.IconFont, FontSize = 11,
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 1, 0, 0),
                };
                glyph.SetResourceReference(TextBlock.ForegroundProperty, "TbActAttention");
                item.Children.Add(glyph);
            }
            Items.Children.Add(item);
        }
        if (Items.Children.Count == 0)
        {
            // Ainda sem dados: um rótulo discreto mantém o widget clicável.
            Items.Children.Add(new TextBlock
            {
                Text = _app.Usage.IsRefreshing ? "TokenBar …" : "TokenBar –",
                Foreground = fg, FontSize = 12, Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center,
            });
        }
        Dispatcher.BeginInvoke(Reposition, DispatcherPriority.Loaded);
    }

    /// <summary>
    /// Bolinha no canto do ícone: âmbar = algo precisa de você (aprovação ou resultado para revisar),
    /// azul pulsando = agente trabalhando.
    /// </summary>
    private UIElement ActivityDot(List<AgentSession> sessions)
    {
        bool attention = ActivityService.NeedsAttention(sessions);
        var dot = new Ellipse
        {
            Width = 7, Height = 7,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, -3, -4, 0),
        };
        dot.SetResourceReference(Shape.FillProperty, attention ? "TbActAttention" : "TbActRunning");
        if (!attention)
            dot.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0.35, TimeSpan.FromSeconds(0.9))
            {
                AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever,
            });
        return dot;
    }

    /// <summary>
    /// Janela de 5h quando existe; senão a semanal, marcada com "s" (semana).
    /// No limite (100%), traz junto o horário em que a janela reinicia.
    /// </summary>
    private (string Text, string? Suffix, bool Dim, string? ResetAt) Headline(ProviderState st, DateTimeOffset now)
    {
        if (st.Snapshot?.GetHeadline() is not { } h)
            return (st.Error != null ? "–" : "…", null, st.Error != null, null);
        var suffix = h.Kind == WindowKind.Weekly ? "s" : null;
        var pct = Math.Round(h.EffectivePercent(now));
        var resetAt = pct >= 100 && h.ResetsAt is { } r && r > now ? Fmt.WhenShort(r) : null;
        return (pct.ToString("0"), suffix, false, resetAt);
    }

    public void Reposition()
    {
        if (_hwnd == IntPtr.Zero) return;
        var tb = Win32.FindWindow("Shell_TrayWnd", null);
        if (tb == IntPtr.Zero || !Win32.GetWindowRect(tb, out var r)) return;

        double scale = Win32.GetDpiForWindow(_hwnd) / 96.0;
        double heightDip = r.Height / scale;
        if (Math.Abs(Host.Height - heightDip) > 0.5)
        {
            Host.Height = heightDip;
            UpdateLayout();
        }

        int w = (int)Math.Ceiling(ActualWidth * scale);
        int off = (int)Math.Round(_app.Settings.Offset * scale);
        int x = _app.Settings.AnchorTray ? TrayLeft(tb, r) - off - w
            : _app.Settings.AnchorRight ? r.Right - off - w
            : r.Left + off;
        x = Math.Clamp(x, r.Left, Math.Max(r.Left, r.Right - w));
        if (Win32.GetWindowRect(_hwnd, out var cur) && cur.Left == x && cur.Top == r.Top) return;
        Win32.SetWindowPos(_hwnd, Win32.HWND_TOPMOST, x, r.Top, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
    }

    /// <summary>
    /// Procura, da bandeja do sistema para a esquerda, um trecho vazio da barra onde o widget caiba.
    /// Outros widgets (ex.: FluentFlyout) costumam ser janelas transparentes da largura da barra,
    /// então olhamos os pixels: coluna com ícone/texto tem contraste vertical alto.
    /// Deve ser chamado com o TokenBar oculto. Retorna o Offset a partir da bandeja, ou null.
    /// </summary>
    public double? FindFreeOffset()
    {
        var tb = Win32.FindWindow("Shell_TrayWnd", null);
        if (tb == IntPtr.Zero || !Win32.GetWindowRect(tb, out var r) || r.Width <= 0) return null;
        double scale = Win32.GetDpiForWindow(tb) / 96.0;

        Host.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        // Folga para os números crescerem ("…" → "100s").
        int need = (int)Math.Ceiling((Host.DesiredSize.Width + 48) * scale);
        int gap = (int)Math.Round(10 * scale);

        bool[] busy;
        try
        {
            using var bmp = new System.Drawing.Bitmap(r.Width, r.Height);
            using (var g = System.Drawing.Graphics.FromImage(bmp))
                g.CopyFromScreen(r.Left, r.Top, 0, 0, bmp.Size);
            busy = new bool[r.Width];
            int y0 = r.Height / 10, y1 = r.Height * 9 / 10;
            for (int x = 0; x < r.Width; x++)
            {
                int min = 255, max = 0;
                for (int y = y0; y < y1; y += 2)
                {
                    var c = bmp.GetPixel(x, y);
                    int lum = (c.R * 3 + c.G * 6 + c.B) / 10;
                    if (lum < min) min = lum;
                    if (lum > max) max = lum;
                }
                busy[x] = max - min > 45;
            }
        }
        catch (Exception ex)
        {
            Log.Write("scan da barra: " + ex.Message);
            return null;
        }

        int trayLeft = TrayLeft(tb, r) - r.Left;
        int run = 0;
        for (int x = trayLeft - 1; x >= 0; x--)
        {
            run = busy[x] ? 0 : run + 1;
            // Ícones de apps no centro também contam como ocupado, então isso nunca os invade.
            if (run >= need + 2 * gap) return (trayLeft - (x + run - gap)) / scale;
        }
        return null;
    }

    /// <summary>
    /// Borda esquerda da bandeja (seta de ícones ocultos, idioma, relógio). Ela cresce quando aparece
    /// um ícone novo (ex.: microfone em uso), por isso o widget se ancora nela e não na borda da tela.
    /// </summary>
    private static int TrayLeft(IntPtr taskbar, Win32.RECT r)
    {
        var tray = Win32.FindWindowEx(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
        return tray != IntPtr.Zero && Win32.GetWindowRect(tray, out var t) && t.Left > r.Left && t.Left <= r.Right
            ? t.Left
            : r.Right;
    }

    private void KeepOnTop()
    {
        if (_hwnd == IntPtr.Zero) return;
        AttachToTaskbar(); // barato; cobre o Explorer reiniciando sem mandar TaskbarCreated
        var hide = ShouldHide(out var why);
        if (hide && Visibility == Visibility.Visible) { Visibility = Visibility.Hidden; Log.Write("widget oculto: " + why); }
        else if (!hide && Visibility != Visibility.Visible) Visibility = Visibility.Visible;
        // Acompanha a bandeja crescendo/encolhendo (não move nada se a posição não mudou).
        if (!hide && !_pressed) Reposition();
        if (!hide) Win32.SetWindowPos(_hwnd, Win32.HWND_TOPMOST, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
    }

    /// <summary>Some com a barra oculta (auto-ocultar) ou com um app em tela cheia (jogos, vídeos).</summary>
    private bool ShouldHide(out string why)
    {
        why = "";
        var tb = Win32.FindWindow("Shell_TrayWnd", null);
        if (tb == IntPtr.Zero || !Win32.GetWindowRect(tb, out var r)) { why = "barra não encontrada"; return true; }
        var mon = Win32.Monitor(tb).rcMonitor;
        int visible = Math.Min(r.Bottom, mon.Bottom) - Math.Max(r.Top, mon.Top);
        if (visible < r.Height / 2) { why = "barra auto-oculta"; return true; }

        var fg = Win32.GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == tb || fg == _hwnd || fg == _app.FlyoutHandle) return false;
        var cls = Win32.ClassName(fg);
        // ForegroundStaging: janela transparente do tamanho da tela que o shell usa nas transições do Iniciar.
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "TopLevelWindowForOverflowXamlIsland"
            or "Windows.UI.Core.CoreWindow" or "XamlExplorerHostIslandWindow" or "ForegroundStaging") return false;
        // Janelas invisíveis ou camufladas pelo DWM (ex.: hosts do Iniciar/Pesquisa) não são tela cheia de verdade.
        if (!Win32.IsWindowVisible(fg) || Win32.IsCloaked(fg)) return false;
        if (!Win32.GetWindowRect(fg, out var f)) return false;
        var fm = Win32.Monitor(fg).rcMonitor;
        bool sameMonitor = fm.Left == mon.Left && fm.Top == mon.Top;
        why = $"tela cheia: {cls}";
        return sameMonitor && f.Left <= fm.Left && f.Top <= fm.Top && f.Right >= fm.Right && f.Bottom >= fm.Bottom;
    }

    // Clique abre o painel; arrastar na horizontal reposiciona o widget na barra.
    private void OnPress(object sender, MouseButtonEventArgs e)
    {
        _pressed = true;
        _dragging = false;
        Win32.GetCursorPos(out _pressPoint);
        _pressOffset = _app.Settings.Offset;
        Chip.SetResourceReference(Border.BackgroundProperty, "TbPressed");
        Host.CaptureMouse();
        e.Handled = true;
    }

    private void OnDrag(object sender, MouseEventArgs e)
    {
        if (!_pressed) return;
        Win32.GetCursorPos(out var p);
        int dx = p.X - _pressPoint.X;
        if (!_dragging && Math.Abs(dx) < 5) return;
        _dragging = true;
        double delta = dx / (Win32.GetDpiForWindow(_hwnd) / 96.0);
        _app.Settings.Offset = Math.Max(0, _pressOffset + (_app.Settings.AnchorRight ? -delta : delta));
        Reposition();
    }

    private void OnRelease(object sender, MouseButtonEventArgs e)
    {
        if (!_pressed) return;
        bool wasDrag = _dragging;
        _pressed = false;
        _dragging = false;
        Host.ReleaseMouseCapture();
        if (Host.IsMouseOver) Chip.SetResourceReference(Border.BackgroundProperty, "TbHover");
        else Chip.Background = Brushes.Transparent;
        if (wasDrag) _app.Settings.Save();
        else _app.ToggleFlyout();
    }
}
