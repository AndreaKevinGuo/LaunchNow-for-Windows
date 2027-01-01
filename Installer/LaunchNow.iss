; LaunchNow for Windows v1.0.3 — Inno Setup 6 Installer Script
; Builds a standalone, self-contained, bilingual (简体中文 / English) Windows x64 installer.

#ifndef SourceDir
  #define SourceDir "..\publish\win-x64"
#endif

#ifndef OutputDir
  #define OutputDir "..\Release"
#endif

#define MyAppName "LaunchNow"
#ifndef MyAppVersion
  #define MyAppVersion "1.0.3"
#endif
#define MyAppPublisher "Kevin Guo"
#define MyAppURL "https://github.com/AndreaKevinGuo/LaunchNow-for-Windows"
#define MyAppExeName "LaunchNow.exe"

[Setup]
AppId={{7E8E6135-5E2B-4E12-A3A6-3C4A4B19C820}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
AppUpdatesURL={#MyAppURL}/releases
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputDir={#OutputDir}
OutputBaseFilename=LaunchNow_Setup_{#MyAppVersion}_x64
SetupIconFile=..\Assets\LaunchNow.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
VersionInfoVersion={#MyAppVersion}.0
VersionInfoProductName={#MyAppName}
VersionInfoProductVersion={#MyAppVersion}.0
VersionInfoCompany={#MyAppPublisher}
VersionInfoDescription=LaunchNow for Windows Installer
WizardStyle=modern
Compression=lzma2/ultra64
SolidCompression=yes
LZMAUseSeparateProcess=yes
CloseApplications=force
CloseApplicationsFilter=LaunchNow.exe
RestartApplications=no
ShowLanguageDialog=auto

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Default.isl,ChineseSimplified.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
english.AdditionalIcons=Additional shortcuts:
english.CreateDesktopIcon=Create a &desktop shortcut
english.StartupGroup=Windows integration:
english.AutoStartTask=&Start silently in background when Windows starts
english.LaunchAfterInstall=Launch LaunchNow now

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "autostart"; Description: "{cm:AutoStartTask}"; GroupDescription: "{cm:StartupGroup}"; Flags: checkedonce

[InstallDelete]
; Clean up stale unused AI/ML/Search/Widgets/trimmed BCL DLLs when upgrading from older versions (e.g. v1.0.0)
Type: files; Name: "{app}\onnxruntime*.dll"
Type: files; Name: "{app}\DirectML.dll"
Type: files; Name: "{app}\Microsoft.Windows.AI*.dll"
Type: files; Name: "{app}\Microsoft.Windows.Search*.dll"
Type: files; Name: "{app}\Microsoft.Asg.*.dll"
Type: files; Name: "{app}\Microsoft.Windows.Widgets*.dll"
Type: files; Name: "{app}\PerceptiveStreaming.dll"
Type: files; Name: "{app}\workloads*.json"
Type: files; Name: "{app}\createdump.exe"
Type: files; Name: "{app}\mscordaccore*.dll"
Type: files; Name: "{app}\mscordbi.dll"
Type: files; Name: "{app}\Microsoft.DiaSymReader*.dll"
Type: files; Name: "{app}\System.*.dll"
Type: files; Name: "{app}\Microsoft.CSharp.dll"
Type: files; Name: "{app}\Microsoft.VisualBasic*.dll"
Type: files; Name: "{app}\Microsoft.Win32.*.dll"
Type: files; Name: "{app}\mscorlib.dll"
Type: files; Name: "{app}\netstandard.dll"
Type: files; Name: "{app}\WindowsBase.dll"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Registry]
; Matches StartupService.cs exactly (HKCU\...\Run\LaunchNow -> "<exe>" --background)
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "LaunchNow"; ValueData: """{app}\{#MyAppExeName}"" --background"; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchAfterInstall}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "taskkill.exe"; Parameters: "/F /IM LaunchNow.exe"; Flags: runhidden; RunOnceId: "KillLaunchNowBeforeUninstall"

[Code]
procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
begin
  if CurStep = ssInstall then
  begin
    Exec('taskkill.exe', '/F /IM LaunchNow.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  end;
end;
