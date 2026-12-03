using GtaviControl.Core;

namespace GtaviControl.Core.Tests;

/// <summary>Memória falsa: regiões com bytes; o teste muda os bytes entre as amostras.</summary>
internal sealed class FakeMemory : IMemorySource
{
    public readonly List<(MemoryRegion Region, byte[] Data)> Regions = new();
    public ulong StaticBase { get; set; }
    public string StaticModule { get; set; } = "Jogo.exe";

    public byte[] AddRegion(ulong baseAddr, int size, bool isStatic, Random? fill = null)
    {
        var data = new byte[size];
        fill?.NextBytes(data);
        Regions.Add((new MemoryRegion(baseAddr, size, isStatic), data));
        return data;
    }

    public IReadOnlyList<MemoryRegion> GetRegions() => Regions.Select(r => r.Region).ToList();

    public int Read(ulong address, Span<byte> buffer)
    {
        foreach (var (r, d) in Regions)
        {
            if (address < r.Base || address >= r.Base + (ulong)r.Size) continue;
            int off = (int)(address - r.Base);
            int n = Math.Min(buffer.Length, d.Length - off);
            d.AsSpan(off, n).CopyTo(buffer);
            return n;
        }
        return 0;
    }

    public void Set(ulong address, byte value)
    {
        foreach (var (r, d) in Regions)
            if (address >= r.Base && address < r.Base + (ulong)r.Size) { d[address - r.Base] = value; return; }
        throw new ArgumentOutOfRangeException(nameof(address));
    }
}

public class StateScannerTests
{
    private const ulong ExeBase = 0x1_4000_0000;
    private const ulong HeapBase = 0x2_0000_0000;

    /// <summary>Simula um jogo: um byte de estado no heap e uma cópia no .exe, mais ruído mudando a cada amostra.</summary>
    private static (FakeMemory mem, ulong heapFlag, ulong staticFlag, Action<Random> noise) Game()
    {
        var rnd = new Random(42);
        var mem = new FakeMemory { StaticBase = ExeBase };
        var exe = mem.AddRegion(ExeBase + 0x1000, 64 * 1024, isStatic: true, rnd);
        var heap = mem.AddRegion(HeapBase, 1 << 20, isStatic: false, rnd);
        ulong heapFlag = HeapBase + 0x5_4321, staticFlag = ExeBase + 0x1000 + 0x2345;
        void Noise(Random r)
        {
            // Contadores/timers: 5 mil bytes aleatórios mudam a cada amostra.
            for (int i = 0; i < 5000; i++) heap[r.Next(heap.Length)] = (byte)r.Next(256);
            for (int i = 0; i < 50; i++) exe[r.Next(exe.Length)] = (byte)r.Next(256);
        }
        return (mem, heapFlag, staticFlag, Noise);
    }

    private static void SetState(FakeMemory mem, ulong a, ulong b, int state)
    {
        mem.Set(a, state == StateScanner.OnFoot ? (byte)0 : (byte)1);
        mem.Set(b, state == StateScanner.OnFoot ? (byte)0 : (byte)1);
    }

    [Fact]
    public void FindsStateByte_AndPrefersStatic()
    {
        var (mem, heapFlag, staticFlag, noise) = Game();
        var rnd = new Random(7);
        using var sc = new StateScanner(mem);
        int[] seq = [0, 1, 0, 1, 0, 1];
        foreach (int st in seq)
        {
            SetState(mem, heapFlag, staticFlag, st);
            noise(rnd);
            sc.Sample(st);
        }

        Assert.True(sc.IsReady);
        Assert.True(sc.Contains(heapFlag));
        Assert.True(sc.Contains(staticFlag));
        Assert.InRange(sc.CandidateCount, 2, 20);

        var best = sc.Best(5);
        Assert.Equal(staticFlag, best[0].Address);
        Assert.True(best[0].IsStatic);
        Assert.Equal(0x1000UL + 0x2345, best[0].Offset);
        Assert.Equal(0, best[0].OnFoot);
        Assert.Equal(1, best[0].Vehicle);
        Assert.Equal(-1, best[0].Aircraft);
    }

    [Fact]
    public void FirstSample_OnlySnapshots_SameSideRetakes()
    {
        var (mem, heapFlag, staticFlag, _) = Game();
        using var sc = new StateScanner(mem);
        SetState(mem, heapFlag, staticFlag, 0);
        sc.Sample(StateScanner.OnFoot);
        Assert.False(sc.HasCandidates);
        Assert.Equal(-1, sc.CandidateCount);

        sc.Sample(StateScanner.OnFoot); // mesmo estado: refaz a cópia
        Assert.False(sc.HasCandidates);
        Assert.Equal(1, sc.SampleCount);

        SetState(mem, heapFlag, staticFlag, 1);
        sc.Sample(StateScanner.Vehicle);
        Assert.True(sc.HasCandidates);
        Assert.Equal(2, sc.CandidateCount); // só os dois bytes mudaram (sem ruído)
    }

    [Fact]
    public void WrongSample_DropsCandidate()
    {
        var (mem, heapFlag, staticFlag, _) = Game();
        using var sc = new StateScanner(mem);
        SetState(mem, heapFlag, staticFlag, 0); sc.Sample(0);
        SetState(mem, heapFlag, staticFlag, 1); sc.Sample(1);
        // O usuário diz "a pé" mas continua no carro: o byte vale 1 ≠ 0 registrado → descartado.
        sc.Sample(StateScanner.OnFoot);
        Assert.Equal(0, sc.CandidateCount);
    }

    [Fact]
    public void ThreeStates_AircraftDistinct()
    {
        var mem = new FakeMemory { StaticBase = ExeBase };
        mem.AddRegion(ExeBase, 8192, isStatic: true);
        ulong flag = ExeBase + 100, inVehicle = ExeBase + 200;
        using var sc = new StateScanner(mem);
        void Go(int st, byte f, byte v) { mem.Set(flag, f); mem.Set(inVehicle, v); sc.Sample(st); }

        Go(StateScanner.OnFoot, 0, 0);
        Go(StateScanner.Vehicle, 1, 1);
        Go(StateScanner.OnFoot, 0, 0);
        Go(StateScanner.Aircraft, 2, 1); // tipo de veículo: 2 = aeronave; "inVehicle" = 1 nos dois
        Go(StateScanner.OnFoot, 0, 0);

        Assert.True(sc.Contains(flag));
        Assert.True(sc.Contains(inVehicle));
        var c = sc.Best(10).Single(x => x.Address == flag);
        Assert.Equal((0, 1, 2), (c.OnFoot, c.Vehicle, c.Aircraft));

        var cfg = DetectionConfig.FromCandidate(c, "Jogo.exe", 1, 0);
        Assert.True(cfg.AircraftDistinct);
        Assert.Equal(StateScanner.OnFoot, cfg.StateOf(0));
        Assert.Equal(StateScanner.Vehicle, cfg.StateOf(1));
        Assert.Equal(StateScanner.Aircraft, cfg.StateOf(2));
        Assert.Equal(-1, cfg.StateOf(7));

        var v = sc.Best(10).Single(x => x.Address == inVehicle);
        var cfg2 = DetectionConfig.FromCandidate(v, "Jogo.exe", 1, 0);
        Assert.False(cfg2.AircraftDistinct);
        Assert.Equal(StateScanner.Vehicle, cfg2.StateOf(1)); // aeronave = veículo nesse byte
    }

    [Fact]
    public void FreedMemory_DropsCandidates()
    {
        var (mem, heapFlag, staticFlag, _) = Game();
        using var sc = new StateScanner(mem);
        SetState(mem, heapFlag, staticFlag, 0); sc.Sample(0);
        SetState(mem, heapFlag, staticFlag, 1); sc.Sample(1);
        mem.Regions.RemoveAll(r => !r.Region.IsStatic); // heap liberado
        SetState(mem, staticFlag, staticFlag, 0);
        sc.Sample(0);
        Assert.Equal(1, sc.CandidateCount);
        Assert.True(sc.Contains(staticFlag));
    }

    [Fact]
    public void Config_MapsValues()
    {
        var cfg = new DetectionConfig { OnFoot = 0, Vehicle = 1 };
        Assert.Equal(0, cfg.StateOf(0));
        Assert.Equal(1, cfg.StateOf(1));
        Assert.Equal(-1, cfg.StateOf(5));
        Assert.Equal(-1, cfg.StateOf(-1));
        Assert.False(cfg.AircraftDistinct);
    }

    [Fact]
    public void Transitions_FromContext_SuppressedByDetection()
    {
        var profile = CompiledProfile.Compile(ProfileSerializer.LoadDefault());
        var e = new MapperEngine(profile, new NullPadSink());
        Assert.True(InputKeys.TryParse("F", out int f));
        Assert.True(InputKeys.TryParse("F8", out int f8));
        string Ctx() => profile.Contexts[e.ContextIndex].Id;

        e.AutoTransitionsSuppressed = true;
        e.KeyDown(f, Ms(1000)); e.KeyUp(f, Ms(1100));
        Assert.Equal("onFoot", Ctx()); // F não troca mais

        e.KeyDown(f8, Ms(3000)); e.KeyUp(f8, Ms(3100));
        Assert.Equal("vehicle", Ctx()); // manual continua valendo

        e.AutoTransitionsSuppressed = false;
        e.KeyDown(f, Ms(6000)); e.KeyUp(f, Ms(6100));
        Assert.Equal("onFoot", Ctx()); // sem detecção, F volta a valer
    }

    private static long Ms(double ms) => (long)(ms * System.Diagnostics.Stopwatch.Frequency / 1000.0);
}
