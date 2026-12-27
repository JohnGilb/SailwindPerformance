using Crest;
using HarmonyLib;
using System.Collections.Generic;
using UnityEngine;

namespace SailwindPerformance
{
    /// <summary>
    /// The game lowers islands beyond the horizon into the sea, hundreds of metres when they are far off. Unity still gets
    /// the ground of each one ready for every camera, every frame, even those much farther away than a camera can see. Here
    /// ground that lies deep under the sea is switched off until its island comes up again.
    /// </summary>
    internal static class SunkenLand
    {
        private sealed class Ground
        {
            internal Terrain Terrain;
            internal Transform At;
            internal float Top;      // its highest point, above its own foot
            internal float Since;    // when it was met, or last needed
            internal bool Off;
        }

        // Its highest point, in metres under the sea. A lookout aloft sees farther over the horizon than the player, for
        // whom the islands are lowered: up to some 80 m of land that is still under water here.
        private const float Deep = -150f, Rising = -140f;
        // The ocean photographs the sea floor of an island as it starts.
        private const float Settled = 15f;
        private const int LookEvery = 30;

        private static readonly List<IslandHorizon> Islands = new List<IslandHorizon>();
        private static readonly Dictionary<Terrain, Ground> Known = new Dictionary<Terrain, Ground>();
        private static readonly List<Ground> All = new List<Ground>();
        private static readonly List<Terrain> Found = new List<Terrain>();
        private static int _next;

        /// <summary>For tests.</summary>
        internal static int OffCount
        {
            get
            {
                int n = 0;
                foreach (Ground g in All) if (g.Off) n++;
                return n;
            }
        }

        internal static void Install(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(IslandHorizon), "Start"), postfix: new HarmonyMethod(typeof(SunkenLand), nameof(Met)));
            harmony.Patch(AccessTools.Method(typeof(OceanDepthCache), "PopulateCache"), new HarmonyMethod(typeof(SunkenLand), nameof(BeforePhotograph)));
        }

        internal static void Update()
        {
            if (!Plugin.SkipSunkenLand.Value)
            {
                if (All.Count > 0) Restore();
                return;
            }
            if (Time.frameCount % LookEvery == 0) Look();
            float now = Time.unscaledTime;
            for (int i = All.Count - 1; i >= 0; i--)
            {
                Ground g = All[i];
                if (!g.Terrain)
                {
                    Known.Remove(g.Terrain);
                    All.RemoveAt(i);
                    continue;
                }
                float top = g.At.position.y + g.Top;
                if (g.Off)
                {
                    // Someone else has switched it on: we have no more to do with it.
                    if (g.Terrain.enabled) { g.Off = false; g.Since = float.MaxValue; }
                    else if (top > Rising) TurnOn(g);
                }
                else if (top < Deep && now - g.Since > Settled && g.Terrain.enabled)
                {
                    g.Terrain.enabled = false;
                    g.Off = true;
                }
            }
        }

        internal static void Clear()
        {
            Restore();
            Islands.Clear();
        }

        private static void Met(IslandHorizon __instance)
        {
            if (!Islands.Contains(__instance)) Islands.Add(__instance);
        }

        // One island at a time: mods build theirs over many frames, and may change the ground later.
        private static void Look()
        {
            if (Islands.Count == 0) return;
            if (++_next >= Islands.Count) _next = 0;
            IslandHorizon island = Islands[_next];
            if (!island)
            {
                Islands.RemoveAt(_next);
                return;
            }
            island.GetComponentsInChildren(true, Found);
            foreach (Terrain t in Found)
            {
                if (!t.terrainData) continue;
                float top = t.terrainData.bounds.max.y;
                Ground g;
                if (Known.TryGetValue(t, out g)) g.Top = top;
                else
                {
                    g = new Ground { Terrain = t, At = t.transform, Top = top, Since = Time.unscaledTime };
                    Known[t] = g;
                    All.Add(g);
                }
            }
            Found.Clear();
        }

        private static void BeforePhotograph()
        {
            foreach (Ground g in All)
                if (g.Off && g.Terrain) TurnOn(g);
        }

        private static void TurnOn(Ground g)
        {
            g.Terrain.enabled = true;
            g.Off = false;
            g.Since = Time.unscaledTime;
        }

        private static void Restore()
        {
            foreach (Ground g in All)
                if (g.Off && g.Terrain) g.Terrain.enabled = true;
            All.Clear();
            Known.Clear();
        }
    }
}
