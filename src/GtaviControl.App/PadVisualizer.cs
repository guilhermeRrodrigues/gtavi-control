using System.Globalization;
using System.Windows;
using System.Windows.Media;
using GtaviControl.Core;

namespace GtaviControl.App;

/// <summary>Desenha o estado do controle virtual (sticks, gatilhos e botões) em tempo real.</summary>
public sealed class PadVisualizer : FrameworkElement
{
    private PadState _state;

    private static readonly Brush Bg = Frozen(new SolidColorBrush(Color.FromRgb(0x1E, 0x22, 0x2B)));
    private static readonly Brush Off = Frozen(new SolidColorBrush(Color.FromRgb(0x33, 0x39, 0x46)));
    private static readonly Brush On = Frozen(new SolidColorBrush(Color.FromRgb(0xF5, 0x5D, 0x9C)));
    private static readonly Brush Text = Frozen(new SolidColorBrush(Color.FromRgb(0xE6, 0xE8, 0xEE)));
    private static readonly Brush Dim = Frozen(new SolidColorBrush(Color.FromRgb(0x8A, 0x92, 0xA6)));
    private static readonly Pen Ring = Frozen(new Pen(Frozen(new SolidColorBrush(Color.FromRgb(0x55, 0x5E, 0x72))), 2));
    private static readonly Typeface Face = new("Segoe UI");

    private static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }

    public void Update(PadState s)
    {
        if (s == _state) return;
        _state = s;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRoundedRectangle(Bg, null, new Rect(0, 0, w, h), 12, 12);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        // Gatilhos
        DrawTrigger(dc, new Rect(20, 14, 140, 14), _state.LeftTrigger, "LT", dpi);
        DrawTrigger(dc, new Rect(w - 160, 14, 140, 14), _state.RightTrigger, "RT", dpi);

        // Ombros
        DrawPill(dc, new Rect(20, 36, 140, 22), "LB", Has(PadButtons.LeftShoulder), dpi);
        DrawPill(dc, new Rect(w - 160, 36, 140, 22), "RB", Has(PadButtons.RightShoulder), dpi);

        // Sticks
        double r = Math.Min(55, (h - 100) / 2);
        var lc = new Point(90, 70 + r + 10);
        var rc = new Point(w - 90, 70 + r + 10);
        DrawStick(dc, lc, r, _state.LeftX, _state.LeftY, "LS", Has(PadButtons.LeftThumb), dpi);
        DrawStick(dc, rc, r, _state.RightX, _state.RightY, "RS", Has(PadButtons.RightThumb), dpi);

        // D-pad
        double cx = w / 2 - 70, cy = 70 + r + 10;
        DrawPill(dc, new Rect(cx - 15, cy - 45, 30, 26), "↑", Has(PadButtons.DPadUp), dpi);
        DrawPill(dc, new Rect(cx - 15, cy + 19, 30, 26), "↓", Has(PadButtons.DPadDown), dpi);
        DrawPill(dc, new Rect(cx - 47, cy - 13, 30, 26), "←", Has(PadButtons.DPadLeft), dpi);
        DrawPill(dc, new Rect(cx + 17, cy - 13, 30, 26), "→", Has(PadButtons.DPadRight), dpi);

        // Face buttons
        double fx = w / 2 + 70, fy = cy;
        DrawCircleButton(dc, new Point(fx, fy + 30), "A", Has(PadButtons.A), dpi);
        DrawCircleButton(dc, new Point(fx + 30, fy), "B", Has(PadButtons.B), dpi);
        DrawCircleButton(dc, new Point(fx - 30, fy), "X", Has(PadButtons.X), dpi);
        DrawCircleButton(dc, new Point(fx, fy - 30), "Y", Has(PadButtons.Y), dpi);

        // View / Menu
        DrawPill(dc, new Rect(w / 2 - 60, 36, 54, 22), "View", Has(PadButtons.Back), dpi);
        DrawPill(dc, new Rect(w / 2 + 6, 36, 54, 22), "Menu", Has(PadButtons.Start), dpi);
    }

    private bool Has(PadButtons b) => (_state.Buttons & b) != 0;

    private static void DrawTrigger(DrawingContext dc, Rect r, byte v, string label, double dpi)
    {
        dc.DrawRoundedRectangle(Off, null, r, 6, 6);
        if (v > 0) dc.DrawRoundedRectangle(On, null, new Rect(r.X, r.Y, r.Width * v / 255.0, r.Height), 6, 6);
        var t = Txt(label, 10, Text, dpi);
        dc.DrawText(t, new Point(r.X + 6, r.Y + (r.Height - t.Height) / 2));
    }

    private static void DrawPill(DrawingContext dc, Rect r, string label, bool on, double dpi)
    {
        dc.DrawRoundedRectangle(on ? On : Off, null, r, 8, 8);
        var t = Txt(label, 12, Text, dpi);
        dc.DrawText(t, new Point(r.X + (r.Width - t.Width) / 2, r.Y + (r.Height - t.Height) / 2));
    }

    private static void DrawCircleButton(DrawingContext dc, Point c, string label, bool on, double dpi)
    {
        dc.DrawEllipse(on ? On : Off, null, c, 13, 13);
        var t = Txt(label, 12, Text, dpi);
        dc.DrawText(t, new Point(c.X - t.Width / 2, c.Y - t.Height / 2));
    }

    private static void DrawStick(DrawingContext dc, Point c, double r, short x, short y, string label, bool pressed, double dpi)
    {
        dc.DrawEllipse(pressed ? On : null, Ring, c, r, r);
        double px = c.X + x / 32767.0 * r;
        double py = c.Y - y / 32767.0 * r;
        dc.DrawEllipse(On, null, new Point(px, py), 9, 9);
        var t = Txt($"{label}  {x / 327.67:0}% , {y / 327.67:0}%", 10, Dim, dpi);
        dc.DrawText(t, new Point(c.X - t.Width / 2, c.Y + r + 4));
    }

    private static FormattedText Txt(string s, double size, Brush b, double dpi) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, size, b, dpi);
}
