# Valheim Performance Monitor (VPM)

A BepInEx mod that benchmarks Valheim and finds what slows it down: a slow mod, a game event such as a zone loading, or a busy server. Made for big modpacks.

**Download:** [Hexium](https://valheim.hexium.gg/mods/GoodEnoughForNow/ValheimPerformanceMonitor). What it does and how to use it is on the mod page, also in [docs/mod-page.md](docs/mod-page.md).

![Benchmark tab](docs/screenshots/benchmark.jpg)

## Source layout

- `src/ValheimPerformanceMonitor.Core`: statistics and analysis with no Unity dependency, covered by host tests.
- `src/ValheimPerformanceMonitor.Plugin`: the BepInEx plugin (`Plugin.cs`), the menu (`MenuView.cs`), `Api/` (the public tool API) and `Tools/` (one file per built-in tool).
- `src/ValheimPerformanceMonitor.Preloader`: a BepInEx patcher that timestamps plugin loading for the Load times tool.
- `src/VpmExampleTool`: a small example of a mod that adds a tool through `ValheimPerformanceMonitor.Api`. It is not shipped.

## Build and test

Everything runs in Windows PowerShell 5.1 and compiles with the Visual Studio 2022 Roslyn compiler (`csc.exe`); no .NET SDK project is involved.

1. Copy the `BepInEx/core` folder of [BepInExPack_Valheim](https://valheim.hexium.gg/mods/denikson/BepInExPack_Valheim) to `references/BepInEx/core`. Game and BepInEx DLLs are not in this repository.
2. Build. Pass `-GamePath` if Valheim is not in `E:\Program Files\Steam\steamapps\common\Valheim`, and `-Csc` for another compiler path. The CS1701 warning about the BepInEx mscorlib identity is expected.

```powershell
powershell -NoProfile -File scripts/Build.ps1
powershell -NoProfile -File tests/Run-ToolTests.ps1
powershell -NoProfile -File tests/Run-CollectionTests.ps1
powershell -NoProfile -File tests/Run-ExportTests.ps1
powershell -NoProfile -File tests/Test-Core.ps1
powershell -NoProfile -File tests/Test-Export.ps1
powershell -NoProfile -File tests/Test-Storage.ps1
powershell -NoProfile -File tests/Test-Status.ps1
powershell -NoProfile -File tests/Test-HotPath.ps1
powershell -NoProfile -File scripts/Package.ps1
```

Build outputs go to `outputs/plugin`: `ValheimPerformanceMonitor.dll` (for `BepInEx/plugins`), `ValheimPerformanceMonitor.Preloader.dll` (for `BepInEx/patchers`) and `VpmExampleTool.dll`. `Package.ps1` writes the Thunderstore zip to `outputs/release`.

## More

- [Changelog](package/CHANGELOG.md)
- [Mod page text](docs/mod-page.md) and [FAQ](docs/mod-faq.md), as posted on Hexium.

## License

[MIT](LICENSE)
