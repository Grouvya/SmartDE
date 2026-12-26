$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
dotnet publish "d:\Development\Desktop Environment\GrouvyaDesktop.csproj" `
    -c Release `
    -r win-x64 `
    --self-contained true `
    --no-restore `
    -p:PublishSingleFile=true `
    -p:IncludeAllContentForSelfExtract=true `
    -o "d:\Development\Desktop Environment\publish\win-x64"
