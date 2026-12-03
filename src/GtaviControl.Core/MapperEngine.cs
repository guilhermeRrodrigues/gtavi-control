namespace GtaviControl.Core;

/// <summary>
/// Motor de mapeamento teclado/mouse → controle.
///
/// Regras de latência:
/// - Orientado a eventos: cada tecla/movimento recalcula o estado e envia na hora (sem polling).
/// - Repasse 1:1: apertar/soltar uma tecla aperta/solta o botão; o jogo decide toque/segurar/toque duplo.
/// - Caminho principal sem alocação.
///
/// Thread-safety: todos os métodos de entrada (KeyDown, KeyUp, MouseMove, Wheel, Tick, Flush,
/// SetActive, ProcessRequests) devem ser chamados da MESMA thread (a thread de entrada).
/// Outras threads (UI) usam apenas os métodos Request* e as propriedades de leitura.
/// </summary>
public sealed class MapperEngine
{
    private readonly IPadSink _sink;
    private CompiledProfile _profile;
    private CompiledContext _ctx;
    private int _ctxIndex;

    private readonly bool[] _down = new bool[InputKeys.Count];
    private readonly int[] _held = new int[128];
    private int _heldCount;

    private readonly MouseStickProcessor _mouse = new();
    private bool _radial;
    private bool _mouseDirty;

    private long _wheelUpUntil, _wheelDownUntil;
    private bool _wheelUpActive, _wheelDownActive;

    private int _macro = -1;
    private int _macroStep;
    private long _macroStepEnd;

    private long _lastTransition = long.MinValue / 4;
    private bool _enabled = true;
    private bool _active = true;
    private PadState _last;

    // Pedidos vindos de outras threads
    private CompiledProfile? _pendingProfile;
    private MouseSettings? _pendingMouse;
    private int _toggleRequested;
    private int _contextRequested = -1;
    private int _enableRequested = -1;

    // Leitura pela UI (escritas só na thread de entrada)
    private volatile int _publicContext;
    private volatile bool _publicEffective = true;
    private long _submitCount;
    private PadState _publicState;
    private readonly object _stateLock = new();

    public MapperEngine(CompiledProfile profile, IPadSink sink)
    {
        _sink = sink;
        _profile = profile;
        _ctx = profile.Contexts[0];
        _mouse.Settings = profile.Source.Mouse.Clone();
    }

    // ------------------------------------------------------------------
    // Leitura (qualquer thread)
    // ------------------------------------------------------------------

    public CompiledProfile Profile => _profile;
    public int ContextIndex => _publicContext;
    public string ContextName => _profile.Contexts[Math.Min(_publicContext, _profile.Contexts.Length - 1)].Name;
    public bool Enabled => _enabled;
    public bool Active => _active;
    public bool Effective => _publicEffective;
    public long SubmitCount => Interlocked.Read(ref _submitCount);

    public PadState LastState
    {
        get { lock (_stateLock) return _publicState; }
    }

    /// <summary>Precisa de ticks periódicos (mouse drenando, macro rodando ou pulso da roda).</summary>
    public bool NeedsTick => _enabled && _active && (_mouse.HasPending || _macro >= 0 || _wheelUpActive || _wheelDownActive);

    /// <summary>A tecla está mapeada no contexto atual (usado para suprimir teclas).</summary>
    public bool IsMapped(int key) => key != _profile.ToggleKey && _profile.IsMapped(_ctxIndex, key);

    public bool IsToggleKey(int key) => key == _profile.ToggleKey;

    // ------------------------------------------------------------------
    // Pedidos (qualquer thread). O host deve "acordar" a thread de entrada depois.
    // ------------------------------------------------------------------

    public void RequestProfile(CompiledProfile profile) => Volatile.Write(ref _pendingProfile, profile);
    public void RequestMouseSettings(MouseSettings settings) => Volatile.Write(ref _pendingMouse, settings.Clone());
    public void RequestToggle() => Interlocked.Exchange(ref _toggleRequested, 1);
    public void RequestEnabled(bool enabled) => Interlocked.Exchange(ref _enableRequested, enabled ? 1 : 0);
    public void RequestContext(int index) => Interlocked.Exchange(ref _contextRequested, index);

    /// <summary>
    /// Desliga as transições "adivinhadas" do perfil (as que têm contexto de origem, ex.: soltar F a pé → veículo)
    /// enquanto a detecção pela memória do jogo está funcionando. As manuais ("from": "*", ex.: F6/F7/F8) continuam.
    /// </summary>
    public bool AutoTransitionsSuppressed { get => _autoSuppressed; set => _autoSuppressed = value; }
    private volatile bool _autoSuppressed;

    /// <summary>Aplica pedidos pendentes. Chamado pela thread de entrada.</summary>
    public void ProcessRequests(long now)
    {
        bool changed = false;

        var p = Interlocked.Exchange(ref _pendingProfile, null);
        if (p != null)
        {
            var id = _ctx.Id;
            _profile = p;
            int idx = p.IndexOfContext(id);
            _ctxIndex = idx < 0 ? 0 : idx;
            _ctx = p.Contexts[_ctxIndex];
            _publicContext = _ctxIndex;
            _mouse.Settings = p.Source.Mouse.Clone();
            StopMacro();
            changed = true;
        }

        var m = Interlocked.Exchange(ref _pendingMouse, null);
        if (m != null) { _mouse.Settings = m; changed = true; }

        if (Interlocked.Exchange(ref _toggleRequested, 0) == 1) { SetEnabled(!_enabled, now); changed = false; }

        int en = Interlocked.Exchange(ref _enableRequested, -1);
        if (en >= 0) { SetEnabled(en == 1, now); changed = false; }

        int ctx = Interlocked.Exchange(ref _contextRequested, -1);
        if (ctx >= 0 && ctx < _profile.Contexts.Length) { SetContext(ctx, now); changed = true; }

        if (changed && Effective) Recompute(now);
    }

    // ------------------------------------------------------------------
    // Entrada (thread de entrada)
    // ------------------------------------------------------------------

    public void KeyDown(int key, long now)
    {
        if ((uint)key >= InputKeys.Count) return;
        if (_down[key]) return; // auto-repeat do teclado
        _down[key] = true;
        AddHeld(key);

        if (key == _profile.ToggleKey) { SetEnabled(!_enabled, now); return; }
        if (!(_enabled && _active)) return;

        FlushMouseIfDirty(now);
        RunTransitions(key, false, now);
        StartMacros(key, now);
        Recompute(now);
    }

    public void KeyUp(int key, long now)
    {
        if ((uint)key >= InputKeys.Count) return;
        if (!_down[key]) return;
        _down[key] = false;
        RemoveHeld(key);

        if (key == _profile.ToggleKey) return;
        if (!(_enabled && _active)) return;

        FlushMouseIfDirty(now);
        RunTransitions(key, true, now);
        Recompute(now);
    }

    /// <summary>Movimento relativo do mouse. Com defer=true, só acumula (o host chama Flush no fim do lote).</summary>
    public void MouseMove(int dx, int dy, long now, bool defer = false)
    {
        if (!(_enabled && _active)) return;
        if (_radial) _mouse.AddRadial(dx, dy);
        else _mouse.Add(dx, dy, now);

        if (defer) { _mouseDirty = true; return; }
        _mouseDirty = false;
        Recompute(now);
    }

    /// <summary>Envia o estado acumulado por MouseMove(defer: true).</summary>
    public void Flush(long now) => FlushMouseIfDirty(now);

    private void FlushMouseIfDirty(long now)
    {
        if (!_mouseDirty) return;
        _mouseDirty = false;
        Recompute(now);
    }

    /// <summary>Roda do mouse: gera um toque curto em WheelUp/WheelDown.</summary>
    public void Wheel(int delta, long now)
    {
        if (!(_enabled && _active) || delta == 0) return;
        FlushMouseIfDirty(now);
        long until = now + _profile.WheelPulseTicks;
        if (delta > 0)
        {
            _wheelUpUntil = until;
            if (!_wheelUpActive) { _wheelUpActive = true; PressPseudo(InputKeys.WheelUp, now); }
        }
        else
        {
            _wheelDownUntil = until;
            if (!_wheelDownActive) { _wheelDownActive = true; PressPseudo(InputKeys.WheelDown, now); }
        }
        Recompute(now);
    }

    private void PressPseudo(int key, long now)
    {
        if (_down[key]) return;
        _down[key] = true;
        AddHeld(key);
        StartMacros(key, now);
        RunTransitions(key, false, now);
    }

    private void ReleasePseudo(int key, long now)
    {
        if (!_down[key]) return;
        _down[key] = false;
        RemoveHeld(key);
        RunTransitions(key, true, now);
    }

    /// <summary>Avança macros, pulsos da roda e a drenagem do mouse. Chamado pelo timer de 1 ms.</summary>
    public void Tick(long now)
    {
        if (!(_enabled && _active)) return;
        FlushMouseIfDirty(now);

        if (_wheelUpActive && now >= _wheelUpUntil) { _wheelUpActive = false; ReleasePseudo(InputKeys.WheelUp, now); }
        if (_wheelDownActive && now >= _wheelDownUntil) { _wheelDownActive = false; ReleasePseudo(InputKeys.WheelDown, now); }

        if (_macro >= 0)
        {
            var mac = _profile.Macros[_macro];
            while (_macro >= 0 && now >= _macroStepEnd)
            {
                _macroStep++;
                if (_macroStep >= mac.Buttons.Length) StopMacro();
                else _macroStepEnd += mac.DurationTicks[_macroStep];
            }
        }

        Recompute(now);
    }

    /// <summary>O jogo está em foco? (definido pelo host). Fora de foco o controle fica neutro.</summary>
    public void SetActive(bool active, long now)
    {
        if (_active == active) return;
        _active = active;
        OnEffectiveChanged(now);
    }

    public void SetEnabled(bool enabled, long now)
    {
        if (_enabled == enabled) return;
        _enabled = enabled;
        OnEffectiveChanged(now);
    }

    public void SetContext(int index, long now)
    {
        if (index == _ctxIndex || (uint)index >= (uint)_profile.Contexts.Length) return;
        _ctxIndex = index;
        _ctx = _profile.Contexts[index];
        _publicContext = index;
        _lastTransition = now;
    }

    // ------------------------------------------------------------------
    // Internos
    // ------------------------------------------------------------------

    private void OnEffectiveChanged(long now)
    {
        bool eff = _enabled && _active;
        _publicEffective = eff;
        if (!eff)
        {
            _mouse.Clear();
            _mouse.ResetRadial();
            _radial = false;
            _mouseDirty = false;
            StopMacro();
            if (_wheelUpActive) { _wheelUpActive = false; _down[InputKeys.WheelUp] = false; RemoveHeld(InputKeys.WheelUp); }
            if (_wheelDownActive) { _wheelDownActive = false; _down[InputKeys.WheelDown] = false; RemoveHeld(InputKeys.WheelDown); }
            Emit(default);
        }
        else
        {
            Recompute(now);
        }
    }

    private void RunTransitions(int key, bool release, long now)
    {
        var ts = _profile.Transitions;
        for (int i = 0; i < ts.Length; i++)
        {
            ref readonly var t = ref ts[i];
            if (t.Key != key || t.OnRelease != release) continue;
            if (t.From >= 0 && (_autoSuppressed || t.From != _ctxIndex)) continue;
            if (t.To == _ctxIndex) continue;
            if (now - _lastTransition < t.CooldownTicks) continue;
            SetContext(t.To, now);
            return;
        }
    }

    private void StartMacros(int key, long now)
    {
        var arr = _ctx.ByKey[key];
        for (int i = 0; i < arr.Length; i++)
        {
            ref readonly var b = ref arr[i];
            if (b.Kind != BindingKind.Macro || !Cond(in b)) continue;
            _macro = b.MacroIndex;
            _macroStep = 0;
            _macroStepEnd = now + _profile.Macros[_macro].DurationTicks[0];
            return;
        }
    }

    private void StopMacro()
    {
        _macro = -1;
        _macroStep = 0;
    }

    private bool Cond(in CompiledBinding b) =>
        (b.WhenKey < 0 || _down[b.WhenKey]) && (b.UnlessKey < 0 || !_down[b.UnlessKey]);

    private void Recompute(long now)
    {
        var ctx = _ctx;
        PadButtons buttons = PadButtons.None;
        byte lt = 0, rt = 0;
        float lx = 0, ly = 0, rx = 0, ry = 0, scale = 1f;
        bool radial = false;

        for (int h = 0; h < _heldCount; h++)
        {
            var arr = ctx.ByKey[_held[h]];
            for (int i = 0; i < arr.Length; i++)
            {
                ref readonly var b = ref arr[i];
                if (!Cond(in b)) continue;
                switch (b.Kind)
                {
                    case BindingKind.Button:
                        buttons |= b.Buttons;
                        break;
                    case BindingKind.Trigger:
                        if (b.LeftSide) { if (b.Value > lt) lt = b.Value; }
                        else if (b.Value > rt) rt = b.Value;
                        buttons |= b.Buttons;
                        break;
                    case BindingKind.Stick:
                        if (b.LeftSide) { lx += b.X; ly += b.Y; }
                        else { rx += b.X; ry += b.Y; }
                        break;
                    case BindingKind.StickScale:
                        if (b.Scale < scale) scale = b.Scale;
                        break;
                }
                if (b.Radial) radial = true;
            }
        }

        if (_macro >= 0) buttons |= _profile.Macros[_macro].Buttons[_macroStep];

        Normalize(ref lx, ref ly);
        lx *= scale; ly *= scale;
        Normalize(ref rx, ref ry);

        if (radial != _radial)
        {
            _radial = radial;
            _mouse.Clear();
            _mouse.ResetRadial();
        }

        if (ctx.Mouse != MouseTarget.None)
        {
            var (mx, my) = _radial ? _mouse.RadialOutput() : _mouse.Compute(now);
            if (ctx.Mouse == MouseTarget.RightStick) { rx += mx; ry += my; }
            else { lx += mx; ly += my; }
        }

        PadState s;
        s.Buttons = buttons;
        s.LeftTrigger = lt;
        s.RightTrigger = rt;
        s.LeftX = ToShort(lx);
        s.LeftY = ToShort(ly);
        s.RightX = ToShort(rx);
        s.RightY = ToShort(ry);
        Emit(s);
    }

    private void Emit(PadState s)
    {
        if (s == _last) return;
        _last = s;
        _sink.Submit(in s);
        Interlocked.Increment(ref _submitCount);
        lock (_stateLock) _publicState = s;
    }

    private static void Normalize(ref float x, ref float y)
    {
        float len2 = x * x + y * y;
        if (len2 > 1f)
        {
            float len = MathF.Sqrt(len2);
            x /= len; y /= len;
        }
    }

    private static short ToShort(float v)
    {
        if (v >= 1f) return short.MaxValue;
        if (v <= -1f) return -short.MaxValue;
        return (short)MathF.Round(v * short.MaxValue);
    }

    private void AddHeld(int key)
    {
        if (_heldCount < _held.Length) _held[_heldCount++] = key;
    }

    private void RemoveHeld(int key)
    {
        for (int i = 0; i < _heldCount; i++)
        {
            if (_held[i] != key) continue;
            _held[i] = _held[--_heldCount];
            return;
        }
    }
}
