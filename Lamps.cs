using HarmonyLib;
using System.Collections.Generic;
using UnityEngine;

namespace SailwindPerformance
{
    /// <summary>
    /// Every lantern lit aboard a ship makes Unity draw everything in its reach once more, which for a laden ship is some
    /// hundreds of things a lantern, however far off she lies. Of a ship at the other end of the harbour the light can be worked
    /// out along with the rest, from corner to corner instead of pixel by pixel.
    /// </summary>
    internal static class Lamps
    {
        // As it looks without a spyglass (m).
        private const float Far = 80f, Back = 70f;
        private const int PerFrame = 8;

        private sealed class Lamp { internal ShipItemLight Item; internal Light Light; internal bool Simple; }

        private static readonly List<Lamp> All = new List<Lamp>();
        private static readonly AccessTools.FieldRef<ShipItemLight, Light> LightOf = AccessTools.FieldRefAccess<ShipItemLight, Light>("light");
        private static int _next;

        internal static int SimpleCount
        {
            get { int n = 0; foreach (Lamp l in All) if (l.Simple) n++; return n; }
        }

        internal static void Install(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(ShipItemLight), "OnLoad"), postfix: new HarmonyMethod(typeof(Lamps), nameof(Loaded)));
            if (Plugin.Generation < 2) return;
            foreach (ShipItemLight item in Resources.FindObjectsOfTypeAll<ShipItemLight>())
                if (item.gameObject.scene.IsValid()) Loaded(item);
        }

        private static void Loaded(ShipItemLight __instance)
        {
            Light light = LightOf(__instance);
            if (!light || light.renderMode != LightRenderMode.Auto) return;
            foreach (Lamp l in All)
                if (l.Item == __instance) return;
            All.Add(new Lamp { Item = __instance, Light = light });
        }

        internal static void Clear()
        {
            foreach (Lamp l in All) Restore(l);
        }

        private static void Restore(Lamp l)
        {
            if (!l.Simple) return;
            l.Simple = false;
            // Unless somebody else has set it meanwhile.
            if (l.Light && l.Light.renderMode == LightRenderMode.ForceVertex) l.Light.renderMode = LightRenderMode.Auto;
        }

        internal static void Update()
        {
            if (All.Count == 0) return;
            if (!Plugin.SimpleFarLamps.Value)
            {
                Clear();
                return;
            }
            Camera camera = Camera.main;
            if (!camera) return;
            Vector3 eye = camera.transform.position;
            float zoom = FarIslands.Zoom();
            for (int i = Mathf.Min(PerFrame, All.Count); i > 0 && All.Count > 0; i--)
            {
                if (_next >= All.Count) _next = 0;
                Lamp l = All[_next];
                if (!l.Item || !l.Light)
                {
                    All[_next] = All[All.Count - 1];
                    All.RemoveAt(All.Count - 1);
                    continue;
                }
                _next++;
                float away = (l.Light.transform.position - eye).magnitude * zoom;
                if (l.Simple)
                {
                    if (away < Back) Restore(l);
                }
                else if (away > Far && l.Light.renderMode == LightRenderMode.Auto)
                {
                    l.Light.renderMode = LightRenderMode.ForceVertex;
                    l.Simple = true;
                }
            }
        }
    }
}
