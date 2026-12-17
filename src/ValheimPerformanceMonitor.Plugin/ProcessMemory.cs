using System;
using System.Runtime.InteropServices;

namespace ValheimPerformanceMonitor
{
    // Mono's Process.WorkingSet64 and PrivateMemorySize64 read 0 in Unity's Windows player, so process
    // memory comes from psapi. The call does not allocate, so it is safe while a run records.
    internal static class ProcessMemory
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Counters
        {
            public uint Cb, PageFaultCount;
            public UIntPtr PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage,
                QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage, PrivateUsage;
        }

        [DllImport("kernel32.dll", EntryPoint = "K32GetProcessMemoryInfo")]
        private static extern bool GetProcessMemoryInfo(IntPtr process, ref Counters counters, uint size);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        private static readonly uint Size = (uint)Marshal.SizeOf(typeof(Counters));

        // Working set and private bytes in MB; false when Windows reports nothing.
        public static bool TryRead(out double workingMb, out double privateMb)
        {
            var counters = new Counters { Cb = Size };
            workingMb = privateMb = double.NaN;
            if (!GetProcessMemoryInfo(GetCurrentProcess(), ref counters, Size) || counters.WorkingSetSize == UIntPtr.Zero) return false;
            workingMb = counters.WorkingSetSize.ToUInt64() / 1048576.0;
            privateMb = counters.PrivateUsage.ToUInt64() / 1048576.0;
            return true;
        }
    }
}
