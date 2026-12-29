; Inno Setup Script for Smart DE v19.9.221 (Ember Edition)
[Setup]
; Matches the implicit AppId used by earlier releases (AppName) so setup
; upgrades or reinstalls cleanly in place.
AppId=Smart DE
AppName=Smart DE
AppVersion=19.9.221
AppCopyright=Copyright: Grouvya! 2026
AppPublisher=Grouvya
PrivilegesRequired=admin
DefaultDirName={autopf}\Smart DE
UsePreviousAppDir=yes
DefaultGroupName=Smart DE
OutputDir=dist
OutputBaseFilename=SmartDE-v19.9.221-Setup-Ember
SetupIconFile=Assets\app.ico
UninstallDisplayIcon={app}\GrouvyaDesktop.exe
WizardImageFile=Assets\installer-wizard.bmp
WizardSmallImageFile=Assets\installer-small.bmp
WizardImageStretch=no
WizardImageBackColor=$1A1614
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Let Windows Restart Manager close Smart DE when reinstalling its executable.
CloseApplications=force
CloseApplicationsFilter=GrouvyaDesktop.exe
RestartApplications=no
ChangesEnvironment=yes

[Files]
Source: "publish\win-x64-v19.9.221\GrouvyaDesktop.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "Assets\Wallpapers\*.png"; DestDir: "{app}\Assets\Wallpapers"; Flags: ignoreversion
Source: "Assets\WslConnector\*"; DestDir: "{app}\Assets\WslConnector"; Flags: ignoreversion
Source: "Assets\FlipperLogin\FlipperCredentialProvider.dll"; DestDir: "{app}\Assets\FlipperLogin"; Flags: ignoreversion
Source: "Assets\FlipperLogin\FlipperCredentialProvider.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "Assets\installer-restore.ico"; DestDir: "{app}\Assets"; Flags: ignoreversion
Source: "Assets\installer-uninstall.ico"; DestDir: "{app}\Assets"; Flags: ignoreversion

[Icons]
Name: "{group}\Smart DE"; Filename: "{app}\GrouvyaDesktop.exe"
Name: "{group}\Restore Windows Taskbar"; Filename: "{app}\GrouvyaDesktop.exe"; Parameters: "--restore-taskbar"; IconFilename: "{app}\Assets\installer-restore.ico"
Name: "{group}\Uninstall Smart DE"; Filename: "{uninstallexe}"; IconFilename: "{app}\Assets\installer-uninstall.ico"
Name: "{autodesktop}\Smart DE"; Filename: "{app}\GrouvyaDesktop.exe"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "Create a Desktop shortcut"; GroupDescription: "Additional icons:"
Name: "wslconnector"; Description: "Install Smart DE WSL Connector (.deb / .rpm) into WSL distros"; GroupDescription: "WSL Desktop Integration:"
Name: "installffmpeg"; Description: "Install FFmpeg (via winget) and add it to PATH for Screen Recording"; GroupDescription: "Media & Screen Recording:"
Name: "desktopreplacement"; Description: "Use Smart DE desktop, taskbar, and Start menu (keep Windows shell services)"; GroupDescription: "Windows desktop integration:"
Name: "resetuserdata"; Description: "Delete Smart DE settings and saved customizations for a clean start"; GroupDescription: "Clean install:"; Flags: unchecked

[Code]
procedure InitializeWizard();
var
  BgColor, SurfaceColor, CreamColor, MutedColor, AccentColor, MintColor: TColor;
begin
  { High-readability Ember Studio palette (Inno/Windows BGR hex: $BBGGRR) }
  BgColor := $1A1614;       { #14161A — deep crisp charcoal background }
  SurfaceColor := $2E2723;  { #23272E — clearly elevated card/input surface }
  CreamColor := $EFF7FA;    { #FAF7EF — primary text (~14:1 contrast) }
  MutedColor := $CEC9C4;    { #C4C9CE — secondary text (~9:1 contrast) }
  AccentColor := $75ADFF;   { #FFAD75 — warm Ember peach }
  MintColor := $C1DD88;     { #88DDC1 — Ember mint status }

  WizardForm.Color := BgColor;
  WizardForm.Font.Name := 'Segoe UI';
  WizardForm.Font.Color := CreamColor;

  WizardForm.WelcomePage.Color := BgColor;
  WizardForm.FinishedPage.Color := BgColor;
  WizardForm.InnerPage.Color := BgColor;
  WizardForm.MainPanel.Color := SurfaceColor;
  WizardForm.PageNameLabel.Font.Color := AccentColor;
  WizardForm.PageNameLabel.Font.Style := [fsBold];
  WizardForm.PageDescriptionLabel.Font.Color := MutedColor;

  WizardForm.WelcomeLabel1.Font.Color := AccentColor;
  WizardForm.WelcomeLabel2.Font.Color := CreamColor;
  WizardForm.FinishedHeadingLabel.Font.Color := MintColor;
  WizardForm.FinishedLabel.Font.Color := CreamColor;

  WizardForm.SelectDirLabel.Font.Color := CreamColor;
  WizardForm.SelectDirBrowseLabel.Font.Color := MutedColor;
  WizardForm.DiskSpaceLabel.Font.Color := MutedColor;
  WizardForm.DirEdit.Color := SurfaceColor;
  WizardForm.DirEdit.Font.Color := CreamColor;

  WizardForm.SelectComponentsLabel.Font.Color := CreamColor;
  WizardForm.ComponentsDiskSpaceLabel.Font.Color := MutedColor;
  WizardForm.SelectStartMenuFolderLabel.Font.Color := CreamColor;
  WizardForm.SelectStartMenuFolderBrowseLabel.Font.Color := MutedColor;
  WizardForm.GroupEdit.Color := SurfaceColor;
  WizardForm.GroupEdit.Font.Color := CreamColor;

  WizardForm.SelectTasksLabel.Font.Color := CreamColor;
  WizardForm.TasksList.Color := SurfaceColor;
  WizardForm.TasksList.Font.Color := CreamColor;
  WizardForm.ReadyLabel.Font.Color := CreamColor;
  WizardForm.ReadyMemo.Color := SurfaceColor;
  WizardForm.ReadyMemo.Font.Color := CreamColor;

  WizardForm.StatusLabel.Font.Color := AccentColor;
  WizardForm.FilenameLabel.Font.Color := MutedColor;
  WizardForm.RunList.Color := SurfaceColor;
  WizardForm.RunList.Font.Color := CreamColor;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode, Attempt: Integer;
  OldExe, OldDll, AppDir: String;
begin
  Result := '';
  AppDir := ExpandConstant('{app}');
  OldExe := AppDir + '\GrouvyaDesktop.exe';
  OldDll := AppDir + '\FlipperCredentialProvider.dll';

  if FileExists(OldExe) then
  begin
    { 1. Stop running Smart DE watchdog/service cleanly }
    Exec(OldExe, '--stop-service', AppDir, SW_HIDE, ewWaitUntilTerminated, ResultCode);
    if WizardIsTaskSelected('resetuserdata') and (ResultCode <> 0) then
    begin
      Result := 'The previous Smart DE watchdog could not be stopped. The clean install was cancelled to protect your settings.';
      Exit;
    end;

    { 2. Force-close any leftover GrouvyaDesktop.exe process (NO /T so we never kill Setup if launched from Smart DE!) }
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM GrouvyaDesktop.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Sleep(450);

    { 3. Remove previous executable and retry briefly if a lock is releasing }
    for Attempt := 1 to 6 do
    begin
      if not FileExists(OldExe) then Break;
      DeleteFile(OldExe);
      if FileExists(OldExe) then
        Sleep(400);
    end;

    { 4. Explicitly verify the previous version was deleted before installing }
    if FileExists(OldExe) then
    begin
      Result := 'Setup verified that the previous version of Smart DE (' + OldExe + ') could not be deleted. Close any running Smart DE windows or restart your PC, then run this installer again.';
      Exit;
    end;
  end;

  { Best-effort cleanup of previous credential provider copy at app root }
  if FileExists(OldDll) then
    DeleteFile(OldDll);
end;

procedure AddDirToSystemPath(const DirToAdd: String);
var
  CurrentPath, UpperPath, UpperDir: String;
begin
  if not RegQueryStringValue(HKEY_LOCAL_MACHINE,
    'SYSTEM\CurrentControlSet\Control\Session Manager\Environment', 'Path', CurrentPath) then
    CurrentPath := '';

  UpperPath := ';' + Uppercase(CurrentPath) + ';';
  UpperDir := ';' + Uppercase(DirToAdd) + ';';
  if Pos(UpperDir, UpperPath) > 0 then Exit;

  if (CurrentPath <> '') and (CurrentPath[Length(CurrentPath)] <> ';') then
    CurrentPath := CurrentPath + ';';
  CurrentPath := CurrentPath + DirToAdd;

  RegWriteExpandStringValue(HKEY_LOCAL_MACHINE,
    'SYSTEM\CurrentControlSet\Control\Session Manager\Environment', 'Path', CurrentPath);
end;

procedure EnsureFfmpegInstalled();
var
  ResultCode: Integer;
  LocalFfmpegDir, WingetLinksDir: String;
begin
  LocalFfmpegDir := ExpandConstant('{app}\Tools\ffmpeg');
  if FileExists(LocalFfmpegDir + '\ffmpeg.exe') then
  begin
    AddDirToSystemPath(LocalFfmpegDir);
    Exit;
  end;

  { Check if ffmpeg is already available in PATH }
  if Exec(ExpandConstant('{sys}\where.exe'), 'ffmpeg.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0) then
    Exit;

  { Install official Gyan.FFmpeg via winget (run as original user so winget works reliably) }
  Exec(ExpandConstant('{cmd}'), '/c winget install --id Gyan.FFmpeg -e --silent --accept-package-agreements --accept-source-agreements', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);

  { Ensure WinGet Links directory is present on system PATH so Smart DE sees ffmpeg immediately }
  WingetLinksDir := ExpandConstant('{localappdata}\Microsoft\WinGet\Links');
  if FileExists(WingetLinksDir + '\ffmpeg.exe') then
    AddDirToSystemPath(WingetLinksDir);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and WizardIsTaskSelected('installffmpeg') then
    EnsureFfmpegInstalled();
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if (CurPageID = wpSelectTasks) and not WizardIsTaskSelected('desktopreplacement') then
  begin
    MsgBox('Smart DE desktop, taskbar, and Start menu integration is required to install Smart DE.', mbError, MB_OK);
    Result := False;
  end;
end;

[Run]
Filename: "{app}\GrouvyaDesktop.exe"; Parameters: "--install-wsl-connector"; StatusMsg: "Installing Smart DE WSL Connector into WSL distros..."; Flags: shellexec runhidden waituntilterminated; Tasks: wslconnector
Filename: "{app}\GrouvyaDesktop.exe"; Parameters: "--clean-user-data"; StatusMsg: "Removing Smart DE settings and saved customizations..."; Flags: shellexec runhidden waituntilterminated runasoriginaluser; Tasks: resetuserdata
Filename: "{app}\GrouvyaDesktop.exe"; Parameters: "--enable-desktop-replacement"; StatusMsg: "Saving Smart DE desktop integration preference..."; Flags: shellexec runhidden waituntilterminated runasoriginaluser; Tasks: desktopreplacement
Filename: "{app}\GrouvyaDesktop.exe"; Parameters: "--install-service"; StatusMsg: "Installing startup and crash recovery..."; Flags: shellexec runhidden waituntilterminated; Tasks: desktopreplacement

[UninstallRun]
Filename: "{app}\GrouvyaDesktop.exe"; Parameters: "--uninstall-service"; StatusMsg: "Stopping Smart DE startup and crash recovery..."; Flags: shellexec runhidden waituntilterminated; RunOnceId: "RemoveSmartDEWatchdog"
Filename: "{app}\GrouvyaDesktop.exe"; Parameters: "--restore-native-shell --smartde-roaming-appdata ""{userappdata}"" --smartde-local-appdata ""{localappdata}"""; StatusMsg: "Restoring native Windows desktop and taskbar..."; Flags: shellexec runhidden waituntilterminated; RunOnceId: "RestoreNativeWindowsShell"
