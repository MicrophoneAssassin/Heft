# Heft

A fast, ad-free disk space analyzer for Windows. It shows what is filling a drive as a folder list beside a colour-coded map.

- Scans without administrator rights. An optional admin scan reads the NTFS file table directly and includes protected folders. Only a small helper is elevated, never the window.
- Largest files, file types, and duplicates compared by content.
- Search such as `report *.mp4 >500mb older:1y -draft`.
- Deleting asks first and uses the Recycle Bin.
- A Clean up menu opens Windows' own tools: Storage settings, cleanup recommendations, Disk Cleanup, Storage Sense, installed apps and the Recycle Bin.
- Follows the Windows light or dark setting.

## Download

Get `Heft.exe` from the [latest release](https://github.com/MicrophoneAssassin/Heft/releases/latest). There is nothing to install, but it needs 64-bit Windows and the [.NET 11 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/11.0).

## Build

Needs the .NET 11 SDK on Windows. There are no third-party packages.

```powershell
dotnet run --project Heft -c Release
dotnet run --project Heft.Tests -c Release
dotnet publish Heft -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o App
```

The published `App\Heft.exe` needs the .NET 11 Desktop Runtime.

## Options

`Heft.exe [folder] [--screen N] [--theme light|dark] [--background]`

`--screen 2` opens the window directly on the second display. `--background` opens it without taking focus.

`Heft.exe --verify C: report.txt`, run as administrator, scans a drive both ways and writes down where they differ. The report contains file names.

## Layout

- `Heft/Core`: scanners, file tree, search, duplicates, Recycle Bin
- `Heft/UI`: treemap, list rows, theme
- `Heft.Tests`: a console program that checks the engine, including a hand-made NTFS volume

## License

[MIT](LICENSE)
