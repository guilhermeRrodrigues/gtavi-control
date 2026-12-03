using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GtaviControl.Core;
using GtaviControl.Output;

namespace GtaviControl.App;

public partial class MainWindow : Window
{
    private readonly AppController _c;
    private readonly DispatcherTimer _uiTimer;
    private int _latencyTick;

    // Edição de binds (cópia de trabalho do perfil)
    private ProfileDto _working;
    private readonly Dictionary<string, ObservableCollection<BindingDto>> _rows = new();
    private bool _capturing;
    private DateTime _captureStarted;

    // Mouse
    private readonly List<(Slider slider, TextBlock label, Func<MouseSettings, float> get, Action<MouseSettings, float> set, string fmt)> _mouseSliders = new();
    private CheckBox? _invertY;
    private bool _loadingMouse;

    public MainWindow(AppController controller)
    {
        _c = controller;
        InitializeComponent();

        _working = _c.CloneProfile();
        LoadBindEditor();
        BuildMouseEditor();
        LoadOptions();
        LoadChecklist();
        BuildContextButtons();

        var ver = Assembly.GetExecutingAssembly().GetName().Version;
        AboutText.Text = $"GtaviControl v{ver?.ToString(3)} · Perfil: {_c.ProfilePath}\n" +
                         "Projeto independente, sem afiliação com a Rockstar Games/Take-Two. Recomendado para o modo história; " +
                         "no modo online, controles virtuais podem ser detectados pelo anti-cheat.";

        if (_c.ProfileLoadError != null && !App.IsSmokeTest)
            MessageBox.Show("Seu perfil tem erros e o padrão foi carregado no lugar (o arquivo não foi alterado):\n\n" + _c.ProfileLoadError,
                "GtaviControl", MessageBoxButton.OK, MessageBoxImage.Warning);
        if (_c.Host.StartError != null && !App.IsSmokeTest)
            MessageBox.Show("Falha ao iniciar a captura de teclado/mouse:\n" + _c.Host.StartError, "GtaviControl",
                MessageBoxButton.OK, MessageBoxImage.Error);

        _uiTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
        _uiTimer.Tick += (_, _) => RefreshStatus();
        _uiTimer.Start();
        RefreshStatus();

        _c.FocusChanged += OnFocusChanged;
        OnFocusChanged();
        _c.DetectionChanged += RefreshDetection;
        RefreshDetection();

        PreviewKeyDown += Window_PreviewKeyDown;
        PreviewMouseDown += Window_PreviewMouseDown;
        PreviewMouseWheel += Window_PreviewMouseWheel;
    }

    // =====================================================================
    // Status
    // =====================================================================

    private void RefreshStatus()
    {
        if (!IsVisible) return;
        var eng = _c.Engine;

        if (_c.Pad.IsConnected)
        {
            DriverText.Text = $"✅ Conectado: {_c.Pad.BackendName}. O jogo vê um controle Xbox comum.";
            DriverDownloadButton.Visibility = Visibility.Collapsed;
            DriverRetryButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            DriverText.Text = _driverStatus ?? ("❌ " + (_c.DriverError ?? "Driver não conectado.") +
                              "\nClique em \"Instalar driver agora\". Se pedir, reinicie o PC e clique em \"Tentar conectar de novo\".");
            DriverDownloadButton.Visibility = Visibility.Visible;
            DriverDownloadButton.IsEnabled = !_installingDriver;
            DriverRetryButton.Visibility = Visibility.Visible;
        }

        ToggleButton.Content = eng.Enabled ? "● ATIVO  (F12)" : "○ PAUSADO  (F12)";
        ToggleButton.Background = eng.Enabled
            ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xC2, 0x3A, 0x74))
            : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x2B, 0x31, 0x40));

        string fg = string.IsNullOrEmpty(_c.Host.ForegroundProcess) ? "(nenhum)" : _c.Host.ForegroundProcess;
        FocusText.Text = _c.Settings.AlwaysActive
            ? $"Modo SEMPRE ATIVO (teste). Janela em foco: {fg}"
            : _c.Host.GameFocused
                ? $"🎮 Jogo em foco: {fg} — mapeamento {(eng.Effective ? "funcionando" : "pausado")}."
                : $"Aguardando o jogo. Janela em foco agora: {fg}. Use \"🎯 Focar\" para escolher a janela do jogo.";

        var warn = new List<string>();
        if (_c.Host.ProtectedForeground && !Environment.IsPrivilegedProcess)
            warn.Add("A janela em foco é de um programa rodando como administrador. Se for o jogo, feche o GtaviControl e abra-o com \"Executar como administrador\".");
        if (_c.Host.StartError != null) warn.Add("Captura de entrada falhou: " + _c.Host.StartError);
        if (_c.Settings.SuppressKeys && !_c.Host.SuppressingKeys && _c.Host.IsRunning) warn.Add("Não foi possível instalar o bloqueio de teclas; as teclas também chegam ao jogo.");
        WarningText.Text = string.Join("\n", warn);
        WarningText.Visibility = warn.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (_c.FocusCountdown == 0) UpdateTargetText();
        ContextText.Text = eng.ContextName;
        var w = _c.Watcher;
        ContextModeText.Text = w.Config != null && w.Healthy
            ? "Troca automática pela memória do jogo (aba Detecção). Correção manual: F6 ou ` = A pé · F8 = Veículo · F7 = Aeronave. F12 liga/desliga."
            : (w.Config != null ? "Detecção pela memória: " + w.Status + " " : "") +
              "Troca automática: F (soltar) entra/sai do veículo. Correção manual: F6 ou ` = A pé · F8 = Veículo · F7 = Aeronave. F12 liga/desliga.";
        Visualizer.Update(eng.LastState);
        if (_latencyTick % 8 == 0 && Tabs.SelectedItem is TabItem { Header: "Detecção" }) RefreshDetectionLive();

        if (++_latencyTick % 15 == 0)
        {
            var l = _c.Latency;
            LatencyText.Text = l.Total == 0
                ? "Sem amostras ainda (use o teclado/mouse com o mapeamento ativo)."
                : $"p50 = {l.Percentile(50)} µs   p99 = {l.Percentile(99)} µs   máx = {l.MaxMicroseconds} µs   amostras = {l.Total:N0}" +
                  (l.Percentile(99) > 1000 ? "   ⚠ acima da meta" : "   ✓");
        }
    }

    private void BuildContextButtons()
    {
        ContextButtons.Children.Clear();
        for (int i = 0; i < _c.Profile.Contexts.Length; i++)
        {
            int idx = i;
            var b = new Button { Content = _c.Profile.Contexts[i].Name, Padding = new Thickness(10, 3, 10, 3) };
            b.Click += (_, _) => _c.SetContext(idx);
            ContextButtons.Children.Add(b);
        }
    }

    private void Toggle_Click(object sender, RoutedEventArgs e) => _c.Toggle();

    // =====================================================================
    // Focar (alvo pela janela)
    // =====================================================================

    private void Focus_Click(object sender, RoutedEventArgs e) => _c.ToggleFocusCountdown();

    private void ForgetTarget_Click(object sender, RoutedEventArgs e) => _c.ClearTarget();

    private void OnFocusChanged()
    {
        int n = _c.FocusCountdown;
        FocusButton.Content = n > 0 ? $"⏳ Troque para o jogo… {n}  (clique p/ cancelar)" : "🎯 Focar (5 s)";

        if (n == 0 && _c.FocusMessage != null)
        {
            LoadOptions(); // o executável pode ter sido adicionado à lista
            if (_c.FocusMessageIsError && IsVisible)
                MessageBox.Show(_c.FocusMessage, "GtaviControl", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        UpdateTargetText();
    }

    private void UpdateTargetText()
    {
        if (_c.FocusCountdown > 0)
        {
            TargetText.Text = $"Troque para a janela do jogo agora. Faltam {_c.FocusCountdown} s…";
            TargetText.Foreground = (System.Windows.Media.Brush)FindResource("WarnBrush");
            return;
        }
        if (_c.Host.HasTarget)
        {
            TargetText.Text = "🎯 Alvo: " + _c.Host.TargetDescription;
            TargetText.Foreground = (System.Windows.Media.Brush)FindResource("AccentBrush");
        }
        else
        {
            TargetText.Text = "Nenhuma janela-alvo definida. O app usa a lista de executáveis da aba Opções.";
            TargetText.Foreground = (System.Windows.Media.Brush)FindResource("DimBrush");
        }
        ForgetTargetButton.IsEnabled = _c.Host.HasTarget;
    }

    // =====================================================================
    // Detecção pela memória do jogo
    // =====================================================================

    private List<DetectionCandidate> _candidates = new();

    private void RefreshDetection()
    {
        bool cal = _c.Calibrating;
        CalibrationButton.Content = cal ? "■ Encerrar calibração" : "▶ Iniciar calibração";
        SampleFootButton.IsEnabled = SampleVehicleButton.IsEnabled = SampleAircraftButton.IsEnabled = cal && !_c.Sampling;
        CalibrationText.Text = cal || _c.CalibrationStatus.Length > 0
            ? _c.CalibrationStatus
            : "Nenhuma calibração em andamento.";
        CalibrationText.Foreground = (System.Windows.Media.Brush)FindResource(_c.CalibrationStatusIsError ? "WarnBrush" : "TextBrush");

        int sel = CandidateList.SelectedIndex;
        _candidates = _c.Sampling ? new() : _c.Candidates(20);
        CandidateList.ItemsSource = _candidates.Select(CandidateLine).ToList();
        if (_candidates.Count > 0) CandidateList.SelectedIndex = sel >= 0 && sel < _candidates.Count ? sel : 0;
        UseCandidateButton.IsEnabled = cal && !_c.Sampling && _candidates.Count > 0;
        RefreshDetectionLive();
    }

    private string CandidateLine(DetectionCandidate c)
    {
        static string V(int v) => v < 0 ? "?" : v.ToString();
        string module = _c.Scanner?.Source.StaticModule ?? "";
        string where = c.IsStatic ? $"fixo  {module}+0x{c.Offset:X}" : $"temp  0x{c.Address:X}";
        int now = _c.ReadCandidate(c);
        return $"{where,-34} a pé={V(c.OnFoot),-3} veículo={V(c.Vehicle),-3} aeronave={V(c.Aircraft),-3} · agora={V(now)}";
    }

    private void RefreshDetectionLive()
    {
        var w = _c.Watcher;
        var cfg = w.Config;
        if (cfg == null)
        {
            DetectionStateText.Text = "○ Desligada — o contexto muda pela tecla F (ou F6/F7/F8). Calibre abaixo para ligar.";
            DetectionStateText.Foreground = (System.Windows.Media.Brush)FindResource("DimBrush");
            DetectionConfigText.Text = "";
        }
        else
        {
            DetectionStateText.Text = (w.Healthy ? "● " : "◌ ") + w.Status;
            DetectionStateText.Foreground = (System.Windows.Media.Brush)FindResource(w.Healthy ? "AccentBrush" : "WarnBrush");
            DetectionConfigText.Text = $"Byte: {cfg.Describe()} · valor agora: {(w.LastValue < 0 ? "?" : w.LastValue)} · trocas: {w.Switches}";
        }
        DisableDetectionButton.IsEnabled = cfg != null;

        var sc = _c.Scanner;
        CalibrationProgress.Visibility = _c.Sampling ? Visibility.Visible : Visibility.Collapsed;
        if (sc != null && _c.Sampling) CalibrationProgress.Value = sc.Progress;
        if (!_c.Sampling && _candidates.Count > 0 && IsVisible)
        {
            int sel = CandidateList.SelectedIndex;
            CandidateList.ItemsSource = _candidates.Select(CandidateLine).ToList();
            CandidateList.SelectedIndex = sel;
        }
    }

    private void Calibration_Click(object sender, RoutedEventArgs e)
    {
        if (_c.Calibrating) { _c.StopCalibration(); return; }
        var (ok, msg) = _c.StartCalibration();
        if (!ok) MessageBox.Show(msg, "GtaviControl", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void SampleFoot_Click(object sender, RoutedEventArgs e) => _ = _c.TakeSampleAsync(StateScanner.OnFoot);
    private void SampleVehicle_Click(object sender, RoutedEventArgs e) => _ = _c.TakeSampleAsync(StateScanner.Vehicle);
    private void SampleAircraft_Click(object sender, RoutedEventArgs e) => _ = _c.TakeSampleAsync(StateScanner.Aircraft);

    private void UseCandidate_Click(object sender, RoutedEventArgs e)
    {
        int i = CandidateList.SelectedIndex;
        if (i < 0 || i >= _candidates.Count) return;
        try
        {
            var cfg = _c.UseCandidate(_candidates[i]);
            MessageBox.Show("Detecção ligada: " + cfg.Describe() +
                            (cfg.IsStatic ? "\n\nEndereço fixo: vale também nas próximas vezes que o jogo abrir."
                                          : "\n\nEndereço temporário: vale até fechar o jogo. Na próxima vez, recalibre (ou continue usando a tecla F)."),
                "GtaviControl", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "GtaviControl", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void DisableDetection_Click(object sender, RoutedEventArgs e) => _c.DisableDetection();

    private string? _driverStatus;
    private bool _installingDriver;

    private async void DriverDownload_Click(object sender, RoutedEventArgs e)
    {
        if (_installingDriver) return;
        _installingDriver = true;
        try
        {
            var progress = new Progress<string>(s => _driverStatus = "⏳ " + s);
            int code = await DriverInstaller.InstallAsync(progress);
            _driverStatus = "⏳ Conectando ao driver…";
            await Task.Delay(1500);
            bool ok = _c.ConnectDriver();
            _driverStatus = null;
            if (ok)
                MessageBox.Show("Driver ViGEmBus instalado e controle virtual conectado.", "GtaviControl",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            else if (code is 3010 or 1641)
                MessageBox.Show("Driver instalado. Reinicie o PC para terminar e abra o GtaviControl de novo.", "GtaviControl",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            else
                MessageBox.Show($"O instalador terminou (código {code}), mas o driver ainda não respondeu.\n" +
                                "Reinicie o PC e clique em \"Tentar conectar de novo\".\n\nInstalação manual: " + ViGEmPad.DriverDownloadUrl,
                    "GtaviControl", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            _driverStatus = null;
            Log.Write("Falha ao instalar ViGEmBus: " + ex);
            if (MessageBox.Show(ex.Message + "\n\nAbrir a página de download para instalar manualmente?", "GtaviControl",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                OpenUrl(ViGEmPad.DriverDownloadUrl);
        }
        finally
        {
            _installingDriver = false;
        }
    }

    private void DriverRetry_Click(object sender, RoutedEventArgs e)
    {
        if (!_c.ConnectDriver())
            MessageBox.Show(_c.DriverError ?? "Falhou.", "GtaviControl", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void ResetLatency_Click(object sender, RoutedEventArgs e) => _c.Latency.Reset();

    // =====================================================================
    // Binds
    // =====================================================================

    private void LoadBindEditor()
    {
        _rows.Clear();
        foreach (var ctx in _working.Contexts)
            _rows[ctx.Id] = new ObservableCollection<BindingDto>(ctx.Bindings);
        var prev = (BindContextCombo.SelectedItem as ContextDto)?.Id;
        BindContextCombo.ItemsSource = _working.Contexts;
        int idx = prev == null ? 0 : Math.Max(0, _working.Contexts.FindIndex(c => c.Id == prev));
        BindContextCombo.SelectedIndex = _working.Contexts.Count > 0 ? idx : -1;
    }

    private void BindContext_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (BindContextCombo.SelectedItem is ContextDto ctx && _rows.TryGetValue(ctx.Id, out var rows))
            BindGrid.ItemsSource = rows;
    }

    private ObservableCollection<BindingDto>? CurrentRows =>
        BindContextCombo.SelectedItem is ContextDto ctx && _rows.TryGetValue(ctx.Id, out var r) ? r : null;

    private void AddBind_Click(object sender, RoutedEventArgs e)
    {
        var rows = CurrentRows;
        if (rows == null) return;
        var b = new BindingDto { Key = "", Type = "button", Buttons = "A", Note = "Novo bind" };
        rows.Add(b);
        BindGrid.SelectedItem = b;
        BindGrid.ScrollIntoView(b);
        StartCapture();
    }

    private void RemoveBind_Click(object sender, RoutedEventArgs e)
    {
        if (BindGrid.SelectedItem is BindingDto b) CurrentRows?.Remove(b);
    }

    private void Capture_Click(object sender, RoutedEventArgs e)
    {
        if (BindGrid.SelectedItem is not BindingDto)
        {
            MessageBox.Show("Selecione uma linha primeiro.", "GtaviControl");
            return;
        }
        StartCapture();
    }

    private void StartCapture()
    {
        BindGrid.CommitEdit(DataGridEditingUnit.Row, true);
        _capturing = true;
        _captureStarted = DateTime.UtcNow;
        CaptureHint.Text = "Aperte a tecla ou botão do mouse para este bind (8 s)…";
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            if (_capturing && (DateTime.UtcNow - _captureStarted).TotalSeconds >= 7.9) { _capturing = false; CaptureHint.Text = ""; }
        };
        t.Start();
    }

    private void FinishCapture(int code)
    {
        _capturing = false;
        CaptureHint.Text = "";
        if (BindGrid.SelectedItem is not BindingDto b) return;
        b.Key = InputKeys.NameOf(code);
        BindGrid.Items.Refresh();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_capturing) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.ImeProcessed || key == Key.DeadCharProcessed) return;
        int vk = KeyInterop.VirtualKeyFromKey(key);
        if (vk <= 0) return;
        e.Handled = true;
        FinishCapture(vk);
    }

    private void Window_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_capturing || (DateTime.UtcNow - _captureStarted).TotalMilliseconds < 150) return;
        int code = e.ChangedButton switch
        {
            MouseButton.Left => InputKeys.MouseLeft,
            MouseButton.Right => InputKeys.MouseRight,
            MouseButton.Middle => InputKeys.MouseMiddle,
            MouseButton.XButton1 => InputKeys.MouseX1,
            MouseButton.XButton2 => InputKeys.MouseX2,
            _ => -1,
        };
        if (code < 0) return;
        e.Handled = true;
        FinishCapture(code);
    }

    private void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_capturing) return;
        e.Handled = true;
        FinishCapture(e.Delta > 0 ? InputKeys.WheelUp : InputKeys.WheelDown);
    }

    private void ApplyBinds_Click(object sender, RoutedEventArgs e)
    {
        BindGrid.CommitEdit(DataGridEditingUnit.Row, true);
        foreach (var ctx in _working.Contexts)
        {
            if (!_rows.TryGetValue(ctx.Id, out var rows)) continue;
            ctx.Bindings = rows.Select(Clean).ToList();
        }
        _working.Mouse = _c.ProfileDto.Mouse.Clone();
        try
        {
            _c.ApplyProfile(_working);
            _working = _c.CloneProfile();
            LoadBindEditor();
            BuildContextButtons();
            MessageBox.Show("Binds aplicados e salvos. Já estão valendo.", "GtaviControl", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (ProfileException ex)
        {
            MessageBox.Show(string.Join("\n", ex.Errors), "Corrija antes de salvar", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static BindingDto Clean(BindingDto b)
    {
        var c = b.Clone();
        static string? N(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        c.Key = c.Key?.Trim() ?? "";
        c.Buttons = N(c.Buttons);
        c.Trigger = N(c.Trigger);
        c.Stick = N(c.Stick);
        c.Macro = N(c.Macro);
        c.When = N(c.When);
        c.Unless = N(c.Unless);
        c.Note = N(c.Note);
        return c;
    }

    private void RevertBinds_Click(object sender, RoutedEventArgs e)
    {
        _working = _c.CloneProfile();
        LoadBindEditor();
    }

    private void RestoreDefault_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show("Substituir o perfil atual pelo padrão? (binds e mouse)", "GtaviControl",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _c.RestoreDefaultProfile();
        _working = _c.CloneProfile();
        LoadBindEditor();
        LoadMouseEditor();
        BuildContextButtons();
    }

    private void OpenProfileFolder_Click(object sender, RoutedEventArgs e) => OpenUrl(AppSettings.ProfilesDir);
    private void OpenDataFolder_Click(object sender, RoutedEventArgs e) => OpenUrl(AppSettings.DataDir);

    private void ReloadFile_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _c.ReloadProfileFile();
            _working = _c.CloneProfile();
            LoadBindEditor();
            LoadMouseEditor();
            BuildContextButtons();
            MessageBox.Show("Perfil recarregado do arquivo.", "GtaviControl");
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Perfil inválido", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // =====================================================================
    // Mouse
    // =====================================================================

    private void BuildMouseEditor()
    {
        AddSlider("Sensibilidade X", 0.1, 10, m => m.SensitivityX, (m, v) => m.SensitivityX = v, "0.00");
        AddSlider("Sensibilidade Y", 0.1, 10, m => m.SensitivityY, (m, v) => m.SensitivityY = v, "0.00");
        AddSlider("Anti-deadzone (compensa a zona morta do jogo)", 0, 0.6, m => m.AntiDeadzone, (m, v) => m.AntiDeadzone = v, "0.00");
        AddSlider("Escala total (contagens/ms para deflexão máxima — menor = mais rápido)", 1, 40, m => m.FullScaleCountsPerMs, (m, v) => m.FullScaleCountsPerMs = v, "0.0");
        AddSlider("Curva (1 = linear)", 0.3, 3, m => m.Exponent, (m, v) => m.Exponent = v, "0.00");
        AddSlider("Janela de velocidade (ms)", 1, 30, m => m.WindowMs, (m, v) => m.WindowMs = v, "0");
        AddSlider("Sensibilidade da roda de armas", 0.1, 5, m => m.RadialSensitivity, (m, v) => m.RadialSensitivity = v, "0.00");

        _invertY = new CheckBox { Content = "Inverter eixo Y", Margin = new Thickness(0, 8, 0, 0) };
        _invertY.Checked += (_, _) => MouseChanged();
        _invertY.Unchecked += (_, _) => MouseChanged();
        MousePanel.Children.Add(_invertY);

        LoadMouseEditor();
    }

    private void AddSlider(string title, double min, double max, Func<MouseSettings, float> get, Action<MouseSettings, float> set, string fmt)
    {
        var label = new TextBlock { Margin = new Thickness(0, 8, 0, 2) };
        var slider = new Slider { Minimum = min, Maximum = max, SmallChange = (max - min) / 200, LargeChange = (max - min) / 20 };
        slider.ValueChanged += (_, _) =>
        {
            label.Text = $"{title}: {slider.Value.ToString(fmt)}";
            MouseChanged();
        };
        MousePanel.Children.Add(label);
        MousePanel.Children.Add(slider);
        _mouseSliders.Add((slider, label, get, set, fmt));
        label.Text = title;
    }

    private void LoadMouseEditor()
    {
        _loadingMouse = true;
        var m = _c.ProfileDto.Mouse;
        foreach (var s in _mouseSliders) s.slider.Value = s.get(m);
        if (_invertY != null) _invertY.IsChecked = m.InvertY;
        _loadingMouse = false;
    }

    private MouseSettings ReadMouseEditor()
    {
        var m = _c.ProfileDto.Mouse.Clone();
        foreach (var s in _mouseSliders) s.set(m, (float)s.slider.Value);
        m.InvertY = _invertY?.IsChecked == true;
        return m;
    }

    private void MouseChanged()
    {
        if (_loadingMouse) return;
        _c.PreviewMouse(ReadMouseEditor());
    }

    private void SaveMouse_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _c.SaveMouse(ReadMouseEditor());
            _working.Mouse = _c.ProfileDto.Mouse.Clone();
            MessageBox.Show("Configurações do mouse salvas no perfil.", "GtaviControl");
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "GtaviControl", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void DefaultMouse_Click(object sender, RoutedEventArgs e)
    {
        var def = ProfileSerializer.LoadDefault().Mouse;
        _loadingMouse = true;
        foreach (var s in _mouseSliders) s.slider.Value = s.get(def);
        if (_invertY != null) _invertY.IsChecked = def.InvertY;
        _loadingMouse = false;
        MouseChanged();
    }

    // =====================================================================
    // Opções
    // =====================================================================

    private void LoadOptions()
    {
        var s = _c.Settings;
        ProcessNamesBox.Text = string.Join(Environment.NewLine, s.ProcessNames);
        AlwaysActiveBox.IsChecked = s.AlwaysActive;
        ClipCursorBox.IsChecked = s.ClipCursor;
        SuppressKeysBox.IsChecked = s.SuppressKeys;
        ShowOverlayBox.IsChecked = s.ShowOverlay;
        StartMinimizedBox.IsChecked = s.StartMinimized;
    }

    private void SaveOptions_Click(object sender, RoutedEventArgs e)
    {
        var s = _c.Settings.Clone();
        s.ProcessNames = ProcessNamesBox.Text
            .Split(['\r', '\n', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        s.AlwaysActive = AlwaysActiveBox.IsChecked == true;
        s.ClipCursor = ClipCursorBox.IsChecked == true;
        s.SuppressKeys = SuppressKeysBox.IsChecked == true;
        s.ShowOverlay = ShowOverlayBox.IsChecked == true;
        s.StartMinimized = StartMinimizedBox.IsChecked == true;
        try
        {
            _c.ApplySettings(s);
            MessageBox.Show("Opções salvas.", "GtaviControl");
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "GtaviControl", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // =====================================================================
    // Checklist
    // =====================================================================

    private void LoadChecklist()
    {
        using var s = typeof(MainWindow).Assembly.GetManifestResourceStream("GtaviControl.App.CHECKLIST.md");
        if (s == null) return;
        using var r = new StreamReader(s);
        ChecklistBox.Text = r.ReadToEnd();
    }

    private static void OpenUrl(string target)
    {
        try
        {
            if (!target.StartsWith("http", StringComparison.OrdinalIgnoreCase)) Directory.CreateDirectory(target);
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "GtaviControl");
        }
    }
}
