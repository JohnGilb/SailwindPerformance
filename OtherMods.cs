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

            InstallTamarack(harmony, tower);
            if (_capeRoot != null && _capeRoot.IsStatic && _capeRoot.FieldType == typeof(Transform))
            {
                Patch(harmony, "LampOilIsland.Island", "Tick", nameof(CapeSettled));
                Patch(harmony, "LampOilIsland.CapeMercySeason", "Tick", nameof(CapeSettled));
            }
            InstallHooks(harmony);
            MethodInfo debug = AccessTools.DeclaredMethod(typeof(Debugger), "Update");
            if (debug != null) harmony.Patch(debug, new HarmonyMethod(typeof(OtherMods), nameof(Cheats)));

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

        private static bool Dalkey(object __instance)
        {
            if (Turn(FarEvery) || !Plugin.RestTamarack.Value) return true;
            Look();
            var island = _dalkey.GetValue(__instance) as GameObject;
            return !(island && IsFar(island.transform));
        }

        private static bool Lamp(object __instance)
        {
            if (Turn(FarEvery) || !Plugin.RestTamarack.Value) return true;
            Look();
            return !IsFar(_lampAt(__instance));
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

        // ---- Tamarack and the Dalkey Islands.
        private const float Near = 3000f;
        private const int PollEvery = 4, HarbourEvery = 5;
        private static FieldInfo _tower, _places;
        private static AccessTools.FieldRef<object, bool> _hold;
        private static AccessTools.FieldRef<object, Action> _rest;
        private static float _settledAt = -1f, _placesAt;
        private static bool _placesFar, _placesNear = true;

        private static void InstallTamarack(Harmony harmony, Type tower)
        {
            if (tower == null || _dalkey == null || _dalkey.IsStatic) return;
            FieldInfo places = AccessTools.DeclaredField(tower, "_dkPlaces"), hold = AccessTools.DeclaredField(tower, "_dkLoadHold"), rest = AccessTools.DeclaredField(tower, "_dkRest");
            foreach (string name in new[] { "Instance", "instance", "<Instance>k__BackingField" })
                if (_tower == null) _tower = AccessTools.DeclaredField(tower, name);
            if (places == null || hold == null || rest == null || _tower == null || !_tower.IsStatic || hold.FieldType != typeof(bool) || rest.FieldType != typeof(Action)
                || !typeof(System.Collections.Generic.List<IslandHorizon>).IsAssignableFrom(places.FieldType)) return;
            _places = places;
            _hold = AccessTools.FieldRefAccess<object, bool>(hold);
            _rest = AccessTools.FieldRefAccess<object, Action>(rest);
            Patch(harmony, "TamarackIsland.TamarackOutlineGuard", "LateUpdate", nameof(Outlines));
            Patch(harmony, "TamarackIsland.MartelloTowerPlugin", "PortTick", nameof(Harbour));
            Patch(harmony, "TamarackIsland.MartelloTowerPlugin", "DalkeyTick", nameof(Harbour));
            Type poll = tower.Assembly.GetType("DixiecaptShared.IslandLoad");
            MethodInfo m = poll != null ? AccessTools.DeclaredMethod(poll, "Poll") : null;
            if (m == null || m.ReturnType != typeof(void)) return;
            harmony.Patch(m, new HarmonyMethod(typeof(OtherMods), nameof(Poll)));
            _patched++;
        }

        // How far the nearest of its islands is. With Scrambled Seas they may lie anywhere.
        private static void LookPlaces()
        {
            if (Time.unscaledTime < _placesAt) return;
            _placesAt = Time.unscaledTime + 1f;
            _placesFar = false;
            _placesNear = true;
            object tower = _tower.GetValue(null);
            Camera camera = Camera.main;
            if (tower == null || !camera) return;
            var main = _dalkey.GetValue(tower) as GameObject;
            var places = _places.GetValue(tower) as System.Collections.Generic.List<IslandHorizon>;
            if (!main || places == null) return;
            Vector3 eye = camera.transform.position;
            float nearest = Way(main.transform, eye);
            foreach (IslandHorizon place in places)
                if (place) nearest = Mathf.Min(nearest, Way(place.transform, eye));
            _placesNear = !(nearest > Near);
            _placesFar = nearest > Far;
        }

        private static float Way(Transform at, Vector3 eye)
        {
            Vector3 way = at.position - eye;
            way.y = 0f;
            return way.magnitude;
        }

        // It keeps the outlines off what is on those islands. Nothing there is outlined unless you are there.
        private static bool Outlines()
        {
            if (!Plugin.RestTamarack.Value || !Sailing) return true;
            LookPlaces();
            return _placesNear;
        }

        private static bool Harbour()
        {
            if (!Plugin.RestTamarack.Value) return true;
            LookPlaces();
            object tower;
            if (!_placesFar || !Sailing || Input.anyKeyDown || (tower = _tower.GetValue(null)) == null || _hold(tower) || _rest(tower) != null)
            {
                _settledAt = -1f;
                return true;
            }
            if (_settledAt < 0f) _settledAt = Time.unscaledTime + 60f;
            return Time.unscaledTime < _settledAt || Turn(HarbourEvery);
        }

        // Asks which islands you have come near, one after the other.
        private static bool Poll() => !Plugin.RestTamarack.Value || !Sailing || Turn(PollEvery);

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
