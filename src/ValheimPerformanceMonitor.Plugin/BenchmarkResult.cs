using System;
using ValheimPerformanceMonitor.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ValheimPerformanceMonitor
{
    // One home for the tool version: the plugin attribute and every export read it.
    internal static class VersionInfo
    {
        public const string Tool = "1.0.2";
    }

    // Top-level wire names stay compatible with previous exports.
    public sealed class BenchmarkResult
    {
        [JsonProperty("schemaVersion")] public int SchemaVersion { get; set; }
        [JsonProperty("toolVersion")] public string ToolVersion { get; set; }
        [JsonProperty("analysisVersion")] public int AnalysisVersion { get; set; }
        [JsonProperty("benchmark")] public string Benchmark { get; set; }
        [JsonProperty("configuration")] public string Configuration { get; set; }
        [JsonProperty("startedUtc")] public DateTime StartedUtc { get; set; }
        [JsonProperty("requestedSeconds")] public double RequestedSeconds { get; set; }
        [JsonProperty("boundaryElapsedSeconds")] public double BoundaryElapsedSeconds { get; set; }
        [JsonProperty("stopReason")] public string StopReason { get; set; }
        [JsonProperty("qualityFlags")] public string QualityFlags { get; set; }
        [JsonProperty("analysisWarnings")] public string[] AnalysisWarnings { get; set; }
        [JsonProperty("rejectedSamples")] public int RejectedSamples { get; set; }
        [JsonProperty("capacityExceeded")] public bool CapacityExceeded { get; set; }
        [JsonProperty("timingSource")] public string TimingSource { get; set; }
        [JsonProperty("percentileMethod")] public string PercentileMethod { get; set; }
        [JsonProperty("lowFpsMethod")] public string LowFpsMethod { get; set; }
        [JsonProperty("rawFramesFile")] public string RawFramesFile { get; set; }
        [JsonProperty("statistics")] public FrameStatistics Statistics { get; set; }
        [JsonProperty("environment")] public object Environment { get; set; }
        [JsonProperty("limitations")] public string Limitations { get; set; }
        [JsonProperty("collection", NullValueHandling = NullValueHandling.Ignore)] public object Collection { get; set; }
    }

    // Read-only compatibility view. Does not recalculate, manufacture missing metrics, or rewrite files.
    public sealed class SavedBenchmark
    {
        public JObject Document { get; private set; }
        public int? AnalysisVersion { get; private set; }
        public bool AnalysisVersionInferred { get; private set; }
        public double? MedianFps { get { return (double?)Document["statistics"]?["MedianFps"]; } }
        public int? Above8Point33Ms { get { return (int?)Document["statistics"]?["Above8Point33Ms"]; } }
        public bool? InsufficientDuration { get { return (bool?)Document["statistics"]?["InsufficientDuration"]; } }

        public static SavedBenchmark Read(string json)
        {
            var document = JObject.Parse(json);
            if (!(document["statistics"] is JObject)) throw new ArgumentException("Missing statistics object.");
            var result = new SavedBenchmark { Document = document, AnalysisVersion = (int?)document["analysisVersion"] };
            System.Version tool;
            if (!result.AnalysisVersion.HasValue && (int?)document["schemaVersion"] == 1 &&
                System.Version.TryParse((string)document["toolVersion"], out tool) &&
                tool.Major == 0 && tool.Minor == 1 && tool.Build >= 0 && tool.Build <= 8)
            {
                result.AnalysisVersion = 1;
                result.AnalysisVersionInferred = true;
            }
            return result;
        }
    }
}
