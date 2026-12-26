$exe = "d:\Development\Desktop Environment\publish\win-x64\GrouvyaDesktop.exe"
$ws = New-Object -ComObject WScript.Shell
foreach ($dir in @(
    [Environment]::GetFolderPath("DesktopDirectory"),
    [Environment]::GetFolderPath("StartMenu")
)) {
    $lnk = $ws.CreateShortcut((Join-Path $dir "GrouvyaDesktop.lnk"))
    $lnk.TargetPath = $exe
    $lnk.WorkingDirectory = Split-Path $exe
    $lnk.IconLocation = "$exe,0"
    $lnk.Save()
}
Write-Host "Shortcuts created on Desktop and Start Menu."
