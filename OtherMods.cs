using HarmonyLib;
using System;
using System.Reflection;
using UnityEngine;

namespace SailwindPerformance
{
    /// <summary>
    /// Small jobs that other mods do in every frame and that can wait a few: the lamps, sounds and people of islands far out
    /// of sight, and the search for a lateen's ropes near where the player looks. Each is found by name; one that its mod no
    /// longer has is left out.
    /// </summary>
    internal static class OtherMods
    {
        // Farther than any light or land shows.
        private const float Far = 30000f;
        private const int FarEvery = 10, LookEvery = 5;

        private static FieldInfo _capeRoot, _dalkey;
        private static AccessTools.FieldRef<object, Transform> _lampAt;
        private static int _patched, _frame = -1;
        private static bool _capeFar;
        private static Vector3 _eye;

        /// <summary>Called once every mod is there.</summary>
        internal static void Install(Harmony harmony)
        {
            Type cape = AccessTools.TypeByName("LampOilIsland.IslandRange");
            _capeRoot = cape != null ? AccessTools.Field(cape, "_root") : null;
            if (_capeRoot != null && _capeRoot.IsStatic && _capeRoot.FieldType == typeof(Transform))
            {
                Patch(harmony, "LampOilIsland.TradeHouse", "TickLamps", nameof(Cape));
                Patch(harmony, "LampOilIsland.CapeMercySfx", "Tick", nameof(Cape));
                Patch(harmony, "LampOilIsland.TradeHouse+NpcLife", "LateUpdate", nameof(Cape));
            }

            Type tower = AccessTools.TypeByName("TamarackIsland.MartelloTowerPlugin");
            _dalkey = tower != null ? AccessTools.Field(tower, "_dk") : null;
            if (_dalkey != null && !_dalkey.IsStatic && _dalkey.FieldType == typeof(GameObject))
                Patch(harmony, "TamarackIsland.MartelloTowerPlugin", "DkLightsTick", nameof(Dalkey));
            Type light = AccessTools.TypeByName("TamarackIsland.FarLight");
            FieldInfo anchor = light != null ? AccessTools.Field(light, "anchor") : null;
            if (anchor != null && !anchor.IsStatic && anchor.FieldType == typeof(Transform))
            {
                _lampAt = AccessTools.FieldRefAccess<object, Transform>(anchor);
                Patch(harmony, "TamarackIsland.FarLight", "LateUpdate", nameof(Lamp));
            }

            // Breathing Lateens.
            Patch(harmony, "BetterLateens.LateenShroudShifter", "UpdateGlobalHover", nameof(Gaze));
            Patch(harmony, "BetterLateens.LateenTackVang", "UpdateGlobalTackHover", nameof(Gaze));
            if (_patched > 0) Plugin.Log.LogInfo("Other mods' small jobs that can wait: " + _patched + ".");
        }

        private static void Patch(Harmony harmony, string type, string method, string prefix)
        {
            Type t = AccessTools.TypeByName(type);
            MethodInfo m = t != null ? AccessTools.DeclaredMethod(t, method) : null;
            if (m == null || m.ReturnType != typeof(void)) return;
            harmony.Patch(m, new HarmonyMethod(typeof(OtherMods), prefix));
            _patched++;
        }

        private static bool Turn(int every) => Time.frameCount % every == 0;

        private static void Look()
        {
            if (_frame == Time.frameCount) return;
            _frame = Time.frameCount;
            _capeFar = false;
            Camera camera = Camera.main;
            if (!camera) { _eye = new Vector3(float.NaN, 0f, 0f); return; }
            _eye = camera.transform.position;
            if (_capeRoot != null) _capeFar = IsFar(_capeRoot.GetValue(null) as Transform);
        }

        // Not when it is unknown: then the mod does as it always did.
        private static bool IsFar(Transform at)
        {
            if (!at) return false;
            Vector3 way = at.position - _eye;
            way.y = 0f;   // far islands are lowered, Cape Mercy by many kilometres
            return way.sqrMagnitude > Far * Far;
        }

        private static bool Cape()
        {
            if (Turn(FarEvery) || !Plugin.LazyMods.Value) return true;
            Look();
            return !_capeFar;
        }

        private static bool Dalkey(object __instance)
        {
            if (Turn(FarEvery) || !Plugin.LazyMods.Value) return true;
            Look();
            var island = _dalkey.GetValue(__instance) as GameObject;
            return !(island && IsFar(island.transform));
        }

        private static bool Lamp(object __instance)
        {
            if (Turn(FarEvery) || !Plugin.LazyMods.Value) return true;
            Look();
            return !IsFar(_lampAt(__instance));
        }

        // What it found last stays until the next search. A click is always searched for.
        private static bool Gaze() => Turn(LookEvery) || !Plugin.LazyMods.Value || Input.GetMouseButton(1);
    }
}
