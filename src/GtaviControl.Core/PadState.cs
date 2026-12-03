namespace GtaviControl.Core;

/// <summary>Botões do controle Xbox, com os mesmos bits do XInput (XINPUT_GAMEPAD_*).</summary>
[Flags]
public enum PadButtons : ushort
{
    None = 0,
    DPadUp = 0x0001,
    DPadDown = 0x0002,
    DPadLeft = 0x0004,
    DPadRight = 0x0008,
    Start = 0x0010,        // Menu
    Back = 0x0020,         // View
    LeftThumb = 0x0040,    // LS (clique)
    RightThumb = 0x0080,   // RS (clique)
    LeftShoulder = 0x0100, // LB
    RightShoulder = 0x0200,// RB
    Guide = 0x0400,
    A = 0x1000,
    B = 0x2000,
    X = 0x4000,
    Y = 0x8000,
}

/// <summary>Estado completo do controle virtual. Struct sem alocação.</summary>
public struct PadState : IEquatable<PadState>
{
    public PadButtons Buttons;
    public byte LeftTrigger;
    public byte RightTrigger;
    public short LeftX;
    public short LeftY;
    public short RightX;
    public short RightY;

    public readonly bool Equals(PadState o) =>
        Buttons == o.Buttons && LeftTrigger == o.LeftTrigger && RightTrigger == o.RightTrigger &&
        LeftX == o.LeftX && LeftY == o.LeftY && RightX == o.RightX && RightY == o.RightY;

    public override readonly bool Equals(object? obj) => obj is PadState p && Equals(p);
    public override readonly int GetHashCode() => HashCode.Combine(Buttons, LeftTrigger, RightTrigger, LeftX, LeftY, RightX, RightY);
    public static bool operator ==(PadState a, PadState b) => a.Equals(b);
    public static bool operator !=(PadState a, PadState b) => !a.Equals(b);

    public override readonly string ToString() =>
        $"[{Buttons}] LT={LeftTrigger} RT={RightTrigger} L=({LeftX},{LeftY}) R=({RightX},{RightY})";
}

/// <summary>Destino do estado do controle (ViGEm no Windows, fakes nos testes).</summary>
public interface IPadSink
{
    void Submit(in PadState state);
}

/// <summary>Sink que descarta tudo (usado quando o driver não está instalado).</summary>
public sealed class NullPadSink : IPadSink
{
    public void Submit(in PadState state) { }
}

public static class PadButtonNames
{
    private static readonly Dictionary<string, PadButtons> Map = new(StringComparer.OrdinalIgnoreCase)
    {
        ["A"] = PadButtons.A, ["B"] = PadButtons.B, ["X"] = PadButtons.X, ["Y"] = PadButtons.Y,
        ["LB"] = PadButtons.LeftShoulder, ["LeftShoulder"] = PadButtons.LeftShoulder,
        ["RB"] = PadButtons.RightShoulder, ["RightShoulder"] = PadButtons.RightShoulder,
        ["LS"] = PadButtons.LeftThumb, ["LeftThumb"] = PadButtons.LeftThumb, ["L3"] = PadButtons.LeftThumb,
        ["RS"] = PadButtons.RightThumb, ["RightThumb"] = PadButtons.RightThumb, ["R3"] = PadButtons.RightThumb,
        ["View"] = PadButtons.Back, ["Back"] = PadButtons.Back, ["Select"] = PadButtons.Back,
        ["Menu"] = PadButtons.Start, ["Start"] = PadButtons.Start,
        ["DPadUp"] = PadButtons.DPadUp, ["Up"] = PadButtons.DPadUp,
        ["DPadDown"] = PadButtons.DPadDown, ["Down"] = PadButtons.DPadDown,
        ["DPadLeft"] = PadButtons.DPadLeft, ["Left"] = PadButtons.DPadLeft,
        ["DPadRight"] = PadButtons.DPadRight, ["Right"] = PadButtons.DPadRight,
        ["Guide"] = PadButtons.Guide,
    };

    /// <summary>Converte "LB+X" em flags. Retorna false se algum nome for desconhecido.</summary>
    public static bool TryParse(string? text, out PadButtons buttons, out string? bad)
    {
        buttons = PadButtons.None;
        bad = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        foreach (var raw in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!Map.TryGetValue(raw, out var b)) { bad = raw; return false; }
            buttons |= b;
        }
        return true;
    }

    public static string Format(PadButtons b)
    {
        if (b == PadButtons.None) return "";
        var parts = new List<string>();
        foreach (PadButtons v in Enum.GetValues<PadButtons>())
        {
            if (v != PadButtons.None && (b & v) == v) parts.Add(Short(v));
        }
        return string.Join("+", parts);
    }

    public static string Short(PadButtons v) => v switch
    {
        PadButtons.LeftShoulder => "LB",
        PadButtons.RightShoulder => "RB",
        PadButtons.LeftThumb => "LS",
        PadButtons.RightThumb => "RS",
        PadButtons.Back => "View",
        PadButtons.Start => "Menu",
        _ => v.ToString(),
    };
}
