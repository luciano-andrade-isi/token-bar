using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using TokenBar.Agents;
using TokenBar.Controls;
using TokenBar.Native;
using TokenBar.Services;
using TokenBar.Views;
using Forms = System.Windows.Forms;

namespace TokenBar;

public partial class App : Application
{
    private Mutex? _mutex;
    private TaskbarWidget _widget = null!;
    private FlyoutWindow _flyout = null!;
    private Forms.NotifyIcon _tray = null!;
    private Forms.ContextMenuStrip _menu = null!;
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly MemoryGuard _memoryGuard = new();
    private string[] _startupArgs = Array.Empty<string>();

    public AppSettings Settings { get; private set; } = new();
    public UsageService Usage { get; private set; } = null!;
    public ActivityService Activity { get; } = new();
    public IntPtr FlyoutHandle => _flyout?.Handle ?? IntPtr.Zero;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.FirstOrDefault() == UpdateInstaller.ApplyFlag)
        {
            UpdateInstaller.Apply(e.Args);
            Shutdown();
            return;
        }
        if (e.Args.Length > 1 && e.Args[0] == MemoryGuard.RestartFlag)
        {
            MemoryGuard.CompleteRestart(e.Args);
            Shutdown();
            return;
        }
        if (e.Args.Length > 0 && e.Args[0] == CodexNotify.Flag)
        {
            // Chamado pelo Codex a cada evento: registra, repassa e sai sem abrir janela.
            CodexNotify.Handle(e.Args);
            Shutdown();
            return;
        }

        _mutex = new Mutex(true, @"Local\TokenBar.SingleInstance", out var created);
        if (!created) { Shutdown(); return; }
        _startupArgs = e.Args.TakeWhile(a => a != UpdateInstaller.ReadyFlag).ToArray();

        DispatcherUnhandledException += (_, a) => { Log.Write("UI: " + a.Exception); a.Handled = true; };
        AppDomain.CurrentDomain.UnhandledException += (_, a) => Log.Write("fatal: " + a.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, a) => { Log.Write("task: " + a.Exception); a.SetObserved(); };
        // Sem "saindo" no log antes do próximo "iniciado" = o processo foi morto de fora.
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Log.Write("saindo");
        Log.Write($"iniciado (pid {Environment.ProcessId})");

        // A GPU reinicia o driver ao voltar da suspensão (TDR) e janelas WPF transparentes ficam em
        // branco. O widget é minúsculo, então desenhar por software não custa nada.
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        SystemEvents.PowerModeChanged += (_, a) =>
        {
            if (a.Mode is PowerModes.StatusChange) return;
            Log.Write("energia: " + a.Mode);
            if (a.Mode == PowerModes.Resume) Dispatcher.BeginInvoke(RecoverAfterWake);
        };
        SystemEvents.SessionSwitch += (_, a) =>
        {
            if (a.Reason is SessionSwitchReason.SessionUnlock) Dispatcher.BeginInvoke(RecoverAfterWake);
        };
        SystemEvents.SessionEnding += (_, a) => Log.Write("sessão encerrando: " + a.Reason);

        Theme.Apply();
        SystemEvents.UserPreferenceChanged += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            Theme.Apply();
            _flyout.ApplyBackdrop();
            RenderAll();
        });

        var demo = e.Args.Contains("--demo");
        Settings = AppSettings.Load(preserveFile: e.Args.Contains(UpdateInstaller.ReadyFlag));
        Usage = new UsageService(demo);
        Usage.Changed += RenderAll;
        Activity.Changed += RenderAll;
        if (!demo) Activity.Maintenance = () => CodexNotify.EnsureInstalled(Settings.CodexNotify);

        _widget = new TaskbarWidget(this);
        _flyout = new FlyoutWindow(this);
        CreateTray();

        Usage.Configure(Settings);
        RenderAll();
        if (Settings.AutoPlace) AutoPlace();
        _widget.Show();
        UpdateInstaller.ConfirmStartup(e.Args);
        _ = Usage.RefreshAllAsync();
        if (!demo) Activity.Start();

        _tick.Tick += (_, _) =>
        {
            RenderAll(); // resets e "há X min" mudam com o tempo
            if (_memoryGuard.CheckAndRestart(_startupArgs)) Quit();
        };
        _tick.Start();

        if (e.Args.Contains("--open"))
            Dispatcher.BeginInvoke(ToggleFlyout, DispatcherPriority.ApplicationIdle);
    }

    private void RenderAll()
    {
        _widget.Render();
        _flyout.Refresh();
        UpdateTrayText();
    }

    private bool _recovering;

    /// <summary>
    /// Depois de suspender/desbloquear, a barra de tarefas e a rede levam alguns segundos para voltar:
    /// reafirma o widget algumas vezes e atualiza os dados quando a rede já deve estar de pé.
    /// </summary>
    private async void RecoverAfterWake()
    {
        if (_recovering) return;
        _recovering = true;
        try
        {
            for (int i = 0; i < 4; i++)
            {
                await Task.Delay(TimeSpan.FromSeconds(i == 0 ? 2 : 5));
                _widget.Show();
                _widget.Reposition();
                RenderAll();
            }
            await Usage.RefreshAllAsync();
        }
        catch (Exception ex) { Log.Write("retomada: " + ex); }
        finally { _recovering = false; }
    }

    public void ToggleFlyout()
    {
        Win32.GetWindowRect(_widget.Handle, out var r);
        ToggleFlyoutAt(r);
    }

    private void ToggleFlyoutAt(Win32.RECT anchor)
    {
        if (_flyout.IsVisible) { _flyout.HideFlyout(); return; }
        // O clique que tirou o foco do painel não deve reabri-lo.
        if ((DateTime.Now - _flyout.HiddenAt).TotalMilliseconds < 300) return;
        _flyout.ShowNear(anchor);
        if (DateTimeOffset.Now - Usage.LastRefresh > TimeSpan.FromSeconds(60)) _ = Usage.RefreshAllAsync();
    }

    public void ShowMenu() => _menu.Show(Forms.Cursor.Position);

    internal async Task InstallUpdateAsync(ReleaseUpdate update, CancellationToken ct)
    {
        var staging = await update.DownloadAsync(ct);
        try
        {
            await UpdateInstaller.StartAsync(staging, _startupArgs.Contains("--demo"), ct);
        }
        catch
        {
            UpdateInstaller.Cleanup(staging);
            throw;
        }
        Quit();
    }

    public void Quit()
    {
        _tray.Visible = false;
        _tray.Dispose();
        Shutdown();
    }

    private void CreateTray()
    {
        _menu = new Forms.ContextMenuStrip();
        _menu.Items.Add("Abrir painel", null, (_, _) => ToggleFlyout());
        _menu.Items.Add("Atualizar agora", null, async (_, _) => await Usage.RefreshAllAsync());
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add("Editar configurações…", null, (_, _) => OpenFile(AppSettings.FilePath));
        _menu.Items.Add("Recarregar configurações", null, async (_, _) => await ReloadSettings());
        _menu.Items.Add("Reposicionar automaticamente", null, async (_, _) =>
        {
            _widget.Hide();
            await Task.Delay(400); // dá tempo do widget sumir da tela antes de ler a barra
            AutoPlace();
            _widget.Show();
            _widget.Reposition();
        });
        _menu.Items.Add("Abrir pasta de dados", null, (_, _) => OpenFile(Paths.DataDir));
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add("Sair", null, (_, _) => Quit());

        _tray = new Forms.NotifyIcon
        {
            Icon = TrayIcon.Create(),
            Text = "TokenBar",
            Visible = true,
            ContextMenuStrip = _menu,
        };
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button != Forms.MouseButtons.Left) return;
            var p = Forms.Cursor.Position;
            ToggleFlyoutAt(new Win32.RECT { Left = p.X, Right = p.X, Top = p.Y, Bottom = p.Y });
        };
    }

    private void AutoPlace()
    {
        var offset = _widget.FindFreeOffset();
        Settings.Anchor = offset != null ? "Tray" : "Left";
        Settings.Offset = offset ?? 12;
        Settings.AutoPlace = false;
        Settings.Save();
    }

    public async Task ReloadSettings()
    {
        Settings = AppSettings.Load();
        Usage.Configure(Settings);
        CodexNotify.EnsureInstalled(Settings.CodexNotify);
        _flyout.ApplyBackdrop();
        _widget.Reposition();
        await Usage.RefreshAllAsync();
    }

    private void UpdateTrayText()
    {
        var parts = Usage.States.Select(s =>
        {
            var h = s.Snapshot?.GetHeadline();
            return h == null ? $"{ProviderVisuals.Name(s.Id)} –" : $"{ProviderVisuals.Name(s.Id)} {Fmt.Pct(h.EffectivePercent(DateTimeOffset.Now))}";
        });
        var text = "TokenBar\n" + string.Join(" · ", parts);
        _tray.Text = text.Length > 127 ? text[..127] : text;
    }

    private static void OpenFile(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch { Process.Start("notepad.exe", $"\"{path}\""); }
    }
}

/// <summary>Ícone da bandeja desenhado em tempo de execução (três barras de uso).</summary>
internal static class TrayIcon
{
    public static System.Drawing.Icon Create()
    {
        using var bmp = new System.Drawing.Bitmap(32, 32);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var bg = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(0xD9, 0x77, 0x57));
            using var path = new System.Drawing.Drawing2D.GraphicsPath();
            path.AddArc(1, 1, 12, 12, 180, 90);
            path.AddArc(19, 1, 12, 12, 270, 90);
            path.AddArc(19, 19, 12, 12, 0, 90);
            path.AddArc(1, 19, 12, 12, 90, 90);
            path.CloseFigure();
            g.FillPath(bg, path);
            using var white = new System.Drawing.SolidBrush(System.Drawing.Color.White);
            g.FillRectangle(white, 7, 18, 4, 7);
            g.FillRectangle(white, 14, 12, 4, 13);
            g.FillRectangle(white, 21, 7, 4, 18);
        }
        return System.Drawing.Icon.FromHandle(bmp.GetHicon());
    }
}
