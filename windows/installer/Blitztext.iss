; Installiert nur für den angemeldeten Benutzer, ohne Administratorrechte.
#ifndef AppVersion
  #define AppVersion "1.0.5"
#endif

[Setup]
AppId={{6B0E7C55-6C0B-4D0B-9B0E-2F6D1B1E7A21}
AppName=Blitztext
AppVersion={#AppVersion}
AppPublisher=art2media
DefaultDirName={localappdata}\Programs\Blitztext
DisableProgramGroupPage=yes
DisableDirPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
AppMutex=BlitztextApp
CloseApplications=yes
OutputDir=..\ausgabe
OutputBaseFilename=Blitztext-Setup-{#AppVersion}
SetupIconFile=..\Blitztext.Windows\Blitztext.ico
UninstallDisplayIcon={app}\Blitztext.exe
Compression=lzma2
SolidCompression=yes
WizardStyle=modern

[Languages]
Name: "de"; MessagesFile: "compiler:Languages\German.isl"

[Tasks]
Name: "autostart"; Description: "Blitztext mit Windows starten"

[Files]
Source: "..\publish\Blitztext.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Blitztext"; Filename: "{app}\Blitztext.exe"

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Blitztext"; ValueData: """{app}\Blitztext.exe"""; Tasks: autostart
; Entfernt den Autostart beim Deinstallieren auch dann, wenn er erst in der App eingeschaltet wurde.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "Blitztext"; Flags: uninsdeletevalue

[Run]
Filename: "{app}\Blitztext.exe"; Description: "Blitztext jetzt starten"; Flags: nowait postinstall skipifsilent

[UninstallRun]
; Der API-Key soll nach dem Deinstallieren nicht auf dem PC bleiben.
Filename: "{app}\Blitztext.exe"; Parameters: "--forget-key"; RunOnceId: "ForgetKey"
