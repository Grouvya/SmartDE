$ProgressPreference = "SilentlyContinue"
$root = $PSScriptRoot
$project = [xml](Get-Content (Join-Path $root "GrouvyaDesktop.csproj") -Raw)
$version = $project.Project.PropertyGroup |
    Where-Object { $_.Version } |
    Select-Object -First 1 -ExpandProperty Version
if ([string]::IsNullOrWhiteSpace($version)) {
    throw "Could not read the application version from GrouvyaDesktop.csproj."
}
& (Join-Path $root "publish.ps1")
if ($LASTEXITCODE -ne 0) {
    throw "publish.ps1 failed with exit code $LASTEXITCODE."
}
$dist = Join-Path $root "dist"
New-Item -ItemType Directory -Force -Path $dist | Out-Null
$publishDir = Join-Path $root "publish\win-x64-v$version"
$executable = Join-Path $publishDir "GrouvyaDesktop.exe"
if (-not (Test-Path $executable)) {
    throw "Published executable was not created: $executable"
}
$zip = Join-Path $dist "SmartDE-v$version-win-x64.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path @(
    $executable,
    (Join-Path $root "create_shortcut.ps1"),
    (Join-Path $root "installer.iss"),
    (Join-Path $root "CHANGELOG.md")
) -DestinationPath $zip -CompressionLevel Optimal
Write-Host "Packaged release:" $zip
