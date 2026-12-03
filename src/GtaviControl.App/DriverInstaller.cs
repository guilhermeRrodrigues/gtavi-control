using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;

namespace GtaviControl.App;

/// <summary>
/// Instala o driver ViGEmBus 1.22: usa o instalador que acompanha o app (pasta drivers\)
/// ou baixa da release oficial, sempre conferindo o SHA256.
/// </summary>
public static class DriverInstaller
{
    public const string FileName = "ViGEmBus_1.22.0_x64_x86_arm64.exe";
    public const string Url = "https://github.com/nefarius/ViGEmBus/releases/download/v1.22.0/" + FileName;
    public const string Sha256 = "89220a7865076b342892f98865f3499fb7c4cfd673159e89d352c360fd014c6a";

    /// <summary>Retorna o código de saída do instalador (0 = ok, 3010 = reiniciar), ou lança exceção.</summary>
    public static async Task<int> InstallAsync(IProgress<string> progress)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "drivers", FileName);
        if (!File.Exists(path) || !HashOk(path))
        {
            progress.Report("Baixando o ViGEmBus 1.22…");
            path = Path.Combine(Path.GetTempPath(), FileName);
            using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd("GtaviControl");
                var bytes = await http.GetByteArrayAsync(Url);
                await File.WriteAllBytesAsync(path, bytes);
            }
            if (!HashOk(path))
            {
                File.Delete(path);
                throw new InvalidOperationException("O arquivo baixado do ViGEmBus não confere (SHA256). Instalação cancelada.");
            }
        }

        progress.Report("Instalando o driver (aceite o pedido de permissão do Windows)…");
        var psi = new ProcessStartInfo(path, "/exenoui /qn /norestart") { UseShellExecute = true, Verb = "runas" };
        try
        {
            using var p = Process.Start(psi) ?? throw new InvalidOperationException("Não foi possível iniciar o instalador.");
            await p.WaitForExitAsync();
            return p.ExitCode;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            throw new InvalidOperationException("Instalação cancelada (permissão de administrador negada).");
        }
    }

    private static bool HashOk(string path)
    {
        using var s = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(s)).Equals(Sha256, StringComparison.OrdinalIgnoreCase);
    }
}
