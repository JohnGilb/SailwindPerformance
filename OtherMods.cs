using HarmonyLib;
using System;
using System.Reflection;
using UnityEngine;

namespace SailwindPerformance
{
    /// <summary>
    /// Small jobs that other mods do in every frame and that can wait a few: the lamps, sounds and people of Cape Mercy while it is far out
    /// of sight, and the search for a lateen's ropes near where the player looks. Each is found by name; one that its mod no
    /// longer has is left out.
    /// </summary>
    internal static class OtherMods
    {
        // Farther than any light or land shows.
        private const float Far = 30000f;
        private const int FarEvery = 10, LookEvery = 5, ShipsEvery = 8;

        private static FieldInfo _capeRoot;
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
                Patch(harmony, "LampOilIsland.Island", "Tick", nameof(CapeSettled));
                Patch(harmony, "LampOilIsland.CapeMercySeason", "Tick", nameof(CapeSettled));
            }
            InstallHooks(harmony);
            MethodInfo debug = AccessTools.DeclaredMethod(typeof(Debugger), "Update");
            if (debug != null) harmony.Patch(debug, new HarmonyMethod(typeof(OtherMods), nameof(Cheats)));
            // The game's own: whether each ship of the world is within 10 km, to switch it on or off.
            MethodInfo ships = AccessTools.DeclaredMethod(typeof(BoatHorizonPerformanceSwitcher), "Update");
            if (ships != null) harmony.Patch(ships, new HarmonyMethod(typeof(OtherMods), nameof(FarShips)));

            // Breathing Lateens.
            Type lateens = AccessTools.TypeByName("BetterLateens.Plugin");
            MethodInfo alt = lateens != null ? AccessTools.DeclaredMethod(lateens, "IsAltHeld", Type.EmptyTypes) : null;
            if (alt != null && alt.IsStatic && alt.ReturnType == typeof(bool))
            {
                _altHeld = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), alt);
                Patch(harmony, "BetterLateens.LateenShroudShifter", "UpdateGlobalHover", nameof(Gaze));
                Patch(harmony, "BetterLateens.LateenTackVang", "UpdateGlobalTackHover", nameof(Gaze));
            }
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

        // Those switched off count the time to their next look by the frames in which they are asked.
        private static readonly AccessTools.FieldRef<BoatHorizon, float> NextLook = AccessTools.FieldRefAccess<BoatHorizon, float>("updateCooldown");
        private static float _skipped;
        private static bool FarShips(BoatHorizonPerformanceSwitcher __instance)
        {
            if (!Plugin.RestFarScripts.Value || !GameState.playing || GameState.recovering) { _skipped = 0f; return true; }
            if (!Turn(ShipsEvery)) { _skipped += Time.deltaTime; return false; }
            foreach (BoatHorizon ship in __instance.horizons)
                if (ship && !ship.transform.parent.gameObject.activeInHierarchy) NextLook(ship) -= _skipped;
            _skipped = 0f;
            return true;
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
            if (Turn(FarEvery) || !Plugin.RestCapeMercy.Value) return true;
            Look();
            return !_capeFar;
        }

        // ---- Cape Mercy's weather, snow and ice, its harbour and its keepers. Some of it eases from one state to another by the
        // time that went by, so it gets a minute to settle; and it reads keys.
        private const int SettledEvery = 8;
        private static float _capeSettledAt = -1f;

        private static bool CapeSettled()
        {
            if (!Plugin.RestCapeMercy.Value) return true;
            Look();
            if (!_capeFar || !Sailing || Input.anyKeyDown) { _capeSettledAt = -1f; return true; }
            if (_capeSettledAt < 0f) _capeSettledAt = Time.unscaledTime + 60f;
            return Time.unscaledTime < _capeSettledAt || Turn(SettledEvery);
        }

        private static bool Sailing => GameState.playing && !GameState.currentlyLoading && !GameState.justStarted && !GameState.recovering;

        // ---- Hooks Hang More: each thing that can be held asks for the mouse wheel in every frame. We ask once for all of them.
        private static Type _hook;
        private static Action<object> _hookTurn;
        private static readonly System.Collections.Generic.List<Behaviour> Hooks = new System.Collections.Generic.List<Behaviour>();
        private static bool _hooksRest;

        private static void InstallHooks(Harmony harmony)
        {
            Type t = AccessTools.TypeByName("HooksHangMore.PickupableItemAddOns");
            MethodInfo start = t != null ? AccessTools.DeclaredMethod(t, "Start") : null, update = t != null ? AccessTools.DeclaredMethod(t, "Update") : null;
            if (start == null || update == null || !typeof(Behaviour).IsAssignableFrom(t)) return;
            _hook = t;
            _hookTurn = (Action<object>)AccessTools.DeclaredMethod(typeof(OtherMods), nameof(Open)).MakeGenericMethod(t).Invoke(null, new object[] { update });
            harmony.Patch(start, null, new HarmonyMethod(typeof(OtherMods), nameof(HookMade)));
            foreach (UnityEngine.Object o in UnityEngine.Object.FindObjectsOfType(t)) Hooks.Add((Behaviour)o);
            _patched++;
        }

        private static Action<object> Open<T>(MethodInfo method)
        {
            var call = (Action<T>)Delegate.CreateDelegate(typeof(Action<T>), method);
            return o => call((T)o);
        }

        private static void HookMade(Behaviour __instance)
        {
            Hooks.Add(__instance);
            if (_hooksRest) __instance.enabled = false;
        }

        private static float _nextHooks;

        internal static void Update()
        {
            if (_hook == null) return;
            bool rest = Plugin.OneHookCheck.Value;
            if (rest != _hooksRest || Time.unscaledTime >= _nextHooks)
            {
                _hooksRest = rest;
                _nextHooks = Time.unscaledTime + 10f;
                for (int i = Hooks.Count - 1; i >= 0; i--)
                    if (Hooks[i]) { if (Hooks[i].enabled == rest) Hooks[i].enabled = !rest; }
                    else Hooks.RemoveAt(i);
            }
            if (!rest || !GameInput.GetKey(InputName.RotateH)) return;
            foreach (Behaviour hook in Hooks)
                if (hook && hook.gameObject.activeInHierarchy) _hookTurn(hook);
        }

        internal static void Clear()
        {
            foreach (Behaviour hook in Hooks)
                if (hook) hook.enabled = true;
            Hooks.Clear();
            _hooksRest = false;
            _hook = null;
        }

        // The game's own debugging keys. Without a key there is nothing in it but a text nobody sees.
        private static bool Cheats() => !Plugin.RestDebugKeys.Value || Input.anyKeyDown || Application.isEditor;

        // What it found last stays until the next search. A click is always searched for, and so is everything while its key (Alt)
        // is held: the mod then writes its text where the search last saw the rope, and the ship moves on every frame.
        private static Func<bool> _altHeld;
        private static bool Gaze() => Turn(LookEvery) || !Plugin.FewerRopeSearches.Value || Input.GetMouseButton(1) || _altHeld();
    }
}
