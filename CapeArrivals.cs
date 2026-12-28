using HarmonyLib;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace SailwindPerformance
{
    /// <summary>
    /// Two things Cape Mercy does right after its island is there, wherever you are: it opens close to a hundred sound
    /// files, one a frame and 50 ms each, and dresses all its townspeople in a single frame. The sounds carry 5 km at the
    /// most, so far away they can wait; the mod is silent until it has them all. The people are dressed one at a time.
    /// </summary>
    internal static class CapeArrivals
    {
        private const float SoundsFrom = 20000f;    // a quarter of an hour's sailing before the first can be heard
        private const float AtOnce = 8000f;
        private const float BetweenSounds = 1.5f, BetweenPeople = 0.3f;

        private static Func<Vector3> _centre;
        private static FieldInfo _root;
        private static AccessTools.FieldRef<bool> _started;
        private static AccessTools.FieldRef<object, Transform> _body;
        private static float _nextPerson, _waited = float.MinValue, _firstWait = float.MinValue;
        private static bool _loading;
        private static int _frame = -1;
        private static float _distance;

        internal static void Install(Harmony harmony)
        {
            Type island = AccessTools.TypeByName("LampOilIsland.Island");
            if (island == null) return;
            MethodInfo centre = AccessTools.DeclaredMethod(island, "RealCenter");
            _root = AccessTools.Field(island, "_root");
            if (centre == null || !centre.IsStatic || centre.ReturnType != typeof(Vector3) || centre.GetParameters().Length != 0 || _root == null || !_root.IsStatic) return;
            _centre = (Func<Vector3>)Delegate.CreateDelegate(typeof(Func<Vector3>), centre);

            Type sounds = island.Assembly.GetType("LampOilIsland.CapeMercySfx");
            MethodInfo tick = sounds != null ? AccessTools.DeclaredMethod(sounds, "Tick", Type.EmptyTypes) : null;
            MethodInfo load = sounds != null ? AccessTools.DeclaredMethod(sounds, "LoadAll", Type.EmptyTypes) : null;
            FieldInfo started = sounds != null ? AccessTools.Field(sounds, "_started") : null;
            if (tick != null && load != null && load.ReturnType == typeof(IEnumerator) && started != null && started.IsStatic && started.FieldType == typeof(bool))
            {
                _started = AccessTools.StaticFieldRefAccess<bool>(started);
                harmony.Patch(tick, new HarmonyMethod(typeof(CapeArrivals), nameof(BeforeSounds)));
                harmony.Patch(load, null, new HarmonyMethod(typeof(CapeArrivals), nameof(AfterLoad)));
            }

            Type person = island.Assembly.GetType("LampOilIsland.TradeHouse+NpcFigure");
            MethodInfo update = person != null ? AccessTools.DeclaredMethod(person, "Update") : null;
            FieldInfo body = person != null ? AccessTools.Field(person, "_body") : null;
            if (update != null && body != null && !body.IsStatic && body.FieldType == typeof(Transform))
            {
                _body = AccessTools.FieldRefAccess<object, Transform>(body);
                harmony.Patch(update, new HarmonyMethod(typeof(CapeArrivals), nameof(BeforePerson)));
            }
        }

        /// <summary>For the notice.</summary>
        internal static void Describe(List<string> into)
        {
            if (_loading) into.Add("Cape Mercy's sounds");
            // (Some are tried again seconds later: not worth another word.)
            if (Time.unscaledTime < _waited + BetweenPeople && Time.unscaledTime < _firstWait + 4f) into.Add("Cape Mercy's people");
        }

        private static bool Asleep => GameState.eyesFullyClosed;

        private static float Distance()
        {
            if (_frame == Time.frameCount) return _distance;
            _frame = Time.frameCount;
            FloatingOriginManager origin = FloatingOriginManager.instance;
            if (!origin || !Refs.observerMirror) return _distance = 0f;
            Vector3 d = _centre() - origin.ShiftingPosToRealPos(Refs.observerMirror.transform.position);
            return _distance = new Vector2(d.x, d.z).magnitude;
        }

        private static bool BeforeSounds() => _started() || !Plugin.LateCapeSounds.Value || Asleep || Distance() < SoundsFrom;

        private static void AfterLoad(ref IEnumerator __result) => __result = Unhurried(__result);

        // The mod's own steps, with a pause after each file.
        private static IEnumerator Unhurried(IEnumerator all)
        {
            _loading = true;
            try
            {
                IEnumerator files = Files(all);
                while (files.MoveNext()) yield return files.Current;
            }
            finally { _loading = false; }
        }

        private static IEnumerator Files(IEnumerator all)
        {
            while (all.MoveNext())
            {
                var folder = all.Current as IEnumerator;
                if (folder == null) { yield return all.Current; continue; }
                while (folder.MoveNext())
                {
                    yield return folder.Current;
                    float until = Time.unscaledTime + BetweenSounds;
                    while (Time.unscaledTime < until && Plugin.LateCapeSounds.Value && !Asleep && Distance() > AtOnce) yield return null;
                }
            }
        }

        private static bool BeforePerson(object __instance)
        {
            if (_body(__instance)) return true;
            if (Time.unscaledTime < _nextPerson && Plugin.CapePeopleInTurn.Value && !Asleep && Distance() > AtOnce) { if (Time.unscaledTime > _waited + 60f) _firstWait = Time.unscaledTime; _waited = Time.unscaledTime; return false; }
            _nextPerson = Time.unscaledTime + BetweenPeople;
            return true;
        }
    }
}
