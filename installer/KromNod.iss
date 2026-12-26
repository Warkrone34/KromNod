#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif

[Setup]
AppId={{8F6C2B41-3A9E-4D17-9B2C-5E7A1F0D4C88}
AppName=KromNod
AppVersion={#AppVersion}
AppVerName=KromNod {#AppVersion}
AppPublisher=Warkrone34
AppPublisherURL=https://github.com/Warkrone34/KromNod
AppSupportURL=https://github.com/Warkrone34/KromNod/issues
AppUpdatesURL=https://github.com/Warkrone34/KromNod/releases
DefaultDirName={localappdata}\Programs\KromNod
DefaultGroupName=KromNod
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
LicenseFile=..\LICENSE
SetupIconFile=..\Assets\KromNod.ico
UninstallDisplayIcon={app}\KromNod.exe
UninstallDisplayName=KromNod
OutputDir=..\releases
OutputBaseFilename=KromNod-Setup-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "turkish"; MessagesFile: "compiler:Languages\Turkish.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
turkish.StartupTask=Windows başlangıcında sistem tepsisinde otomatik başlat
english.StartupTask=Launch silently in system tray at Windows startup
turkish.CreateDesktop=Masaüstü kısayolu oluştur
english.CreateDesktop=Create desktop shortcut

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktop}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "startup"; Description: "{cm:StartupTask}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "..\dist\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\docs\GUIDE.md"; DestDir: "{app}\docs"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\KromNod"; Filename: "{app}\KromNod.exe"; IconFilename: "{app}\Assets\KromNod.ico"
Name: "{autodesktop}\KromNod"; Filename: "{app}\KromNod.exe"; IconFilename: "{app}\Assets\KromNod.ico"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "SOFTWARE\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "KromNod"; ValueData: """{app}\KromNod.exe"" --minimized"; Flags: uninsdeletevalue; Tasks: startup

[Run]
Filename: "{app}\KromNod.exe"; Description: "{cm:LaunchProgram,KromNod}"; Flags: nowait postinstall skipifsilent
