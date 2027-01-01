; Esp32_LogicAnalyzer - Installer (Inno Setup 6)
; Installation pro Benutzer, ohne Administratorrechte.
; Bauen: tools\build_installer.ps1

#ifndef AppVersion
  #define AppVersion "0.5.2"
#endif
#define AppName "Esp32_LogicAnalyzer"
#define AppExe "Esp32LogicAnalyzer.exe"

[Setup]
AppId={{6F3E2B8A-4C1D-4E7B-9A55-2D8C1F0B7E31}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=wikischwemler-ops
AppPublisherURL=https://github.com/wikischwemler-ops/Esp32_LogicAnalyzer
DefaultDirName={localappdata}\Programs\Esp32LogicAnalyzer
DefaultGroupName={#AppName}
UsePreviousGroup=no
UsePreviousTasks=yes
; Alle Seiten zeigen, auch beim Update
DisableWelcomePage=no
DisableDirPage=no
DisableProgramGroupPage=no
DisableReadyPage=no
DisableFinishedPage=no
AlwaysShowDirOnReadyPage=yes
AlwaysShowGroupOnReadyPage=yes
UsePreviousAppDir=yes
ShowLanguageDialog=auto
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\artifacts\installer
OutputBaseFilename=Esp32LogicAnalyzer-Setup-{#AppVersion}
SetupIconFile=..\pc\src\Esp32LogicAnalyzer\Assets\app.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
WizardSizePercent=110
WizardImageFile=wizard-large-100.bmp,wizard-large-200.bmp
WizardSmallImageFile=wizard-small-100.bmp,wizard-small-200.bmp
WizardImageStretch=no
CloseApplications=yes
ChangesAssociations=yes
LicenseFile=..\LICENSE

[Languages]
Name: "de"; MessagesFile: "compiler:Languages\German.isl"; InfoBeforeFile: "info.txt"
Name: "en"; MessagesFile: "compiler:Default.isl"; InfoBeforeFile: "info-en.txt"

[Messages]
de.WelcomeLabel2=Dieser Assistent installiert [name/ver] auf Ihrem Computer.%n%nEsp32_LogicAnalyzer nimmt digitale Signale mit einem ESP32 oder ESP32-S3 auf (USB oder WLAN), zeigt sie als Kurven und dekodiert UART, I²C und SPI.%n%nEs werden keine Administratorrechte benötigt.
en.WelcomeLabel2=This will install [name/ver] on your computer.%n%nEsp32_LogicAnalyzer captures digital signals with an ESP32 or ESP32-S3 (USB or Wi-Fi), shows them as waveforms and decodes UART, I²C and SPI.%n%nNo administrator rights are required.

[CustomMessages]
de.AssocTask=.lacap-Dateien mit {#AppName} öffnen
en.AssocTask=Open .lacap files with {#AppName}
de.AssocName=Logic-Analyzer-Aufnahme
en.AssocName=Logic analyzer capture

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "assoc"; Description: "{cm:AssocTask}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "..\artifacts\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "wikihub.json"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion

[InstallDelete]
; Alte Programmdateien entfernen, Einstellungen (%APPDATA%\Esp32LogicAnalyzer) bleiben erhalten.
Type: filesandordirs; Name: "{app}\*.dll"
; Bis 0.5.1 hieß das Programm mit Leerzeichen: alte Verknüpfungen entfernen.
Type: files; Name: "{group}\Esp32 LogicAnalyzer.lnk"
Type: files; Name: "{group}\Esp32 LogicAnalyzer (Demo).lnk"
Type: files; Name: "{group}\*Esp32 LogicAnalyzer*.lnk"
Type: files; Name: "{userprograms}\Esp32 LogicAnalyzer\*.lnk"
Type: dirifempty; Name: "{userprograms}\Esp32 LogicAnalyzer"
Type: files; Name: "{autodesktop}\Esp32 LogicAnalyzer.lnk"

[Registry]
Root: HKA; Subkey: "Software\Classes\.lacap"; ValueType: string; ValueName: ""; ValueData: "Esp32LogicAnalyzer.Capture"; Flags: uninsdeletevalue; Tasks: assoc
Root: HKA; Subkey: "Software\Classes\Esp32LogicAnalyzer.Capture"; ValueType: string; ValueName: ""; ValueData: "{cm:AssocName}"; Flags: uninsdeletekey; Tasks: assoc
Root: HKA; Subkey: "Software\Classes\Esp32LogicAnalyzer.Capture\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#AppExe},0"; Tasks: assoc
Root: HKA; Subkey: "Software\Classes\Esp32LogicAnalyzer.Capture\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" ""%1"""; Tasks: assoc

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{group}\{#AppName} (Demo)"; Filename: "{app}\{#AppExe}"; Parameters: "--demo"
Name: "{group}\{cm:UninstallProgram,{#AppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
