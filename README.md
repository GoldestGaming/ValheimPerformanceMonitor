# Valheim Performance Monitor (VPM)

A BepInEx mod that benchmarks Valheim and finds what slows it down. This file is the developer readme. The text players see on the mod page is [docs/mod-page.md](docs/mod-page.md); update it together with any user-facing change, and keep planned features out of it. The user-facing changelog is [package/CHANGELOG.md](package/CHANGELOG.md).

Current version: 1.1.0 (export schema 4). Plugin ID `GoodEnoughForNow.ValheimPerformanceMonitor`, API namespace `ValheimPerformanceMonitor.Api`.

## What it contains

- The benchmark: timed runs that record frame times and, depending on the collection (Quick, Standard, Full or Diagnose), memory, hitches, render counters, network, world counts and per-mod cost.
- History: saved runs and a comparison of two or three of them.
- A Tools tab with fifteen tools, built on a public tool API. `src/VpmExampleTool` is a small example of a mod that adds a tool.
- A server-only mode for dedicated servers.

## Source layout

- `src/ValheimPerformanceMonitor.Core`: statistics and analysis with no Unity dependency, covered by host tests.
- `src/ValheimPerformanceMonitor.Plugin`: the BepInEx plugin (`Plugin.cs`), the menu (`MenuView.cs`), `Api/` (the public tool API) and `Tools/` (one file per built-in tool).
- `src/ValheimPerformanceMonitor.Preloader`: a BepInEx patcher that timestamps plugin loading for the Load times tool.
- `src/VpmExampleTool`: the example tool plugin. It is not shipped.

## Build, test, package

Everything runs in Windows PowerShell 5.1. The build and the tests compile with the Visual Studio 2022 Roslyn compiler (`csc.exe`) against the game's own reference assemblies; no .NET SDK project is involved. `Build.ps1` takes `-Csc` for another compiler path and `-GamePath` if Valheim is not in `E:\Program Files\Steam\steamapps\common\Valheim`. `Test-BaselineResults.ps1` and `Test-LegacyResults.ps1` need local reference recordings (`outputs/stage0-0.2.0`, `test-results`) that are not in the repository. The build prints the known CS1701 warning about the BepInEx mscorlib identity; ignore it.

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
powershell -NoProfile -File tests/Test-Impact.ps1
powershell -NoProfile -File tests/Test-BaselineResults.ps1
powershell -NoProfile -File tests/Test-LegacyResults.ps1
powershell -NoProfile -File scripts/Package.ps1
```

Build outputs are in `outputs/plugin`:

- `ValheimPerformanceMonitor.dll` goes in `BepInEx/plugins`.
- `ValheimPerformanceMonitor.Preloader.dll` goes in `BepInEx/patchers`.
- `VpmExampleTool.dll` is the developer sample.

Game and BepInEx DLLs are not distributed. `Package.ps1` writes the Thunderstore zip `outputs/release/ValheimPerformanceMonitor-<version>.zip` (manifest, the mod page as README, changelog, icon, plugin and preloader). Loading under the game's Mono runtime is checked by hand; see [first-run.md](docs/first-run.md).

## Documentation

- [Architecture](docs/architecture.md): the original design, measurement definitions and overhead risks.
- [Validation protocol](docs/validation.md): how to check overhead and compare runs fairly.
- Stage records, oldest first: [Stage 0](docs/stage-0.md) (statistics and the A/B gate), [Stage 1](docs/stage-1.md) (overlay and status), [Stage 2](docs/stage-2.md) (menu), [Stage 3](docs/stage-3.md) (collections, Diagnose, History), [Stage 4](docs/stage-4.md) (1.0: the tool API, all fifteen tools, overhead results).
- Smaller records: [first-run.md](docs/first-run.md), [first-run-validation.md](docs/first-run-validation.md), [repeated-run-validation.md](docs/repeated-run-validation.md), [stage-0-recording-audit.md](docs/stage-0-recording-audit.md), [stage-1-functional-results.md](docs/stage-1-functional-results.md), [overlay-sizing-diagnostic.md](docs/overlay-sizing-diagnostic.md).

The stage and validation files are records of past work. Where a name or menu path in them differs from the current mod, the file says so.
