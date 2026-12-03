using System.Runtime;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace GtaviControl.App;

public partial class App : Application
{
    private Mutex? _singleInstance;
    private AppController? _controller;
    private MainWindow? _main;
    private OverlayWindow? _overlay;
    private System.Windows.Forms.NotifyIcon? _tray;
    private DispatcherTimer? _overlayTimer;
    private bool _exiting;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstance = new Mutex(true, "GtaviControl.SingleInstance", out bool created);
        if (!created)
        {
            MessageBox.Show("O GtaviControl já está aberto (veja o ícone na bandeja).", "GtaviControl",
                MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        // Evita pausas longas do GC enquanto o jogo roda.
        GCSettings.LatencyMode = GCLatencyMode.SustainedLowLatency;

        DispatcherUnhandledException += (_, ex) =>
        {
            Log.Write("Erro não tratado (UI): " + ex.Exception);
            MessageBox.Show("Erro inesperado: " + ex.Exception.Message + "\n\nDetalhes em " + AppSettings.LogPath,
                "GtaviControl", MessageBoxButton.OK, MessageBoxImage.Error);
            ex.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ex) => Log.Write("Erro não tratado: " + ex.ExceptionObject);

        _controller = new AppController();
        try
        {
            _controller.Start();
        }
        catch (Exception ex)
        {
            Log.Write("Falha ao iniciar: " + ex);
            MessageBox.Show("Falha ao iniciar: " + ex.Message, "GtaviControl", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }

        _main = new MainWindow(_controller);
        _main.Closing += (_, args) =>
        {
            if (_exiting) return;
            args.Cancel = true; // fechar = minimizar para a bandeja
            _main.Hide();
            ShowTrayTip("O GtaviControl continua rodando na bandeja. F12 liga/desliga.");
        };

        _overlay = new OverlayWindow();
        if (_controller.Settings.ShowOverlay) _overlay.Show();
        _overlayTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(150) };
        _overlayTimer.Tick += (_, _) => UpdateOverlay();
        _overlayTimer.Start();

        CreateTray();

        if (!_controller.Settings.StartMinimized) _main.Show();
    }

    private void UpdateOverlay()
    {
        if (_controller == null || _overlay == null) return;
        bool want = _controller.Settings.ShowOverlay;
        if (want && !_overlay.IsVisible) _overlay.Show();
        if (!want && _overlay.IsVisible) _overlay.Hide();
        var eng = _controller.Engine;
        _overlay.SetStatus(eng.Effective, eng.Enabled, eng.ContextName);
        if (_tray != null)
        {
            string text = $"GtaviControl — {(eng.Effective ? "ATIVO" : eng.Enabled ? "aguardando jogo" : "pausado")} · {eng.ContextName}";
            if (text.Length > 63) text = text[..63];
            if (_tray.Text != text) _tray.Text = text;
        }
    }

    private void CreateTray()
    {
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Abrir", null, (_, _) => ShowMain());
        menu.Items.Add("Ativar / Pausar (F12)", null, (_, _) => _controller?.Toggle());
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("Sair", null, (_, _) => ExitApp());

        _tray = new System.Windows.Forms.NotifyIcon
        {
            Icon = System.Drawing.SystemIcons.Application,
            Text = "GtaviControl",
            Visible = true,
            ContextMenuStrip = menu,
        };
        _tray.DoubleClick += (_, _) => ShowMain();
    }

    private void ShowTrayTip(string text)
    {
        try { _tray?.ShowBalloonTip(2500, "GtaviControl", text, System.Windows.Forms.ToolTipIcon.Info); } catch { }
    }

    private void ShowMain()
    {
        if (_main == null) return;
        _main.Show();
        if (_main.WindowState == WindowState.Minimized) _main.WindowState = WindowState.Normal;
        _main.Activate();
    }

    public void ExitApp()
    {
        _exiting = true;
        _overlayTimer?.Stop();
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; }
        _controller?.Dispose();
        _overlay?.Close();
        _main?.Close();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (!_exiting)
        {
            _tray?.Dispose();
            _controller?.Dispose();
        }
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
