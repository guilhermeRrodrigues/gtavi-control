using System.IO;
using System.Windows.Threading;
using GtaviControl.Core;
using GtaviControl.Input;
using GtaviControl.Output;

namespace GtaviControl.App;

/// <summary>Encaminha para o controle virtual atual (permite reconectar o driver sem recriar o motor).</summary>
internal sealed class SwitchablePadSink : IPadSink
{
    private volatile IPadSink _inner = new NullPadSink();
    public IPadSink Inner { get => _inner; set => _inner = value; }
    public void Submit(in PadState state) => _inner.Submit(in state);
}

/// <summary>Raiz de composição: perfil, driver, motor e thread de entrada.</summary>
public sealed class AppController : IDisposable
{
    private readonly SwitchablePadSink _sink = new();

    public AppSettings Settings { get; private set; } = new();
    public ProfileDto ProfileDto { get; private set; } = new();
    public CompiledProfile Profile { get; private set; } = null!;
    public string? ProfileLoadError { get; private set; }
    public IVirtualPad Pad { get; private set; } = new DisconnectedPad();
    public string? DriverError { get; private set; }
    public MapperEngine Engine { get; private set; } = null!;
    public InputHost Host { get; private set; } = null!;
    public LatencyHistogram Latency { get; } = new();
    public ContextWatcher Watcher { get; private set; } = null!;
    private Dispatcher _dispatcher = null!;

    public string ProfilePath => Path.Combine(AppSettings.ProfilesDir, Settings.ProfileFile);

    public void Start()
    {
        Settings = AppSettings.Load();
        LoadProfileFromDisk();
        ConnectDriver();

        _dispatcher = Dispatcher.CurrentDispatcher;
        Engine = new MapperEngine(Profile, _sink);
        Host = new InputHost(Engine, HostOptions(), Latency);
        WireHost();
        Host.Start();
        if (Host.StartError != null) Log.Write("Falha ao iniciar entrada: " + Host.StartError);

        Watcher = new ContextWatcher(Engine, () => Host.Wake());
        Watcher.Configure(Settings.Detection);
    }

    private void WireHost()
    {
        Host.CalibrationKey += state => _dispatcher.BeginInvoke(() => _ = TakeSampleAsync(state));
        Host.CalibrationKeysEnabled = _scanner != null;
    }

    private InputHostOptions HostOptions() => new()
    {
        ProcessNames = Settings.ProcessNames.ToArray(),
        AlwaysActive = Settings.AlwaysActive,
        ClipCursor = Settings.ClipCursor,
        SuppressKeys = Settings.SuppressKeys,
    };

    // ---------------- Driver ----------------

    public bool ConnectDriver()
    {
        if (Pad.IsConnected) return true;
        string? error = null;
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            if (ViGEmPad.TryCreate(out var pad, out error, out var detail))
            {
                Pad = pad!;
                DriverError = null;
                _sink.Inner = Pad;
                Log.Write($"ViGEmBus conectado (tentativa {attempt}).");
                return true;
            }
            Log.Write($"Tentativa {attempt}: {error}\n{detail}");
            if (error != null && error.Contains("não encontrado")) break; // driver ausente: não adianta repetir
            Thread.Sleep(700);
        }
        DriverError = error;
        if (error != null && !error.Contains("não encontrado") &&
            !File.Exists(Path.Combine(Environment.SystemDirectory, "drivers", "xusb22.sys")))
            DriverError = "O ViGEmBus está instalado, mas este Windows não tem o driver de controle Xbox 360 (xusb22). " +
                          "Conecte um controle Xbox uma vez ou rode o Windows Update (atualizações opcionais de driver) e reinicie.";
        if (error != null && !error.Contains("não encontrado"))
            Log.Write("Diagnóstico DS4: " + ViGEmPad.DiagnoseDualShock4() +
                      " | xusb22: " + (File.Exists(Path.Combine(Environment.SystemDirectory, "drivers", "xusb22.sys")) ? "presente" : "ausente") +
                      " | Windows: " + Environment.OSVersion.VersionString);
        return false;
    }

    // ---------------- Perfil ----------------

    private void LoadProfileFromDisk()
    {
        Directory.CreateDirectory(AppSettings.ProfilesDir);
        if (!File.Exists(ProfilePath))
            File.WriteAllText(ProfilePath, ProfileSerializer.DefaultProfileJson());

        try
        {
            var dto = ProfileSerializer.Deserialize(File.ReadAllText(ProfilePath));
            Profile = CompiledProfile.Compile(dto);
            ProfileDto = dto;
            ProfileLoadError = null;
        }
        catch (Exception ex)
        {
            // Perfil do usuário com erro: usa o padrão em memória sem sobrescrever o arquivo.
            ProfileLoadError = ex.Message;
            Log.Write("Perfil inválido, usando o padrão: " + ex.Message);
            ProfileDto = ProfileSerializer.LoadDefault();
            Profile = CompiledProfile.Compile(ProfileDto);
        }
    }

    /// <summary>Compila, salva e aplica um perfil (lança ProfileException se inválido).</summary>
    public void ApplyProfile(ProfileDto dto)
    {
        var compiled = CompiledProfile.Compile(dto);
        Directory.CreateDirectory(AppSettings.ProfilesDir);
        File.WriteAllText(ProfilePath, ProfileSerializer.Serialize(dto));
        ProfileDto = dto;
        Profile = compiled;
        ProfileLoadError = null;
        Engine.RequestProfile(compiled);
        Host.Wake();
    }

    /// <summary>Relê o arquivo JSON (após edição manual).</summary>
    public void ReloadProfileFile()
    {
        var dto = ProfileSerializer.Deserialize(File.ReadAllText(ProfilePath));
        var compiled = CompiledProfile.Compile(dto);
        ProfileDto = dto;
        Profile = compiled;
        ProfileLoadError = null;
        Engine.RequestProfile(compiled);
        Host.Wake();
    }

    public void RestoreDefaultProfile() => ApplyProfile(ProfileSerializer.LoadDefault());

    public ProfileDto CloneProfile() => ProfileSerializer.Deserialize(ProfileSerializer.Serialize(ProfileDto));

    // ---------------- Mouse ----------------

    public void PreviewMouse(MouseSettings settings)
    {
        Engine.RequestMouseSettings(settings);
        Host.Wake();
    }

    public void SaveMouse(MouseSettings settings)
    {
        var dto = CloneProfile();
        dto.Mouse = settings.Clone();
        ApplyProfile(dto);
    }

    // ---------------- Focar (alvo pela janela) ----------------

    private DispatcherTimer? _focusTimer;

    /// <summary>Segundos restantes da contagem do "Focar" (0 = sem contagem).</summary>
    public int FocusCountdown { get; private set; }
    /// <summary>Mensagem do último "Focar" (exibida por alguns segundos no overlay).</summary>
    public string? FocusMessage { get; private set; }
    public bool FocusMessageIsError { get; private set; }
    public DateTime FocusMessageUntil { get; private set; }
    /// <summary>Disparado (na thread da UI) a cada passo da contagem e ao terminar.</summary>
    public event Action? FocusChanged;

    /// <summary>Inicia a contagem; no fim, a janela em foco vira o alvo. Chamar de novo cancela.</summary>
    public void ToggleFocusCountdown(int seconds = 5)
    {
        if (FocusCountdown > 0) { CancelFocusCountdown(); return; }
        FocusCountdown = seconds;
        FocusMessage = null;
        _focusTimer ??= CreateFocusTimer();
        _focusTimer.Start();
        FocusChanged?.Invoke();
    }

    public void CancelFocusCountdown()
    {
        _focusTimer?.Stop();
        FocusCountdown = 0;
        FocusChanged?.Invoke();
    }

    private DispatcherTimer CreateFocusTimer()
    {
        var t = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(1) };
        t.Tick += (_, _) =>
        {
            FocusCountdown--;
            if (FocusCountdown <= 0)
            {
                t.Stop();
                FocusCountdown = 0;
                var (ok, message) = CaptureForegroundAsTarget();
                FocusMessage = message;
                FocusMessageIsError = !ok;
                FocusMessageUntil = DateTime.UtcNow.AddSeconds(5);
            }
            FocusChanged?.Invoke();
        };
        return t;
    }

    /// <summary>Usa a janela em foco agora como alvo do mapeamento.</summary>
    public (bool Ok, string Message) CaptureForegroundAsTarget()
    {
        var w = InputHost.GetForegroundInfo();
        if (w.Handle == IntPtr.Zero)
            return (false, "Nenhuma janela estava em foco. Tente de novo.");
        if (w.ProcessId == (uint)Environment.ProcessId)
            return (false, "Você continuou na janela do GtaviControl. Clique em Focar e troque para o jogo antes de acabar a contagem.");

        Host.SetTarget(w);
        Engine.RequestEnabled(true);
        Host.Wake();

        if (!w.IsProtected && w.ProcessName.Length > 0 &&
            !Settings.ProcessNames.Contains(w.ProcessName, StringComparer.OrdinalIgnoreCase))
        {
            var s = Settings.Clone();
            s.ProcessNames.Add(w.ProcessName);
            ApplySettings(s);
        }

        Log.Write("Alvo definido: " + Host.TargetDescription);
        string msg = "Alvo: " + Host.TargetDescription;
        if (w.IsProtected && !Environment.IsPrivilegedProcess)
            msg += " — o jogo roda como administrador: abra o GtaviControl como administrador também.";
        return (true, msg);
    }

    public void ClearTarget()
    {
        Host.ClearTarget();
        FocusMessage = null;
        FocusChanged?.Invoke();
    }

    // ---------------- Estado ----------------

    public void Toggle()
    {
        Engine.RequestToggle();
        Host.Wake();
    }

    public void SetContext(int index)
    {
        Engine.RequestContext(index);
        Host.Wake();
    }

    public void ApplySettings(AppSettings settings)
    {
        bool restart = settings.SuppressKeys != Settings.SuppressKeys;
        Settings = settings;
        Settings.Save();
        if (restart)
        {
            Host.Stop();
            Host = new InputHost(Engine, HostOptions(), Latency);
            WireHost();
            Host.Start();
        }
        else
        {
            Host.UpdateOptions(HostOptions());
        }
    }

    // ---------------- Detecção pela memória do jogo ----------------

    private StateScanner? _scanner;
    private ProcessMemory? _scanMem;
    private CancellationTokenSource? _scanCts;

    /// <summary>Calibração em andamento?</summary>
    public bool Calibrating => _scanner != null;
    /// <summary>Lendo a memória agora (amostra em andamento)?</summary>
    public bool Sampling { get; private set; }
    public StateScanner? Scanner => _scanner;
    public string CalibrationTarget => _scanMem == null ? "" : $"{_scanMem.ProcessName} (PID {_scanMem.ProcessId})";
    public string CalibrationStatus { get; private set; } = "";
    public bool CalibrationStatusIsError { get; private set; }
    /// <summary>Disparado na thread da UI quando a calibração ou a detecção mudam.</summary>
    public event Action? DetectionChanged;

    /// <summary>Processo do jogo: alvo do "Focar" ou um executável da lista que esteja aberto.</summary>
    private int FindGameProcess()
    {
        if (Host.TargetProcessId != 0) return Host.TargetProcessId;
        foreach (var n in Settings.ProcessNames)
        {
            var name = Path.GetFileNameWithoutExtension(n.Trim());
            if (name.Length == 0) continue;
            var procs = System.Diagnostics.Process.GetProcessesByName(name);
            try { if (procs.Length > 0) return procs[0].Id; }
            finally { foreach (var p in procs) p.Dispose(); }
        }
        return 0;
    }

    public (bool Ok, string Message) StartCalibration(int pid = 0)
    {
        if (Sampling) return (false, "Aguarde a amostra atual terminar.");
        StopCalibration();
        if (pid == 0) pid = FindGameProcess();
        if (pid == 0)
            return (false, "Jogo não encontrado. Abra o jogo e use \"🎯 Focar\" (aba Status) antes de calibrar.");
        if (pid == Environment.ProcessId && !App.IsSmokeTest)
            return (false, "O alvo é o próprio GtaviControl. Use \"🎯 Focar\" no jogo antes de calibrar.");
        try
        {
            _scanMem = ProcessMemory.Open(pid);
        }
        catch (InvalidOperationException ex)
        {
            return (false, ex.Message);
        }
        _scanner = new StateScanner(_scanMem);
        Host.CalibrationKeysEnabled = true;
        SetCalibrationStatus($"Calibrando {CalibrationTarget}. No jogo: a pé aperte F9; no carro aperte F10 (aeronave: F11). Alterne pelo menos 3 vezes.", false);
        Log.Write("Calibração iniciada: " + CalibrationTarget);
        return (true, CalibrationStatus);
    }

    public void StopCalibration()
    {
        _scanCts?.Cancel();
        if (Host != null) Host.CalibrationKeysEnabled = false;
        if (Sampling) { _stopAfterSample = true; return; }
        _scanner?.Dispose();
        _scanner = null;
        _scanMem?.Dispose();
        _scanMem = null;
        CalibrationStatus = "";
        DetectionChanged?.Invoke();
    }

    private bool _stopAfterSample;

    /// <summary>Registra uma amostra (o personagem está agora no estado indicado). Ignora se já houver uma em andamento.</summary>
    public async Task TakeSampleAsync(int state)
    {
        var scanner = _scanner;
        if (scanner == null || Sampling) return;
        Sampling = true;
        _stopAfterSample = false;
        _scanCts = new CancellationTokenSource();
        var ct = _scanCts.Token;
        SetCalibrationStatus($"Lendo a memória ({StateScanner.StateNames[state]})… não mude de estado até terminar.", false);
        try
        {
            await Task.Run(() => scanner.Sample(state, ct), ct);
            int n = scanner.CandidateCount;
            string msg = n < 0
                ? $"Amostra {StateScanner.StateNames[state]} gravada ({scanner.LastScannedBytes / (1024 * 1024)} MB). Agora mude de estado e aperte a outra tecla."
                : n == 0
                    ? "Nenhum candidato sobrou. Recomece a calibração (confira se apertou a tecla certa em cada estado)."
                    : $"Amostra {scanner.SampleCount}: {n:N0} candidato(s)." +
                      (scanner.IsReady ? (n <= 20 ? " ✓ Pronto — escolha um abaixo e clique em Usar." : " Continue alternando para reduzir.") : " Continue alternando.");
            bool error = n == 0;
            if (scanner.CandidateLimitHit)
            {
                msg = $"Mudaram bytes demais entre as duas primeiras amostras (limite de {scanner.MaxCandidates:N0} candidatos) e o byte certo pode ter ficado de fora. " +
                      "Encerre e recomece a calibração, fazendo as duas primeiras amostras (F9 e F10) com poucos segundos de diferença.";
                error = true;
            }
            if (scanner.SkippedBytes > 0)
                msg += $" ({scanner.SkippedBytes / (1024 * 1024):N0} MB de memória ficaram de fora do limite de {scanner.MaxTotalBytes / (1024 * 1024 * 1024)} GB.)";
            SetCalibrationStatus(msg, error);
            Log.Write($"Calibração: amostra {StateScanner.StateIds[state]}, candidatos = {n}, lidos = {scanner.LastScannedBytes / (1024 * 1024)} MB, " +
                      $"ignorados = {scanner.SkippedBytes / (1024 * 1024)} MB, limite atingido = {scanner.CandidateLimitHit}");
        }
        catch (OperationCanceledException)
        {
            SetCalibrationStatus("Amostra cancelada.", true);
        }
        catch (Exception ex)
        {
            Log.Write("Falha na amostra: " + ex);
            SetCalibrationStatus("Falha ao ler a memória: " + ex.Message, true);
        }
        finally
        {
            Sampling = false;
            if (_stopAfterSample) StopCalibration();
            DetectionChanged?.Invoke();
        }
    }

    private void SetCalibrationStatus(string text, bool error)
    {
        CalibrationStatus = text;
        CalibrationStatusIsError = error;
        DetectionChanged?.Invoke();
    }

    /// <summary>Os melhores candidatos da calibração atual.</summary>
    public List<DetectionCandidate> Candidates(int max = 20) => _scanner?.Best(max) ?? [];

    /// <summary>Valor atual de um candidato (para conferir ao vivo).</summary>
    public int ReadCandidate(DetectionCandidate c) => _scanner?.ReadByte(c.Address) ?? -1;

    /// <summary>Passa a usar o candidato para trocar o contexto sozinho (salvo nas configurações).</summary>
    public DetectionConfig UseCandidate(DetectionCandidate c, bool save = true)
    {
        var mem = _scanMem ?? throw new InvalidOperationException("Nenhuma calibração em andamento.");
        var cfg = DetectionConfig.FromCandidate(c, mem.ProcessName, mem.ProcessId, mem.StartUtcTicks);
        if (save)
        {
            var s = Settings.Clone();
            s.Detection = cfg;
            Settings = s;
            Settings.Save();
        }
        Watcher.Configure(cfg);
        Log.Write("Detecção configurada: " + cfg.Describe());
        StopCalibration(); // libera F9/F10/F11 e a memória da busca; o overlay volta a mostrar o status "(auto)"
        DetectionChanged?.Invoke();
        return cfg;
    }

    public void DisableDetection()
    {
        var s = Settings.Clone();
        s.Detection = null;
        Settings = s;
        Settings.Save();
        Watcher.Configure(null);
        Engine.AutoTransitionsSuppressed = false;
        DetectionChanged?.Invoke();
    }

    /// <summary>
    /// Autoteste (smoke test do CI): calibra contra o PRÓPRIO processo usando um byte que alterna 0/1,
    /// confere que o scanner o encontra e que o watcher troca o contexto. Lança exceção se falhar.
    /// </summary>
    public unsafe string RunDetectionSelfTest()
    {
        byte* flag = (byte*)System.Runtime.InteropServices.NativeMemory.AllocZeroed(4096);
        var saved = Watcher.Config;
        try
        {
            var (ok, msg) = StartCalibration(Environment.ProcessId);
            if (!ok) throw new InvalidOperationException("StartCalibration: " + msg);
            var sc = _scanner!;
            int[] states = [StateScanner.OnFoot, StateScanner.Vehicle, StateScanner.OnFoot, StateScanner.Vehicle, StateScanner.OnFoot];
            ulong addr = (ulong)flag;
            var trace = new List<string>();
            foreach (int st in states)
            {
                *flag = st == StateScanner.OnFoot ? (byte)0 : (byte)1;
                sc.Sample(st);
                trace.Add($"{StateScanner.StateIds[st]}: {sc.CandidateCount} cand., {sc.LastScannedBytes / (1024 * 1024)} MB, byte {(sc.HasCandidates ? (sc.Contains(addr) ? "presente" : "AUSENTE") : "-")}");
            }
            if (!sc.Contains(addr))
                throw new InvalidOperationException($"o byte de teste 0x{addr:X} não foi encontrado (limite atingido = {sc.CandidateLimitHit}, páginas perdidas = {sc.PartialChunks}; " +
                                                    $"regiões: {string.Join(", ", _scanMem!.GetRegions().Where(r => addr >= r.Base && addr < r.Base + (ulong)r.Size).Select(r => $"0x{r.Base:X}+{r.Size}"))}) — " +
                                                    string.Join(" | ", trace));
            Log.Write("Autoteste da detecção: " + string.Join(" | ", trace) + $" | páginas perdidas = {sc.PartialChunks}");
            var mem = _scanMem!;
            int staticRegions = mem.GetRegions().Count(r => r.IsStatic);
            if (mem.StaticBase == 0 || staticRegions == 0)
                throw new InvalidOperationException($"executável principal não localizado (base 0x{mem.StaticBase:X}, regiões fixas = {staticRegions})");
            string processName = mem.ProcessName;
            ulong staticBase = mem.StaticBase;
            string result = $"{sc.CandidateCount:N0} candidatos, {sc.LastScannedBytes / (1024 * 1024)} MB por amostra, " +
                            $"{staticRegions} regiões fixas em {processName}";

            int vehicle = Profile.IndexOfContext("vehicle"), onFoot = Profile.IndexOfContext("onFoot");
            void Flip(string mode)
            {
                *flag = 1;
                if (!WaitFor(() => Engine.ContextIndex == vehicle)) throw new InvalidOperationException($"[{mode}] o watcher não trocou para Veículo: " + Watcher.Status);
                *flag = 0;
                if (!WaitFor(() => Engine.ContextIndex == onFoot)) throw new InvalidOperationException($"[{mode}] o watcher não voltou para A pé: " + Watcher.Status);
            }

            // 1) Endereço temporário (heap), pelo mesmo caminho do botão "Usar o selecionado".
            UseCandidate(new DetectionCandidate(addr, false, 0, 0, 1, -1), save: false);
            if (Calibrating) throw new InvalidOperationException("Usar não encerrou a calibração");
            Flip("temp");

            // 2) Caminho "fixo": achar o processo pelo nome do executável + offset a partir do módulo principal.
            Watcher.Configure(new DetectionConfig
            {
                Enabled = true, IsStatic = true, ProcessName = processName,
                Offset = unchecked(addr - staticBase), OnFoot = 0, Vehicle = 1,
            });
            Flip("fixo");
            return result;
        }
        finally
        {
            StopCalibration();
            Watcher.Configure(saved);
            System.Runtime.InteropServices.NativeMemory.Free(flag);
        }

        static bool WaitFor(Func<bool> cond)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 3000)
            {
                if (cond()) return true;
                Thread.Sleep(20);
            }
            return cond();
        }
    }

    public void Dispose()
    {
        try { _scanCts?.Cancel(); _scanner?.Dispose(); _scanMem?.Dispose(); } catch { }
        try { Watcher?.Dispose(); } catch { }
        try { Host?.Stop(); } catch { }
        try { Pad.Dispose(); } catch { }
    }
}
