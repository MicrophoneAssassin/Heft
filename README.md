<img src="docs/banners/fleece-blocks.svg" width="100%" alt="Heft, in stitched fleece letters on bright sewn panels">

# Heft

A fast, ad-free disk space analyzer for Windows. It shows what is filling a drive as a folder list beside a colour-coded map.

<img src="docs/images/folders.png" alt="Heft in its Dark look, showing a folder list beside a colour-coded map of the files in it">

- Scans without administrator rights. An optional admin scan reads the NTFS file table directly and includes protected folders. Only a small helper is elevated, never the window.
- Largest files, file types, and duplicates compared by content.
- Search such as `report *.mp4 >500mb older:1y -draft`.
- Deleting asks first and uses the Recycle Bin.
- A Clean up menu opens Windows' own tools: Storage settings, cleanup recommendations, Disk Cleanup, Storage Sense, installed apps and the Recycle Bin.
- Three looks, switched with the Look button: Dark, the plain grey one it starts with; Mondrian, neutral surfaces with a bright map; and Fleece, a 90s fleece vest with stitching and a zip. Dark stays dark. The others follow the Windows light or dark setting.

## Gallery

| File types, lit up on the map | Duplicates, compared by content | Search by name, size and age |
| --- | --- | --- |
| [![The File types list with .mp4 picked and its files highlighted on the map](docs/images/types.png)](docs/images/types.png) | [![Groups of identical files and the space their extra copies take](docs/images/duplicates.png)](docs/images/duplicates.png) | [![Search results for mp4 files over 500 MB, largest first](docs/images/search.png)](docs/images/search.png) |

| The Mondrian look | Mondrian in the dark |
| --- | --- |
| [![The folder list and map in the light Mondrian look](docs/images/mondrian-light.png)](docs/images/mondrian-light.png) | [![The folder list and map in the dark Mondrian look](docs/images/mondrian-dark.png)](docs/images/mondrian-dark.png) |

| The Fleece look | Fleece in the dark |
| --- | --- |
| [![The folder list and map in the light Fleece look](docs/images/folders-light.png)](docs/images/folders-light.png) | [![The folder list and map in the dark Fleece look](docs/images/folders-dark.png)](docs/images/folders-dark.png) |

## Download

Get Heft from the [latest release](https://github.com/MicrophoneAssassin/Heft/releases/latest). It needs 64-bit Windows, and there is no installer. Pick one:

- `Heft-standalone.exe` (64 MB) includes .NET, so it runs as is. Not sure which to pick? Get this one. The first start is slower because it unpacks about 120 MB to `%TEMP%\.net`.
- `Heft.exe` (0.3 MB) needs the [.NET 11 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/11.0).

## Build

Needs the .NET 11 SDK on Windows. There are no third-party packages.

```powershell
dotnet run --project Heft -c Release
dotnet run --project Heft.Tests -c Release
dotnet publish Heft -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o App
```

The published `App\Heft.exe` needs the .NET 11 Desktop Runtime. To include .NET instead:

```powershell
dotnet publish Heft -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeAllContentForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o App-standalone
```

`IncludeAllContentForSelfExtract` is needed: without it, WPF fails to load and the app crashes at startup. The SDK's NETSDK1244 warning about it is expected.

## Options

`Heft.exe [folder] [--screen N] [--theme light|dark] [--look dark|mondrian|fleece] [--background]`

`--screen 2` opens the window directly on the second display. `--background` opens it without taking focus. `--look` applies to that run only.

## The admin scan and your account

The optional admin scan starts a second copy of Heft with administrator rights. Any program running under your account can change files in folders you can write to, such as Downloads, so it could swap that copy before you approve it. If you use the admin scan, keep Heft in a folder that needs administrator rights to change, such as `C:\Program Files\Heft`, and use the smaller `Heft.exe`: the standalone one unpacks to `%TEMP%`, which your account can always write to.

The admin scan needs your own account to be an administrator. Approving it with a different account doesn't work.

## Checking the scanner

`Heft.exe --verify C: report.txt`, run as administrator, scans a drive both ways and writes down where they differ. The report contains file names.

## Layout

- `Heft/Core`: scanners, file tree, search, duplicates, Recycle Bin
- `Heft/UI`: treemap, list rows, theme
- `Heft.Tests`: a console program that checks the engine, including a hand-made NTFS volume

## License

[MIT](LICENSE)
