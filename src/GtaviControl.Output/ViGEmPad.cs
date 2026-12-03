using GtaviControl.Core;
using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Exceptions;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;

namespace GtaviControl.Output;

/// <summary>Abstração do controle virtual (permite trocar ViGEmBus por outro backend no futuro).</summary>
public interface IVirtualPad : IPadSink, IDisposable
{
    string BackendName { get; }
    bool IsConnected { get; }
}

/// <summary>
/// Controle Xbox 360 virtual via ViGEmBus. Um único SubmitReport por mudança de estado
/// (AutoSubmitReport desligado) para enviar botões + eixos num só pacote.
/// </summary>
public sealed class ViGEmPad : IVirtualPad
{
    public const string DriverDownloadUrl = "https://github.com/nefarius/ViGEmBus/releases/tag/v1.22.0";

    private readonly ViGEmClient _client;
    private readonly IXbox360Controller _pad;
    private bool _disposed;

    private ViGEmPad(ViGEmClient client, IXbox360Controller pad)
    {
        _client = client;
        _pad = pad;
    }

    public string BackendName => "ViGEmBus (Xbox 360)";
    public bool IsConnected { get; private set; }

    /// <summary>Tenta conectar ao driver. Retorna mensagem de erro amigável em caso de falha.</summary>
    public static bool TryCreate(out ViGEmPad? pad, out string? error) => TryCreate(out pad, out error, out _);

    public static bool TryCreate(out ViGEmPad? pad, out string? error, out string? detail)
    {
        pad = null;
        error = null;
        detail = null;
        ViGEmClient? client = null;
        try
        {
            client = new ViGEmClient();
            var x360 = client.CreateXbox360Controller();
            x360.AutoSubmitReport = false;
            x360.Connect();
            pad = new ViGEmPad(client, x360) { IsConnected = true };
            return true;
        }
        catch (VigemBusNotFoundException ex)
        {
            detail = ex.ToString();
            error = "Driver ViGEmBus não encontrado. Instale o ViGEmBus 1.22 e reinicie o app.";
        }
        catch (VigemBusAccessFailedException ex)
        {
            detail = ex.ToString();
            error = "Sem acesso ao driver ViGEmBus. Reinicie o PC após instalar o driver.";
        }
        catch (VigemBusVersionMismatchException ex)
        {
            detail = ex.ToString();
            error = "Versão do ViGEmBus incompatível. Instale o ViGEmBus 1.22.";
        }
        catch (Exception ex)
        {
            detail = ex.ToString();
            error = "Falha ao criar o controle virtual: " + ex.Message;
        }
        client?.Dispose();
        return false;
    }

    /// <summary>
    /// Diagnóstico: tenta plugar um DualShock 4 virtual (driver HID padrão do Windows).
    /// Se o DS4 funciona e o Xbox 360 não, o barramento está ok e falta o driver de controle
    /// Xbox 360 (xusb22) no Windows — comum em Windows Server/edições sem esse driver.
    /// </summary>
    public static string DiagnoseDualShock4()
    {
        try
        {
            using var client = new ViGEmClient();
            var ds4 = client.CreateDualShock4Controller();
            ds4.Connect();
            ds4.Disconnect();
            return "OK";
        }
        catch (Exception ex)
        {
            return "falhou: " + ex.Message;
        }
    }

    public void Submit(in PadState s)
    {
        if (_disposed) return;
        _pad.SetButtonsFull((ushort)s.Buttons);
        _pad.SetSliderValue(Xbox360Slider.LeftTrigger, s.LeftTrigger);
        _pad.SetSliderValue(Xbox360Slider.RightTrigger, s.RightTrigger);
        _pad.SetAxisValue(Xbox360Axis.LeftThumbX, s.LeftX);
        _pad.SetAxisValue(Xbox360Axis.LeftThumbY, s.LeftY);
        _pad.SetAxisValue(Xbox360Axis.RightThumbX, s.RightX);
        _pad.SetAxisValue(Xbox360Axis.RightThumbY, s.RightY);
        _pad.SubmitReport();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            _pad.ResetReport();
            _pad.SubmitReport();
            _pad.Disconnect();
        }
        catch { /* driver pode ter sumido */ }
        IsConnected = false;
        _client.Dispose();
    }
}

/// <summary>Controle "fantasma" usado quando o driver não está disponível (o app continua abrindo).</summary>
public sealed class DisconnectedPad : IVirtualPad
{
    public string BackendName => "Nenhum (driver ausente)";
    public bool IsConnected => false;
    public void Submit(in PadState state) { }
    public void Dispose() { }
}
