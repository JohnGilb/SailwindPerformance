using HarmonyLib;
using System;
using System.Reflection;
using UnityEngine;

namespace SailwindPerformance
{
    /// <summary>
    /// Hanging Hammocks swings every hammock and lays its ropes anew in every frame. One that no camera sees hangs still, its
    /// ropes put away, until it comes into view.
    /// </summary>
    internal static class Hammocks
    {
        private const int LooksEvery = 8;

        private static AccessTools.FieldRef<object, ShipItem> _item;
        private static AccessTools.FieldRef<object, Renderer[]> _cloth;
        private static AccessTools.FieldRef<object, bool> _dirty, _hasPrev, _hung;
        private static AccessTools.FieldRef<object, float> _recheck;
        private static AccessTools.FieldRef<object, Vector3[]> _top;
        private static AccessTools.FieldRef<object, Behaviour> _outline;
        private static AccessTools.FieldRef<object, Behaviour[]> _outlines;
        private static Action<object, bool> _ropes;

        private static readonly Plane[] View = new Plane[6];
        private static int _frame = -1;
        private static bool _camera;

        /// <summary>Called once every mod is there.</summary>
        internal static void Install(Harmony harmony)
        {
            Type t = AccessTools.TypeByName("HangingHammock.HammockHanger");
            if (t == null) return;
            _item = Field<ShipItem>(t, "item");
            _cloth = Field<Renderer[]>(t, "hammockRenderers");
            _dirty = Field<bool>(t, "anchorsDirty");
            _hasPrev = Field<bool>(t, "hasPrev");
            _recheck = Field<float>(t, "anchorRecheckAt");
            _top = Field<Vector3[]>(t, "topL");
            _outline = Field<Behaviour>(t, "rootOutline");
            _outlines = Field<Behaviour[]>(t, "partOutlines");
            _hung = Field<bool>(t, "<IsHung>k__BackingField");
            _ropes = (Action<object, bool>)AccessTools.DeclaredMethod(typeof(Hammocks), nameof(Open)).MakeGenericMethod(t)
                .Invoke(null, new object[] { Need(AccessTools.DeclaredMethod(t, "SetRopesVisible", new[] { typeof(bool) }), "SetRopesVisible") });
            harmony.Patch(Need(AccessTools.DeclaredMethod(t, "LateUpdate"), "LateUpdate"), new HarmonyMethod(typeof(Hammocks), nameof(Hang)));
            harmony.Patch(Need(AccessTools.DeclaredMethod(t, "MirrorVisuals", new[] { typeof(bool) }), "MirrorVisuals"), new HarmonyMethod(typeof(Hammocks), nameof(Looks)));
            Plugin.Log.LogInfo("Hanging Hammocks: those out of sight hang still.");
        }

        private static AccessTools.FieldRef<object, T> Field<T>(Type type, string name)
        {
            FieldInfo f = AccessTools.DeclaredField(type, name);
            if (f == null || f.IsStatic || f.FieldType != typeof(T)) throw new MissingFieldException(type.Name, name);
            return AccessTools.FieldRefAccess<object, T>(f);
        }

        private static Action<object, bool> Open<T>(MethodInfo method)
        {
            var call = (Action<T, bool>)Delegate.CreateDelegate(typeof(Action<T, bool>), method);
            return (o, on) => call((T)o, on);
        }

        private static MethodInfo Need(MethodInfo method, string name) => method ?? throw new MissingMethodException("HammockHanger", name);

        private static bool Hang(MonoBehaviour __instance)
        {
            if (!Plugin.RestHammocks.Value || !_hung(__instance) || _dirty(__instance)) return true;
            ShipItem item = _item(__instance);
            if ((object)item == null || (object)item.held != null || item.IsLookedAt()) return true;
            float recheck = _recheck(__instance);
            if (recheck > 0f && Time.time >= recheck) return true;
            Transform at = __instance.transform;
            if (GameState.inBed == at || Seen(__instance, at)) return true;
            _ropes(__instance, false);
            _hasPrev(__instance) = false;   // where it hung last says nothing about its speed when it is seen again
            return false;
        }

        /// <summary>Whether the player's camera may take in anything of a ball. Yes if there is no camera.</summary>
        internal static bool InView(Vector3 centre, float reach)
        {
            if (_frame != Time.frameCount)
            {
                _frame = Time.frameCount;
                Camera camera = Camera.main;
                _camera = camera;
                if (_camera) GeometryUtility.CalculateFrustumPlanes(camera, View);
            }
            if (!_camera) return true;
            for (int i = 0; i < 4; i++)   // the sides
                if (View[i].GetDistanceToPoint(centre) < -reach) return false;
            return true;
        }

        // By its cloth (any camera, and the lamps that throw its shadow), and by a ball that takes in the ropes.
        private static bool Seen(object hammock, Transform at)
        {
            Renderer[] cloth = _cloth(hammock);
            if (cloth == null) return true;
            foreach (Renderer r in cloth)
                if (r && r.isVisible) return true;
            float reach = 2f;
            Vector3[] top = _top(hammock);
            if (top != null)
                foreach (Vector3 hook in top) reach = Mathf.Max(reach, hook.magnitude);
            reach += 0.5f;
            return InView(at.position, reach);
        }

        // Copies whether the hammock is shown and outlined to its parts, by reflection. Only an outline changes often.
        private static bool Looks(MonoBehaviour __instance, bool __0)
        {
            if (!Plugin.RestHammocks.Value) return true;
            if ((Time.frameCount + (__instance.GetInstanceID() >> 1 & 0xffff)) % LooksEvery == 0) return true;
            Behaviour outline = _outline(__instance);
            Behaviour[] parts = _outlines(__instance);
            Renderer[] cloth = _cloth(__instance);
            if ((object)outline == null || parts == null || parts.Length == 0 || cloth == null || cloth.Length == 0) return true;
            return outline.enabled || (object)parts[0] != null && parts[0].enabled || cloth[0].enabled != __0;
        }
    }
}
