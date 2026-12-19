# Hexium FAQ entries

Posted as separate FAQ entries on the Hexium mod page (title = bold question, body = answer). Hexium lists them alphabetically.

**How do I find the mod that makes my game stutter?** Run a Diagnose benchmark where the stutter happens. Its run on the History tab lists the mods whose own code takes the most time per frame. That is cost only: a mod that skips or rewrites game code, such as a performance mod, can save more time than it uses, so before removing a mod, compare normal runs with and without it. For single hitches, open Hitch causes on the Tools tab.

**Does VPM slow my game?** Installed but idle, not measurably. Quick, Standard and Full benchmarks cost about 1% of frame time or less; Diagnose costs more. The live frame-time graph costs about 6% while it is on screen.

**My FPS changes between runs with the same setup.** That is normal. Use the same place and path each time, and run each setup twice when results are close. VPM calls differences under 1% too small to matter.

**Can other mods add tools?** Yes. Reference `ValheimPerformanceMonitor.dll` and use the `ValheimPerformanceMonitor.Api` namespace to add a tool with its own page, actions and benchmark data.
