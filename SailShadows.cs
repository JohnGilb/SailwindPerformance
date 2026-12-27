using HarmonyLib;
using System.Collections.Generic;
using UnityEngine;

namespace SailwindPerformance
{
    /// <summary>
    /// How much the other sails take the wind out of each one, which the game looks into with a ray a frame for every sail,
    /// over and over. The same rays, but a sail's nine are spread over a third of a second or so.
    /// </summary>
    internal static class SailShadows
    {
        private sealed class State
        {
            internal Vector3[] Points;
            internal int Next;
            internal float Sum, Due;
        }

        private const float Reach = 18f;
        private const int Sails = 1 << 24;
        private const float Every = 0.04f;

        private static readonly Dictionary<SailShadowCol, State> States = new Dictionary<SailShadowCol, State>();
        private static readonly Dictionary<Collider, Sail> Owners = new Dictionary<Collider, Sail>();
        private static readonly AccessTools.FieldRef<SailShadowCol, float> Shadow = AccessTools.FieldRefAccess<SailShadowCol, float>("currentShadow");
        private static readonly AccessTools.FieldRef<SailShadowCol, bool> Checking = AccessTools.FieldRefAccess<SailShadowCol, bool>("checking");
        private static readonly AccessTools.FieldRef<SailShadowCol, Mesh> Shape = AccessTools.FieldRefAccess<SailShadowCol, Mesh>("colMesh");
        private static bool _othersChecked, _others;

        internal static void Install(Harmony harmony) =>
            harmony.Patch(AccessTools.Method(typeof(SailShadowCol), "Update"), new HarmonyMethod(typeof(SailShadows), nameof(Before)));

        internal static void Clear()
        {
            States.Clear();
            Owners.Clear();
        }

        private static bool PatchedByOthers()
        {
            if (_othersChecked) return _others;
            _othersChecked = true;
            foreach (string owner in Harmony.GetPatchInfo(AccessTools.Method(typeof(SailShadowCol), "Update")).Owners) _others |= owner != Plugin.PLUGIN_ID;
            var check = AccessTools.Method(typeof(SailShadowCol), "CheckShadow");
            foreach (var method in new[] { check, AccessTools.EnumeratorMoveNext(check) })
            {
                Patches patches = Harmony.GetPatchInfo(method);
                _others |= patches != null && patches.Owners.Count > 0;
            }
            if (_others) Plugin.Log.LogInfo("Another mod changes how sails shade each other; leaving that to the game.");
            return _others;
        }

        private static bool Before(SailShadowCol __instance)
        {
            if (!Plugin.SlowSailShadows.Value || PatchedByOthers() || Checking(__instance)) return true;   // one the game has begun runs out
            float now = Time.unscaledTime;
            State state;
            if (!States.TryGetValue(__instance, out state))
            {
                if (States.Count > 200) Clear();   // sails that are gone
                States[__instance] = state = new State { Points = Shape(__instance).vertices, Due = now + Random.Range(0f, Every) };
            }
            if (now < state.Due) return false;
            state.Due = now + Every * Random.Range(0.9f, 1.1f);
            Sail own = __instance.GetSail();
            if (own.currentUnroll <= 0f || state.Points.Length == 0) return false;

            RaycastHit hit;
            Vector3 from = __instance.transform.TransformPoint(state.Points[state.Next]);
            if (Physics.Raycast(from, -Wind.currentWind, out hit, Reach, Sails))
            {
                Sail other = OwnerOf(hit.collider);
                if (other && other != own) state.Sum += other.currentUnroll * Mathf.InverseLerp(Reach, Reach * 0.15f, hit.distance);
            }
            if (++state.Next < state.Points.Length) return false;
            Shadow(__instance) = state.Sum / state.Points.Length;
            state.Next = 0;
            state.Sum = 0f;
            return false;
        }

        private static Sail OwnerOf(Collider collider)
        {
            Sail sail;
            if (Owners.TryGetValue(collider, out sail)) return sail;
            var shadow = collider.GetComponent<SailShadowCol>();
            return Owners[collider] = shadow ? shadow.GetSail() : null;
        }
    }
}
