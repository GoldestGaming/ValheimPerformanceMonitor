# Checks the on-screen benchmark status text and its UI lifecycle against stub Unity types (StatusUiStubs.cs).
# Real TextMeshPro rendering still needs an in-game check.
# Run: powershell -NoProfile -ExecutionPolicy Bypass -File tests\Test-Status.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot 'TestCompiler.ps1')
$source = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'StatusUiStubs.cs'))
$source += "`n" + [IO.File]::ReadAllText((Join-Path $root 'src/ValheimPerformanceMonitor.Plugin/StatusTextSchedule.cs')).Replace('using System;', '').Replace('using System.Globalization;', '')
$source += "`n" + [IO.File]::ReadAllText((Join-Path $root 'src/ValheimPerformanceMonitor.Plugin/BenchmarkStatus.cs')).Replace('using TMPro;', '').Replace('using UnityEngine;', '')
$source = "using System.Globalization;`nusing TMPro;`nusing UnityEngine;`n" + $source
# Disambiguate UnityEngine.Object after combining compilation units.
$source = $source.Replace('if (root) Object.Destroy(root);', 'if (root) UnityEngine.Object.Destroy(root);')
$source += @'
public static class StatusChecks
{
    private static int count;
    private static void Check(bool pass, string message) { if (!pass) throw new Exception(message); count++; }
    public static string Run()
    {
        var plan = new ValheimPerformanceMonitor.StatusTextSchedule("  ", 60);
        string text;
        Check(plan.TryGetText(0, out text) && text == "Benchmarking: Default - 0 / 60s", "Default scenario");
        Check(!plan.TryGetText(0.999, out text), "No fractional-second update");
        Check(plan.TryGetText(1, out text) && text.EndsWith("1 / 60s"), "Second boundary");
        Check(plan.TryGetText(5.5, out text) && text.EndsWith("5 / 60s"), "Skip missed seconds without catchup");
        Check(!plan.TryGetText(5.99, out text), "Only once per displayed second");
        plan = new ValheimPerformanceMonitor.StatusTextSchedule(" Ocean\nTest ", 60.5);
        Check(plan.TryGetText(24, out text) && text == "Benchmarking: Ocean Test - 24 / 60.5s", "Name and fractional target");

        var ui = new ValheimPerformanceMonitor.BenchmarkStatus();
        MessageHud.instance = new MessageHud();
        int created = GameObject.Created;
        ui.Prepare(false, "Ocean", 60);
        Check(!ui.Begin() && GameObject.Created == created, "Disabled: no UI creation");
        ui.Complete(true, 10);
        Check(GameObject.Created == created, "Disabled: no completion element");
        ui.Prepare(true, "Ocean", 60);
        var label = TextMeshProUGUI.Last;
        var root = GameObject.LastRoot;
        Check(!root.activeSelf && !label.raycastTarget && !label.richText, "Prewarm hidden/noninteractive");
        Check(label.font == MessageHud.instance.m_messageText.font && label.fontSharedMaterial == MessageHud.instance.m_messageText.fontSharedMaterial, "Shared native upper-left style references");
        Check(label.alignment == TextAlignmentOptions.TopLeft && label.fontSize == MessageHud.instance.m_messageText.fontSize, "Native-size upper-left status");
        Check(label.rectTransform.anchoredPosition.x == 60 && label.rectTransform.anchoredPosition.y == -78 && label.rectTransform.pivot.x == 0 && label.rectTransform.pivot.y == 1, "Position below native bounds with eight-unit gap");
        created = GameObject.Created;
        ui.TryPrepareUI();
        Check(GameObject.Created == created, "Warmup reuses element");
        Check(ui.Begin() && root.activeSelf && label.text.EndsWith("0 / 60s"), "Start shows zero");
        int writes = TextMeshProUGUI.Writes;
        for (int i = 0; i < 10000; i++) ui.TickRecording(0.5);
        Check(TextMeshProUGUI.Writes == writes && GameObject.Created == created, "No within-second UI work");
        // Warm the methods before measuring the full recording controller with UI doubles.
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 200000; i++) ui.TickRecording(i * 59.0 / 200000);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(bytes == 0, "Recording controller host allocations: " + bytes);
        Check(TextMeshProUGUI.Writes - writes == 58 && GameObject.Created == created, "Only changed seconds write text; no capture-time creation");
        ui.Complete(true, 100);
        Check(label.text == "Benchmark Complete" && root.activeSelf, "Timed completion");
        ui.TickIdle(102.99);
        Check(root.activeSelf, "Feedback lifetime");
        ui.TickIdle(103);
        Check(!root.activeSelf, "Feedback expires");
        ui.Prepare(true, "Ocean", 60); ui.Begin(); ui.Complete(false, 200);
        Check(label.text == "Benchmark Stopped", "Manual stop feedback");
        ui.Prepare(true, "Ocean", 60); ui.Begin();
        MessageHud.instance = new MessageHud();
        ui.TickRecording(1);
        Check(root.destroyed && !root.activeSelf && GameObject.Created == created, "HUD replacement disposes without capture-time recreation");
        ui.Prepare(true, "Ocean", 60);
        Check(GameObject.Created == created + 2, "Next warmup binds replacement HUD");
        root = GameObject.LastRoot;
        ui.DisposeUI();
        Check(root.destroyed && !root.activeSelf, "Explicit transition/unload cleanup");
        MessageHud.instance = null;
        ui.Prepare(true, "Ocean", 60);
        Check(!ui.Begin(), "Missing HUD cannot pretend indicator is active");
        MessageHud.instance = new MessageHud();
        ui.Prepare(true, "Forest", 60); ui.Begin();
        root = GameObject.LastRoot;
        UnityEngine.Object.Destroy(MessageHud.instance);
        Check(!ui.TickRecording(1) && root.destroyed, "Destroyed owner cannot leave label on a surviving canvas");
        return "PASS: " + count + " status checks; 200,000 controller ticks allocate zero host bytes with UI doubles. Actual TMP/rendering requires in-game validation.";
    }
}
'@
Add-RoslynType -TypeDefinition $source
[StatusChecks]::Run()
