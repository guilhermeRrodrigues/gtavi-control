# Abre o app com --smoke-test (todas as abas) e confere que fechou sem erro.
# -ExpectDriver: exige também que o controle virtual (ViGEmBus) tenha conectado.
param(
    [Parameter(Mandatory = $true)][string]$Exe,
    [switch]$ExpectDriver
)

$ErrorActionPreference = 'Stop'
$log = Join-Path $env:APPDATA 'GtaviControl\log.txt'
Remove-Item $log -ErrorAction SilentlyContinue

$p = Start-Process -FilePath (Resolve-Path $Exe) -ArgumentList '--smoke-test' -PassThru
$null = $p.Handle
$timedOut = -not $p.WaitForExit(120000)
if ($timedOut) { $p.Kill() }

if (Test-Path $log) { Get-Content $log | Out-Host }
if ($timedOut) { throw 'Smoke test travou (timeout)' }
if ($p.ExitCode -ne 0) { throw "Smoke test falhou (código $($p.ExitCode))" }
if (-not (Select-String -Path $log -Pattern 'Smoke test OK' -Quiet)) { throw 'Smoke test não confirmou sucesso' }
if (-not (Select-String -Path $log -Pattern 'Detecção \(autoteste\) OK' -Quiet)) { throw 'Autoteste da detecção pela memória não passou' }
if ($ExpectDriver -and -not (Select-String -Path $log -Pattern 'ViGEmBus conectado' -Quiet)) {
    # Runners do GitHub (Windows Server) não têm o driver de controle Xbox 360 (xusb22), que vem
    # de fábrica no Windows 10/11. Nesse caso exige a prova de que o barramento funciona:
    # um DualShock 4 virtual plugado com sucesso.
    if (Select-String -Path $log -Pattern 'Diagnóstico DS4: OK \| xusb22: ausente' -Quiet) {
        Write-Host 'ViGEmBus funcionando (DS4 virtual OK). Xbox 360 virtual indisponível só porque este Windows não tem o xusb22.'
    } else {
        throw 'O app abriu, mas não conectou ao ViGEmBus'
    }
}
Write-Host 'Smoke test OK'
