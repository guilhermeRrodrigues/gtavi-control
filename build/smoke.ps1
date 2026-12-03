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
if ($ExpectDriver -and -not (Select-String -Path $log -Pattern 'ViGEmBus conectado' -Quiet)) {
    throw 'O app abriu, mas não conectou ao ViGEmBus'
}
Write-Host 'Smoke test OK'
