using System;
using System.Runtime.CompilerServices;
using UnityEngine.Profiling;

namespace ValheimPerformanceMonitor
{
    // Managed allocation counter. Thread: exact bytes allocated by the calling thread, where the runtime
    // counts them. Heap: growth of the GC heap's used size (all threads); Valheim's Boehm GC hands out
    // whole blocks and reuses space freed by the last collection without growing it, so it undercounts
    // and is coarse per call, but ranks allocators fairly over many calls. A drop means a collection ran.
    internal static class AllocationCounter
    {
        internal enum Kind { None, Thread, Heap }

        private static bool detected;
        internal static Kind Mode { get; private set; }

        internal static Kind Detect()
        {
            if (detected) return Mode;
            detected = true;
            Mode = Kind.None;
            try
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                GC.KeepAlive(new byte[4096]);
                if (GC.GetAllocatedBytesForCurrentThread() > before) return Mode = Kind.Thread;
            }
            catch (Exception) { }
            try
            {
                long before = Profiler.GetMonoUsedSizeLong();
                GC.KeepAlive(new byte[1 << 20]);
                if (Profiler.GetMonoUsedSizeLong() > before) return Mode = Kind.Heap;
            }
            catch (Exception) { }
            return Mode;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static long Read()
        {
            return Mode == Kind.Thread ? GC.GetAllocatedBytesForCurrentThread() : Mode == Kind.Heap ? Profiler.GetMonoUsedSizeLong() : 0;
        }

        internal static string Source
        {
            get
            {
                return Mode == Kind.Thread ? "GC.GetAllocatedBytesForCurrentThread (main thread, exact)"
                    : Mode == Kind.Heap ? "GC heap growth (all threads, approximate: misses reuse of space freed by the last collection)" : null;
            }
        }

        internal const string NoneReason = "Neither the thread allocation counter nor the GC heap size moved on a test allocation in this runtime.";
    }
}
