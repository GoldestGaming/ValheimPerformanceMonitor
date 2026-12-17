using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using HarmonyLib;
using ValheimPerformanceMonitor.Api;
using ValheimPerformanceMonitor.Core;
using UnityEngine;

namespace ValheimPerformanceMonitor.Tools
{
    // Scripted routes: record a walk once, then replay it exactly (position and view) inside
    // benchmarks so two setups can be compared on the same path (A/B).
    internal sealed class RoutesTool : VpmTool
    {
        private enum State { Idle, Recording, Preview, Warmup, Running, Gap }
        private sealed class SeriesRun { public int Series; public string Route; public int Run; public double Fps, Low; public string Folder; public DateTime When; public string Setup; }

        private const int SeriesLength = 3;
        private const double GapSeconds = 3;
        private State state = State.Idle;
        private readonly List<RoutePoint> recording = new List<RoutePoint>();
        private double recordStart, nextPoint;
        private List<string> routeFiles = new List<string>();
        private int selected;
        private List<RoutePoint> route;
        private string routeName = "";
        private double playStart, gapEnd;
        private int hint, runIndex, seriesNumber;
        private readonly List<SeriesRun> results = new List<SeriesRun>();
        private string message = "";
        private bool loaded;

        private static AccessTools.FieldRef<Player, Quaternion> lookYaw;
        private static AccessTools.FieldRef<Player, float> lookPitch;
        private static AccessTools.FieldRef<Player, Rigidbody> body;
        private static AccessTools.FieldRef<Player, float> maxAirAltitude;
        private static bool fieldsTried;

        public override string Id { get { return "routes"; } }
        public override string Label { get { return "Scripted routes"; } }
        public override string Description { get { return "Record a path once, then replay it in benchmarks to compare setups on the same route."; } }
        public override bool HasCollector { get { return false; } }
        public override bool WantsTick { get { return true; } }

        public RoutesTool()
        {
            VpmApi.RunStarted += OnRunStarted;
            VpmApi.RunFinished += OnRunFinished;
        }

        private static string Folder { get { return ToolServices.Folder("routes"); } }
        private bool InWorld { get { return Player.m_localPlayer != null && ZNetScene.instance != null && !ToolServices.InLoadingScreen(ZNetScene.instance); } }
        private bool SeriesActive { get { return state == State.Warmup || state == State.Running || state == State.Gap; } }

        public override IList<VpmAction> Actions
        {
            get
            {
                return new[]
                {
                    new VpmAction(state == State.Recording ? "Stop recording" : "Record route", ToggleRecord, () => InWorld && (state == State.Idle || state == State.Recording) && !ToolServices.Busy),
                    new VpmAction("Next route", NextRoute, () => state == State.Idle && routeFiles.Count > 1),
                    new VpmAction(state == State.Preview ? "Stop playing" : "Play route", TogglePreview, () => InWorld && (state == State.Idle || state == State.Preview) && routeFiles.Count > 0 && !ToolServices.Busy),
                    new VpmAction(SeriesActive ? "Stop benchmarks" : "Benchmark x" + SeriesLength, ToggleSeries, () => SeriesActive || (InWorld && state == State.Idle && routeFiles.Count > 0 && !ToolServices.Busy))
                };
            }
        }

        private void LoadList()
        {
            loaded = true;
            try
            {
                routeFiles = Directory.GetFiles(Folder, "route-*.csv").OrderBy(f => RouteNumber(f)).ToList();
                LoadResults();
            }
            catch (Exception ex) { message = "Could not read routes: " + ex.Message; }
            if (selected >= routeFiles.Count) selected = Math.Max(0, routeFiles.Count - 1);
        }

        private static int RouteNumber(string file)
        {
            int n;
            string stem = Path.GetFileNameWithoutExtension(file).Substring("route-".Length);
            return int.TryParse(stem, NumberStyles.Integer, CultureInfo.InvariantCulture, out n) ? n : int.MaxValue;
        }

        private static string NameOf(string file) { return "Route " + Path.GetFileNameWithoutExtension(file).Substring("route-".Length); }

        private bool LoadSelected()
        {
            if (routeFiles.Count == 0) return false;
            try
            {
                List<RoutePoint> points = RoutePath.Parse(File.ReadAllText(routeFiles[selected]));
                if (points.Count < 2) { message = NameOf(routeFiles[selected]) + " has fewer than 2 points."; return false; }
                route = points;
                routeName = NameOf(routeFiles[selected]);
                hint = 0;
                return true;
            }
            catch (Exception ex) { message = "Could not load the route: " + ex.Message; return false; }
        }

        private void NextRoute()
        {
            if (routeFiles.Count == 0) return;
            selected = (selected + 1) % routeFiles.Count;
            message = "";
        }

        private static void FindFields()
        {
            if (fieldsTried) return;
            fieldsTried = true;
            lookYaw = Ref<Quaternion>("m_lookYaw");
            lookPitch = Ref<float>("m_lookPitch");
            body = Ref<Rigidbody>("m_body");
            maxAirAltitude = Ref<float>("m_maxAirAltitude");
        }

        private static AccessTools.FieldRef<Player, T> Ref<T>(string name)
        {
            try
            {
                var field = AccessTools.Field(typeof(Player), name);
                if (field == null || field.IsStatic || field.FieldType != typeof(T)) { ToolServices.Log.LogWarning("Routes: Player." + name + " not found as " + typeof(T).Name + "."); return null; }
                return AccessTools.FieldRefAccess<Player, T>(field);
            }
            catch (Exception ex) { ToolServices.Log.LogWarning("Routes: Player." + name + ": " + ex.Message); return null; }
        }

        private void ToggleRecord()
        {
            if (state == State.Recording) { StopRecording(); return; }
            FindFields();
            recording.Clear();
            recordStart = Time.unscaledTimeAsDouble;
            nextPoint = 0;
            state = State.Recording;
            message = "";
        }

        private void StopRecording()
        {
            state = State.Idle;
            AddPoint(true);
            if (recording.Count < 2 || RoutePath.Duration(recording) < 5) { message = "Route too short (needs 5 s or more). Not saved."; return; }
            int number = 1;
            foreach (string f in routeFiles) number = Math.Max(number, RouteNumber(f) + 1);
            string path = Path.Combine(Folder, "route-" + number.ToString(CultureInfo.InvariantCulture) + ".csv");
            try
            {
                File.WriteAllText(path, RoutePath.Format(recording), new UTF8Encoding(false));
                LoadList();
                selected = Math.Max(0, routeFiles.IndexOf(path));
                message = "Saved Route " + number + "." + (RoutePath.Length(recording) < 5 ? " It moves under 5 m, so replays measure one spot." : "");
            }
            catch (Exception ex) { message = "Could not save the route: " + ex.Message; }
        }

        private void AddPoint(bool force)
        {
            Player p = Player.m_localPlayer;
            if (p == null) return;
            double t = Time.unscaledTimeAsDouble - recordStart;
            Vector3 pos = p.transform.position;
            float yaw = lookYaw != null ? lookYaw(p).eulerAngles.y : p.transform.eulerAngles.y;
            float pitch = lookPitch != null ? lookPitch(p) : 0;
            var point = new RoutePoint(t, pos.x, pos.y, pos.z, yaw, pitch);
            if (force || RoutePath.WorthAdding(recording, point, 0.1, 0.05f, 0.5f))
            {
                if (force && recording.Count > 0 && recording[recording.Count - 1].T >= t) return;
                recording.Add(point);
            }
        }

        private void TogglePreview()
        {
            if (state == State.Preview) { StopReplay("Stopped."); return; }
            if (!LoadSelected()) return;
            FindFields();
            playStart = Time.unscaledTimeAsDouble;
            state = State.Preview;
            VpmPlayerAndCameraInput.ReplayActive = true;
            message = "Playing " + routeName + " (loops). Press Stop playing to end.";
        }

        private void ToggleSeries()
        {
            if (SeriesActive) { AbortSeries("Stopped by you."); return; }
            if (ToolServices.Host.DiagnoseSelected) { message = "Pick Quick, Standard or Full on the Benchmark tab first. Diagnose probes slow the game, so route runs would not compare."; return; }
            if (!LoadSelected()) return;
            FindFields();
            seriesNumber = results.Count == 0 ? 1 : results.Max(r => r.Series) + 1;
            runIndex = 0;
            VpmPlayerAndCameraInput.ReplayActive = true;
            StartRun();
        }

        private void StartRun()
        {
            ToolServices.Host.ScenarioOverride = routeName;
            ToolServices.Host.SecondsOverride = (float)Math.Max(10, RoutePath.Duration(route));
            Place(0);
            if (!ToolServices.Host.StartBenchmarkFromTool()) { AbortSeries("A benchmark is already running."); return; }
            state = State.Warmup;
            message = routeName + ": warming up for run " + (runIndex + 1) + " of " + SeriesLength + ".";
        }

        private void OnRunStarted(VpmRunInfo run)
        {
            if (state != State.Warmup) return;
            state = State.Running;
            playStart = Time.unscaledTimeAsDouble;
            hint = 0;
            message = routeName + ": run " + (runIndex + 1) + " of " + SeriesLength + " recording.";
        }

        private void OnRunFinished(VpmRunInfo run)
        {
            if (state != State.Running) return;
            results.Add(new SeriesRun { Series = seriesNumber, Route = routeName, Run = runIndex + 1, Fps = run.AverageFps, Low = run.OnePercentLowFps, Folder = run.ResultFolder ?? "", When = DateTime.Now, Setup = (run.Profile ?? "Default") + " · " + (run.Preset ?? "") });
            AppendResult(results[results.Count - 1]);
            runIndex++;
            if (runIndex >= SeriesLength) { EndSeries(); return; }
            state = State.Gap;
            gapEnd = Time.unscaledTimeAsDouble + GapSeconds;
            Place(0);
        }

        private void EndSeries()
        {
            ClearOverrides();
            StopReplay(routeName + ": " + SeriesLength + " runs done.");
            ToolServices.Log.LogInfo("Route series " + seriesNumber + " finished: " + Compare());
        }

        private void AbortSeries(string why)
        {
            ClearOverrides();
            if (state == State.Warmup || state == State.Running) ToolServices.Host.StopBenchmarkFromTool();
            StopReplay("Series stopped: " + why);
        }

        private static void ClearOverrides()
        {
            if (ToolServices.Host == null) return;
            ToolServices.Host.ScenarioOverride = null;
            ToolServices.Host.SecondsOverride = 0;
        }

        private void StopReplay(string why)
        {
            state = State.Idle;
            VpmPlayerAndCameraInput.ReplayActive = false;
            message = why;
        }

        public override void Tick()
        {
            if (!loaded) LoadList();
            if (state == State.Idle) return;
            if (!InWorld)
            {
                if (state == State.Recording) { state = State.Idle; message = "Recording stopped: left the world."; }
                else { ClearOverrides(); StopReplay("Stopped: left the world."); }
                return;
            }
            double now = Time.unscaledTimeAsDouble;
            switch (state)
            {
                case State.Recording:
                    if (now >= nextPoint) { nextPoint = now + 0.1; AddPoint(false); }
                    break;
                case State.Preview:
                    Place(now - playStart);
                    break;
                case State.Warmup:
                    if (!ToolServices.Host.BenchmarkBusy) { AbortSeries("the warm-up was cancelled."); return; }
                    Place(0);
                    break;
                case State.Running:
                    if (!ToolServices.Host.BenchmarkBusy) { AbortSeries("the run ended early."); return; }
                    Place(Math.Min(now - playStart, RoutePath.Duration(route)));
                    break;
                case State.Gap:
                    Place(0);
                    if (now >= gapEnd) StartRun();
                    break;
            }
        }

        private void Place(double t)
        {
            Player p = Player.m_localPlayer;
            if (p == null || route == null) return;
            RoutePoint at = RoutePath.Sample(route, t, ref hint);
            var pos = new Vector3(at.X, at.Y, at.Z);
            p.transform.position = pos;
            if (body != null)
            {
                Rigidbody rb = body(p);
                if (rb != null) { rb.position = pos; rb.linearVelocity = Vector3.zero; }
            }
            Quaternion yaw = Quaternion.Euler(0, at.Yaw, 0);
            if (lookYaw != null) lookYaw(p) = yaw;
            if (lookPitch != null) lookPitch(p) = at.Pitch;
            p.transform.rotation = yaw;
            if (maxAirAltitude != null) maxAirAltitude(p) = at.Y;
        }

        private void LoadResults()
        {
            results.Clear();
            string path = Path.Combine(Folder, "series.csv");
            if (!File.Exists(path)) return;
            foreach (string line in File.ReadAllLines(path).Skip(1))
            {
                string[] c = line.Split(',');
                if (c.Length < 7) continue;
                int series, run; double fps, low; DateTime when;
                if (!int.TryParse(c[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out series) || !int.TryParse(c[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out run)) continue;
                double.TryParse(c[3], NumberStyles.Float, CultureInfo.InvariantCulture, out fps);
                double.TryParse(c[4], NumberStyles.Float, CultureInfo.InvariantCulture, out low);
                DateTime.TryParse(c[6], CultureInfo.InvariantCulture, DateTimeStyles.None, out when);
                results.Add(new SeriesRun { Series = series, Route = c[1], Run = run, Fps = fps, Low = low, Folder = c[5], When = when, Setup = c.Length > 7 ? c[7] : "" });
            }
        }

        private void AppendResult(SeriesRun r)
        {
            try
            {
                string path = Path.Combine(Folder, "series.csv");
                const string header = "series,route,run,avg_fps,one_percent_low_fps,result_folder,when,setup";
                if (!File.Exists(path)) File.WriteAllText(path, header + "\n", new UTF8Encoding(false));
                else
                {
                    // Files from before the setup column get an empty setup on their old rows.
                    string[] lines = File.ReadAllLines(path);
                    if (lines.Length > 0 && lines[0] != header)
                        File.WriteAllText(path, string.Join("\n", lines.Select((l, i) => i == 0 ? header : l.Split(',').Length < 8 ? l + "," : l)) + "\n", new UTF8Encoding(false));
                }
                File.AppendAllText(path, r.Series.ToString(CultureInfo.InvariantCulture) + "," + ToolServices.Csv(r.Route) + "," + r.Run.ToString(CultureInfo.InvariantCulture) + ","
                    + ToolServices.Cell(r.Fps) + "," + ToolServices.Cell(r.Low) + "," + ToolServices.Csv(Path.GetFileName(r.Folder)) + "," + r.When.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                    + "," + ToolServices.Csv(r.Setup ?? "") + "\n", new UTF8Encoding(false));
            }
            catch (Exception ex) { ToolServices.Log.LogWarning("Could not save the route result: " + ex.Message); }
        }

        // The last series against the series before it on the same route.
        internal string Compare()
        {
            if (results.Count == 0) return "No benchmark series yet.";
            int lastSeries = results[results.Count - 1].Series;
            string lastRoute = results[results.Count - 1].Route;
            List<SeriesRun> b = results.Where(r => r.Series == lastSeries).ToList();
            int previous = results.Where(r => r.Route == lastRoute && r.Series < lastSeries).Select(r => r.Series).DefaultIfEmpty(0).Max();
            string bText = "Series " + lastSeries + " on " + lastRoute + " (" + b.Count + " runs): " + ToolServices.F(b.Average(r => r.Fps), 1) + " FPS, 1% low " + ToolServices.F(b.Average(r => r.Low), 1);
            if (previous == 0) return bText + ". Change one thing and benchmark again to compare.";
            List<SeriesRun> a = results.Where(r => r.Series == previous).ToList();
            double fa = a.Average(r => r.Fps), fb = b.Average(r => r.Fps), la = a.Average(r => r.Low), lb = b.Average(r => r.Low);
            return bText + "\nAgainst series " + previous + ": FPS " + Delta(fa, fb) + ", 1% low " + Delta(la, lb) + "." + SetupNote(a[0].Setup, b[0].Setup);
        }

        // Says what differed between two series, as far as VPM can see (profile label and collection).
        internal static string SetupNote(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return "";
            if (a == b) return " Both ran " + a + ", so the difference comes from a change outside VPM or from run-to-run noise.";
            return " Setup changed: " + a + " to " + b + ".";
        }

        private static string Delta(double a, double b)
        {
            if (a <= 0 || double.IsNaN(a) || double.IsNaN(b)) return "n/a";
            double pct = (b - a) / a * 100;
            return ToolServices.F(a, 1) + " to " + ToolServices.F(b, 1) + " (" + (pct >= 0 ? "+" : "") + ToolServices.F(pct, 1) + "%)";
        }

        public override string Activity
        {
            get
            {
                if (state == State.Recording) return "Recording route " + ToolServices.F(Time.unscaledTimeAsDouble - recordStart, 0) + " s";
                if (SeriesActive) return routeName + " run " + (runIndex + 1) + " of " + SeriesLength;
                if (state == State.Preview) return "Playing " + routeName;
                return null;
            }
        }

        public override string PageText()
        {
            if (!loaded) LoadList();
            var text = new StringBuilder();
            if (state == State.Recording) text.Append("Recording: ").Append(ToolServices.F(Time.unscaledTimeAsDouble - recordStart, 0)).Append(" s, ").Append(recording.Count).Append(" points. Walk or ride the route, then press Stop recording.\n");
            else if (routeFiles.Count == 0) text.Append("No routes yet. Press Record route, walk or ride a path, then Stop recording.\n");
            else
            {
                text.Append("Selected: ").Append(NameOf(routeFiles[selected])).Append(" (").Append(routeFiles.Count).Append(routeFiles.Count == 1 ? " route" : " routes").Append(")");
                try
                {
                    if (route == null || NameOf(routeFiles[selected]) != routeName) LoadSelected();
                    if (route != null) text.Append("  ·  ").Append(ToolServices.F(RoutePath.Duration(route), 0)).Append(" s, ").Append(ToolServices.F(RoutePath.Length(route), 0)).Append(" m");
                }
                catch { }
                text.Append('\n');
            }
            if (message.Length > 0) text.Append(message).Append('\n');
            text.Append(Compare()).Append('\n');
            text.Append("Benchmark x").Append(SeriesLength).Append(" replays the route in ").Append(SeriesLength).Append(" runs; your controls are off until it ends. Results: Tools/routes/series.csv.");
            return text.ToString();
        }
    }
}
