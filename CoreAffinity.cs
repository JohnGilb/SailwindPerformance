using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;

namespace SailwindPerformance
{
    public enum CoreMode { Auto, Off, Custom }

    /// <summary>
    /// Unity hands out dozens of tiny jobs a frame and waits for each. When the workers sit on another group of cores
    /// (their own L3 cache), every hand-over is slow, so the game runs faster on one group. Lasts until the game exits.
    /// </summary>
    internal static class CoreAffinity
    {
        private static ulong _original;
        private static bool _changed;
        private static ulong _mask;
        private static bool _oneEach;

        /// <summary>How many cores the game was put on one thread each by <see cref="CoreMode.Auto"/>; 0 otherwise.</summary>
        internal static int CoresInUse
        {
            get
            {
                if (!_changed || Plugin.Cores.Value != CoreMode.Auto || !_oneEach) return 0;
                int count = 0;
                for (ulong m = _mask; m != 0UL; m &= m - 1UL) count++;
                return count;
            }
        }

        internal static void Apply()
        {
            try
            {
                ulong process, system;
                IntPtr self = GetCurrentProcess();
                if (!GetProcessAffinityMask(self, out UIntPtr p, out UIntPtr s)) { Plugin.Log.LogWarning("Cores: could not read the current setting."); return; }
                process = p.ToUInt64(); system = s.ToUInt64();
                if (!_changed) _original = process;

                string why;
                ulong mask = Choose(system, out why);
                if (mask == 0UL)
                {
                    Restore();
                    Plugin.Log.LogInfo("Cores: left as they are (" + why + ").");
                    return;
                }
                if (!SetProcessAffinityMask(self, new UIntPtr(mask))) { Plugin.Log.LogWarning("Cores: Windows refused mask 0x" + mask.ToString("X") + "."); return; }
                _changed = true;
                _mask = mask;
                Plugin.Log.LogInfo("Cores: using 0x" + mask.ToString("X") + " (" + why + ").");
            }
            catch (Exception e) { Plugin.Log.LogWarning("Cores: left as they are: " + e.Message); }
        }

        internal static void Restore()
        {
            if (!_changed) return;
            SetProcessAffinityMask(GetCurrentProcess(), new UIntPtr(_original));
            _changed = false;
        }

        private static ulong Choose(ulong system, out string why)
        {
            switch (Plugin.Cores.Value)
            {
                case CoreMode.Off: why = "switched off"; return 0UL;
                case CoreMode.Custom:
                    string text = (Plugin.CustomCores.Value ?? "").Trim();
                    if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) text = text.Substring(2);
                    ulong custom;
                    if (!ulong.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out custom)) { why = "the custom mask is not a hexadecimal number"; return 0UL; }
                    custom &= system;
                    why = custom == 0UL ? "the custom mask names no processor" : "custom";
                    return custom;
            }
            if (_original != system) { why = "already limited outside the game"; return 0UL; }
            List<Entry> topology = Topology();
            return Pick(topology.Where(e => e.Cache).ToList(), topology.Where(e => !e.Cache).Select(e => e.Mask).ToList(), out why);
        }

        internal struct Entry { internal bool Cache; internal ulong Mask; internal uint Size; }

        /// <summary>The group of cores to use: the biggest cache, then most cores, then the last (Windows favours the first).</summary>
        internal static ulong Pick(List<Entry> caches, List<ulong> cores, out string why)
        {
            if (caches.Count < 2) { why = "all cores share one cache"; return 0UL; }
            Entry best = caches.OrderByDescending(c => c.Size).ThenByDescending(c => cores.Count(k => (k & c.Mask) != 0UL)).ThenByDescending(c => c.Mask).First();
            List<ulong> inGroup = cores.Where(k => (k & best.Mask) != 0UL).ToList();
            // Under six cores the game needs the second threads, and under four the group is too small to be confined to.
            if (inGroup.Count < 4) { why = "its groups of cores are too small"; return 0UL; }
            _oneEach = inGroup.Count >= 6;
            ulong mask = _oneEach ? inGroup.Aggregate(0UL, (m, k) => m | (k & (~k + 1UL))) : best.Mask;
            why = caches.Count + " groups of cores; one of " + inGroup.Count + " cores chosen" + (_oneEach ? ", one thread each" : "");
            return mask;
        }

        private static List<Entry> Topology()
        {
            var found = new List<Entry>();
            foreach (int relation in new[] { 0, 2 }) // processor cores, caches
            {
                uint length = 0;
                GetLogicalProcessorInformationEx(relation, IntPtr.Zero, ref length);
                IntPtr buffer = Marshal.AllocHGlobal((int)length);
                try
                {
                    if (!GetLogicalProcessorInformationEx(relation, buffer, ref length)) throw new InvalidOperationException("no processor information");
                    for (int at = 0; at < length;)
                    {
                        int size = Marshal.ReadInt32(buffer, at + 4);
                        // Cores: flags, class, 20 reserved, group count, then the mask. Caches: level, associativity,
                        // line size, size, type, 18 reserved, group count, then the mask.
                        if (relation == 0) found.Add(new Entry { Mask = (ulong)Marshal.ReadInt64(buffer, at + 32) });
                        else if (Marshal.ReadByte(buffer, at + 8) == 3)
                            found.Add(new Entry { Cache = true, Size = (uint)Marshal.ReadInt32(buffer, at + 12), Mask = (ulong)Marshal.ReadInt64(buffer, at + 40) });
                        at += size;
                    }
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            return found;
        }

        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetProcessAffinityMask(IntPtr process, out UIntPtr processMask, out UIntPtr systemMask);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetProcessAffinityMask(IntPtr process, UIntPtr mask);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetLogicalProcessorInformationEx(int relation, IntPtr buffer, ref uint length);
    }
}
