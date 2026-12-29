$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
$root = $PSScriptRoot
$project = [xml](Get-Content (Join-Path $root "GrouvyaDesktop.csproj") -Raw)
$version = $project.Project.PropertyGroup |
    Where-Object { $_.Version } |
    Select-Object -First 1 -ExpandProperty Version
if ([string]::IsNullOrWhiteSpace($version)) {
    throw "Could not read the application version from GrouvyaDesktop.csproj."
}
$output = Join-Path $root "publish\win-x64-v$version"
dotnet publish (Join-Path $root "GrouvyaDesktop.csproj") `
    -c Release `
    -r win-x64 `
    --self-contained true `
    --no-restore `
    -p:PublishSingleFile=true `
    -p:IncludeAllContentForSelfExtract=true `
    -o $output
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE."
}
