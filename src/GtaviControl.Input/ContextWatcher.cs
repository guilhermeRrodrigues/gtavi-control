using System.Diagnostics;
using GtaviControl.Core;

namespace GtaviControl.Input;

/// <summary>
/// Lê o byte calibrado da memória do jogo ~20x/s e troca o contexto (a pé / veículo / aeronave) quando o
/// valor muda. Só leitura; roda numa thread própria de baixa prioridade (não toca a thread de entrada).
/// </summary>
public sealed class ContextWatcher : IDisposable
{
    private readonly MapperEngine _engine;
    private readonly Action _wake;
    private volatile DetectionConfig? _config;
    private Thread? _thread;
    private volatile bool _stop;
    private readonly AutoResetEvent _changed = new(false);

    private ProcessMemory? _mem;
    private ulong _address;
    private long _nextAttach;
    private int _lastValue = -1;
    private long _unknownSince;

    public ContextWatcher(MapperEngine engine, Action wake)
    {
        _engine = engine;
        _wake = wake;
    }

    /// <summary>Byte lido agora (-1 = sem leitura).</summary>
    public int LastValue => Volatile.Read(ref _lastValue);
    /// <summary>A detecção está lendo um valor conhecido (e controlando o contexto).</summary>
    public bool Healthy { get; private set; }
    public string Status { get; private set; } = "Desligada.";
    public DetectionConfig? Config => _config;
    /// <summary>Número de trocas de contexto feitas pela detecção.</summary>
    public int Switches { get; private set; }

    public void Configure(DetectionConfig? config)
    {
        _config = config is { Enabled: true } ? config : null;
        _changed.Set();
        if (_config != null && _thread == null)
        {
            _thread = new Thread(Run) { IsBackground = true, Name = "GtaviControl.Detection", Priority = ThreadPriority.BelowNormal };
            _thread.Start();
        }
    }

    private void Run()
    {
        DetectionConfig? current = null;
        while (!_stop)
        {
            var cfg = _config;
            if (!ReferenceEquals(cfg, current))
            {
                Detach();
                current = cfg;
                _nextAttach = 0;
                Volatile.Write(ref _lastValue, -1);
            }

            if (cfg == null)
            {
                SetUnhealthy("Desligada.");
                _changed.WaitOne(1000);
                continue;
            }

            try
            {
                Step(cfg);
            }
            catch (Exception ex)
            {
                Detach();
                SetUnhealthy("Erro: " + ex.Message);
            }
            _changed.WaitOne(50);
        }
        Detach();
        _engine.AutoTransitionsSuppressed = false;
    }

    private void Step(DetectionConfig cfg)
    {
        long now = Environment.TickCount64;
        if (_mem == null)
        {
            if (now < _nextAttach) return;
            _nextAttach = now + 1000;
            if (!Attach(cfg)) return;
        }

        int v = ReadByte();
        if (v < 0)
        {
            Detach();
            SetUnhealthy($"O jogo ({cfg.ProcessName}) fechou ou a leitura falhou. Tentando de novo…");
            return;
        }

        int prev = Volatile.Read(ref _lastValue);
        Volatile.Write(ref _lastValue, v);
        int state = cfg.StateOf(v);
        if (state < 0)
        {
            if (_unknownSince == 0) _unknownSince = now;
            if (now - _unknownSince > 2000)
                SetUnhealthy($"Valor {v} desconhecido (não é nenhum dos calibrados). A troca pela tecla F voltou a valer — recalibre se continuar.");
            return;
        }
        _unknownSince = 0;
        Healthy = true;
        _engine.AutoTransitionsSuppressed = true;
        Status = $"Funcionando: {StateScanner.StateNames[state]} (valor {v}).";

        if (v == prev) return; // só troca quando o valor muda (F6/F7/F8 manuais continuam valendo)

        var profile = _engine.Profile;
        int cur = _engine.ContextIndex;
        string curId = cur < profile.Contexts.Length ? profile.Contexts[cur].Id : "";
        // Byte não distingue aeronave: se o usuário pôs "Aeronave" na mão (F7), mantém.
        if (state == StateScanner.Vehicle && !cfg.AircraftDistinct &&
            curId.Equals(StateScanner.StateIds[StateScanner.Aircraft], StringComparison.OrdinalIgnoreCase))
            return;
        int idx = profile.IndexOfContext(StateScanner.StateIds[state]);
        if (idx >= 0 && idx != cur)
        {
            _engine.RequestContext(idx);
            _wake();
            Switches++;
        }
    }

    private bool Attach(DetectionConfig cfg)
    {
        if (cfg.IsStatic)
        {
            string name = Path.GetFileNameWithoutExtension(cfg.ProcessName);
            var procs = Process.GetProcessesByName(name);
            try
            {
                if (procs.Length == 0) { SetUnhealthy($"Esperando o jogo ({cfg.ProcessName}) abrir…"); return false; }
                var mem = ProcessMemory.Open(procs[0].Id);
                if (mem.StaticBase == 0) { mem.Dispose(); SetUnhealthy("Não foi possível localizar o executável do jogo na memória."); return false; }
                _mem = mem;
                _address = mem.StaticBase + cfg.Offset;
            }
            catch (InvalidOperationException ex)
            {
                SetUnhealthy(ex.Message);
                return false;
            }
            finally
            {
                foreach (var p in procs) p.Dispose();
            }
        }
        else
        {
            try
            {
                var mem = ProcessMemory.Open(cfg.ProcessId);
                if (cfg.ProcessStartUtcTicks != 0 && mem.StartUtcTicks != 0 && mem.StartUtcTicks != cfg.ProcessStartUtcTicks)
                {
                    mem.Dispose();
                    SetUnhealthy("A calibração era temporária e o jogo foi reaberto. Recalibre na aba Detecção.");
                    _nextAttach = Environment.TickCount64 + 5000;
                    return false;
                }
                _mem = mem;
                _address = cfg.Address;
            }
            catch (InvalidOperationException)
            {
                SetUnhealthy("A calibração era temporária e o jogo foi fechado. Recalibre na aba Detecção.");
                _nextAttach = Environment.TickCount64 + 5000;
                return false;
            }
        }
        Status = "Conectado ao jogo.";
        return true;
    }

    private int ReadByte()
    {
        Span<byte> b = stackalloc byte[1];
        return _mem!.Read(_address, b) == 1 ? b[0] : -1;
    }

    private void SetUnhealthy(string status)
    {
        Healthy = false;
        _engine.AutoTransitionsSuppressed = false;
        Status = status;
    }

    private void Detach()
    {
        _mem?.Dispose();
        _mem = null;
        _unknownSince = 0;
        Volatile.Write(ref _lastValue, -1);
    }

    public void Dispose()
    {
        _stop = true;
        _changed.Set();
        _thread?.Join(2000);
        _thread = null;
    }
}
