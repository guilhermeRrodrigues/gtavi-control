using System.Diagnostics;

namespace GtaviControl.Core;

/// <summary>
/// Histograma de latência em microssegundos (0–9999 µs, o resto vai para o último balde).
/// Record() não aloca e pode ser chamado na thread de entrada; leitura pela UI é aproximada.
/// </summary>
public sealed class LatencyHistogram
{
    private const int Buckets = 10_000;
    private readonly int[] _counts = new int[Buckets];
    private long _total;
    private long _maxUs;

    public long Total => Interlocked.Read(ref _total);
    public long MaxMicroseconds => Interlocked.Read(ref _maxUs);

    public void RecordTicks(long ticks)
    {
        long us = ticks * 1_000_000 / Stopwatch.Frequency;
        if (us < 0) us = 0;
        int b = us >= Buckets ? Buckets - 1 : (int)us;
        Interlocked.Increment(ref _counts[b]);
        Interlocked.Increment(ref _total);
        if (us > Interlocked.Read(ref _maxUs)) Interlocked.Exchange(ref _maxUs, us);
    }

    /// <summary>Percentil (0–100) em microssegundos.</summary>
    public int Percentile(double p)
    {
        long total = Total;
        if (total == 0) return 0;
        long target = (long)Math.Ceiling(total * p / 100.0);
        long acc = 0;
        for (int i = 0; i < Buckets; i++)
        {
            acc += Volatile.Read(ref _counts[i]);
            if (acc >= target) return i;
        }
        return Buckets - 1;
    }

    public void Reset()
    {
        Array.Clear(_counts);
        Interlocked.Exchange(ref _total, 0);
        Interlocked.Exchange(ref _maxUs, 0);
    }
}
