# Valheim Performance Monitor

Find out why your game stutters. VPM runs a timed benchmark, measures FPS and hitches, and points to the cause: a slow mod, a game event such as a zone loading, or a busy server. It was made for big modpacks, where one slow mod is hard to spot.

## Need to know

- **Client mod.** Works in single player, when hosting and when joining a server. The server doesn't need it; installing it on a dedicated server is optional and is what lets the Server stats tool show the server's side.
- **It changes nothing in your world.** During a benchmark it holds your own time of day, weather and wind steady so runs compare fairly, then puts them back. Only you see this. Turn it off under Settings > Benchmark.
- **Settings** are in the menu (F10 > Settings) or in `BepInEx/config/GoodEnoughForNow.ValheimPerformanceMonitor.cfg`.
- **Results** are saved in `BepInEx/Diagnostics/ValheimPerformanceMonitor`. The newest 20 runs are kept; put a `KEEP.txt` in a run's folder to keep it for good.

## Quick start

1. Load a world and press **F10**.
2. Pick a collection and press **Start benchmark** (or **F8**). After a 5-second warm-up it records for 60 seconds. Stand still, or walk the same path each time.
3. Read the result on the Benchmark tab. Change one thing (a mod, a setting), run again, and compare the two runs on the History tab.

**Keys:** F8 start or stop a benchmark, F9 overlay, F2 overlay detail, F10 menu. Change them under Settings > Controls; VPM warns if another mod uses the same key.

## Collections

How much a benchmark records. Each one adds to the one before.

- **Quick:** FPS, 1% and 0.1% lows, frame times, CPU and memory, hitches (frames far slower than the ones around them), freezes, garbage collection pauses and log errors.
- **Standard:** adds where each frame's time goes, what caused each hitch, memory trend, object counts, server stats, and render, network and world counts.
- **Full:** adds the mod patch list and a position timeline, sampled twice a second.
- **Diagnose:** Standard plus the mod patch list and a ranking of every mod by the time its own code takes per frame (cost only: time a mod saves by skipping or rewriting game code is not counted). Its probes slow the game, so compare its FPS only with other Diagnose runs. To see what a mod really does to your FPS, use the Mod impact tool.
- **Custom:** your own pick, made by ticking tools on the Tools tab or switches under Settings > Collection.

## Tools

Sixteen tools on the Tools tab, each with its own page. Most record as part of the collections above; Load times, Routes, Graphs, Memory by mod and Share report are used from their page, or ticked to record in a benchmark.

- **Finding the cause:** Mod impact (switches one mod off and on while you stand still and measures what it costs or saves; solo worlds only), Hitch causes, Freezes (stalls of 2 seconds or more), Frame breakdown, Errors (with the mod they came from), Mod patches (where two mods change the same game method), Hotkeys (keys used by more than one mod).
- **Memory:** Memory trend (does it keep climbing?), Garbage collection (pauses and the mods that force them), Memory by mod, Object census.
- **Loading and servers:** Load times (startup and world loads, slowest mods), Server stats.
- **Testing:** Routes (record a path once, replay it in every benchmark), Graphs (live frame-time graph and run charts).
- **Getting help:** Share report, one zip with a readable report, the latest run and your logs. Logs can contain your Steam name and folder paths, so check before posting it publicly.

## Overlay

F2 steps the overlay through three levels and back to hidden: Compact (FPS and status), Performance (main thread, render thread and GPU time, and what limits your FPS) and Network (server, players, ping, data and objects). It replaces Valheim's F2 panel; turn off Settings > Overlay > ReplaceF2 to get the vanilla panel and its Kick buttons back.

## Comparing setups

Label runs with a **scenario** (where you are, such as Base or Swamp) and a **profile** (your mod or settings setup, such as No shaders). Tick up to three runs with the same scenario or profile on the History tab: VPM shows the difference in each number and tells you when a change is too small to matter.

## Manual install

Needs [BepInExPack_Valheim](https://valheim.hexium.gg/mods/denikson/BepInExPack_Valheim). Copy `plugins/ValheimPerformanceMonitor.dll` to `BepInEx/plugins` and `patchers/ValheimPerformanceMonitor.Preloader.dll` to `BepInEx/patchers`.
