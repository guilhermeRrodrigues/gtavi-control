using System.Diagnostics;

namespace GtaviControl.Core;

/// <summary>
/// Converte movimento relativo do mouse em deflexão de analógico.
/// Mede a velocidade do mouse numa janela deslizante curta (padrão 6 ms): o primeiro
/// pacote já gera saída (sem esperar), e a saída volta a zero sozinha quando o mouse para.
/// Sem alocação: buffer circular pré-alocado.
/// </summary>
public sealed class MouseStickProcessor
{
    private struct Sample { public long T; public int Dx, Dy; }

    private readonly Sample[] _buf = new Sample[2048];
    private int _head, _count;
    private long _sumX, _sumY;
    private long _windowTicks;
    private float _windowMs;
    private MouseSettings _s = new();

    // Modo radial (roda de armas)
    private float _px, _py;

    public MouseStickProcessor() => Settings = new MouseSettings();

    public MouseSettings Settings
    {
        get => _s;
        set
        {
            _s = value ?? new MouseSettings();
            _windowMs = Math.Clamp(_s.WindowMs, 0.5f, 100f);
            _windowTicks = Math.Max(1, (long)(_windowMs * Stopwatch.Frequency / 1000.0));
        }
    }

    /// <summary>Há movimento dentro da janela (a saída ainda vai mudar com o tempo).</summary>
    public bool HasPending => _count > 0;

    public void Add(int dx, int dy, long now)
    {
        Expire(now);
        if (_count == _buf.Length)
        {
            ref var old = ref _buf[_head];
            _sumX -= old.Dx; _sumY -= old.Dy;
            _head = (_head + 1) % _buf.Length;
            _count--;
        }
        ref var s = ref _buf[(_head + _count) % _buf.Length];
        s.T = now; s.Dx = dx; s.Dy = dy;
        _count++;
        _sumX += dx; _sumY += dy;
    }

    public void Clear()
    {
        _head = 0; _count = 0; _sumX = 0; _sumY = 0;
    }

    private void Expire(long now)
    {
        while (_count > 0 && now - _buf[_head].T >= _windowTicks)
        {
            ref var old = ref _buf[_head];
            _sumX -= old.Dx; _sumY -= old.Dy;
            _head = (_head + 1) % _buf.Length;
            _count--;
        }
    }

    /// <summary>Deflexão atual (-1..1). Y positivo = analógico para cima.</summary>
    public (float X, float Y) Compute(long now)
    {
        Expire(now);
        if (_count == 0 || (_sumX == 0 && _sumY == 0)) return (0f, 0f);

        float full = Math.Max(0.01f, _s.FullScaleCountsPerMs);
        float vx = _sumX / _windowMs * _s.SensitivityX / full;
        float vy = _sumY / _windowMs * _s.SensitivityY / full;
        float m = MathF.Sqrt(vx * vx + vy * vy);
        if (m <= 0f) return (0f, 0f);

        float dz = Math.Clamp(_s.AntiDeadzone, 0f, 0.95f);
        float exp = Math.Clamp(_s.Exponent, 0.1f, 5f);
        float shaped = MathF.Min(m, 1f);
        if (exp != 1f) shaped = MathF.Pow(shaped, exp);
        float outM = dz + (1f - dz) * shaped;

        float x = vx / m * outM;
        float y = -vy / m * outM; // mouse para baixo (dy>0) = analógico para baixo
        if (_s.InvertY) y = -y;
        return (x, y);
    }

    // ---------------- Modo radial ----------------

    public void ResetRadial() { _px = 0; _py = 0; }

    public void AddRadial(int dx, int dy)
    {
        float k = Math.Clamp(_s.RadialSensitivity, 0.05f, 20f) / 150f;
        _px += dx * k;
        _py -= dy * k;
        float len = MathF.Sqrt(_px * _px + _py * _py);
        if (len > 1f) { _px /= len; _py /= len; }
    }

    /// <summary>Direção escolhida na roda (magnitude total) ou centro se o mouse quase não se moveu.</summary>
    public (float X, float Y) RadialOutput()
    {
        float len = MathF.Sqrt(_px * _px + _py * _py);
        if (len < 0.2f) return (0f, 0f);
        return (_px / len, _py / len);
    }
}
