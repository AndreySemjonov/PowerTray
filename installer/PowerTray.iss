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
; The helper service runs with all rights from this folder, so it has to be one that only administrators can change.
DisableDirPage=yes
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
#ifdef Sign
SignTool=sign
#endif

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
; An update from inside PowerTray: it closed itself for this, so it comes back.
Filename: "{app}\{#AppExe}"; Flags: nowait runasoriginaluser; Check: IsUpdate

[UninstallRun]
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\uninstall-service.ps1"""; Flags: runhidden waituntilterminated; RunOnceId: "PowerTrayBatteryImpactService"

[Code]
const
  RestartNeeded = 3010;
  RuntimeUrl = 'https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe';
  RuntimeSetup = 'windowsdesktop-runtime.exe';

var
  IsRestartNeeded: Boolean;
  RuntimePage: TDownloadWizardPage;

function IsUpdate: Boolean;
begin
  Result := ExpandConstant('{param:UPDATE|0}') = '1';
end;

function NeedRestart: Boolean;
begin
  Result := IsRestartNeeded;
end;

function IsPawnIoInstalled: Boolean;
begin
  Result := RegKeyExists(HKLM64, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO') or
    RegKeyExists(HKLM32, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO');
end;

// PowerTray and its helper service are framework-dependent .NET 10 apps; the Desktop Runtime includes both runtimes they need.
function IsDesktopRuntime10Installed: Boolean;
var
  FindRec: TFindRec;
begin
  Result := FindFirst(ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App\10.*'), FindRec);
  if Result then
    FindClose(FindRec);
end;

procedure InitializeWizard;
begin
  RuntimePage := CreateDownloadPage('.NET 10 Desktop Runtime', 'PowerTray needs it. Setup downloads it from Microsoft.', nil);
end;

function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo, MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: String): String;
begin
  Result := MemoDirInfo;
  if MemoTasksInfo <> '' then
    Result := Result + NewLine + NewLine + MemoTasksInfo;
  if not IsDesktopRuntime10Installed then
    Result := Result + NewLine + NewLine + 'Also needed, downloaded from Microsoft (about 60 MB):' + NewLine + Space + '.NET 10 Desktop Runtime (x64)';
end;

// The link always gives the newest 10.0, so there is no fixed hash to compare: the signature says whether it is from Microsoft.
function IsFromMicrosoft(FileName: String): Boolean;
var
  ExitCode: Integer;
begin
  StringChangeEx(FileName, '''', '''''', True);
  Result := Exec('powershell.exe', '-NoProfile -ExecutionPolicy Bypass -Command "$s = Get-AuthenticodeSignature -LiteralPath ''' + FileName + '''; ' +
      'if ($s.Status -ne ''Valid'' -or $s.SignerCertificate.Subject -notmatch '', O=Microsoft Corporation, '') { exit 1 }"',
      '', SW_HIDE, ewWaitUntilTerminated, ExitCode) and (ExitCode = 0);
end;

// Returns what went wrong, or nothing.
function InstallDesktopRuntime: String;
var
  FileName: String;
  ExitCode: Integer;
begin
  Result := '';
  FileName := ExpandConstant('{tmp}\') + RuntimeSetup;
  RuntimePage.Clear;
  RuntimePage.Add(RuntimeUrl, RuntimeSetup, '');
  RuntimePage.Show;
  try
    try
      RuntimePage.Download;
    except
      Result := 'It could not be downloaded: ' + GetExceptionMessage;
      Exit;
    end;

    RuntimePage.SetText('Installing the .NET 10 Desktop Runtime...', '');
    if not IsFromMicrosoft(FileName) then
      Result := 'The downloaded file is not signed by Microsoft, so it was not started.'
    else if not Exec(FileName, '/install /quiet /norestart', '', SW_HIDE, ewWaitUntilTerminated, ExitCode) or
        ((ExitCode <> 0) and (ExitCode <> RestartNeeded)) then
      Result := 'Its setup did not finish: ' + SysErrorMessage(ExitCode) + ' (code ' + IntToStr(ExitCode) + ').'
    else if not IsDesktopRuntime10Installed then
      Result := 'Its setup finished, but the runtime is not there.'
    else if ExitCode = RestartNeeded then
      IsRestartNeeded := True;
  finally
    RuntimePage.Hide;
  end;
end;

// Before any file of PowerTray is copied: without the runtime nothing of it would start.
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  // By /DIR on the command line, or an older version that was put elsewhere.
  if Pos(Lowercase(ExpandConstant('{commonpf64}\')), Lowercase(ExpandFileName(ExpandConstant('{app}')))) <> 1 then
  begin
    Result := 'PowerTray can only be installed in ' + ExpandConstant('{commonpf64}') + ': its helper service has all rights, and in another folder any user could replace it.' + #13#10#13#10 +
        'If PowerTray is installed in ' + ExpandConstant('{app}') + ' now, uninstall it first. Your settings and history stay.';
    Exit;
  end;

  if IsDesktopRuntime10Installed then
    Exit;

  Result := InstallDesktopRuntime;
  if Result <> '' then
    Result := 'PowerTray needs the .NET 10 Desktop Runtime (x64). ' + Result + #13#10#13#10 +
        'You can install it yourself from https://dotnet.microsoft.com/download/dotnet/10.0 and then run this setup again.';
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
      IsRestartNeeded := IsRestartNeeded or (ExitCode = RestartNeeded);
  end;

  if not Exec('powershell.exe', ExpandConstant('-NoProfile -ExecutionPolicy Bypass -File "{app}\install-service.ps1" -InstallDir "{app}"'),
      '', SW_HIDE, ewWaitUntilTerminated, ExitCode) or (ExitCode <> 0) then
    SuppressibleMsgBox('PowerTray is installed, but its helper service could not be set up.' + #13#10#13#10 +
        'PowerTray still works, but Windows asks for administrator approval for Dell changes. ' +
        'To try again, restart Windows and run this setup again.', mbError, MB_OK, IDOK);
end;
