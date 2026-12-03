; Instalador do GtaviControl (Inno Setup 6)
; Compilar: ISCC /DAppVersion=0.1.2 installer\GtaviControl.iss
; Instala o app e, se faltar, o driver ViGEmBus 1.22 (necessário para o controle virtual).

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#define VigemExe "ViGEmBus_1.22.0_x64_x86_arm64.exe"

[Setup]
AppId={{B0BC389E-47E8-4F20-BB7E-11768D8BA7A0}
AppName=GtaviControl
AppVersion={#AppVersion}
AppVerName=GtaviControl {#AppVersion}
AppPublisher=GtaviControl
AppPublisherURL=https://github.com/guilhermeRrodrigues/gtavi-control
AppSupportURL=https://github.com/guilhermeRrodrigues/gtavi-control/issues
DefaultDirName={autopf}\GtaviControl
DefaultGroupName=GtaviControl
DisableProgramGroupPage=yes
OutputDir=..\out
OutputBaseFilename=GtaviControl-Setup-v{#AppVersion}
Compression=lzma2/ultra64
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
WizardStyle=modern
LicenseFile=..\LICENSE
UninstallDisplayIcon={app}\GtaviControl.exe
UninstallDisplayName=GtaviControl
CloseApplications=yes
RestartApplications=no
MinVersion=10.0

[Languages]
Name: "brazilianportuguese"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[Tasks]
Name: "vigem"; Description: "Instalar o driver ViGEmBus 1.22 (obrigatório para o controle virtual)"; Check: not ViGEmInstalled
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "..\publish\GtaviControl.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\profiles\gtavi-default.json"; DestDir: "{app}\profiles"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\docs\CHECKLIST.md"; DestDir: "{app}"; Flags: ignoreversion
; Instalador do driver: fica em {app}\drivers (o app usa para reinstalar) e é executado durante a instalação.
Source: "deps\{#VigemExe}"; DestDir: "{app}\drivers"; Flags: ignoreversion
Source: "deps\ViGEmBus-LICENSE.txt"; DestDir: "{app}\licenses"; Flags: ignoreversion

[Icons]
Name: "{group}\GtaviControl"; Filename: "{app}\GtaviControl.exe"
Name: "{group}\Desinstalar GtaviControl"; Filename: "{uninstallexe}"
Name: "{autodesktop}\GtaviControl"; Filename: "{app}\GtaviControl.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\GtaviControl.exe"; Description: "{cm:LaunchProgram,GtaviControl}"; Flags: nowait postinstall skipifsilent runasoriginaluser

[UninstallDelete]
Type: dirifempty; Name: "{app}"

[Messages]
brazilianportuguese.FinishedLabel=O GtaviControl foi instalado.%n%nO driver ViGEmBus não é removido ao desinstalar o app (outros programas podem usá-lo).

[Code]
var
  NeedsReboot: Boolean;

function ViGEmInstalled: Boolean;
begin
  Result := RegKeyExists(HKLM, 'SYSTEM\CurrentControlSet\Services\ViGEmBus');
end;

procedure InstallViGEm;
var
  ResultCode: Integer;
  Exe: String;
begin
  Exe := ExpandConstant('{app}\drivers\{#VigemExe}');
  WizardForm.StatusLabel.Caption := 'Instalando o driver ViGEmBus 1.22...';
  WizardForm.ProgressGauge.Style := npbstMarquee;
  try
    // Instalador Advanced Installer: /exenoui = sem interface do EXE; /qn = MSI silencioso.
    if Exec(Exe, '/exenoui /qn /norestart', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    begin
      Log('ViGEmBus: código de saída ' + IntToStr(ResultCode));
      if (ResultCode = 3010) or (ResultCode = 1641) then
        NeedsReboot := True
      else if ResultCode <> 0 then
        SuppressibleMsgBox('O instalador do driver ViGEmBus terminou com o código ' + IntToStr(ResultCode) + '.' + #13#10 +
          'Abra o GtaviControl e use o botão "Instalar driver" na aba Status, ou instale manualmente:' + #13#10 +
          'https://github.com/nefarius/ViGEmBus/releases/tag/v1.22.0', mbError, MB_OK, IDOK);
    end
    else
      SuppressibleMsgBox('Não foi possível executar o instalador do ViGEmBus: ' + SysErrorMessage(ResultCode), mbError, MB_OK, IDOK);
  finally
    WizardForm.ProgressGauge.Style := npbstNormal;
  end;

  if (not NeedsReboot) and (not ViGEmInstalled) then
    Log('ViGEmBus: serviço não encontrado após a instalação.');
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and WizardIsTaskSelected('vigem') then
    InstallViGEm;
end;

function NeedRestart(): Boolean;
begin
  Result := NeedsReboot;
end;
