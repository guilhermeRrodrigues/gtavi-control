using System.Buffers;

namespace GtaviControl.Core;

/// <summary>Região de memória gravável de um processo.</summary>
/// <param name="IsStatic">Pertence ao executável principal (endereço = módulo + offset, sobrevive a reiniciar o jogo).</param>
public readonly record struct MemoryRegion(ulong Base, long Size, bool IsStatic);

/// <summary>Memória de um processo (implementação real no Windows; falsa nos testes).</summary>
public interface IMemorySource
{
    /// <summary>Endereço base do executável principal (0 se desconhecido).</summary>
    ulong StaticBase { get; }
    /// <summary>Nome do executável principal (ex.: GTA6.exe).</summary>
    string StaticModule { get; }
    /// <summary>Regiões graváveis e confirmadas no momento da chamada.</summary>
    IReadOnlyList<MemoryRegion> GetRegions();
    /// <summary>Lê bytes; retorna quantos foram lidos (0 = falhou).</summary>
    int Read(ulong address, Span<byte> buffer);
}

/// <summary>Byte candidato a indicar "a pé / no veículo / na aeronave". Valores -1 = ainda não amostrado.</summary>
public readonly record struct DetectionCandidate(ulong Address, bool IsStatic, ulong Offset, int OnFoot, int Vehicle, int Aircraft);

/// <summary>
/// Busca (estilo Cheat Engine) do byte da memória do jogo que muda junto com o estado do personagem.
/// O usuário informa o estado real em várias amostras ("estou a pé", "estou no carro"…); sobram os bytes
/// cujo valor é sempre o mesmo em cada estado e diferente entre "a pé" e "veículo/aeronave".
/// Só lê memória, nunca escreve.
/// </summary>
public sealed class StateScanner : IDisposable
{
    public const int OnFoot = 0, Vehicle = 1, Aircraft = 2;
    public static readonly string[] StateIds = ["onFoot", "vehicle", "aircraft"];
    public static readonly string[] StateNames = ["A pé", "Veículo", "Aeronave"];

    private const int ChunkSize = 1 << 20;
    private const int PageSize = 4096;
    private const byte StaticFlag = 0x80;

    private readonly IMemorySource _mem;

    /// <summary>Limite total lido por amostra (o que passar disso é ignorado e contado em <see cref="SkippedBytes"/>).</summary>
    public long MaxTotalBytes { get; init; } = 8L << 30;
    public int MaxCandidates { get; init; } = 30_000_000;
    /// <summary>Pasta do arquivo temporário da primeira amostra (cópia da memória).</summary>
    public string TempDir { get; init; } = Path.GetTempPath();

    // Primeira amostra (cópia da memória em disco)
    private FileStream? _snap;
    private readonly List<MemoryRegion> _snapRegions = new();
    private int _snapState = -1;

    // Candidatos (estruturas paralelas, ordem = ordem de varredura)
    private bool _hasCandidates;
    private ulong[] _addr = [];
    private byte[] _val = [];   // 3 por candidato (a pé, veículo, aeronave)
    private byte[] _info = [];  // bit s = estado s conhecido; bit 7 = estático
    private int _count;

    private readonly int[] _samples = new int[3];
    private double _progress;

    public StateScanner(IMemorySource memory) => _mem = memory;

    public IMemorySource Source => _mem;
    public int SampleCount { get; private set; }
    public int SamplesOf(int state) => _samples[state];
    public long LastScannedBytes { get; private set; }
    /// <summary>Bytes de memória que ficaram de fora da cópia por causa de <see cref="MaxTotalBytes"/>.</summary>
    public long SkippedBytes { get; private set; }
    public bool CandidateLimitHit { get; private set; }
    /// <summary>Páginas que não puderam ser relidas na segunda amostra (memória liberada).</summary>
    public int PartialChunks { get; private set; }
    /// <summary>Progresso da amostra em andamento (0–1), legível de outra thread.</summary>
    public double Progress => Volatile.Read(ref _progress);
    public bool HasCandidates => _hasCandidates;
    /// <summary>Número de candidatos (-1 antes da segunda amostra).</summary>
    public int CandidateCount => _hasCandidates ? _count : -1;
    /// <summary>Há candidatos e amostras suficientes (≥ 2 a pé e ≥ 2 em veículo/aeronave).</summary>
    public bool IsReady => _hasCandidates && _count > 0 && _samples[OnFoot] >= 2 && _samples[Vehicle] + _samples[Aircraft] >= 2;

    /// <summary>Registra uma amostra: o personagem está agora no estado <paramref name="state"/>.</summary>
    public void Sample(int state, CancellationToken ct = default)
    {
        if ((uint)state > 2) throw new ArgumentOutOfRangeException(nameof(state));
        Volatile.Write(ref _progress, 0);
        if (_hasCandidates)
        {
            Filter(state, ct);
        }
        else if (_snapState >= 0 && (_snapState == OnFoot) != (state == OnFoot))
        {
            Diff(state, ct);
        }
        else
        {
            // Primeira amostra, ou mesmo "lado" da anterior (a pé/a pé, veículo/aeronave): refaz a cópia.
            TakeSnapshot(state, ct);
        }
        _samples[state]++;
        SampleCount++;
        Volatile.Write(ref _progress, 1);
    }

    // ------------------------------------------------------------------
    // Amostra 1: cópia das regiões em disco
    // ------------------------------------------------------------------

    private List<MemoryRegion> SelectRegions()
    {
        var all = _mem.GetRegions().Where(r => r.Size > 0).ToList();
        // Estáticas primeiro (endereço estável, preferidas), depois o restante, cada grupo em ordem de endereço.
        var ordered = all.Where(r => r.IsStatic).OrderBy(r => r.Base)
            .Concat(all.Where(r => !r.IsStatic).OrderBy(r => r.Base));
        var list = new List<MemoryRegion>();
        long total = 0, skipped = 0;
        foreach (var r in ordered)
        {
            if (total + r.Size > MaxTotalBytes) { skipped += r.Size; continue; }
            list.Add(r);
            total += r.Size;
        }
        SkippedBytes = skipped;
        return list;
    }

    private void TakeSnapshot(int state, CancellationToken ct)
    {
        _snap?.Dispose();
        _snap = null;
        _snapRegions.Clear();
        Array.Clear(_samples);
        SampleCount = 0;

        var regions = SelectRegions();
        long total = Math.Max(1, regions.Sum(r => r.Size)), done = 0;
        var path = Path.Combine(TempDir, $"gtavi-snap-{Environment.ProcessId}-{Guid.NewGuid():N}.bin");
        var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 20, FileOptions.DeleteOnClose);
        var buf = ArrayPool<byte>.Shared.Rent(ChunkSize);
        try
        {
            foreach (var r in regions)
            {
                for (long off = 0; off < r.Size; off += ChunkSize)
                {
                    ct.ThrowIfCancellationRequested();
                    int len = (int)Math.Min(ChunkSize, r.Size - off);
                    var span = buf.AsSpan(0, len);
                    int n = _mem.Read(r.Base + (ulong)off, span);
                    if (n < len) span[Math.Max(n, 0)..].Clear();
                    file.Write(span);
                    done += len;
                    Volatile.Write(ref _progress, (double)done / total);
                }
                _snapRegions.Add(r);
            }
            file.Flush();
        }
        catch
        {
            file.Dispose();
            _snapRegions.Clear();
            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buf);
        }
        _snap = file;
        _snapState = state;
        LastScannedBytes = done;
    }

    // ------------------------------------------------------------------
    // Amostra 2: bytes que mudaram viram candidatos
    // ------------------------------------------------------------------

    private void Diff(int state, CancellationToken ct)
    {
        var file = _snap!;
        file.Position = 0;
        long total = Math.Max(1, _snapRegions.Sum(r => r.Size)), done = 0;
        var a = ArrayPool<byte>.Shared.Rent(ChunkSize);
        var b = ArrayPool<byte>.Shared.Rent(ChunkSize);
        _count = 0;
        CandidateLimitHit = false;
        EnsureCapacity(1 << 16);
        try
        {
            foreach (var r in _snapRegions)
            {
                for (long off = 0; off < r.Size; off += ChunkSize)
                {
                    ct.ThrowIfCancellationRequested();
                    int len = (int)Math.Min(ChunkSize, r.Size - off);
                    file.ReadExactly(a, 0, len);
                    done += len;
                    Volatile.Write(ref _progress, (double)done / total);
                    ulong chunkAddr = r.Base + (ulong)off;
                    int n = Math.Max(0, _mem.Read(chunkAddr, b.AsSpan(0, len)));
                    if (n >= len)
                    {
                        Compare(a.AsSpan(0, len), b.AsSpan(0, len), chunkAddr, r.IsStatic, state);
                        continue;
                    }
                    // Parte do bloco foi liberada/mudou de proteção: aproveita página por página o que ainda dá para ler.
                    for (int pg = 0; pg < len; pg += PageSize)
                    {
                        int plen = Math.Min(PageSize, len - pg);
                        if (pg + plen > n && _mem.Read(chunkAddr + (ulong)pg, b.AsSpan(pg, plen)) < plen) { PartialChunks++; continue; }
                        Compare(a.AsSpan(pg, plen), b.AsSpan(pg, plen), chunkAddr + (ulong)pg, r.IsStatic, state);
                    }
                }
            }
        }
        catch
        {
            _count = 0;
            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(a);
            ArrayPool<byte>.Shared.Return(b);
        }
        _hasCandidates = true;
        LastScannedBytes = done;
        file.Dispose();
        _snap = null;
    }

    private void Compare(ReadOnlySpan<byte> before, ReadOnlySpan<byte> now, ulong baseAddr, bool isStatic, int state)
    {
        int s0 = _snapState;
        int i = 0, len = before.Length;
        for (; i + 64 <= len; i += 64)
        {
            if (before.Slice(i, 64).SequenceEqual(now.Slice(i, 64))) continue;
            for (int j = i; j < i + 64; j++)
                if (before[j] != now[j]) Add(baseAddr + (ulong)j, isStatic, s0, before[j], state, now[j]);
        }
        for (; i < len; i++)
            if (before[i] != now[i]) Add(baseAddr + (ulong)i, isStatic, s0, before[i], state, now[i]);
    }

    private void Add(ulong address, bool isStatic, int s0, byte v0, int s1, byte v1)
    {
        if (_count >= MaxCandidates) { CandidateLimitHit = true; return; }
        EnsureCapacity(_count + 1);
        _addr[_count] = address;
        int k = _count * 3;
        _val[k] = _val[k + 1] = _val[k + 2] = 0;
        _val[k + s0] = v0;
        _val[k + s1] = v1;
        _info[_count] = (byte)((1 << s0) | (1 << s1) | (isStatic ? StaticFlag : 0));
        _count++;
    }

    private void EnsureCapacity(int n)
    {
        if (_addr.Length >= n) return;
        int cap = (int)Math.Min(MaxCandidates, Math.Max(n, Math.Max(1024L, _addr.Length * 2L)));
        Array.Resize(ref _addr, cap);
        Array.Resize(ref _val, cap * 3);
        Array.Resize(ref _info, cap);
    }

    // ------------------------------------------------------------------
    // Amostras seguintes: descarta quem não bate com o estado informado
    // ------------------------------------------------------------------

    private void Filter(int state, CancellationToken ct)
    {
        var page = new byte[PageSize];
        ulong curPage = ulong.MaxValue;
        bool pageOk = false;
        int w = 0;
        for (int i = 0; i < _count; i++)
        {
            if ((i & 0xFFFF) == 0)
            {
                ct.ThrowIfCancellationRequested();
                Volatile.Write(ref _progress, (double)i / _count);
            }
            ulong a = _addr[i];
            ulong p = a & ~(ulong)(PageSize - 1);
            if (p != curPage)
            {
                curPage = p;
                pageOk = _mem.Read(p, page) == PageSize;
            }
            if (!pageOk) continue;
            byte v = page[(int)(a - p)];
            int k = i * 3;
            byte info = _info[i];
            if ((info & (1 << state)) != 0)
            {
                if (_val[k + state] != v) continue;
            }
            else
            {
                // "A pé" precisa ser diferente de veículo e de aeronave (veículo e aeronave podem ser iguais).
                if (state == OnFoot)
                {
                    if (((info & 2) != 0 && _val[k + 1] == v) || ((info & 4) != 0 && _val[k + 2] == v)) continue;
                }
                else if ((info & 1) != 0 && _val[k] == v) continue;
                _val[k + state] = v;
                info |= (byte)(1 << state);
            }
            if (w != i)
            {
                _addr[w] = a;
                int kw = w * 3;
                _val[kw] = _val[k];
                _val[kw + 1] = _val[k + 1];
                _val[kw + 2] = _val[k + 2];
            }
            _info[w] = info;
            w++;
        }
        _count = w;
    }

    // ------------------------------------------------------------------
    // Resultado
    // ------------------------------------------------------------------

    private int Score(int i)
    {
        byte info = _info[i];
        int k = i * 3;
        bool k0 = (info & 1) != 0, k1 = (info & 2) != 0, k2 = (info & 4) != 0;
        int v0 = _val[k], v1 = _val[k + 1], v2 = _val[k + 2];
        int veh = k1 ? v1 : k2 ? v2 : -1;
        int s = (info & StaticFlag) != 0 ? 1000 : 0;
        if (k0 && veh >= 0)
        {
            if (v0 == 0 && veh == 1) s += 200;
            else if (v0 <= 1 && veh <= 1) s += 150;
            else if (v0 < 16 && veh < 16) s += 50;
        }
        if (k1 && k2) s += v1 == v2 ? 30 : 20; // consistente nos dois tipos de veículo
        return s;
    }

    private DetectionCandidate CandidateAt(int i)
    {
        byte info = _info[i];
        int k = i * 3;
        bool isStatic = (info & StaticFlag) != 0;
        ulong a = _addr[i];
        return new DetectionCandidate(a, isStatic, isStatic && _mem.StaticBase != 0 ? a - _mem.StaticBase : 0,
            (info & 1) != 0 ? _val[k] : -1,
            (info & 2) != 0 ? _val[k + 1] : -1,
            (info & 4) != 0 ? _val[k + 2] : -1);
    }

    /// <summary>Os melhores candidatos (estáticos e com valores 0/1 primeiro).</summary>
    public List<DetectionCandidate> Best(int max)
    {
        var top = new List<(int score, int index)>(max + 1);
        if (!_hasCandidates || max <= 0) return [];
        for (int i = 0; i < _count; i++)
        {
            int s = Score(i);
            if (top.Count == max && s <= top[^1].score) continue;
            int pos = top.Count;
            while (pos > 0 && top[pos - 1].score < s) pos--;
            top.Insert(pos, (s, i));
            if (top.Count > max) top.RemoveAt(top.Count - 1);
        }
        return top.Select(t => CandidateAt(t.index)).ToList();
    }

    public bool Contains(ulong address)
    {
        for (int i = 0; i < _count; i++) if (_addr[i] == address) return true;
        return false;
    }

    /// <summary>Valor atual de um byte (-1 se não der para ler).</summary>
    public int ReadByte(ulong address)
    {
        Span<byte> b = stackalloc byte[1];
        return _mem.Read(address, b) == 1 ? b[0] : -1;
    }

    public void Dispose()
    {
        _snap?.Dispose();
        _snap = null;
    }
}

/// <summary>Byte da memória do jogo escolhido na calibração (salvo nas configurações).</summary>
public sealed class DetectionConfig
{
    public bool Enabled { get; set; } = true;
    /// <summary>Executável do jogo (ex.: GTA6.exe).</summary>
    public string ProcessName { get; set; } = "";
    /// <summary>true = executável + offset (vale depois de reabrir o jogo); false = endereço absoluto (só nesta execução).</summary>
    public bool IsStatic { get; set; }
    public ulong Offset { get; set; }
    public ulong Address { get; set; }
    /// <summary>Processo da calibração (endereço absoluto só vale para ele).</summary>
    public int ProcessId { get; set; }
    public long ProcessStartUtcTicks { get; set; }
    public int OnFoot { get; set; } = -1;
    public int Vehicle { get; set; } = -1;
    public int Aircraft { get; set; } = -1;

    public bool AircraftDistinct => Aircraft >= 0 && Aircraft != Vehicle && Aircraft != OnFoot;

    /// <summary>Estado (0 a pé, 1 veículo, 2 aeronave) para um valor lido, ou -1 se desconhecido.</summary>
    public int StateOf(int value)
    {
        if (value < 0) return -1;
        if (value == OnFoot) return StateScanner.OnFoot;
        if (AircraftDistinct && value == Aircraft) return StateScanner.Aircraft;
        if (value == Vehicle || value == Aircraft) return StateScanner.Vehicle;
        return -1;
    }

    public string Describe()
    {
        string where = IsStatic ? $"{ProcessName}+0x{Offset:X}" : $"0x{Address:X} (temporário)";
        string vals = $"a pé = {OnFoot}, veículo = {Vehicle}" + (Aircraft >= 0 ? $", aeronave = {Aircraft}" : "");
        return $"{where} · {vals}";
    }

    public static DetectionConfig FromCandidate(DetectionCandidate c, string processName, int pid, long startTicks) => new()
    {
        Enabled = true,
        ProcessName = processName,
        IsStatic = c.IsStatic,
        Offset = c.Offset,
        Address = c.Address,
        ProcessId = pid,
        ProcessStartUtcTicks = startTicks,
        OnFoot = c.OnFoot,
        Vehicle = c.Vehicle >= 0 ? c.Vehicle : c.Aircraft,
        Aircraft = c.Aircraft,
    };
}
