# Gera os artefatos da release no Windows:
#   out/GtaviControl-Setup-v<versão>.exe   instalador (app + driver ViGEmBus)
#   out/GtaviControl-v<versão>-win-x64.zip  versão portátil (inclui o instalador do driver)
#   out/SHA256SUMS.txt
param([Parameter(Mandatory = $true)][string]$Version)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root

$vigemName = 'ViGEmBus_1.22.0_x64_x86_arm64.exe'
$vigemUrl = "https://github.com/nefarius/ViGEmBus/releases/download/v1.22.0/$vigemName"
$vigemSha256 = '89220a7865076b342892f98865f3499fb7c4cfd673159e89d352c360fd014c6a'
$vigemLicenseUrl = 'https://raw.githubusercontent.com/nefarius/ViGEmBus/v1.22.0/LICENSE'

# 1. Publica o app
dotnet publish src/GtaviControl.App/GtaviControl.App.csproj -c Release -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:PublishReadyToRun=true `
    -p:DebugType=None `
    -p:Version=$Version `
    -o publish
if ($LASTEXITCODE -ne 0) { throw "dotnet publish falhou" }

# 2. Baixa o driver ViGEmBus (hash fixo)
$deps = Join-Path $root 'installer/deps'
New-Item -ItemType Directory -Force -Path $deps | Out-Null
$vigem = Join-Path $deps $vigemName
if (-not (Test-Path $vigem)) { Invoke-WebRequest -Uri $vigemUrl -OutFile $vigem }
$hash = (Get-FileHash $vigem -Algorithm SHA256).Hash.ToLower()
if ($hash -ne $vigemSha256) { throw "SHA256 do ViGEmBus não confere: $hash" }
Invoke-WebRequest -Uri $vigemLicenseUrl -OutFile (Join-Path $deps 'ViGEmBus-LICENSE.txt')

# 3. Instalador (Inno Setup 6)
$iscc = Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'
if (-not (Test-Path $iscc)) {
    choco install innosetup --no-progress -y | Out-Host
}
if (-not (Test-Path $iscc)) { throw "ISCC.exe não encontrado" }
New-Item -ItemType Directory -Force -Path out | Out-Null
& $iscc "/DAppVersion=$Version" installer/GtaviControl.iss | Out-Host
if ($LASTEXITCODE -ne 0) { throw "Inno Setup falhou" }

# 4. Zip portátil
$dir = "GtaviControl-v$Version-win-x64"
$stage = Join-Path 'out' $dir
Remove-Item -Recurse -Force $stage -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path "$stage/profiles", "$stage/drivers", "$stage/licenses" | Out-Null
Copy-Item publish/GtaviControl.exe $stage/
Copy-Item profiles/gtavi-default.json "$stage/profiles/"
Copy-Item README.md, LICENSE, docs/CHECKLIST.md $stage/
Copy-Item $vigem "$stage/drivers/"
Copy-Item (Join-Path $deps 'ViGEmBus-LICENSE.txt') "$stage/licenses/"
Compress-Archive -Path "$stage/*" -DestinationPath "out/$dir.zip" -Force
Remove-Item -Recurse -Force $stage

# 5. Checksums (LF)
$lines = Get-ChildItem out -File | Where-Object { $_.Extension -in '.exe', '.zip' } | ForEach-Object {
    "$((Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower())  $($_.Name)"
}
[IO.File]::WriteAllText((Join-Path $root 'out/SHA256SUMS.txt'), (($lines -join "`n") + "`n"))
Get-ChildItem out | Format-Table Name, Length | Out-Host
