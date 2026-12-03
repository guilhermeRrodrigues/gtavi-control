namespace GtaviControl.Core;

/// <summary>
/// Códigos de entrada unificados. 0x00–0xFF = Virtual-Key do Windows (já normalizado:
/// LShift/RShift, LCtrl/RCtrl, LAlt/RAlt e Numpad distintos das setas).
/// 0x101+ = botões e roda do mouse.
/// </summary>
public static class InputKeys
{
    public const int Count = 0x110;

    public const int MouseLeft = 0x101;
    public const int MouseRight = 0x102;
    public const int MouseMiddle = 0x103;
    public const int MouseX1 = 0x104;
    public const int MouseX2 = 0x105;
    public const int WheelUp = 0x106;
    public const int WheelDown = 0x107;

    // Virtual-Keys usados com frequência
    public const int Backspace = 0x08, Tab = 0x09, Clear = 0x0C, Enter = 0x0D, Pause = 0x13, CapsLock = 0x14, Escape = 0x1B, Space = 0x20;
    public const int PageUp = 0x21, PageDown = 0x22, End = 0x23, Home = 0x24, Left = 0x25, Up = 0x26, Right = 0x27, Down = 0x28;
    public const int Insert = 0x2D, Delete = 0x2E;
    public const int Numpad0 = 0x60, Decimal = 0x6E;
    public const int F1 = 0x70;
    public const int LShift = 0xA0, RShift = 0xA1, LCtrl = 0xA2, RCtrl = 0xA3, LAlt = 0xA4, RAlt = 0xA5;
    public const int GenericShift = 0x10, GenericCtrl = 0x11, GenericAlt = 0x12;

    private static readonly string?[] Names = new string?[Count];
    private static readonly Dictionary<string, int> ByName = new(StringComparer.OrdinalIgnoreCase);

    static InputKeys()
    {
        void Add(int code, string name, params string[] aliases)
        {
            Names[code] ??= name;
            ByName[name] = code;
            foreach (var a in aliases) ByName[a] = code;
        }

        for (int c = 'A'; c <= 'Z'; c++) Add(c, ((char)c).ToString());
        for (int d = 0; d <= 9; d++) Add('0' + d, d.ToString(), "D" + d);
        for (int f = 1; f <= 24; f++) Add(F1 + f - 1, "F" + f);
        for (int n = 0; n <= 9; n++) Add(Numpad0 + n, "Numpad" + n, "Num" + n);

        Add(Backspace, "Backspace");
        Add(Tab, "Tab");
        Add(Enter, "Enter", "Return");
        Add(Pause, "Pause");
        Add(CapsLock, "CapsLock", "Caps");
        Add(Escape, "Escape", "Esc");
        Add(Space, "Space", "Espaco", "Espaço");
        Add(PageUp, "PageUp");
        Add(PageDown, "PageDown");
        Add(End, "End");
        Add(Home, "Home");
        Add(Left, "Left", "SetaEsquerda");
        Add(Up, "Up", "SetaCima");
        Add(Right, "Right", "SetaDireita");
        Add(Down, "Down", "SetaBaixo");
        Add(Insert, "Insert");
        Add(Delete, "Delete", "Del");
        Add(0x6A, "NumpadMultiply");
        Add(0x6B, "NumpadAdd");
        Add(0x6D, "NumpadSubtract");
        Add(Decimal, "NumpadDecimal");
        Add(0x6F, "NumpadDivide");
        Add(LShift, "LShift", "Shift", "LeftShift");
        Add(RShift, "RShift", "RightShift");
        Add(LCtrl, "LCtrl", "Ctrl", "LeftCtrl", "LControl");
        Add(RCtrl, "RCtrl", "RightCtrl", "RControl");
        Add(LAlt, "LAlt", "Alt", "LeftAlt");
        Add(RAlt, "RAlt", "RightAlt", "AltGr");
        Add(0xBA, "Oem1", "Semicolon", "Cedilha");
        Add(0xBB, "OemPlus", "Equals");
        Add(0xBC, "OemComma", "Comma");
        Add(0xBD, "OemMinus", "Minus");
        Add(0xBE, "OemPeriod", "Period");
        Add(0xBF, "Oem2", "Slash");
        Add(0xC0, "Oem3", "Grave", "Backtick", "Tilde");
        Add(0xC1, "AbntC1");
        Add(0xC2, "AbntC2");
        Add(0xDB, "Oem4", "LBracket");
        Add(0xDC, "Oem5", "Backslash");
        Add(0xDD, "Oem6", "RBracket");
        Add(0xDE, "Oem7", "Quote", "Apostrophe");
        Add(0xE2, "Oem102");

        Add(MouseLeft, "MouseLeft", "Mouse1", "LMB");
        Add(MouseRight, "MouseRight", "Mouse2", "RMB");
        Add(MouseMiddle, "MouseMiddle", "Mouse3", "MMB");
        Add(MouseX1, "MouseX1", "Mouse4");
        Add(MouseX2, "MouseX2", "Mouse5");
        Add(WheelUp, "WheelUp", "RodaCima");
        Add(WheelDown, "WheelDown", "RodaBaixo");
    }

    public static bool TryParse(string? name, out int code)
    {
        code = -1;
        if (string.IsNullOrWhiteSpace(name)) return false;
        name = name.Trim();
        if (ByName.TryGetValue(name, out code)) return true;
        // Aceita "VK_0x41" / "0x41" para teclas sem nome.
        var hex = name.StartsWith("VK_", StringComparison.OrdinalIgnoreCase) ? name[3..] : name;
        if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(hex.AsSpan(2), System.Globalization.NumberStyles.HexNumber, null, out code) &&
            code is > 0 and < Count)
            return true;
        code = -1;
        return false;
    }

    public static string NameOf(int code)
    {
        if ((uint)code >= Count) return "?";
        return Names[code] ?? $"0x{code:X2}";
    }

    public static bool IsMouse(int code) => code >= MouseLeft && code <= WheelDown;

    /// <summary>
    /// Normaliza um Virtual-Key vindo do Windows: separa Shift/Ctrl/Alt esquerdo e direito e
    /// converte as teclas do Numpad com NumLock desligado (sem flag E0) nos códigos Numpad.
    /// </summary>
    public static int Normalize(int vk, int makeCode, bool e0)
    {
        switch (vk)
        {
            case GenericShift: return makeCode == 0x36 ? RShift : LShift;
            case GenericCtrl: return e0 ? RCtrl : LCtrl;
            case GenericAlt: return e0 ? RAlt : LAlt;
        }
        if (!e0)
        {
            switch (vk)
            {
                case Insert: return Numpad0;
                case End: return Numpad0 + 1;
                case Down: return Numpad0 + 2;
                case PageDown: return Numpad0 + 3;
                case Left: return Numpad0 + 4;
                case Clear: return Numpad0 + 5;
                case Right: return Numpad0 + 6;
                case Home: return Numpad0 + 7;
                case Up: return Numpad0 + 8;
                case PageUp: return Numpad0 + 9;
                case Delete: return Decimal;
            }
        }
        return vk;
    }
}
