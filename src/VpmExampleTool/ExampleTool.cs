using System.Collections.Generic;
using System.Globalization;
using BepInEx;
using ValheimPerformanceMonitor.Api;

[assembly: System.Reflection.AssemblyTitle("VPM Example Tool")]
[assembly: System.Reflection.AssemblyVersion("1.0.0")]

// A complete VPM tool written against the public API only. Copy this file to start your own.
namespace VpmExample
{
    [BepInPlugin("com.example.vpmexampletool", "VPM Example Tool", "1.0.0")]
    [BepInDependency("GoodEnoughForNow.ValheimPerformanceMonitor")]
    public sealed class ExamplePlugin : BaseUnityPlugin
    {
        private void Awake()
        {
            var tool = new SlowFrameTool();
            VpmApi.Register(tool);
            VpmApi.RunFinished += tool.OnRunFinished;
        }
    }

    // Counts frames slower than 50 ms: a samples.csv column, a value in session.json, a line in
    // summary.txt, a small file, a finding and a page with two actions.
    public sealed class SlowFrameTool : VpmTool
    {
        private string lastRun = "No run yet.";

        public override string Id { get { return "exampleSlowFrames"; } }
        public override string Label { get { return "Example: slow frames"; } }
        public override string Description { get { return "Counts frames over 50 ms. An example of a tool added by another mod."; } }
        // Not in any preset: players switch it on under Settings > Tools, which makes the collection Custom.
        public override VpmPresets DefaultIn { get { return VpmPresets.None; } }

        public override VpmCollector CreateCollector(VpmRunContext context) { return new Collector(context); }

        public override string PageText()
        {
            return Description + "\n\nLast run: " + lastRun + "\n\nAdd marker writes a line to markers.csv while a benchmark records.";
        }

        public override IList<VpmAction> Actions
        {
            get
            {
                return new[]
                {
                    new VpmAction("Add marker", () => VpmApi.Mark("example marker"), () => VpmApi.IsRecording),
                    new VpmAction("Clear note", () => lastRun = "Cleared.")
                };
            }
        }

        internal void OnRunFinished(VpmRunInfo run)
        {
            lastRun = run.Preset + ", " + run.AverageFps.ToString("F1", CultureInfo.InvariantCulture) + " FPS, saved to " + run.ResultFolder;
        }

        private sealed class Collector : VpmCollector
        {
            private readonly int column;
            private int slow, slowSinceSample, frames;

            public Collector(VpmRunContext context) { column = context.AddSampleColumn("example_slow_frames"); }

            public override void Begin() { slow = slowSinceSample = frames = 0; }

            public override void OnFrame(int index, double ms)
            {
                frames++;
                if (ms > 50) { slow++; slowSinceSample++; }
            }

            public override void OnSample(VpmSampleRow row)
            {
                row.Set(column, slowSinceSample);
                slowSinceSample = 0;
            }

            public override void Finish(VpmReport report)
            {
                report.Set("slowFrames", slow);
                report.AddLine("Example: " + slow.ToString(CultureInfo.InvariantCulture) + " frames over 50 ms.");
                int total = slow, all = frames;
                report.AddFile("example.txt", w => w.WriteLine("frames=" + all + " slow=" + total));
                if (frames > 0 && slow * 100 > frames) report.AddFinding(VpmSeverity.Notice, "More than 1% of frames took over 50 ms.");
            }
        }
    }
}
