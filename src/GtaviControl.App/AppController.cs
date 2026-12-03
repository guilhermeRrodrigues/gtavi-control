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

    public string ProfilePath => Path.Combine(AppSettings.ProfilesDir, Settings.ProfileFile);

    public void Start()
    {
        Settings = AppSettings.Load();
        LoadProfileFromDisk();
        ConnectDriver();

        Engine = new MapperEngine(Profile, _sink);
        Host = new InputHost(Engine, HostOptions(), Latency);
        Host.Start();
        if (Host.StartError != null) Log.Write("Falha ao iniciar entrada: " + Host.StartError);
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
            Host.Start();
        }
        else
        {
            Host.UpdateOptions(HostOptions());
        }
    }

    public void Dispose()
    {
        try { Host?.Stop(); } catch { }
        try { Pad.Dispose(); } catch { }
    }
}
