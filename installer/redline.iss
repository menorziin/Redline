; Inno Setup script for Redline. Built by CI with:
;   ISCC.exe /DAppVersion=x.y.z /DSourceDir=<package dir> /DOutputDir=<dir> installer\redline.iss

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\out\package"
#endif
#ifndef OutputDir
  #define OutputDir "..\out"
#endif

[Setup]
AppId={{6F2B8C4E-3D1A-4E7B-9C55-2A8F1E0D7B31}
AppName=Redline
AppVersion={#AppVersion}
AppVerName=Redline {#AppVersion}
AppPublisher=menorziin
AppPublisherURL=https://github.com/menorziin/Redline
AppSupportURL=https://github.com/menorziin/Redline/issues
DefaultDirName={autopf}\Redline
DefaultGroupName=Redline
DisableProgramGroupPage=yes
; Per-user install by default, with the option to install for all users.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputDir={#OutputDir}
OutputBaseFilename=Redline-{#AppVersion}-setup
SetupIconFile=..\assets\redline.ico
UninstallDisplayIcon={app}\Redline.exe
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
LicenseFile=..\LICENSE
CloseApplications=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "brazilianportuguese"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[CustomMessages]
english.AutostartTask=Start the Redline service with Windows (keeps your tuning profile applied)
brazilianportuguese.AutostartTask=Iniciar o serviço do Redline com o Windows (mantém seu perfil de tuning aplicado)

[Tasks]
Name: "autostart"; Description: "{cm:AutostartTask}"
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\Redline"; Filename: "{app}\Redline.exe"
Name: "{group}\{cm:UninstallProgram,Redline}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\Redline"; Filename: "{app}\Redline.exe"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Redline"; \
    ValueData: """{app}\redline-service.exe"" --startup"; Tasks: autostart; Flags: uninsdeletevalue

[Run]
Filename: "{app}\redline-service.exe"; Parameters: "--startup"; Flags: nowait skipifsilent; Tasks: autostart
Filename: "{app}\Redline.exe"; Description: "{cm:LaunchProgram,Redline}"; Flags: nowait postinstall skipifsilent
; Started from the app's updater (/SILENT /UPDATE=1): bring back what was running.
; runasoriginaluser: not elevated, even when updating an install for all users.
Filename: "{app}\redline-service.exe"; Parameters: "--startup"; Flags: nowait runasoriginaluser; Tasks: autostart; Check: IsUpdate
Filename: "{app}\Redline.exe"; Flags: nowait runasoriginaluser; Check: IsUpdate
; The frame time helper, if the user turned it on in the app (a scheduled
; task that runs elevated): stopped before the files were replaced, so
; start it again. Without the task this fails quietly.
Filename: "{sys}\schtasks.exe"; Parameters: "/Run /TN ""Redline Frametime"""; Flags: runhidden nowait runasoriginaluser

[UninstallRun]
Filename: "{app}\redline-service.exe"; Parameters: "--stop-monitor"; Flags: runhidden waituntilterminated; RunOnceId: "StopMonitor"
; Needs administrator rights; on a per-user uninstall it may stay behind,
; pointing at a program that is gone, which does nothing.
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /F /TN ""Redline Frametime"""; Flags: runhidden; RunOnceId: "DeleteMonitorTask"
Filename: "{sys}\taskkill.exe"; Parameters: "/IM redline-service.exe /F"; Flags: runhidden; RunOnceId: "StopService"
Filename: "{sys}\taskkill.exe"; Parameters: "/IM Redline.exe /F"; Flags: runhidden; RunOnceId: "StopApp"

[Code]
// True when the in-app updater started this setup.
function IsUpdate: Boolean;
begin
  Result := ExpandConstant('{param:update|0}') = '1';
end;

// The service is not registered with Restart Manager, so stop it before
// copying files over a running install.
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  // The frame time helper runs elevated, beyond taskkill's reach here: ask
  // it to stop.
  if FileExists(ExpandConstant('{app}\redline-service.exe')) then
    Exec(ExpandConstant('{app}\redline-service.exe'), '--stop-monitor', '', SW_HIDE,
         ewWaitUntilTerminated, ResultCode);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM redline-service.exe /F', '', SW_HIDE,
       ewWaitUntilTerminated, ResultCode);
  // The quick panel (Redline.exe --panel) stays running hidden for a while
  // after it's closed, with no window Restart Manager could ask to close:
  // end it, and only it, so a window of the app that's open still gets
  // the usual prompt.
  Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
       '-NoProfile -NonInteractive -Command "Get-CimInstance Win32_Process -Filter ''Name=''''Redline.exe'''''' | ' +
       'Where-Object { $_.CommandLine -like ''*--panel*'' } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force }"',
       '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  // The updater quits the app itself; this covers it still closing.
  if IsUpdate then
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM Redline.exe /F', '', SW_HIDE,
         ewWaitUntilTerminated, ResultCode);
  Result := '';
end;
