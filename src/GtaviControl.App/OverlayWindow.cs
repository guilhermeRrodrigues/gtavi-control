using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace GtaviControl.App;

/// <summary>
/// Indicador discreto no canto da tela (ATIVO/PAUSADO + contexto). Não recebe cliques nem foco.
/// Aparece sobre jogos em tela cheia sem borda (borderless); em tela cheia exclusiva pode não aparecer.
/// </summary>
public sealed class OverlayWindow : Window
{
    private readonly TextBlock _text;
    private readonly Border _border;

    public OverlayWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        Left = 12;
        Top = 12;

        _text = new TextBlock
        {
            Foreground = Brushes.White,
            FontFamily = new FontFamily("Segoe UI Semibold"),
            FontSize = 13,
        };
        _border = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 4, 10, 4),
            Background = new SolidColorBrush(Color.FromArgb(0xB0, 0x14, 0x17, 0x1E)),
            Child = _text,
        };
        Content = _border;
    }

    /// <summary>Mensagem temporária (contagem do Focar / resultado), no lugar do status.</summary>
    public void SetMessage(string text, bool highlight)
    {
        if (_text.Text != text) _text.Text = text;
        _border.BorderBrush = highlight ? Brushes.Gold : Brushes.HotPink;
        _border.BorderThickness = new Thickness(highlight ? 2 : 1);
    }

    public void SetStatus(bool effective, bool enabled, string context)
    {
        string dot = effective ? "●" : "○";
        string state = effective ? "ATIVO" : enabled ? "AGUARDANDO JOGO" : "PAUSADO (F12)";
        string s = $"{dot} GtaviControl · {state} · {context.ToUpperInvariant()}";
        if (_text.Text != s) _text.Text = s;
        _border.BorderBrush = effective ? Brushes.HotPink : Brushes.Gray;
        _border.BorderThickness = new Thickness(1);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        const int GWL_EXSTYLE = -20;
        const long WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000, WS_EX_LAYERED = 0x80000;
        long ex = GetWindowLongPtrW(hwnd, GWL_EXSTYLE).ToInt64();
        SetWindowLongPtrW(hwnd, GWL_EXSTYLE, new IntPtr(ex | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_LAYERED));
    }

    [DllImport("user32.dll")] private static extern IntPtr GetWindowLongPtrW(IntPtr hWnd, int index);
    [DllImport("user32.dll")] private static extern IntPtr SetWindowLongPtrW(IntPtr hWnd, int index, IntPtr value);
}
