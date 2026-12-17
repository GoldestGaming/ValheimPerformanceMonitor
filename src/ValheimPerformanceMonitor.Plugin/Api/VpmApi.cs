using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

// Public API for other mods: add a tool to VPM (a page in the Tools tab, an optional per-run collector, report output).
// Signatures use no Unity types so tools stay simple to write and test. This is API version 1; later versions only add members.
// See src/VpmExampleTool for a complete tool.
namespace ValheimPerformanceMonitor.Api
{
    /// <summary>The benchmark collections a tool can run in. Combine with |.</summary>
    [Flags]
    public enum VpmPresets
    {
        None = 0,
        Quick = 1,
        Standard = 2,
        Full = 4,
        Diagnose = 8,
        StandardAndUp = Standard | Full | Diagnose,
        All = Quick | Standard | Full | Diagnose
    }

    /// <summary>How serious a finding is in the run's summary: Info is context, Notice is worth a look, Warning is a probable problem.</summary>
    public enum VpmSeverity { Info, Notice, Warning }

    /// <summary>Entry point for other mods: register tools, listen for runs and add markers.</summary>
    public static class VpmApi
    {
        /// <summary>The API version this build of VPM implements.</summary>
        public const int ApiVersion = 1;
        private static readonly List<VpmTool> tools = new List<VpmTool>();

        /// <summary>
        /// Raised on the main thread when recording starts. Check <see cref="IsRecording"/> if you track a run in progress.
        /// </summary>
        public static event Action<VpmRunInfo> RunStarted;
        /// <summary>
        /// Raised on the main thread after a run's files are written. It fires only for saved runs: a run that
        /// captured no frames, or whose export failed, gets none (a failed export that F8 later retries and
        /// saves raises it then).
        /// </summary>
        public static event Action<VpmRunInfo> RunFinished;
        // Raised when a tool is registered, so the plugin can build its config switch and menu row.
        internal static event Action<VpmTool> ToolRegistered;

        /// <summary>Every registered tool, built-in and from other mods, in registration order.</summary>
        public static IList<VpmTool> Tools { get { return tools.AsReadOnly(); } }
        /// <summary>True while a benchmark run is recording.</summary>
        public static bool IsRecording { get; internal set; }

        /// <summary>
        /// Adds a tool to VPM. Call it once from your plugin's Awake (declare a BepInDependency on VPM so it loads first).
        /// The id names the tool's settings and its results folder, so it may hold only letters, digits, '-' and '_'.
        /// Throws if the id is empty, holds any other character, or is already registered (ids ignore case).
        /// </summary>
        public static void Register(VpmTool tool)
        {
            if (tool == null) throw new ArgumentNullException(nameof(tool));
            string id = tool.Id;
            if (string.IsNullOrEmpty(id) || !id.All(c => char.IsLetterOrDigit(c) || c == '-' || c == '_'))
                throw new ArgumentException("Tool id must be non-empty and hold only letters, digits, '-' and '_'.", nameof(tool));
            foreach (VpmTool existing in tools)
                if (string.Equals(existing.Id, id, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("A VPM tool with id '" + id + "' is already registered.");
            tools.Add(tool);
            Action<VpmTool> handler = ToolRegistered;
            if (handler != null) handler(tool);
        }

        /// <summary>Returns the registered tool with this id (ignoring case), or null.</summary>
        public static VpmTool Find(string id)
        {
            foreach (VpmTool tool in tools) if (string.Equals(tool.Id, id, StringComparison.OrdinalIgnoreCase)) return tool;
            return null;
        }

        /// <summary>Adds a timestamped marker to the current run (markers.csv). Ignored when no run is recording.</summary>
        public static void Mark(string label)
        {
            Action<string> sink = MarkSink;
            if (sink != null && IsRecording) sink(label);
        }

        internal static Action<string> MarkSink;
        internal static void OnRunStarted(VpmRunInfo info) { Raise(RunStarted, info); }
        internal static void OnRunFinished(VpmRunInfo info) { Raise(RunFinished, info); }

        private static void Raise(Action<VpmRunInfo> handlers, VpmRunInfo info)
        {
            if (handlers == null) return;
            foreach (Action<VpmRunInfo> handler in handlers.GetInvocationList())
            {
                try { handler(info); }
                catch (Exception ex) { ErrorSink?.Invoke("A VPM run event handler failed: " + ex); }
            }
        }

        internal static Action<string> ErrorSink;
    }

    /// <summary>What VPM tells listeners about a run. AverageFps, OnePercentLowFps and ResultFolder are only filled in by RunFinished.</summary>
    public sealed class VpmRunInfo
    {
        /// <summary>The name of the collection that is running (for example Quick, Standard, Full, Diagnose or Custom).</summary>
        public string Preset { get; internal set; }
        /// <summary>The profile label picked on the Benchmark tab (for example "Baseline").</summary>
        public string Profile { get; internal set; }
        /// <summary>The scenario name for the run.</summary>
        public string Scenario { get; internal set; }
        /// <summary>The run length that was asked for, in seconds.</summary>
        public double RequestedSeconds { get; internal set; }
        /// <summary>The folder the run's files were written to.</summary>
        public string ResultFolder { get; internal set; }
        /// <summary>Average frames per second over the run.</summary>
        public double AverageFps { get; internal set; }
        /// <summary>Average FPS of the slowest 1% of frames.</summary>
        public double OnePercentLowFps { get; internal set; }
    }

    /// <summary>A tool module. Subclass it, then pass an instance to <see cref="VpmApi.Register"/> from your plugin's Awake.</summary>
    public abstract class VpmTool
    {
        /// <summary>A short unique word (no spaces or punctuation) used in config and saved data. Do not change it between releases.</summary>
        public abstract string Id { get; }
        /// <summary>The name shown in the menu.</summary>
        public abstract string Label { get; }
        /// <summary>One line saying what the tool does.</summary>
        public virtual string Description { get { return ""; } }
        /// <summary>The collections that run this tool by default. With Custom, the tool's own switch decides.</summary>
        public virtual VpmPresets DefaultIn { get { return VpmPresets.None; } }
        /// <summary>Called at the start of each run. Return a collector, or null when the tool records nothing during runs.</summary>
        public virtual VpmCollector CreateCollector(VpmRunContext context) { return null; }
        /// <summary>False for tools that only work from their page (no switch, not part of runs).</summary>
        public virtual bool HasCollector { get { return true; } }
        /// <summary>The text of the tool's page in the Tools tab. Called while the page is open, so keep it quick.</summary>
        public virtual string PageText() { return Description; }
        /// <summary>Buttons shown on the tool's page.</summary>
        public virtual IList<VpmAction> Actions { get { return new VpmAction[0]; } }
        /// <summary>
        /// Short text while the tool works on its own (for example "Recording route: 12 s"), or null when idle.
        /// Shown next to the tool's name and on the overlay status line.
        /// </summary>
        public virtual string Activity { get { return null; } }
        /// <summary>True when the tool needs <see cref="Tick"/> called every frame outside runs.</summary>
        public virtual bool WantsTick { get { return false; } }
        /// <summary>Per-frame work outside runs; only called while <see cref="WantsTick"/> is true.</summary>
        public virtual void Tick() { }
        // Built-in tools that read other tools' results (the report) finish later.
        internal virtual int FinishOrder { get { return 0; } }
        public override string ToString() { return Id; }
    }

    /// <summary>A button on a tool's page.</summary>
    public sealed class VpmAction
    {
        /// <summary>The button text.</summary>
        public readonly string Label;
        /// <summary>Runs when the button is pressed.</summary>
        public readonly Action Run;
        /// <summary>Optional. When it returns false the button shows but does nothing (for example while recording).</summary>
        public readonly Func<bool> Enabled;
        public VpmAction(string label, Action run, Func<bool> enabled = null) { Label = label; Run = run; Enabled = enabled; }
    }

    /// <summary>
    /// A tool's recorder for one run. OnFrame and OnSample run on the main thread during recording
    /// and must not allocate, so keep them to simple arithmetic on fields.
    /// </summary>
    public abstract class VpmCollector
    {
        /// <summary>Called every frame during the warm-up, before recording starts.</summary>
        public virtual void WarmupTick() { }
        /// <summary>Called once when recording starts. Reset your counters here.</summary>
        public virtual void Begin() { }
        /// <summary>Called for every recorded frame with its index and duration in milliseconds.</summary>
        public virtual void OnFrame(int index, double ms) { }
        /// <summary>Called for every sample row. Fill in the columns you added with <see cref="VpmRunContext.AddSampleColumn"/>.</summary>
        public virtual void OnSample(VpmSampleRow row) { }
        /// <summary>Called once when the run ends. Add your results to the report here.</summary>
        public virtual void Finish(VpmReport report) { }
        /// <summary>Called when the run is over, whether or not it finished normally. Release anything you hold.</summary>
        public virtual void Dispose() { }
    }

    /// <summary>What a tool learns about a run when its collector is created.</summary>
    public sealed class VpmRunContext
    {
        private readonly Func<string, int> addColumn;
        /// <summary>The name of the collection that is running (for example Quick, Standard, Full, Diagnose or Custom).</summary>
        public string Preset { get; private set; }
        /// <summary>The run length that was asked for, in seconds.</summary>
        public double RequestedSeconds { get; private set; }
        /// <summary>How many sample rows are recorded per second.</summary>
        public float SampleRateHz { get; private set; }
        /// <summary>The most frames the run can record; size per-frame arrays with it.</summary>
        public int FrameCapacity { get; private set; }

        internal VpmRunContext(string preset, double seconds, float rate, int frameCapacity, Func<string, int> addColumn)
        {
            Preset = preset; RequestedSeconds = seconds; SampleRateHz = rate; FrameCapacity = frameCapacity; this.addColumn = addColumn;
        }

        /// <summary>
        /// Adds a column to samples.csv and returns its handle for <see cref="VpmSampleRow.Set"/>. Call it from CreateCollector only.
        /// The name is lowercased and cut to letters, digits and underscores; a clash with another column gets a number added.
        /// </summary>
        public int AddSampleColumn(string name) { return addColumn(name); }
    }

    /// <summary>One row of samples.csv, passed to <see cref="VpmCollector.OnSample"/>.</summary>
    public sealed class VpmSampleRow
    {
        private readonly Action<int, double> set;
        /// <summary>Seconds since recording started.</summary>
        public double ElapsedSeconds { get; internal set; }
        internal VpmSampleRow(Action<int, double> set) { this.set = set; }
        /// <summary>Sets this row's value for a column handle from AddSampleColumn. Columns you do not set stay empty.</summary>
        public void Set(int column, double value) { if (column >= 0) set(column, value); }
    }

    /// <summary>One line in the run's findings list.</summary>
    public sealed class VpmFinding
    {
        /// <summary>How serious the finding is.</summary>
        public readonly VpmSeverity Severity;
        /// <summary>The id of the tool that reported the finding, and the finding's text.</summary>
        public readonly string Source, Text;
        public VpmFinding(VpmSeverity severity, string source, string text) { Severity = severity; Source = source; Text = text; }
    }

    /// <summary>What a tool adds to the run's export. Passed to <see cref="VpmCollector.Finish"/>.</summary>
    public sealed class VpmReport
    {
        internal readonly Dictionary<string, object> Values = new Dictionary<string, object>();
        internal readonly List<string> Lines = new List<string>();
        internal readonly List<KeyValuePair<string, Action<TextWriter>>> Files = new List<KeyValuePair<string, Action<TextWriter>>>();
        internal readonly List<VpmFinding> Findings = new List<VpmFinding>();
        internal string Flags = "";
        internal readonly string ToolId;
        /// <summary>How long the run recorded, in seconds.</summary>
        public double DurationSeconds { get; internal set; }
        /// <summary>The values other tools set earlier in Finish (their summary keys), for tools that build on them.</summary>
        public IDictionary<string, object> Collection { get; internal set; }

        internal VpmReport(string toolId) { ToolId = toolId; }

        /// <summary>Adds a named value to your tool's entry in session.json (a number, string, bool, or a dictionary of those).</summary>
        public void Set(string key, object value) { Values[key] = value; }
        /// <summary>Adds a line to summary.txt. Empty lines are ignored.</summary>
        public void AddLine(string line) { if (!string.IsNullOrEmpty(line)) Lines.Add(line); }
        /// <summary>Writes an extra file into the run folder. Give a file name only (no folders). The writer is called when the run is saved.</summary>
        public void AddFile(string name, Action<TextWriter> write)
        {
            if (string.IsNullOrEmpty(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new ArgumentException("Invalid file name.", nameof(name));
            Files.Add(new KeyValuePair<string, Action<TextWriter>>(name, write));
        }
        /// <summary>Adds a short machine-readable flag (for example "gc_capacity_exceeded") to the run's quality flags.</summary>
        public void AddFlag(string flag) { if (!string.IsNullOrEmpty(flag)) Flags += flag.TrimEnd(';') + ";"; }
        /// <summary>Adds a finding for the run's findings list. Write it as a plain sentence that says what to do about it.</summary>
        public void AddFinding(VpmSeverity severity, string text) { if (!string.IsNullOrEmpty(text)) Findings.Add(new VpmFinding(severity, ToolId, text)); }
    }
}
