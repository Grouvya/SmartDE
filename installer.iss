; Inno Setup Script for Smart DE v19.9.99
[Setup]
AppName=Smart DE
AppVersion=19.9.99
AppPublisher=Grouvya
PrivilegesRequired=admin
DefaultDirName={autopf}\Smart DE
DefaultGroupName=Smart DE
OutputDir=dist
OutputBaseFilename=SmartDE-v19.9.99-Setup
SetupIconFile=Assets\app.ico
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
AppMutex=Local\GrouvyaDesktop_SingleInstance_Mutex
CloseApplications=yes

[Files]
Source: "publish\win-x64-v19.9.99\GrouvyaDesktop.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "Assets\WslConnector\*"; DestDir: "{app}\Assets\WslConnector"; Flags: ignoreversion

[Icons]
Name: "{group}\Smart DE"; Filename: "{app}\GrouvyaDesktop.exe"
Name: "{group}\Restore Windows Taskbar"; Filename: "{app}\GrouvyaDesktop.exe"; Parameters: "--restore-taskbar"
Name: "{autodesktop}\Smart DE"; Filename: "{app}\GrouvyaDesktop.exe"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "Create a Desktop shortcut"; GroupDescription: "Additional icons:"
Name: "wslconnector"; Description: "Install Smart DE WSL Connector (.deb / .rpm) into WSL distros"; GroupDescription: "WSL Desktop Integration:"

[Run]
Filename: "{app}\GrouvyaDesktop.exe"; Parameters: "--install-wsl-connector"; StatusMsg: "Installing Smart DE WSL Connector into WSL distros..."; Flags: shellexec runhidden waituntilterminated; Tasks: wslconnector
Filename: "{app}\GrouvyaDesktop.exe"; Description: "Launch Smart DE"; Flags: shellexec nowait postinstall skipifsilent
