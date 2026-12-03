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

    /// <summary>
    /// --smoke-test: abre todas as janelas/abas e fecha com código 0 (usado no CI para garantir
    /// que a interface abre no Windows). Nenhuma caixa de mensagem é exibida nesse modo.
    /// </summary>
    public static bool IsSmokeTest { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        IsSmokeTest = e.Args.Any(a => a.Equals("--smoke-test", StringComparison.OrdinalIgnoreCase));

        _singleInstance = new Mutex(true, IsSmokeTest ? "GtaviControl.SmokeTest" : "GtaviControl.SingleInstance", out bool created);
        if (!created)
        {
            MessageBox.Show("O GtaviControl já está aberto (veja o ícone na bandeja).\n\n" +
                            "Se não aparecer, encerre \"GtaviControl\" no Gerenciador de Tarefas e abra de novo.", "GtaviControl",
                MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        // Evita pausas longas do GC enquanto o jogo roda.
        GCSettings.LatencyMode = GCLatencyMode.SustainedLowLatency;

        DispatcherUnhandledException += (_, ex) =>
        {
            Log.Write("Erro não tratado (UI): " + ex.Exception);
            ex.Handled = true;
            if (IsSmokeTest) { Console.Error.WriteLine(ex.Exception); FailAndExit(2); return; }
            MessageBox.Show("Erro inesperado: " + ex.Exception.Message + "\n\nDetalhes em " + AppSettings.LogPath,
                "GtaviControl", MessageBoxButton.OK, MessageBoxImage.Error);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ex) => Log.Write("Erro não tratado: " + ex.ExceptionObject);

        try
        {
            StartApp();
        }
        catch (Exception ex)
        {
            // Falha na abertura: registra, avisa e encerra de verdade (sem ficar rodando invisível).
            Log.Write("Falha ao iniciar: " + ex);
            if (IsSmokeTest) { Console.Error.WriteLine(ex); FailAndExit(1); return; }
            MessageBox.Show("Falha ao iniciar: " + ex.Message + "\n\nDetalhes em " + AppSettings.LogPath, "GtaviControl",
                MessageBoxButton.OK, MessageBoxImage.Error);
            FailAndExit(1);
        }
    }

    private void FailAndExit(int code)
    {
        _exiting = true;
        try { _overlayTimer?.Stop(); } catch { }
        try { if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; } } catch { }
        try { _controller?.Dispose(); } catch { }
        Shutdown(code);
    }

    private void StartApp()
    {
        _controller = new AppController();
        _controller.Start();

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

        if (IsSmokeTest)
        {
            _main.Show();
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, RunSmokeTest);
            return;
        }

        if (!_controller.Settings.StartMinimized) _main.Show();
    }

    /// <summary>Renderiza a janela num PNG (usado no CI para conferir o visual).</summary>
    private static void SaveScreenshot(Window w, string path)
    {
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        var root = (FrameworkElement)w.Content;
        double dpi = System.Windows.Media.VisualTreeHelper.GetDpi(w).PixelsPerInchX;
        int width = (int)Math.Ceiling(root.ActualWidth * dpi / 96), height = (int)Math.Ceiling(root.ActualHeight * dpi / 96);
        if (width <= 0 || height <= 0) return;
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(width, height, dpi, dpi, System.Windows.Media.PixelFormats.Pbgra32);
        var bg = new System.Windows.Media.DrawingVisual();
        using (var dc = bg.RenderOpen())
            dc.DrawRectangle(w.Background, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        bmp.Render(bg);
        bmp.Render(root);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var f = System.IO.File.Create(path);
        enc.Save(f);
    }

    private void RunSmokeTest()
    {
        try
        {
            // Visita todas as abas para materializar todo o XAML.
            var tabs = _main!.Tabs;
            string? shots = Environment.GetEnvironmentVariable("GTAVI_SMOKE_SHOTS");
            for (int i = 0; i < tabs.Items.Count; i++)
            {
                tabs.SelectedIndex = i;
                _main.UpdateLayout();
                // Espera o layout assíncrono (ex.: larguras das colunas do DataGrid) terminar.
                for (int k = 0; k < 3; k++)
                {
                    Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    _main.UpdateLayout();
                }
                if (!string.IsNullOrEmpty(shots)) SaveScreenshot(_main, System.IO.Path.Combine(shots, $"tab{i}.png"));
            }
            _overlay?.SetStatus(true, true, "teste");
            var (ok, msg) = _controller!.CaptureForegroundAsTarget();
            Log.Write($"Smoke Focar: {(ok ? "alvo definido" : "sem alvo")} — {msg}");
            _controller.ClearTarget();
            _controller.ToggleFocusCountdown();
            _controller.CancelFocusCountdown();
            // 3 rodadas: pega falhas intermitentes (memória do próprio processo mudando durante a busca).
            for (int i = 1; i <= 3; i++)
                Log.Write($"Detecção (autoteste) OK [{i}/3] — " + _controller.RunDetectionSelfTest());
            Console.WriteLine("SMOKE TEST OK");
            Log.Write("Smoke test OK");
            ExitApp();
        }
        catch (Exception ex)
        {
            Log.Write("Smoke test falhou: " + ex);
            Console.Error.WriteLine(ex);
            FailAndExit(3);
        }
    }

    private void UpdateOverlay()
    {
        if (_controller == null || _overlay == null) return;
        bool focusing = _controller.FocusCountdown > 0 ||
                        (_controller.FocusMessage != null && DateTime.UtcNow < _controller.FocusMessageUntil);
        bool want = _controller.Settings.ShowOverlay || focusing || _controller.Calibrating; // a contagem aparece mesmo com o overlay desligado
        if (want && !_overlay.IsVisible) _overlay.Show();
        if (!want && _overlay.IsVisible) _overlay.Hide();
        var eng = _controller.Engine;
        var sc = _controller.Scanner;
        if (sc != null && _controller.FocusCountdown == 0)
        {
            int n = sc.CandidateCount;
            string text = _controller.Sampling
                ? $"🔎 Lendo a memória… {sc.Progress:P0} — não mude de estado"
                : $"🔎 Calibração · {(n < 0 ? (sc.SampleCount == 0 ? "aperte F9 a pé ou F10 no carro" : "agora mude de estado") : $"{n:N0} candidato(s)")} · F9 a pé · F10 veículo · F11 aeronave";
            _overlay.SetMessage(text, _controller.Sampling);
        }
        else if (_controller.FocusCountdown > 0)
            _overlay.SetMessage($"🎯 GtaviControl · Focando na janela em foco em {_controller.FocusCountdown}…", true);
        else if (_controller.FocusMessage != null && DateTime.UtcNow < _controller.FocusMessageUntil)
            _overlay.SetMessage((_controller.FocusMessageIsError ? "⚠ " : "🎯 ") + _controller.FocusMessage, _controller.FocusMessageIsError);
        else
            _overlay.SetStatus(eng.Effective, eng.Enabled, eng.ContextName + (_controller.Watcher.Healthy ? " (auto)" : ""));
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
        menu.Items.Add("🎯 Focar (5 s)", null, (_, _) => _controller?.ToggleFocusCountdown());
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
