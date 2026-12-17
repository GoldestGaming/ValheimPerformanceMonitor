using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using HarmonyLib;
using ValheimPerformanceMonitor.Api;
using UnityEngine;

namespace ValheimPerformanceMonitor.Tools
{
    // What the server measures about itself each second. Runs wherever the world is hosted:
    // a dedicated server with VPM installed, or this game when it hosts the world.
    internal static class ServerStats
    {
        public const string HarmonyId = "GoodEnoughForNow.ValheimPerformanceMonitor.server";
        public sealed class Snapshot
        {
            public float Fps, FrameMs, RpcPerSecond, OutKbps, InKbps;
            public int Peers, Zdos;
            public List<KeyValuePair<string, int>> TopRpcs = new List<KeyValuePair<string, int>>();
            public double ReceivedAt;
            public bool Local;
        }

        public static Snapshot Latest;
        private static Harmony harmony;
        private static Func<object, int> methodHash;
        private static Func<string, int> stableHash;
        private static readonly Dictionary<int, string> names = new Dictionary<int, string>();
        private static Dictionary<int, int> window = new Dictionary<int, int>(), spare = new Dictionary<int, int>();
        private static int rpcCount, frames;
        private static long sentBytes, receivedBytes;
        private static double windowStart = double.NaN, frameSeconds;

        public static void Install()
        {
            if (harmony != null) return;
            harmony = new Harmony(HarmonyId);
            try
            {
                Type dataType = AccessTools.Inner(typeof(ZRoutedRpc), "RoutedRPCData");
                FieldInfo hashField = dataType == null ? null : AccessTools.Field(dataType, "m_methodHash");
                if (hashField != null)
                {
                    ParameterExpression p = Expression.Parameter(typeof(object), "data");
                    methodHash = Expression.Lambda<Func<object, int>>(Expression.Field(Expression.Convert(p, dataType), hashField), p).Compile();
                    harmony.Patch(AccessTools.Method(typeof(ZRoutedRpc), "HandleRoutedRPC"), new HarmonyMethod(typeof(ServerStats), nameof(Handled)));
                }
                else GameHooks.Missing.Add("ZRoutedRpc.RoutedRPCData.m_methodHash");
            }
            catch (Exception ex) { GameHooks.Missing.Add("ZRoutedRpc.HandleRoutedRPC: " + ex.Message); }
            try
            {
                MethodInfo invoke = AccessTools.Method(typeof(ZRoutedRpc), "InvokeRoutedRPC", new[] { typeof(long), typeof(ZDOID), typeof(string), typeof(object[]) });
                if (invoke != null) harmony.Patch(invoke, new HarmonyMethod(typeof(ServerStats), nameof(Invoked)));
            }
            catch (Exception ex) { GameHooks.Missing.Add("ZRoutedRpc.InvokeRoutedRPC: " + ex.Message); }
            // Byte counts at the RPC layer: a dedicated Steam server's sockets report 0 B/s from
            // GetConnectionQuality, so the packages sent and handled are counted here instead.
            try
            {
                MethodInfo send = AccessTools.Method(typeof(ZRpc), "SendPackage", new[] { typeof(ZPackage) });
                MethodInfo handle = AccessTools.Method(typeof(ZRpc), "HandlePackage", new[] { typeof(ZPackage) });
                if (send != null) harmony.Patch(send, new HarmonyMethod(typeof(ServerStats), nameof(Sent)));
                else GameHooks.Missing.Add("ZRpc.SendPackage");
                if (handle != null) harmony.Patch(handle, new HarmonyMethod(typeof(ServerStats), nameof(Received)));
                else GameHooks.Missing.Add("ZRpc.HandlePackage");
            }
            catch (Exception ex) { GameHooks.Missing.Add("ZRpc byte counts: " + ex.Message); }
            try
            {
                Type ext = AccessTools.TypeByName("StringExtensionMethods");
                MethodInfo m = ext == null ? null : ext.GetMethod("GetStableHashCode", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string) }, null);
                if (m != null) stableHash = (Func<string, int>)Delegate.CreateDelegate(typeof(Func<string, int>), m);
            }
            catch { }
            if (stableHash == null) stableHash = StableHash;
        }

        public static void Uninstall()
        {
            try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
            harmony = null;
        }

        // Valheim's string hash, used when the game's own helper is not found.
        internal static int StableHash(string s)
        {
            unchecked
            {
                int a = 5381, b = a;
                for (int i = 0; i < s.Length && s[i] != '\0'; i += 2)
                {
                    a = ((a << 5) + a) ^ s[i];
                    if (i == s.Length - 1 || s[i + 1] == '\0') break;
                    b = ((b << 5) + b) ^ s[i + 1];
                }
                return a + b * 1566083941;
            }
        }

        private static void Handled(object[] __args)
        {
            if (methodHash == null || __args == null || __args.Length == 0 || __args[0] == null) return;
            int hash = methodHash(__args[0]);
            rpcCount++;
            int n;
            window.TryGetValue(hash, out n);
            window[hash] = n + 1;
        }

        private static void Sent(ZPackage pkg)
        {
            if (pkg != null) sentBytes += pkg.Size();
        }

        private static void Received(ZPackage package)
        {
            if (package != null) receivedBytes += package.Size();
        }

        private static void Invoked(object[] __args)
        {
            string name = __args != null && __args.Length > 2 ? __args[2] as string : null;
            if (name == null || names.Count >= 4096) return;
            int hash = stableHash(name);
            if (!names.ContainsKey(hash)) names[hash] = name;
        }

        public static string NameOf(int hash)
        {
            string name;
            return names.TryGetValue(hash, out name) ? name : "#" + hash.ToString(CultureInfo.InvariantCulture);
        }

        // Called every frame; builds a snapshot once a second while this game hosts the world.
        public static void Tick()
        {
            ZNet net = ZNet.instance;
            if (net == null || !net.IsServer()) { windowStart = double.NaN; return; }
            double now = Time.unscaledTimeAsDouble;
            if (double.IsNaN(windowStart)) { windowStart = now; frames = 0; frameSeconds = 0; rpcCount = 0; sentBytes = 0; receivedBytes = 0; window.Clear(); return; }
            frames++;
            frameSeconds += Time.unscaledDeltaTime;
            double span = now - windowStart;
            if (span < 1) return;
            var s = new Snapshot { Local = !net.IsDedicated(), ReceivedAt = now };
            s.Fps = (float)(frames / span);
            s.FrameMs = frames > 0 ? (float)(frameSeconds * 1000 / frames) : float.NaN;
            s.RpcPerSecond = (float)(rpcCount / span);
            try { s.Peers = net.GetConnectedPeers().Count; } catch { s.Peers = -1; }
            try { s.Zdos = ZDOMan.instance != null ? ZDOMan.instance.NrOfObjects() : -1; } catch { s.Zdos = -1; }
            float outBytes = 0, inBytes = 0;
            try
            {
                foreach (ZNetPeer peer in net.GetPeers())
                {
                    if (peer == null || peer.m_socket == null) continue;
                    float lq, rq, o, i; int ping;
                    peer.m_socket.GetConnectionQuality(out lq, out rq, out ping, out o, out i);
                    outBytes += o; inBytes += i;
                }
            }
            catch { }
            // The socket rate includes transport overhead; when the socket reports nothing, fall back
            // to the RPC payload bytes counted this window.
            if (outBytes <= 0 && inBytes <= 0) { outBytes = (float)(sentBytes / span); inBytes = (float)(receivedBytes / span); }
            s.OutKbps = outBytes / 1024; s.InKbps = inBytes / 1024;
            foreach (var pair in window.OrderByDescending(p => p.Value).Take(5))
                s.TopRpcs.Add(new KeyValuePair<string, int>(NameOf(pair.Key), (int)Math.Round(pair.Value / span)));
            Latest = s;
            Dictionary<int, int> swap = window; window = spare; spare = swap;
            window.Clear();
            windowStart = now; frames = 0; frameSeconds = 0; rpcCount = 0; sentBytes = 0; receivedBytes = 0;
        }

        public static void Write(ZPackage pkg, Snapshot s)
        {
            pkg.Write(1);
            pkg.Write(s.Fps); pkg.Write(s.FrameMs); pkg.Write(s.Peers); pkg.Write(s.Zdos);
            pkg.Write(s.RpcPerSecond); pkg.Write(s.OutKbps); pkg.Write(s.InKbps);
            pkg.Write(s.TopRpcs.Count);
            foreach (var pair in s.TopRpcs) { pkg.Write(pair.Key); pkg.Write(pair.Value); }
        }

        public static Snapshot Read(ZPackage pkg)
        {
            int version = pkg.ReadInt();
            if (version < 1) return null;
            var s = new Snapshot { Fps = pkg.ReadSingle(), FrameMs = pkg.ReadSingle(), Peers = pkg.ReadInt(), Zdos = pkg.ReadInt(), RpcPerSecond = pkg.ReadSingle(), OutKbps = pkg.ReadSingle(), InKbps = pkg.ReadSingle() };
            int count = pkg.ReadInt();
            for (int i = 0; i < count && i < 20; i++) s.TopRpcs.Add(new KeyValuePair<string, int>(pkg.ReadString(), pkg.ReadInt()));
            return s;
        }
    }

    // Server stats in benchmarks: asks the server once a second and records its frame rate,
    // players, objects, RPC traffic and bandwidth next to this game's own numbers.
    internal sealed class ServerTool : VpmTool
    {
        private const string RequestRpc = "VPM_StatsRequest", ReplyRpc = "VPM_StatsReply";
        private ZRoutedRpc registeredOn;
        private ServerStats.Snapshot lastReply;
        private int replies;
        private string lastRun = "";

        public override string Id { get { return "server"; } }
        public override string Label { get { return "Server stats"; } }
        public override string Description { get { return "The server's FPS, players, objects, RPC traffic and bandwidth during runs (needs VPM on the server)."; } }
        public override VpmPresets DefaultIn { get { return VpmPresets.StandardAndUp; } }
        public override bool WantsTick { get { return true; } }

        public override IList<VpmAction> Actions
        {
            get { return new[] { new VpmAction("Ask server now", Request, () => IsClient) }; }
        }

        private static bool IsClient { get { return ZNet.instance != null && !ZNet.instance.IsServer() && ZRoutedRpc.instance != null; } }
        private static bool IsHost { get { return ZNet.instance != null && ZNet.instance.IsServer(); } }

        public override void Tick()
        {
            ServerStats.Tick();
            ZRoutedRpc rpc = ZRoutedRpc.instance;
            if (rpc == null || rpc == registeredOn) return;
            registeredOn = rpc;
            try
            {
                rpc.Register(RequestRpc, new Action<long>(OnRequest));
                rpc.Register<ZPackage>(ReplyRpc, new Action<long, ZPackage>(OnReply));
            }
            catch (Exception ex) { ToolServices.Log.LogWarning("Server stats RPCs not registered: " + ex.Message); }
        }

        private static void OnRequest(long sender)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer()) return;
            ServerStats.Snapshot s = ServerStats.Latest;
            if (s == null) return;
            var pkg = new ZPackage();
            ServerStats.Write(pkg, s);
            ZRoutedRpc.instance.InvokeRoutedRPC(sender, ReplyRpc, pkg);
        }

        private void OnReply(long sender, ZPackage pkg)
        {
            try
            {
                ServerStats.Snapshot s = ServerStats.Read(pkg);
                if (s == null) return;
                s.ReceivedAt = Time.unscaledTimeAsDouble;
                lastReply = s;
                replies++;
            }
            catch (Exception ex) { ToolServices.Log.LogWarning("Bad server stats reply: " + ex.Message); }
        }

        internal void Request()
        {
            if (!IsClient) return;
            ZNetPeer peer = ZNet.instance != null ? ZNet.instance.GetServerPeer() : null;
            if (peer == null) return;
            try { ZRoutedRpc.instance.InvokeRoutedRPC(peer.m_uid, RequestRpc); }
            catch (Exception ex) { ToolServices.Log.LogWarning("Server stats request failed: " + ex.Message); }
        }

        // The freshest numbers: this game's own when it hosts, otherwise the last reply.
        internal ServerStats.Snapshot Current
        {
            get
            {
                if (IsHost) return ServerStats.Latest;
                return lastReply != null && Time.unscaledTimeAsDouble - lastReply.ReceivedAt < 3 ? lastReply : null;
            }
        }

        public override string PageText()
        {
            var text = new StringBuilder();
            if (ZNet.instance == null) text.Append("Join or host a world to see server stats.\n");
            else if (IsHost) text.Append(ZNet.instance.IsDedicated() ? "This is the dedicated server.\n" : "You host this world, so the server numbers are this game's own.\n");
            else text.Append("Connected to a server. ").Append(replies > 0 ? ToolServices.Plural(replies, "reply", "replies") + " so far.\n" : "No replies yet: the server needs VPM installed. Press Ask server now.\n");
            ServerStats.Snapshot s = IsHost ? ServerStats.Latest : lastReply;
            if (s != null)
            {
                text.Append("Server: ").Append(ToolServices.F(s.Fps, 1)).Append(" FPS (").Append(ToolServices.F(s.FrameMs, 1)).Append(" ms)  ·  ")
                    .Append(s.Peers).Append(s.Local ? " other" : "").Append(s.Peers == 1 ? " player" : " players").Append("  ·  ").Append(ToolServices.N(s.Zdos)).Append(" objects\n")
                    .Append("RPC ").Append(ToolServices.F(s.RpcPerSecond, 0)).Append("/s  ·  out ").Append(ToolServices.F(s.OutKbps, 1)).Append(" KB/s  ·  in ").Append(ToolServices.F(s.InKbps, 1)).Append(" KB/s\n");
                if (s.TopRpcs.Count > 0) text.Append("Busiest RPCs: ").Append(string.Join(", ", s.TopRpcs.Take(4).Select(p => p.Key + " " + p.Value + "/s").ToArray())).Append('\n');
            }
            if (lastRun.Length > 0) text.Append("Last run: ").Append(lastRun);
            return text.ToString().TrimEnd();
        }

        public override VpmCollector CreateCollector(VpmRunContext context) { return new Collector(this, context); }

        private sealed class Collector : VpmCollector
        {
            private readonly ServerTool tool;
            private readonly int cFps, cMs, cPeers, cZdos, cRpc, cOut, cIn;
            private readonly List<double[]> rows = new List<double[]>(2048);
            private readonly Dictionary<string, int> rpcTotals = new Dictionary<string, int>();
            private double lastRequest = double.NegativeInfinity;
            private ServerStats.Snapshot lastUsed;
            private bool local;

            public Collector(ServerTool tool, VpmRunContext context)
            {
                this.tool = tool;
                cFps = context.AddSampleColumn("server_fps");
                cMs = context.AddSampleColumn("server_frame_ms");
                cPeers = context.AddSampleColumn("server_peers");
                cZdos = context.AddSampleColumn("server_zdos");
                cRpc = context.AddSampleColumn("server_rpc_per_s");
                cOut = context.AddSampleColumn("server_out_kb_s");
                cIn = context.AddSampleColumn("server_in_kb_s");
            }

            public override void Begin() { rows.Clear(); rpcTotals.Clear(); local = IsHost; tool.Request(); lastRequest = Time.unscaledTimeAsDouble; }

            public override void OnSample(VpmSampleRow row)
            {
                double now = Time.unscaledTimeAsDouble;
                if (now - lastRequest >= 1) { lastRequest = now; tool.Request(); }
                ServerStats.Snapshot s = tool.Current;
                if (s == null) return;
                row.Set(cFps, s.Fps); row.Set(cMs, s.FrameMs); row.Set(cPeers, s.Peers); row.Set(cZdos, s.Zdos);
                row.Set(cRpc, s.RpcPerSecond); row.Set(cOut, s.OutKbps); row.Set(cIn, s.InKbps);
                if (s == lastUsed) return;
                lastUsed = s;
                rows.Add(new double[] { row.ElapsedSeconds, s.Fps, s.FrameMs, s.Peers, s.Zdos, s.RpcPerSecond, s.OutKbps, s.InKbps });
                foreach (var pair in s.TopRpcs) { int n; rpcTotals.TryGetValue(pair.Key, out n); rpcTotals[pair.Key] = n + pair.Value; }
            }

            public override void Finish(VpmReport report)
            {
                report.Set("snapshots", rows.Count);
                report.Set("local", local);
                if (rows.Count == 0)
                {
                    tool.lastRun = "no server numbers.";
                    if (!local) report.AddFinding(VpmSeverity.Notice, "No server stats: the server did not answer. Install VPM on the server to record its frame rate and traffic.");
                    return;
                }
                double avgFps = rows.Average(r => r[1]), minFps = rows.Min(r => r[1]);
                report.Set("avgFps", Math.Round(avgFps, 2));
                report.Set("minFps", Math.Round(minFps, 2));
                report.Set("avgRpcPerSecond", Math.Round(rows.Average(r => r[5]), 1));
                report.Set("avgOutKbps", Math.Round(rows.Average(r => r[6]), 1));
                report.Set("maxPeers", rows.Max(r => r[3]));
                string top = string.Join(", ", rpcTotals.OrderByDescending(p => p.Value).Take(3).Select(p => p.Key).ToArray());
                report.AddLine("Server" + (local ? " (this game hosts)" : "") + ": " + ToolServices.F(avgFps, 1) + " FPS average, " + ToolServices.F(minFps, 1) + " lowest, "
                    + ToolServices.F(rows.Average(r => r[5]), 0) + " RPC/s, " + ToolServices.F(rows.Average(r => r[6]), 1) + " KB/s out" + (top.Length > 0 ? "; busiest RPCs " + top : "") + ".");
                if (!local && avgFps < 20) report.AddFinding(VpmSeverity.Warning, "The server averaged " + ToolServices.F(avgFps, 1) + " FPS. A slow server makes every player's world lag (objects, enemies, doors).");
                tool.lastRun = ToolServices.F(avgFps, 1) + " server FPS over " + rows.Count + " snapshots.";
                double[][] copy = rows.ToArray();
                report.AddFile("server.csv", w =>
                {
                    w.WriteLine("t_seconds,server_fps,server_frame_ms,server_peers,server_zdos,server_rpc_per_s,server_out_kb_s,server_in_kb_s");
                    foreach (double[] r in copy) w.WriteLine(string.Join(",", r.Select(ToolServices.Cell).ToArray()));
                });
            }
        }
    }
}
