using System.Diagnostics;
using System.Runtime.InteropServices;
using GtaviControl.Core;
using static GtaviControl.Input.Native;

namespace GtaviControl.Input;

public sealed class InputHostOptions
{
    /// <summary>Nomes de executável do jogo (ex.: GTA6.exe). O mapeamento só funciona com um deles em foco.</summary>
    public string[] ProcessNames { get; init; } = [];
    /// <summary>Ignora o foco (útil para testar no joy.cpl / gamepad-tester).</summary>
    public bool AlwaysActive { get; init; }
    /// <summary>Prende o cursor na janela do jogo enquanto ativo.</summary>
    public bool ClipCursor { get; init; } = true;
    /// <summary>Bloqueia as teclas mapeadas para que não cheguem ao jogo/Windows (usa hook de teclado).</summary>
    public bool SuppressKeys { get; init; }
}

/// <summary>
/// Thread de entrada de baixa latência:
/// Raw Input (teclado + mouse, RIDEV_INPUTSINK) → MapperEngine → controle virtual, tudo na mesma
/// thread, sem filas. Thread com prioridade TIME_CRITICAL + MMCSS "Games", timer de alta resolução
/// de 1 ms apenas quando necessário (drenagem do mouse, macros, roda).
/// </summary>
public sealed unsafe class InputHost : IDisposable
{
    private const uint WM_APP_WAKE = WM_APP + 1;

    private readonly MapperEngine _engine;
    private readonly LatencyHistogram _latency;
    private volatile InputHostOptions _options;
    private HashSet<string> _processNames;
    private readonly int _ownPid = Environment.ProcessId;

    private Thread? _thread;
    private volatile uint _threadId;
    private readonly ManualResetEventSlim _started = new();
    private volatile string? _startError;

    // Recursos da thread de entrada
    private IntPtr _hwnd, _classAtomName, _hInstance, _timer, _kbHook, _winEventHook, _winEventHook2, _mmcss;
    private bool _timerArmed, _clipped, _suppress;
    private IntPtr _fgHwnd;
    private RECT _clipRect;
    private bool _quit;

    // Delegates mantidos vivos (GC)
    private WndProc? _wndProc;
    private HookProc? _hookProc;
    private WinEventProc? _winEventProc;

    // Estado público
    private volatile string _foregroundProcess = "";
    private volatile bool _gameFocused;
    private volatile bool _protectedForeground;

    // Alvo escolhido pelo botão "Focar" (janela específica)
    private volatile IntPtr _targetHwnd;
    private volatile uint _targetPid;
    private volatile string _targetDescription = "";

    public InputHost(MapperEngine engine, InputHostOptions options, LatencyHistogram latency)
    {
        _engine = engine;
        _latency = latency;
        _options = options;
        _processNames = BuildNames(options);
    }

    public string ForegroundProcess => _foregroundProcess;
    public bool GameFocused => _gameFocused;
    /// <summary>A janela em foco pertence a um processo elevado (admin) que o app não consegue inspecionar.</summary>
    public bool ProtectedForeground => _protectedForeground;
    public string? StartError => _startError;
    public bool IsRunning => _thread is { IsAlive: true };
    public bool SuppressingKeys => _suppress;

    /// <summary>Há uma janela-alvo definida pelo botão "Focar"?</summary>
    public bool HasTarget => _targetHwnd != IntPtr.Zero;
    /// <summary>Descrição da janela-alvo ("Jogo.exe — Título").</summary>
    public string TargetDescription => _targetDescription;
    /// <summary>Processo da janela-alvo (0 = sem alvo).</summary>
    public int TargetProcessId => (int)_targetPid;

    /// <summary>
    /// Calibração da detecção: F9 (a pé), F10 (veículo) e F11 (aeronave) deixam de ir para o mapeamento e
    /// disparam <see cref="CalibrationKey"/> (na thread de entrada — o assinante deve só repassar para a UI).
    /// </summary>
    public bool CalibrationKeysEnabled { get => _calibrationKeys; set => _calibrationKeys = value; }
    private volatile bool _calibrationKeys;
    public event Action<int>? CalibrationKey;
    private readonly bool[] _calDown = new bool[3];

    /// <summary>Trata F9/F10/F11 durante a calibração. Retorna true se a tecla foi consumida.</summary>
    private bool HandleCalibrationKey(int key, bool up)
    {
        if (!_calibrationKeys) return false;
        int state = key switch { 0x78 => 0, 0x79 => 1, 0x7A => 2, _ => -1 }; // F9, F10, F11
        if (state < 0) return false;
        if (up) { _calDown[state] = false; return true; }
        if (_calDown[state]) return true; // repetição automática
        _calDown[state] = true;
        try { CalibrationKey?.Invoke(state); } catch { }
        return true;
    }

    /// <summary>Informações da janela em foco agora (qualquer thread).</summary>
    public static WindowInfo GetForegroundInfo()
    {
        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return new WindowInfo(IntPtr.Zero, 0, "", "", false);
        GetWindowThreadProcessId(hwnd, out uint pid);
        string name = ProcessName(pid, out bool prot);
        return new WindowInfo(hwnd, pid, name, WindowTitle(hwnd), prot);
    }

    /// <summary>Define a janela-alvo: o mapeamento fica ativo quando ela (ou outra janela do mesmo processo) está em foco.</summary>
    public void SetTarget(WindowInfo w)
    {
        _targetPid = w.ProcessId;
        _targetHwnd = w.Handle;
        string name = w.IsProtected ? "(processo elevado)" : w.ProcessName;
        _targetDescription = string.IsNullOrWhiteSpace(w.Title) ? name : $"{name} — \"{w.Title}\"";
        Wake();
    }

    public void ClearTarget()
    {
        _targetHwnd = IntPtr.Zero;
        _targetPid = 0;
        _targetDescription = "";
        Wake();
    }

    private static string WindowTitle(IntPtr hwnd)
    {
        char* buf = stackalloc char[256];
        int n = GetWindowTextW(hwnd, buf, 256);
        return n > 0 ? new string(buf, 0, n) : "";
    }

    public void Start()
    {
        if (_thread != null) return;
        _started.Reset();
        _thread = new Thread(Run) { IsBackground = true, Name = "GtaviControl.Input", Priority = ThreadPriority.Highest };
        _thread.Start();
        _started.Wait(5000);
    }

    public void Stop()
    {
        var t = _thread;
        if (t == null) return;
        if (_threadId != 0) PostThreadMessageW(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        t.Join(3000);
        _thread = null;
        _threadId = 0;
    }

    public void Dispose() => Stop();

    /// <summary>Acorda a thread de entrada para aplicar pedidos (perfil, toggle, contexto, opções).</summary>
    public void Wake()
    {
        if (_threadId != 0) PostThreadMessageW(_threadId, WM_APP_WAKE, IntPtr.Zero, IntPtr.Zero);
    }

    /// <summary>Atualiza opções. SuppressKeys só muda após Stop/Start.</summary>
    public void UpdateOptions(InputHostOptions options)
    {
        _processNames = BuildNames(options);
        _options = options;
        Wake();
    }

    private static HashSet<string> BuildNames(InputHostOptions o)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in o.ProcessNames)
        {
            var s = n.Trim();
            if (s.Length == 0) continue;
            set.Add(s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? s : s + ".exe");
        }
        return set;
    }

    // ------------------------------------------------------------------
    // Thread de entrada
    // ------------------------------------------------------------------

    private void Run()
    {
        try
        {
            _threadId = GetCurrentThreadId();
            SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_TIME_CRITICAL);
            uint taskIndex = 0;
            try { _mmcss = AvSetMmThreadCharacteristicsW("Games", ref taskIndex); } catch { _mmcss = IntPtr.Zero; }
            try { timeBeginPeriod(1); } catch { }

            CreateWindow();
            RegisterDevices();
            CreateTimer();
            InstallForegroundHook();
            if (_options.SuppressKeys) InstallKeyboardHook();

            UpdateForeground(GetForegroundWindow());
            _started.Set();
            Loop();
        }
        catch (Exception ex)
        {
            _startError = ex.Message;
            _started.Set();
        }
        finally
        {
            Cleanup();
        }
    }

    private void Loop()
    {
        IntPtr timer = _timer;
        while (!_quit)
        {
            uint r = MsgWaitForMultipleObjectsEx(timer == IntPtr.Zero ? 0u : 1u, &timer, INFINITE, QS_ALLINPUT, MWMO_INPUTAVAILABLE);
            long now = Stopwatch.GetTimestamp();

            if (timer != IntPtr.Zero && r == WAIT_OBJECT_0)
                _engine.Tick(now);

            while (PeekMessageW(out var msg, IntPtr.Zero, 0, 0, PM_REMOVE))
            {
                if (msg.message == WM_QUIT) { _quit = true; break; }
                if (msg.message == WM_INPUT)
                {
                    HandleRawInput(msg.lParam);
                    DispatchMessageW(ref msg); // DefWindowProc faz a limpeza do WM_INPUT
                    continue;
                }
                if (msg.hwnd == IntPtr.Zero && msg.message == WM_APP_WAKE)
                {
                    long n = Stopwatch.GetTimestamp();
                    _engine.Flush(n);
                    _engine.ProcessRequests(n);
                    UpdateForeground(GetForegroundWindow());
                    continue;
                }
                DispatchMessageW(ref msg);
            }

            // Fim do lote: envia o movimento acumulado do mouse (1 envio por lote, sem esperar).
            long t0 = Stopwatch.GetTimestamp();
            long before = _engine.SubmitCount;
            _engine.Flush(t0);
            if (_engine.SubmitCount != before) _latency.RecordTicks(Stopwatch.GetTimestamp() - _batchStart);
            _batchStart = 0;

            UpdateTimer();
            UpdateClip();
        }
    }

    private long _batchStart;

    private void HandleRawInput(IntPtr hRawInput)
    {
        long start = Stopwatch.GetTimestamp();
        byte* buf = stackalloc byte[128];
        uint size = 128;
        uint headerSize = (uint)sizeof(RAWINPUTHEADER);
        if (GetRawInputData(hRawInput, RID_INPUT, buf, ref size, headerSize) == unchecked((uint)-1)) return;

        var header = (RAWINPUTHEADER*)buf;
        byte* data = buf + headerSize;

        if (header->dwType == RIM_TYPEKEYBOARD)
        {
            if (_suppress) return; // no modo supressão, o teclado vem do hook
            var kb = (RAWKEYBOARD*)data;
            if (kb->VKey == 0xFF || kb->VKey == 0) return;
            int key = InputKeys.Normalize(kb->VKey, kb->MakeCode, (kb->Flags & RI_KEY_E0) != 0);
            bool up = (kb->Flags & RI_KEY_BREAK) != 0;
            DeliverKey(key, up, start);
        }
        else if (header->dwType == RIM_TYPEMOUSE)
        {
            var m = (RAWMOUSE*)data;
            ushort f = m->usButtonFlags;
            if (f != 0)
            {
                if ((f & RI_MOUSE_LEFT_DOWN) != 0) DeliverKey(InputKeys.MouseLeft, false, start);
                if ((f & RI_MOUSE_LEFT_UP) != 0) DeliverKey(InputKeys.MouseLeft, true, start);
                if ((f & RI_MOUSE_RIGHT_DOWN) != 0) DeliverKey(InputKeys.MouseRight, false, start);
                if ((f & RI_MOUSE_RIGHT_UP) != 0) DeliverKey(InputKeys.MouseRight, true, start);
                if ((f & RI_MOUSE_MIDDLE_DOWN) != 0) DeliverKey(InputKeys.MouseMiddle, false, start);
                if ((f & RI_MOUSE_MIDDLE_UP) != 0) DeliverKey(InputKeys.MouseMiddle, true, start);
                if ((f & RI_MOUSE_BUTTON_4_DOWN) != 0) DeliverKey(InputKeys.MouseX1, false, start);
                if ((f & RI_MOUSE_BUTTON_4_UP) != 0) DeliverKey(InputKeys.MouseX1, true, start);
                if ((f & RI_MOUSE_BUTTON_5_DOWN) != 0) DeliverKey(InputKeys.MouseX2, false, start);
                if ((f & RI_MOUSE_BUTTON_5_UP) != 0) DeliverKey(InputKeys.MouseX2, true, start);
                if ((f & RI_MOUSE_WHEEL) != 0)
                {
                    long before = _engine.SubmitCount;
                    _engine.Wheel((short)m->usButtonData, start);
                    RecordIfSubmitted(before, start);
                }
            }
            if ((m->usFlags & MOUSE_MOVE_ABSOLUTE) == 0 && (m->lLastX != 0 || m->lLastY != 0))
            {
                if (_batchStart == 0) _batchStart = start;
                _engine.MouseMove(m->lLastX, m->lLastY, start, defer: true);
            }
        }
    }

    private void DeliverKey(int key, bool up, long start)
    {
        if (HandleCalibrationKey(key, up)) return;
        long before = _engine.SubmitCount;
        if (up) _engine.KeyUp(key, start); else _engine.KeyDown(key, start);
        RecordIfSubmitted(before, start);
    }

    private void RecordIfSubmitted(long before, long start)
    {
        if (_engine.SubmitCount != before) _latency.RecordTicks(Stopwatch.GetTimestamp() - start);
    }

    // ------------------------------------------------------------------
    // Hook de teclado (opcional: supressão de teclas)
    // ------------------------------------------------------------------

    private IntPtr KeyboardHook(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode == 0)
        {
            var k = (KBDLLHOOKSTRUCT*)lParam;
            long start = Stopwatch.GetTimestamp();
            int key = InputKeys.Normalize((int)k->vkCode, (int)k->scanCode, (k->flags & LLKHF_EXTENDED) != 0);
            bool up = (k->flags & LLKHF_UP) != 0;
            if (HandleCalibrationKey(key, up)) return (IntPtr)1;
            _engine.Flush(start);
            DeliverKey(key, up, start);
            if (_engine.Effective && _engine.IsMapped(key)) return (IntPtr)1; // bloqueia
        }
        return CallNextHookEx(_kbHook, nCode, wParam, lParam);
    }

    // ------------------------------------------------------------------
    // Foco do jogo
    // ------------------------------------------------------------------

    private void OnWinEvent(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        UpdateForeground(GetForegroundWindow());
    }

    private void UpdateForeground(IntPtr hwnd)
    {
        _fgHwnd = hwnd;
        string name = "";
        bool prot = false;
        uint pid = 0;
        if (hwnd != IntPtr.Zero)
        {
            GetWindowThreadProcessId(hwnd, out pid);
            name = ProcessName(pid, out prot);
        }
        var opts = _options;
        bool isOwn = pid == (uint)_ownPid;
        bool isTarget = !isOwn && hwnd != IntPtr.Zero &&
                        (hwnd == _targetHwnd || (_targetPid != 0 && pid == _targetPid));
        bool focused = opts.AlwaysActive || isTarget || (!isOwn && name.Length > 0 && _processNames.Contains(name));
        _foregroundProcess = prot ? "(processo protegido/elevado)" : name;
        _protectedForeground = prot;
        _gameFocused = focused;
        _engine.SetActive(focused, Stopwatch.GetTimestamp());
        _clipRect = default; // força recálculo do ClipCursor
    }

    private static string ProcessName(uint pid, out bool isProtected)
    {
        isProtected = false;
        if (pid == 0) return "";
        IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) { isProtected = true; return ""; }
        try
        {
            char* buf = stackalloc char[1024];
            uint size = 1024;
            if (!QueryFullProcessImageNameW(h, 0, buf, ref size)) return "";
            var full = new string(buf, 0, (int)size);
            return Path.GetFileName(full);
        }
        finally
        {
            CloseHandle(h);
        }
    }

    // ------------------------------------------------------------------
    // Timer e ClipCursor
    // ------------------------------------------------------------------

    private void UpdateTimer()
    {
        if (_timer == IntPtr.Zero) return;
        bool need = _engine.NeedsTick;
        if (need && !_timerArmed)
        {
            long due = -10_000; // 1 ms (unidades de 100 ns, relativo)
            SetWaitableTimer(_timer, ref due, 1, IntPtr.Zero, IntPtr.Zero, false);
            _timerArmed = true;
        }
        else if (!need && _timerArmed)
        {
            CancelWaitableTimer(_timer);
            _timerArmed = false;
        }
    }

    private void UpdateClip()
    {
        bool want = _options.ClipCursor && _engine.Effective && _gameFocused && !_options.AlwaysActive && _fgHwnd != IntPtr.Zero;
        if (want)
        {
            if (GetWindowRect(_fgHwnd, out var r) && (r.Right - r.Left) > 0 && (r.Bottom - r.Top) > 0)
            {
                if (!_clipped || r.Left != _clipRect.Left || r.Top != _clipRect.Top || r.Right != _clipRect.Right || r.Bottom != _clipRect.Bottom)
                {
                    ClipCursor(&r);
                    _clipRect = r;
                    _clipped = true;
                }
            }
        }
        else if (_clipped)
        {
            ClipCursor(null);
            _clipped = false;
            _clipRect = default;
        }
    }

    // ------------------------------------------------------------------
    // Criação / limpeza
    // ------------------------------------------------------------------

    private void CreateWindow()
    {
        _hInstance = GetModuleHandleW(null);
        _wndProc = DefWindowProcW;
        _classAtomName = Marshal.StringToHGlobalUni("GtaviControlRawInput_" + Environment.ProcessId);
        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)sizeof(WNDCLASSEXW),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = _hInstance,
            lpszClassName = _classAtomName,
        };
        if (RegisterClassExW(ref wc) == 0) throw new InvalidOperationException("RegisterClassEx falhou: " + Marshal.GetLastWin32Error());
        // Janela comum invisível (RIDEV_INPUTSINK não funciona com janelas message-only).
        _hwnd = CreateWindowExW(WS_EX_TOOLWINDOW, _classAtomName, "GtaviControl", WS_POPUP, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, _hInstance, IntPtr.Zero);
        if (_hwnd == IntPtr.Zero) throw new InvalidOperationException("CreateWindowEx falhou: " + Marshal.GetLastWin32Error());
    }

    private void RegisterDevices()
    {
        _suppress = _options.SuppressKeys;
        var devs = stackalloc RAWINPUTDEVICE[2];
        devs[0] = new RAWINPUTDEVICE { usUsagePage = 0x01, usUsage = 0x02, dwFlags = RIDEV_INPUTSINK, hwndTarget = _hwnd }; // mouse
        devs[1] = new RAWINPUTDEVICE { usUsagePage = 0x01, usUsage = 0x06, dwFlags = RIDEV_INPUTSINK, hwndTarget = _hwnd }; // teclado
        uint count = _suppress ? 1u : 2u;
        if (!RegisterRawInputDevices(devs, count, (uint)sizeof(RAWINPUTDEVICE)))
            throw new InvalidOperationException("RegisterRawInputDevices falhou: " + Marshal.GetLastWin32Error());
    }

    private void CreateTimer()
    {
        _timer = CreateWaitableTimerExW(IntPtr.Zero, IntPtr.Zero, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
        if (_timer == IntPtr.Zero) _timer = CreateWaitableTimerExW(IntPtr.Zero, IntPtr.Zero, 0, TIMER_ALL_ACCESS);
        if (_timer == IntPtr.Zero) throw new InvalidOperationException("CreateWaitableTimerEx falhou: " + Marshal.GetLastWin32Error());
    }

    private void InstallForegroundHook()
    {
        _winEventProc = OnWinEvent;
        var p = Marshal.GetFunctionPointerForDelegate(_winEventProc);
        _winEventHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, p, 0, 0, WINEVENT_OUTOFCONTEXT);
        _winEventHook2 = SetWinEventHook(EVENT_SYSTEM_MINIMIZEEND, EVENT_SYSTEM_MINIMIZEEND, IntPtr.Zero, p, 0, 0, WINEVENT_OUTOFCONTEXT);
    }

    private void InstallKeyboardHook()
    {
        _hookProc = KeyboardHook;
        _kbHook = SetWindowsHookExW(WH_KEYBOARD_LL, Marshal.GetFunctionPointerForDelegate(_hookProc), GetModuleHandleW(null), 0);
        if (_kbHook == IntPtr.Zero)
        {
            // Sem hook: volta a ler o teclado pelo Raw Input.
            _suppress = false;
            var dev = new RAWINPUTDEVICE { usUsagePage = 0x01, usUsage = 0x06, dwFlags = RIDEV_INPUTSINK, hwndTarget = _hwnd };
            RegisterRawInputDevices(&dev, 1, (uint)sizeof(RAWINPUTDEVICE));
        }
    }

    private void Cleanup()
    {
        try
        {
            _engine.SetActive(false, Stopwatch.GetTimestamp()); // controle neutro ao sair
            if (_clipped) { ClipCursor(null); _clipped = false; }
            if (_kbHook != IntPtr.Zero) { UnhookWindowsHookEx(_kbHook); _kbHook = IntPtr.Zero; }
            if (_winEventHook != IntPtr.Zero) { UnhookWinEvent(_winEventHook); _winEventHook = IntPtr.Zero; }
            if (_winEventHook2 != IntPtr.Zero) { UnhookWinEvent(_winEventHook2); _winEventHook2 = IntPtr.Zero; }
            if (_hwnd != IntPtr.Zero)
            {
                var devs = stackalloc RAWINPUTDEVICE[2];
                devs[0] = new RAWINPUTDEVICE { usUsagePage = 0x01, usUsage = 0x02, dwFlags = RIDEV_REMOVE, hwndTarget = IntPtr.Zero };
                devs[1] = new RAWINPUTDEVICE { usUsagePage = 0x01, usUsage = 0x06, dwFlags = RIDEV_REMOVE, hwndTarget = IntPtr.Zero };
                RegisterRawInputDevices(devs, 2, (uint)sizeof(RAWINPUTDEVICE));
                DestroyWindow(_hwnd);
                _hwnd = IntPtr.Zero;
            }
            if (_classAtomName != IntPtr.Zero)
            {
                UnregisterClassW(_classAtomName, _hInstance);
                Marshal.FreeHGlobal(_classAtomName);
                _classAtomName = IntPtr.Zero;
            }
            if (_timer != IntPtr.Zero) { CancelWaitableTimer(_timer); CloseHandle(_timer); _timer = IntPtr.Zero; }
            try { timeEndPeriod(1); } catch { }
            if (_mmcss != IntPtr.Zero) { AvRevertMmThreadCharacteristics(_mmcss); _mmcss = IntPtr.Zero; }
        }
        catch { }
        _quit = false;
        _timerArmed = false;
    }
}

/// <summary>Janela do Windows (para o botão "Focar").</summary>
public readonly record struct WindowInfo(IntPtr Handle, uint ProcessId, string ProcessName, string Title, bool IsProtected);
