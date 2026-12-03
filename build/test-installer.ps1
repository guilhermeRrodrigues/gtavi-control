# Teste de ponta a ponta do instalador num Windows limpo (CI):
# instala em modo silencioso com o driver, confere o serviço ViGEmBus, abre o app
# instalado e exige que o controle virtual conecte.
param([Parameter(Mandatory = $true)][string]$Version)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root

$setup = Resolve-Path "out/GtaviControl-Setup-v$Version.exe"
$setupLog = Join-Path $root 'out/setup-test.log'

$p = Start-Process -FilePath $setup -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/TASKS="vigem"', "/LOG=`"$setupLog`"" -PassThru
$null = $p.Handle
if (-not $p.WaitForExit(600000)) { $p.Kill(); throw 'Instalador travou (timeout)' }
if (Test-Path $setupLog) { Get-Content $setupLog | Select-String -Pattern 'ViGEm|Erro|Error|código' | Out-Host }
if ($p.ExitCode -ne 0) { throw "Instalador falhou (código $($p.ExitCode))" }

$svc = Get-Service -Name ViGEmBus -ErrorAction SilentlyContinue
if (-not $svc) { throw 'Serviço ViGEmBus não foi instalado' }
Write-Host "Serviço ViGEmBus: $($svc.Status)"
Get-PnpDevice -ErrorAction SilentlyContinue | Where-Object { $_.FriendlyName -like '*ViGEm*' -or $_.InstanceId -like '*ViGEm*' } |
    Format-Table Status, Class, FriendlyName, InstanceId -AutoSize | Out-Host
& pnputil /enum-drivers | Select-String -Context 0,6 -Pattern 'ViGEm' | Out-Host

$exe = Join-Path $env:ProgramFiles 'GtaviControl\GtaviControl.exe'
if (-not (Test-Path $exe)) { throw "App não instalado em $exe" }

& (Join-Path $PSScriptRoot 'smoke.ps1') -Exe $exe -ExpectDriver
Write-Host 'Instalador OK: app + driver instalados e controle virtual conectado.'
