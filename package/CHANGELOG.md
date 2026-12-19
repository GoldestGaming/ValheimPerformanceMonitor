# Changelog

## 1.1.0

- New tool, Mod impact: switches one mod's per-frame code off and on every few seconds while you stand still, and says how much frame time that mod really costs or saves, with FPS with and without it. Unlike the Diagnose ranking, it also counts time a mod saves, so it finds the mod that lowers your FPS. Test one mod or the top 10. Solo worlds only (single player, or hosting with nobody connected).
- The overlay replaces Valheim's F2 panel: F2 steps it through Compact, Performance (main thread, render thread and GPU time, and what limits your FPS) and Network (server, players, ping, data and objects, as in the F2 panel). F9 still shows or hides it. Settings > Overlay > ReplaceF2 brings back the vanilla panel, which has the Kick buttons.

## 1.0.2

- Diagnose: the ranking is now called "Time in mod code" and says it counts cost only. A mod that skips or rewrites game code, such as a performance mod, can save more than it costs, so a high place in the ranking is not a reason to remove it. Each listed mod shows how many game methods it rewrites.
- Hotkeys: the key-conflict list updates when any mod's keys change, not only VPM's, and leaves out the copies of other mods' keys that a key manager mod keeps.
- The menu opens faster: closing it keeps it ready, so opening it again in the same place skips the rebuild, and the first open finds the game's art in one pass.
- The History and Tools tabs read saved runs once and reuse them until a run changes, and update only while they are shown.
- Smoother frames: VPM's on-screen drawing runs only while the overlay, the menu or a tool's graph is up, and the overlay re-measures only when its text changes.
- Smaller download: a smaller icon and a leaner DLL.

## 1.0.1

- New plugin ID `GoodEnoughForNow.ValheimPerformanceMonitor`, and the API namespace is now `ValheimPerformanceMonitor.Api`. Mods that add tools need to update their `BepInDependency` and `using` lines.
- Settings move to `GoodEnoughForNow.ValheimPerformanceMonitor.cfg` automatically on first start; nothing to redo.
- The shared-key warning points to Settings > Controls in the VPM menu.
- Fixed: a locked or unreadable run folder could stop the History tab from listing runs.
- Fixed: if another mod overloaded a game method VPM watches, the hitch-cause and load-time hooks after it were skipped. Only that one method is skipped now.
- Fixed: a garbage collection forced on a background thread could hide one forced by a mod on the main thread.
- Fixed: the export-failed note repeated on every retry and always named F8 even when the key was changed.
- Tool ids from other mods may hold only letters, digits, '-' and '_', since they name folders and settings.
- The overlay hint and last result say "Benchmark" instead of "Test".
- New icon.

## 1.0.0

The complete diagnostic tool. Everything from 0.5.0 stays; fifteen tools are added on a public tool API.

- Tools tab in the VPM menu. Each tool has its own page, actions and, where it records data, a collector that joins benchmark runs.
- Load times: how long startup and each world load took, and which mods loaded slowest.
- Scripted routes: record a path once, then replay it in benchmarks to compare setups on the same route.
- Graphs: a live frame-time graph on screen, and charts of the latest run.
- Server stats: the server's FPS, players, objects, RPC traffic and bandwidth during runs (needs VPM on the server).
- Errors: errors, warnings and exceptions from mods and the game, and which mod they came from.
- Freezes: stalls of 2 seconds or more and what the game was doing at the time.
- Hitch causes: names the game event in each hitch's frame (zone spawn, location or dungeon build, save, object burst, asset bundle load).
- Frame breakdown: scripts, coroutines, physics, animation, rendering and present per frame, timed by stamps in the player loop (works in release builds, which hide the profiler markers).
- Memory trend: whether memory settles or keeps climbing over a session or a run.
- Garbage collection: collections per minute, the pause each one caused, allocation rate, heap before and after, and a gc.csv per run. Flags stutter-length pauses and mods that call GC.Collect.
- Memory by mod: measures the managed memory each mod's fields and components keep alive, with a CSV of every field.
- Mod patches: which mods patch which game methods, and where two mods change the same method.
- Object census: loaded objects by kind, overall and within 64 m of you.
- Share report: one zip with a readable report, the latest run and the logs.
- Hotkeys: keys that more than one mod uses. VPM warns at startup (log and overlay) when another mod shares its keys, because one press runs both mods' actions.
- Public API (`ValheimPerformanceMonitor.Api`): other mods can add tools with pages, actions and run collectors.
- Dedicated servers: VPM runs in server-only mode, without the menu, and answers server stats requests.
- Tools report what they are doing (route recording, a route series) on the menu status line and the overlay through the `VpmTool.Activity` property.
- Scripted route series remember their setup (profile and collection) and the comparison says what changed between series; route series refuse the Diagnose collection so runs stay comparable. `VpmRunInfo.Profile` names the active profile.
- Diagnose crash guard: a method whose patch crashed the game on the last attempt is skipped next time, with the whole type skipped when Mono fails on the class; mods with a missing dependency are left out before patching. Main-menu methods are skipped once a world is loaded.
- Diagnose shows its probe removal progress after a run instead of Ready.
- Errors keep their own message budget, so startup chatter cannot push real errors out; the list puts exceptions first.
- Freezes give their time as minutes after launch and keep startup, loading and in-world stalls apart.
- Frame breakdown includes the wait for the next frame. Process memory comes from the OS.
- Every run's findings (warnings first) are written to summary.txt and shown in the end-of-run overlay, not only in session.json.
- Menu and overlay rework: the hotkey line reads "F8 Start/Stop Test | F9 Overlay | F10 Menu"; the end-of-run overlay shows only the core numbers, with full results in the menu.
- The time and weather lock fades in and out over 2.5 seconds.
- Scenario and profile ship with only Default; "+ Add new" in each dropdown adds a name from the menu. Clicking away closes an open dropdown.
- History rows look like crafting-list entries; clicking a run opens it with all its metrics.
- Settings list every config entry, with an editor and a Reset button on each row. The mouse wheel scrolls a fixed step per notch.
- The clear-runs confirmation has Yes on the left.
- Text fields in the VPM menu accept typing again (key events were being swallowed while the menu was open).
- The overlay shows the average over the last 240 frames again.
- Time lock and weather lock are separate settings (the old combined setting carries over to both).
- Profile starts as Default; old Baseline values move to Default.
- History: tick up to three runs to compare them side by side. The first column is the baseline and MAKE BASELINE swaps another run in; runs that share neither the scenario nor the profile are dimmed. CLEAR SELECTED unticks all.
- Settings use a configuration-manager layout: section header bars, checkboxes, sliders with a value box, and key buttons with Clear.
- The menu tabs sit on an orange rule, with each page in dark panels below it.
- Settings: step buttons on every slider, stepping through a set list of values per setting; hitch threshold is set as a framerate (5 to 120 FPS). Slider text holds the chosen value while dragging. Keep newest runs goes up to 1000. "Available" scenario and profile lists include Default. Wind lock is its own checkbox (on by default). RESET ALL SETTINGS, with a confirmation, resets everything except scenario, profile and the Available lists.
- History: comparisons show the percentage difference and each run's flags; list rows carry a flag icon by severity (red for problems such as a too-short or paused run, blue for notes such as Diagnose). A single run groups its metrics by category, and clicking an open run again closes it.
- Tools page uses the Settings layout: recording and other tools in sections, a Record checkbox and OPEN on each row, and the tool's description on hover.
- Benchmark tab: "Ready to benchmark" and "Last result" are section headers; the last result shows average and 1% low FPS, frame times, slow frames, duration and flags; Scenario and Profile explain themselves on hover.
- The menu panel is slightly larger, with lighter inner panels.
- Server stats measure bandwidth from the RPC packages sent and received when the server's sockets report none, which is the case on a dedicated Steam server.
- Mod patches names only the mods behind a risk (the transpilers or the skipping prefixes), not every mod that patches the method.
- Overhead, measured with PresentMon on a large modpack (five 60-second runs per condition, compared with VPM removed): Quick, Standard and Full runs each within about 1% of the average frame time (Standard +1.1%, the highest); a Full run with overlay and live graph on +0.2%, because the graph hides itself while a run records; installed but idle no slower; the live graph shown outside runs about 6%.
- Allocation figures now work on Valheim's Mono, which has no per-thread counter: they come from GC heap growth and are labelled approximate.
- Diagnose: per-mod allocation ranking (top allocators), and a steadier probe-cost calibration.

## 0.5.0

Collections (Quick, Standard, Full, Diagnose), per-mod Diagnose ranking, hitch list, History comparison with a significance verdict.

## 0.4.0

In-world VPM menu (Benchmark, History, Settings), time and weather locked during runs, saved menu choices.

## 0.3.x

Overlay and status text refinements, run storage with retention.

## 0.2.0

Accepted performance baseline: frame capture and statistics.
