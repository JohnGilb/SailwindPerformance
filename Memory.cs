using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.Scripting;

namespace SailwindPerformance
{
    /// <summary>
    /// The game stops for a moment, 30-50 ms, whenever Unity looks for memory it can use again: every several seconds in a
    /// modded game. With enough of it in the computer, memory can be left to pile up for a minute or two instead, and most of
    /// the looking be done where nobody sees it: asleep, or with the game paused. An autosave does the same looking twice more,
    /// and those half a second can wait for such a moment as well.
    /// </summary>
    internal static class Memory
    {
        private const long Megabyte = 1024 * 1024;
        // In a quiet moment, worth doing from here on. Paused, from a quarter of what may pile up.
        private const long WorthItAsleep = 64 * Megabyte;
        private const float QuietFor = 0.5f;
        private const int SavesWithout = 8;

        private static long _budget, _atLast;
        private static int _collections, _savesWithout;
        private static bool _holding, _assetsWait;
        private static float _quietSince = -1f;

        /// <summary>Unused things an autosave left for later.</summary>
        internal static bool AssetsWait => _assetsWait;
        internal static bool Holding => _holding;

        internal static void Install(Harmony harmony)
        {
            // What the computer has, in MB. With little of it nothing is changed.
            int has = SystemInfo.systemMemorySize;
            _budget = (has >= 30000 ? 1024 : has >= 15000 ? 512 : has >= 11000 ? 256 : 0) * Megabyte;
            MethodInfo save = null;
            foreach (var type in typeof(SaveLoadManager).GetNestedTypes(AccessTools.all))
                if (type.Name.Contains("DoSaveGame")) save = AccessTools.DeclaredMethod(type, "MoveNext");
            if (save == null) throw new MissingMethodException("SaveLoadManager.DoSaveGame");
            harmony.Patch(save, transpiler: new HarmonyMethod(typeof(Memory), nameof(LeaveAssets)));
        }

        private static IEnumerable<CodeInstruction> LeaveAssets(IEnumerable<CodeInstruction> code)
        {
            var unload = AccessTools.DeclaredMethod(typeof(Resources), nameof(Resources.UnloadUnusedAssets));
            var collect = AccessTools.DeclaredMethod(typeof(GC), nameof(GC.Collect), new Type[0]);
            foreach (var line in code)
            {
                if (line.Calls(unload)) line.operand = AccessTools.DeclaredMethod(typeof(Memory), nameof(AfterSave));
                else if (line.Calls(collect)) line.operand = AccessTools.DeclaredMethod(typeof(Memory), nameof(CollectAfterSave));
                yield return line;
            }
        }

        private static bool Later => Plugin.QuietSaves.Value && GameState.playing && !GameState.sleeping && Time.timeScale > 0f && _savesWithout < SavesWithout;

        private static void CollectAfterSave()
        {
            if (Later) return;
            Collect();
        }

        private static AsyncOperation AfterSave()
        {
            if (Later)
            {
                _savesWithout++;
                _assetsWait = true;
                return null;
            }
            _savesWithout = 0;
            _assetsWait = false;
            return Resources.UnloadUnusedAssets();
        }

        internal static void Update()
        {
            bool quiet = GameState.playing && !GameState.currentlyLoading && (GameState.sleeping || Time.timeScale == 0f);
            if (!quiet) _quietSince = -1f;
            else if (_quietSince < 0f) _quietSince = Time.unscaledTime;
            bool now = quiet && Time.unscaledTime - _quietSince > QuietFor;

            if (_assetsWait && now)
            {
                _assetsWait = false;
                _savesWithout = 0;
                Resources.UnloadUnusedAssets();
            }

            bool hold = Plugin.HoldCleanup.Value && _budget > 0 && GameState.playing && !GameState.currentlyLoading;
            if (!hold)
            {
                if (_holding) LetGo();
                return;
            }
            if (!_holding)
            {
                // Just let go for a round of looking: hold again once it is done.
                if (GC.CollectionCount(0) == _collections && GC.GetTotalMemory(false) - _atLast > _budget) return;
                Hold();
                return;
            }
            long piled = GC.GetTotalMemory(false) - _atLast;
            if (now && piled > (GameState.sleeping ? WorthItAsleep : _budget / 4))
            {
                Collect();
                Hold();
            }
            else if (piled > _budget)
            {
                // Unity's own next one takes a third of the time of one asked for.
                _collections = GC.CollectionCount(0);
                LetGo();
            }
        }

        private static void Hold()
        {
            _holding = true;
            _atLast = GC.GetTotalMemory(false);
            GarbageCollector.GCMode = GarbageCollector.Mode.Disabled;
        }

        private static void LetGo()
        {
            _holding = false;
            GarbageCollector.GCMode = GarbageCollector.Mode.Enabled;
        }

        private static void Collect()
        {
            var mode = GarbageCollector.GCMode;
            GarbageCollector.GCMode = GarbageCollector.Mode.Enabled;
            GC.Collect();
            GarbageCollector.GCMode = mode;
            _atLast = GC.GetTotalMemory(false);
        }

        internal static void Clear()
        {
            if (_holding) LetGo();
            _assetsWait = false;
        }
    }
}
