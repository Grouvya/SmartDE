$ProgressPreference = "SilentlyContinue"
& "d:\Development\Desktop Environment\publish.ps1"
$dist = "d:\Development\Desktop Environment\dist"
New-Item -ItemType Directory -Force -Path $dist | Out-Null
$zip = Join-Path $dist "SmartDE-v19.9.2-win-x64.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path @(
    "d:\Development\Desktop Environment\publish\win-x64\GrouvyaDesktop.exe",
    "d:\Development\Desktop Environment\create_shortcut.ps1",
    "d:\Development\Desktop Environment\installer.iss",
    "d:\Development\Desktop Environment\CHANGELOG.md"
) -DestinationPath $zip -CompressionLevel Optimal
Write-Host "Packaged release:" $zip
