#define AppName "PowerTray"
#ifndef AppVersion
  #error AppVersion is not set. Build the installer with build-installer.ps1, which reads it from Directory.Build.props.
#endif
#define Publisher "PowerTray"
#define AppExe "PowerTray.exe"
#define ServiceName "PowerTrayBatteryImpact"
#define ServiceDisplayName "PowerTray Battery Impact Helper"
#define PublishDir "..\.private\installer-publish\PowerTray"
#define PawnIoSetup "..\.private\pawnio\PawnIO_setup.exe"
#define ServicePublishDir "..\.private\installer-publish\PowerTray.Service"

[Setup]
AppId={{F4032CF6-6426-4A2E-A098-8DE999F26105}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#Publisher}
DefaultDirName={autopf}\PowerTray
DefaultGroupName=PowerTray
DisableProgramGroupPage=yes
OutputDir=..\.private\dist
OutputBaseFilename=PowerTraySetup
SetupIconFile=..\PowerTray\Assets\AppIcon.ico
UninstallDisplayIcon={app}\{#AppExe}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#ServicePublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "install-service.ps1"; DestDir: "{app}"; Flags: ignoreversion
Source: "uninstall-service.ps1"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
Source: "THIRD-PARTY-NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PawnIoSetup}"; DestDir: "{tmp}"; Flags: deleteafterinstall; Tasks: pawnio

[Icons]
Name: "{group}\PowerTray"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; IconFilename: "{app}\{#AppExe}"
Name: "{autodesktop}\PowerTray"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; IconFilename: "{app}\{#AppExe}"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"; Flags: unchecked
; Other sensor tools use the same driver, so it is only offered when it is missing, and it stays when PowerTray is removed.
Name: "pawnio"; Description: "Install the PawnIO driver, to show the CPU temperature (Intel processors)"; GroupDescription: "Sensors:"; Check: not IsPawnIoInstalled

[Run]
Filename: "{app}\{#AppExe}"; Description: "Launch PowerTray"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\uninstall-service.ps1"""; Flags: runhidden waituntilterminated; RunOnceId: "PowerTrayBatteryImpactService"

[Code]
const
  RestartNeeded = 3010;

var
  PawnIoNeedsRestart: Boolean;

function NeedRestart: Boolean;
begin
  Result := PawnIoNeedsRestart;
end;

// PowerTray and its helper service are framework-dependent .NET 10 apps; the Desktop Runtime includes both runtimes they need.
function IsPawnIoInstalled: Boolean;
begin
  Result := RegKeyExists(HKLM64, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO') or
    RegKeyExists(HKLM32, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO');
end;

function IsDesktopRuntime10Installed: Boolean;
var
  FindRec: TFindRec;
begin
  Result := FindFirst(ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App\10.*'), FindRec);
  if Result then
    FindClose(FindRec);
end;

function InitializeSetup: Boolean;
var
  ErrorCode: Integer;
begin
  Result := IsDesktopRuntime10Installed;
  if Result then
    Exit;

  if SuppressibleMsgBox('PowerTray needs the .NET 10 Desktop Runtime (x64), which is not installed.' + #13#10#13#10 +
      'Open the download page now? Install the runtime, then run this setup again.',
      mbConfirmation, MB_YESNO, IDNO) = IDYES then
    ShellExec('open', 'https://dotnet.microsoft.com/download/dotnet/10.0', '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);
end;

// Run from code instead of [Run], which ignores the exit code and would hide a failed service install.
procedure CurStepChanged(CurStep: TSetupStep);
var
  ExitCode: Integer;
begin
  if CurStep <> ssPostInstall then
    Exit;

  if WizardIsTaskSelected('pawnio') then
  begin
    if not Exec(ExpandConstant('{tmp}\PawnIO_setup.exe'), '-install -silent', '', SW_HIDE, ewWaitUntilTerminated, ExitCode) or
        ((ExitCode <> 0) and (ExitCode <> RestartNeeded)) then
      SuppressibleMsgBox('PowerTray is installed, but the PawnIO driver could not be set up.' + #13#10#13#10 +
          'PowerTray still works, only without the CPU temperature.', mbError, MB_OK, IDOK)
    else
      PawnIoNeedsRestart := ExitCode = RestartNeeded;
  end;

  if not Exec('powershell.exe', ExpandConstant('-NoProfile -ExecutionPolicy Bypass -File "{app}\install-service.ps1" -InstallDir "{app}"'),
      '', SW_HIDE, ewWaitUntilTerminated, ExitCode) or (ExitCode <> 0) then
    SuppressibleMsgBox('PowerTray is installed, but its helper service could not be set up.' + #13#10#13#10 +
        'PowerTray still works, but Windows asks for administrator approval for Dell changes. ' +
        'To try again, restart Windows and run this setup again.', mbError, MB_OK, IDOK);
end;
