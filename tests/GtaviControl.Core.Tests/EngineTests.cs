using System.Diagnostics;
using GtaviControl.Core;

namespace GtaviControl.Core.Tests;

internal sealed class RecordingSink : IPadSink
{
    public readonly List<PadState> States = new();
    public bool Record = true;
    public int Count;
    public PadState Last;
    public void Submit(in PadState state)
    {
        Count++;
        Last = state;
        if (Record) States.Add(state);
    }
}

public class EngineTests
{
    private static long Ms(double ms) => (long)(ms * Stopwatch.Frequency / 1000.0);
    private static int K(string name) { Assert.True(InputKeys.TryParse(name, out var k), name); return k; }

    private static (MapperEngine engine, RecordingSink sink, CompiledProfile profile) Create()
    {
        var profile = CompiledProfile.Compile(ProfileSerializer.LoadDefault());
        var sink = new RecordingSink();
        return (new MapperEngine(profile, sink), sink, profile);
    }

    [Fact]
    public void DefaultProfileCompilesWithThreeContexts()
    {
        var p = CompiledProfile.Compile(ProfileSerializer.LoadDefault());
        Assert.Equal(new[] { "onFoot", "vehicle", "aircraft" }, p.Contexts.Select(c => c.Id));
        Assert.Equal(K("F12"), p.ToggleKey);
        Assert.Equal(4, p.Macros.Length);
    }

    [Fact]
    public void DefaultProfileRoundTripsThroughJson()
    {
        var dto = ProfileSerializer.LoadDefault();
        var json = ProfileSerializer.Serialize(dto);
        var again = CompiledProfile.Compile(ProfileSerializer.Deserialize(json));
        Assert.Equal(3, again.Contexts.Length);
    }

    [Fact]
    public void ButtonIsPassedThroughImmediatelyOnPressAndRelease()
    {
        var (e, sink, _) = Create();
        long t = Ms(1000);
        e.KeyDown(K("Space"), t);
        Assert.Equal(1, sink.Count);
        Assert.Equal(PadButtons.A, sink.Last.Buttons);
        e.KeyUp(K("Space"), t + Ms(5));
        Assert.Equal(2, sink.Count);
        Assert.Equal(PadButtons.None, sink.Last.Buttons);
    }

    [Fact]
    public void KeyboardAutoRepeatIsIgnored()
    {
        var (e, sink, _) = Create();
        e.KeyDown(K("Space"), Ms(1));
        e.KeyDown(K("Space"), Ms(2));
        e.KeyDown(K("Space"), Ms(3));
        Assert.Equal(1, sink.Count);
    }

    [Fact]
    public void DiagonalMovementIsNormalized()
    {
        var (e, sink, _) = Create();
        e.KeyDown(K("W"), Ms(1));
        e.KeyDown(K("D"), Ms(2));
        var s = sink.Last;
        Assert.InRange(s.LeftX, 23000, 23300);
        Assert.InRange(s.LeftY, 23000, 23300);
        e.KeyUp(K("D"), Ms(3));
        Assert.Equal(0, sink.Last.LeftX);
        Assert.Equal(short.MaxValue, sink.Last.LeftY);
    }

    [Fact]
    public void WalkModifierScalesLeftStick()
    {
        var (e, sink, _) = Create();
        e.KeyDown(K("LAlt"), Ms(1));
        e.KeyDown(K("W"), Ms(2));
        Assert.InRange(sink.Last.LeftY, (short)(0.39 * 32767), (short)(0.41 * 32767));
    }

    [Fact]
    public void OppositeDirectionsCancel()
    {
        var (e, sink, _) = Create();
        e.KeyDown(K("A"), Ms(1));
        e.KeyDown(K("D"), Ms(2));
        Assert.Equal(0, sink.Last.LeftX);
    }

    [Fact]
    public void FocusChordPressesBothThumbs()
    {
        var (e, sink, _) = Create();
        e.KeyDown(K("CapsLock"), Ms(1));
        Assert.Equal(PadButtons.LeftThumb | PadButtons.RightThumb, sink.Last.Buttons);
    }

    [Fact]
    public void MouseButtonsDriveTriggers()
    {
        var (e, sink, _) = Create();
        e.KeyDown(InputKeys.MouseRight, Ms(1));
        e.KeyDown(InputKeys.MouseLeft, Ms(2));
        Assert.Equal(255, sink.Last.LeftTrigger);
        Assert.Equal(255, sink.Last.RightTrigger);
    }

    [Fact]
    public void NativeCombosComposeWithoutMacros()
    {
        // Rolamento = segurar LT + direção + A
        var (e, sink, _) = Create();
        e.KeyDown(InputKeys.MouseRight, Ms(1));
        e.KeyDown(K("A"), Ms(2));
        e.KeyDown(K("Space"), Ms(3));
        Assert.Equal(255, sink.Last.LeftTrigger);
        Assert.True(sink.Last.LeftX < -30000);
        Assert.Equal(PadButtons.A, sink.Last.Buttons);
    }

    [Fact]
    public void WheelZoomOnlyWhileAiming()
    {
        var (e, sink, _) = Create();
        e.Wheel(120, Ms(1));
        Assert.Equal(PadButtons.None, sink.Last.Buttons);
        e.Tick(Ms(100)); // libera o pulso

        e.KeyDown(InputKeys.MouseRight, Ms(200));
        e.Wheel(120, Ms(201));
        Assert.Equal(PadButtons.DPadUp, sink.Last.Buttons);
        Assert.True(e.NeedsTick);
        e.Tick(Ms(220));
        Assert.Equal(PadButtons.DPadUp, sink.Last.Buttons);
        e.Tick(Ms(245)); // 40 ms depois
        Assert.Equal(PadButtons.None, sink.Last.Buttons);
    }

    [Fact]
    public void EnteringAndExitingVehicleSwitchesContext()
    {
        var (e, sink, p) = Create();
        int f = K("F");
        Assert.Equal("onFoot", p.Contexts[e.ContextIndex].Id);

        e.KeyDown(f, Ms(1000));
        Assert.Equal(PadButtons.Y, sink.Last.Buttons); // Y enviado na hora
        e.KeyUp(f, Ms(1100));
        Assert.Equal("vehicle", p.Contexts[e.ContextIndex].Id);

        // No veículo, W = acelerar (RT)
        e.KeyDown(K("W"), Ms(1200));
        Assert.Equal(255, sink.Last.RightTrigger);
        Assert.Equal(0, sink.Last.LeftY);
        e.KeyUp(K("W"), Ms(1300));

        // Sair (toque duplo em F = pular do carro): um só retorno para A pé
        e.KeyDown(f, Ms(5000)); e.KeyUp(f, Ms(5050));
        Assert.Equal("onFoot", p.Contexts[e.ContextIndex].Id);
        e.KeyDown(f, Ms(5150)); e.KeyUp(f, Ms(5200));
        Assert.Equal("onFoot", p.Contexts[e.ContextIndex].Id); // cooldown impede voltar para veículo
    }

    [Fact]
    public void ManualContextKeysWork()
    {
        var (e, _, p) = Create();
        e.KeyDown(K("F7"), Ms(1)); e.KeyUp(K("F7"), Ms(2));
        Assert.Equal("aircraft", p.Contexts[e.ContextIndex].Id);
        e.KeyDown(K("Grave"), Ms(3)); e.KeyUp(K("Grave"), Ms(4));
        Assert.Equal("onFoot", p.Contexts[e.ContextIndex].Id);
    }

    [Fact]
    public void HeldKeyIsReinterpretedAfterContextSwitch()
    {
        var (e, sink, _) = Create();
        e.KeyDown(K("W"), Ms(1));
        Assert.Equal(short.MaxValue, sink.Last.LeftY);
        e.KeyDown(K("F8"), Ms(2)); // força Veículo
        e.KeyDown(K("A"), Ms(3));
        Assert.Equal(255, sink.Last.RightTrigger);
        Assert.Equal(0, sink.Last.LeftY);
    }

    [Fact]
    public void SwitchCharacterMacroFollowsTimings()
    {
        var (e, sink, _) = Create();
        long t0 = Ms(1000);
        e.KeyDown(K("F2"), t0);
        Assert.Equal(PadButtons.DPadRight, sink.Last.Buttons);
        e.KeyUp(K("F2"), t0 + Ms(30)); // macro continua sozinha
        e.Tick(t0 + Ms(399));
        Assert.Equal(PadButtons.DPadRight, sink.Last.Buttons);
        e.Tick(t0 + Ms(401));
        Assert.Equal(PadButtons.DPadRight | PadButtons.RightShoulder, sink.Last.Buttons);
        e.Tick(t0 + Ms(560));
        Assert.Equal(PadButtons.DPadRight, sink.Last.Buttons);
        e.Tick(t0 + Ms(700));
        Assert.Equal(PadButtons.None, sink.Last.Buttons);
        Assert.False(e.NeedsTick);
    }

    [Fact]
    public void ToggleKeyNeutralizesAndRestores()
    {
        var (e, sink, _) = Create();
        e.KeyDown(K("W"), Ms(1));
        Assert.Equal(short.MaxValue, sink.Last.LeftY);
        e.KeyDown(K("F12"), Ms(2));
        Assert.Equal(default, sink.Last);
        Assert.False(e.Effective);
        e.KeyDown(K("Space"), Ms(3));
        Assert.Equal(default, sink.Last);
        e.KeyUp(K("F12"), Ms(4));
        e.KeyDown(K("F12"), Ms(5));
        Assert.True(e.Effective);
        Assert.Equal(PadButtons.A, sink.Last.Buttons); // estado real das teclas seguradas
        Assert.Equal(short.MaxValue, sink.Last.LeftY);
    }

    [Fact]
    public void InactiveWhenGameNotFocused()
    {
        var (e, sink, _) = Create();
        e.SetActive(false, Ms(1));
        e.KeyDown(K("Space"), Ms(2));
        Assert.Equal(PadButtons.None, sink.Last.Buttons);
        e.SetActive(true, Ms(3));
        Assert.Equal(PadButtons.A, sink.Last.Buttons);
    }

    [Fact]
    public void MouseMovementProducesImmediateRightStickAndDrains()
    {
        var (e, sink, _) = Create();
        e.MouseMove(5, 0, Ms(100));
        Assert.True(sink.Last.RightX > 0.22 * 32767 - 10, $"RX={sink.Last.RightX}");
        Assert.Equal(0, sink.Last.RightY);
        Assert.True(e.NeedsTick);
        e.Tick(Ms(107)); // janela de 6 ms expirou
        Assert.Equal(0, sink.Last.RightX);
        Assert.False(e.NeedsTick);
    }

    [Fact]
    public void MouseDownMovesStickDown()
    {
        var (e, sink, _) = Create();
        e.MouseMove(0, 10, Ms(100));
        Assert.True(sink.Last.RightY < 0);
    }

    [Fact]
    public void DeferredMouseIsFlushedOnce()
    {
        var (e, sink, _) = Create();
        e.MouseMove(1, 0, Ms(100), defer: true);
        e.MouseMove(1, 0, Ms(100), defer: true);
        e.MouseMove(1, 0, Ms(100), defer: true);
        Assert.Equal(0, sink.Count);
        e.Flush(Ms(100));
        Assert.Equal(1, sink.Count);
    }

    [Fact]
    public void WeaponWheelUsesRadialMouse()
    {
        var (e, sink, _) = Create();
        e.KeyDown(K("Tab"), Ms(1));
        Assert.Equal(PadButtons.LeftShoulder, sink.Last.Buttons);
        e.MouseMove(0, -200, Ms(2)); // para cima
        Assert.Equal(0, sink.Last.RightX);
        Assert.Equal(short.MaxValue, sink.Last.RightY);
        e.Tick(Ms(100)); // radial não drena com o tempo
        Assert.Equal(short.MaxValue, sink.Last.RightY);
        e.KeyUp(K("Tab"), Ms(150));
        Assert.Equal(0, sink.Last.RightY);
    }

    [Fact]
    public void ProfileHotSwapKeepsContext()
    {
        var (e, _, p) = Create();
        e.KeyDown(K("F8"), Ms(1));
        var p2 = CompiledProfile.Compile(ProfileSerializer.LoadDefault());
        e.RequestProfile(p2);
        e.ProcessRequests(Ms(2));
        Assert.Same(p2, e.Profile);
        Assert.Equal("vehicle", p2.Contexts[e.ContextIndex].Id);
    }

    [Fact]
    public void InvalidProfileReportsAllErrors()
    {
        var dto = ProfileSerializer.LoadDefault();
        dto.Contexts[0].Bindings.Add(new BindingDto { Key = "TeclaQueNaoExiste", Type = "button", Buttons = "A" });
        dto.Contexts[0].Bindings.Add(new BindingDto { Key = "W", Type = "button", Buttons = "Zzz" });
        var ex = Assert.Throws<ProfileException>(() => CompiledProfile.Compile(dto));
        Assert.Equal(2, ex.Errors.Count);
    }

    [Fact]
    public void HotPathDoesNotAllocate()
    {
        var (e, sink, _) = Create();
        sink.Record = false;
        int w = K("W"), space = K("Space"), caps = K("CapsLock");
        long t = Ms(10);
        void Burst()
        {
            for (int i = 0; i < 2000; i++)
            {
                t += Ms(0.5);
                e.KeyDown(w, t);
                e.MouseMove(3, -2, t);
                e.KeyDown(space, t);
                e.KeyDown(caps, t);
                e.Tick(t);
                e.KeyUp(caps, t);
                e.KeyUp(space, t);
                e.KeyUp(w, t);
            }
        }
        Burst(); // aquecimento (JIT)
        long before = GC.GetAllocatedBytesForCurrentThread();
        Burst();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void EvaluationIsFast()
    {
        var (e, sink, _) = Create();
        sink.Record = false;
        int w = K("W"), d = K("D");
        long t = Ms(10);
        for (int i = 0; i < 20_000; i++) { e.KeyDown(w, t); e.KeyUp(w, t); }

        const int N = 200_000;
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < N; i++)
        {
            t += 100;
            e.KeyDown(w, t);
            e.MouseMove(2, 1, t);
            e.KeyDown(d, t);
            e.KeyUp(d, t);
            e.KeyUp(w, t);
        }
        sw.Stop();
        double usPerEvent = sw.Elapsed.TotalMilliseconds * 1000 / (N * 5.0);
        Assert.True(usPerEvent < 5, $"{usPerEvent:F3} µs por evento");
    }
}

public class MouseProcessorTests
{
    private static long Ms(double ms) => (long)(ms * Stopwatch.Frequency / 1000.0);

    [Fact]
    public void ZeroWhenIdle()
    {
        var m = new MouseStickProcessor();
        Assert.Equal((0f, 0f), m.Compute(Ms(5)));
    }

    [Fact]
    public void SmallestMovementJumpsPastDeadzone()
    {
        var m = new MouseStickProcessor { Settings = new MouseSettings { AntiDeadzone = 0.25f } };
        m.Add(1, 0, Ms(10));
        var (x, _) = m.Compute(Ms(10));
        Assert.InRange(x, 0.25f, 0.30f);
    }

    [Fact]
    public void FastMovementSaturates()
    {
        var m = new MouseStickProcessor();
        for (int i = 0; i < 6; i++) m.Add(100, 0, Ms(10 + i));
        var (x, _) = m.Compute(Ms(15));
        Assert.Equal(1f, x, 3);
    }

    [Fact]
    public void FasterMouseGivesMoreDeflection()
    {
        var slow = new MouseStickProcessor();
        var fast = new MouseStickProcessor();
        for (int i = 0; i < 6; i++) { slow.Add(2, 0, Ms(10 + i)); fast.Add(8, 0, Ms(10 + i)); }
        Assert.True(fast.Compute(Ms(15)).X > slow.Compute(Ms(15)).X);
    }

    [Fact]
    public void InvertYFlipsVertical()
    {
        var m = new MouseStickProcessor { Settings = new MouseSettings { InvertY = true } };
        m.Add(0, 10, Ms(1));
        Assert.True(m.Compute(Ms(1)).Y > 0);
    }
}

public class LatencyHistogramTests
{
    [Fact]
    public void PercentilesAreComputed()
    {
        var h = new LatencyHistogram();
        long usTicks = Stopwatch.Frequency / 1_000_000;
        for (int i = 1; i <= 100; i++) h.RecordTicks(i * usTicks);
        Assert.InRange(h.Percentile(50), 49, 51);
        Assert.InRange(h.Percentile(99), 98, 100);
        Assert.Equal(100, h.Total);
    }
}
