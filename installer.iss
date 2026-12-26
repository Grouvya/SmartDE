; Inno Setup Script for Smart DE v19.8.4
[Setup]
AppName=Smart DE
AppVersion=19.8.4
AppPublisher=Grouvya
DefaultDirName={autopf}\Smart DE
DefaultGroupName=Smart DE
OutputDir=dist
OutputBaseFilename=SmartDE-v19.8.4-Setup
SetupIconFile=Assets\app.ico
Compression=lzma2
SolidCompression=yes
WizardStyle=modern

[Files]
Source: "publish\win-x64-v19.8.4\GrouvyaDesktop.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\Smart DE"; Filename: "{app}\GrouvyaDesktop.exe"
Name: "{group}\Restore Windows Taskbar"; Filename: "{app}\GrouvyaDesktop.exe"; Parameters: "--restore-taskbar"
Name: "{autodesktop}\Smart DE"; Filename: "{app}\GrouvyaDesktop.exe"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "Create a Desktop shortcut"; GroupDescription: "Additional icons:"

[Run]
Filename: "{app}\GrouvyaDesktop.exe"; Description: "Launch Smart DE"; Flags: nowait postinstall skipifsilent
