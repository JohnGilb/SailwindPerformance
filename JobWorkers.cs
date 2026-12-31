using System;
using System.Runtime.InteropServices;

namespace SailwindPerformance
{
    /// <summary>
    /// Unity starts a worker thread for every processor there is and wakes them all for its tiny jobs. With the game kept on
    /// a few cores (<see cref="CoreAffinity"/>) they get in the way of each other and of the game's own thread. Unity can have
    /// some of them sit out, but in this version offers that to nobody (later ones have it as JobsUtility.JobWorkerCount), so
    /// this calls the same function by its address, and only in the very build it was found in.
    /// </summary>
    internal static class JobWorkers
    {
        private const uint BuildTime = 0x5D2452CE, ImageSize = 0x17C8000;   // UnityPlayer.dll of 2019.1.10
        private const int SetTarget = 0x76EBA0, Signal = 0x6EA090, QueueAt = 0x163E098;
        private static readonly byte[] SetTargetCode = { 0x40, 0x53, 0x48, 0x83, 0xEC, 0x30, 0x0F, 0x57, 0xD2, 0x44, 0x8B, 0xD2, 0x0F, 0x57, 0xC9, 0x66 };
        private static readonly byte[] SignalCode = { 0x48, 0x83, 0xEC, 0x28, 0x4C, 0x8B, 0xD9, 0xF0, 0x83, 0x0C, 0x24, 0x00, 0x0F, 0x1F, 0x40, 0x00 };
        // In Unity's queue: threads started, where those that sit out wait, how many may run, whether it is closing.
        private const int Threads = 0x30, Parked = 0x58, Target = 0x88, State = 0x90;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Call(IntPtr self, int number);

        private static Call _set, _signal;
        private static IntPtr _queue;
        private static int _all;       // as Unity had it; 0 = not changed
        private static int _now;
        private static bool _looked;

        /// <summary>On the game's own thread, which is the one that hands out jobs.</summary>
        internal static void Update()
        {
            int wanted = 0;
            if (Plugin.FewerWorkers.Value && GameState.playing && !GameState.currentlyLoading) wanted = CoreAffinity.CoresInUse - 1;
            if (wanted < 3) wanted = 0;
            if (wanted == _now) return;
            if (!_looked)
            {
                _looked = true;
                string why = Find();
                Plugin.Log.LogInfo(why == null ? "Unity's " + Marshal.ReadInt32(_queue, Threads) + " workers can be cut down." : "Unity's workers stay as they are: " + why + ".");
                if (why != null) _queue = IntPtr.Zero;
            }
            _now = wanted;
            if (_queue == IntPtr.Zero) return;
            if (wanted == 0) Restore();
            else if (wanted < (_all > 0 ? _all : Marshal.ReadInt32(_queue, Threads)) && Marshal.ReadInt32(_queue, State) == 0)
            {
                if (_all == 0) _all = Marshal.ReadInt32(_queue, Target);
                Set(wanted);
            }
        }

        private static void Set(int count)
        {
            int before = Marshal.ReadInt32(_queue, Target);
            if (count == before) return;
            _set(_queue, count);
            // Those that sat out are not woken by this alone.
            if (count > before) _signal(new IntPtr(_queue.ToInt64() + Parked), count - before);
        }

        private static string Find()
        {
            if (IntPtr.Size != 8) return "not a 64-bit game";
            IntPtr module = GetModuleHandleW("UnityPlayer.dll");
            if (module == IntPtr.Zero) return "no UnityPlayer.dll";
            long at = module.ToInt64();
            var header = new IntPtr(at + Marshal.ReadInt32(module, 0x3C));
            if ((uint)Marshal.ReadInt32(header, 8) != BuildTime || (uint)Marshal.ReadInt32(header, 24 + 56) != ImageSize) return "another version of Unity";
            if (!Same(at + SetTarget, SetTargetCode) || !Same(at + Signal, SignalCode)) return "Unity's code was changed";
            _queue = Marshal.ReadIntPtr(new IntPtr(at + QueueAt));
            if (_queue == IntPtr.Zero) return "no job queue";
            int threads = Marshal.ReadInt32(_queue, Threads), target = Marshal.ReadInt32(_queue, Target);
            if (threads < 1 || threads > 256 || target != threads || Marshal.ReadInt32(_queue, State) != 0) return "its queue looks different (" + threads + ", " + target + ")";
            _set = (Call)Marshal.GetDelegateForFunctionPointer(new IntPtr(at + SetTarget), typeof(Call));
            _signal = (Call)Marshal.GetDelegateForFunctionPointer(new IntPtr(at + Signal), typeof(Call));
            return null;
        }

        private static bool Same(long at, byte[] code)
        {
            for (int i = 0; i < code.Length; i++)
                if (Marshal.ReadByte(new IntPtr(at + i)) != code[i]) return false;
            return true;
        }

        private static void Restore()
        {
            if (_all == 0) return;
            if (Marshal.ReadInt32(_queue, State) == 0) Set(_all);
            _all = 0;
        }

        internal static void Clear()
        {
            if (_queue != IntPtr.Zero) Restore();
            _now = 0;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string name);
    }
}
