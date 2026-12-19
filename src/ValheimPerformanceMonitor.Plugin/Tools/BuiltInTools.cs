using System;
using ValheimPerformanceMonitor.Api;

namespace ValheimPerformanceMonitor.Tools
{
    // Registers the built-in tool modules through the same API other mods use.
    internal static class BuiltInTools
    {
        private static ErrorsTool errors;
        private static StallsTool stalls;
        private static GraphsTool graphs;
        private static MemoryTrendTool memory;
        private static MemoryByModTool memoryByMod;
        private static ModImpactTool modImpact;
        private static bool hooks, server;

        public static void RegisterAll(Plugin plugin)
        {
            if (ToolServices.Host == null) ToolServices.Host = plugin;
            GameHooks.Install(); hooks = true;
            ServerStats.Install(); server = true;
            errors = new ErrorsTool();
            stalls = new StallsTool();
            graphs = new GraphsTool();
            memory = new MemoryTrendTool();
            memoryByMod = new MemoryByModTool();
            var patches = new PatchesTool();
            var census = new CensusTool();
            var report = new ReportTool();
            Add(new LoadTimesTool());
            Add(new RoutesTool());
            Add(graphs);
            Add(new ServerTool());
            Add(errors);
            Add(stalls);
            Add(new CausesTool());
            Add(new BreakdownTool());
            Add(memory);
            Add(new GcTool());
            Add(memoryByMod);
            modImpact = new ModImpactTool();
            Add(modImpact);
            Add(patches);
            Add(census);
            Add(report);
            Add(new KeysTool());
            errors.Start();
            stalls.Start();
            report.AddExtra("errors-session.csv", errors.WriteSession);
            report.AddExtra("freezes-session.csv", stalls.WriteSession);
            report.AddExtra("patches.csv", w => { patches.Summary(); patches.WriteCsv(w); });
        }

        // Dedicated server: only the server tool, which answers the stats requests from players' games.
        public static void RegisterServer()
        {
            ServerStats.Install(); server = true;
            Add(new ServerTool());
        }

        // A built-in tool whose id another mod has already registered is skipped; the rest still load.
        private static void Add(VpmTool tool)
        {
            try { VpmApi.Register(tool); }
            catch (Exception ex) { ToolServices.Log.LogWarning("VPM tool " + tool.Id + " was not added: " + ex.Message); }
        }

        public static void Shutdown()
        {
            if (errors != null) errors.Stop();
            if (stalls != null) stalls.Stop();
            if (graphs != null) graphs.Shutdown();
            if (memory != null) memory.Shutdown();
            if (memoryByMod != null) memoryByMod.Shutdown();
            if (modImpact != null) modImpact.Shutdown();
            if (hooks) GameHooks.Uninstall();
            if (server) ServerStats.Uninstall();
            hooks = server = false;
        }
    }
}
