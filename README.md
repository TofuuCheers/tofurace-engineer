# TofuRace Engineer

Windows x64 racing overlays and race engineer audio for LMU, AC, ACC and AMS2. This release is the standalone 1.5.1 edition.

## Run
Install the Microsoft .NET 10 Desktop Runtime (x64). Download **TofuRace-Engineer-1.5.1.zip** from [Releases](../../releases/latest), extract all three files into one folder and open **TofuRace.exe**. Choose your simulator, then start a driving session. In Settings > Key Bindings, assign a button for Radio Check or use Ctrl+Alt+F8. Use Ctrl+Alt+F9 to toggle the overlays.

## Update
Export your settings from the app, exit, and extract the next portable release into a fresh folder. Run the new executable and import your saved settings if needed. See [CHANGELOG.md](CHANGELOG.md) for simulator-specific behavior.

## Build
On Windows with the .NET 10 SDK, run `dotnet build TofuRace.csproj -c Release`. Run `dotnet run --project tests/TofuRace.Tests.csproj` for the included checks.

## Windows Personal installer

To build the per-user installer, install the .NET 10 SDK and NSIS 3, then run the following from the repository root in PowerShell.

```powershell
dotnet publish .\TofuRace.csproj -c Release -r win-x64 --self-contained false -o .\release\personal
& "${env:ProgramFiles(x86)}\NSIS\makensis.exe" "/DPUBLISH_DIR=$((Resolve-Path .\release\personal).Path)" .\packaging\TofuRace-Personal.nsi
```

The installer creates a Start menu shortcut with the project icon and an uninstall entry for TofuRace Engineer Personal. The client requires Microsoft .NET 10 Desktop Runtime x64.