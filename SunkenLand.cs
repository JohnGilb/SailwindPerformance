using Crest;
using HarmonyLib;
using System.Collections.Generic;
using UnityEngine;

namespace SailwindPerformance
{
    /// <summary>
    /// The game lowers islands beyond the horizon into the sea, hundreds of metres when they are far off. Unity still gets
    /// the ground of each one ready for every camera, every frame, even those much farther away than a camera can see. Here
    /// ground that lies deep under the sea is switched off until its island comes up again, and so are its rocks and houses,
    /// which Unity otherwise goes through as well to find that they are out of sight.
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

        private sealed class Rocks
        {
            internal readonly List<MeshRenderer> Off = new List<MeshRenderer>();
            internal float Top;      // the highest of them, above the island's foot
            internal float Since;    // when the island was met, or last needed
            internal bool Ours;      // no mod switches parts of it for its own ends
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
        private static readonly Dictionary<IslandHorizon, Rocks> Stones = new Dictionary<IslandHorizon, Rocks>();
        private static readonly List<MeshRenderer> Meshes = new List<MeshRenderer>();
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

        internal static int StonesOff
        {
            get
            {
                int n = 0;
                foreach (Rocks rocks in Stones.Values) n += rocks.Off.Count;
                return n;
            }
        }

        internal static void Install(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(IslandHorizon), "Start"), postfix: new HarmonyMethod(typeof(SunkenLand), nameof(Met)));
            harmony.Patch(AccessTools.Method(typeof(OceanDepthCache), "PopulateCache"), new HarmonyMethod(typeof(SunkenLand), nameof(BeforePhotograph)));
            if (Plugin.Generation < 2) return;
            foreach (IslandHorizon island in Object.FindObjectsOfType<IslandHorizon>()) Met(island);
        }

        internal static void Update()
        {
            if (!Plugin.SkipSunkenLand.Value)
            {
                if (All.Count > 0 || Stones.Count > 0) Restore();
                return;
            }
            if (Time.frameCount % LookEvery == 0) Look();
            if ((Time.frameCount & 15) != 0) return;
            float now = Time.unscaledTime;
            foreach (KeyValuePair<IslandHorizon, Rocks> pair in Stones)
                if (pair.Value.Off.Count > 0 && (!pair.Key || pair.Key.transform.position.y + pair.Value.Top > Rising)) Raise(pair.Value);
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
                Stones.Remove(island);
                return;
            }
            LookAtStones(island);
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
            foreach (Rocks rocks in Stones.Values) Raise(rocks);
            foreach (Ground g in All)
                if (g.Off && g.Terrain) TurnOn(g);
        }

        private static void LookAtStones(IslandHorizon island)
        {
            Rocks rocks;
            if (!Stones.TryGetValue(island, out rocks))
                Stones[island] = rocks = new Rocks { Since = Time.unscaledTime, Ours = IsOurs(island) };
            float y = island.transform.position.y;
            if (!rocks.Ours || y > Deep || Time.unscaledTime - rocks.Since < Settled) return;
            island.GetComponentsInChildren(false, Meshes);
            foreach (MeshRenderer mesh in Meshes)
            {
                if (!mesh.enabled) continue;
                float top = mesh.bounds.max.y;
                if (top > Deep) continue;
                if (rocks.Off.Count == 0) rocks.Top = float.MinValue;
                rocks.Top = Mathf.Max(rocks.Top, top - y);
                rocks.Off.Add(mesh);
                mesh.enabled = false;
            }
            Meshes.Clear();
        }

        // Those of the game and of Terra Incognita. The big islands of other mods show and hide parts of theirs themselves.
        private static bool IsOurs(IslandHorizon island) =>
            island.name.StartsWith("island ", System.StringComparison.OrdinalIgnoreCase) || island.name.StartsWith("terra incognita", System.StringComparison.OrdinalIgnoreCase);

        private static void Raise(Rocks rocks)
        {
            if (rocks.Off.Count == 0) return;
            foreach (MeshRenderer mesh in rocks.Off)
                if (mesh) mesh.enabled = true;
            rocks.Off.Clear();
            rocks.Since = Time.unscaledTime;
        }

        private static void TurnOn(Ground g)
        {
            g.Terrain.enabled = true;
            g.Off = false;
            g.Since = Time.unscaledTime;
        }

        private static void Restore()
        {
            foreach (Rocks rocks in Stones.Values) Raise(rocks);
            Stones.Clear();
            foreach (Ground g in All)
                if (g.Off && g.Terrain) g.Terrain.enabled = true;
            All.Clear();
            Known.Clear();
        }
    }
}
