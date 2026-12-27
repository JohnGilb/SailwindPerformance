using Crest;
using HarmonyLib;
using System.Collections.Generic;
using UnityEngine;

namespace SailwindPerformance
{
    /// <summary>
    /// The ocean keeps a map of the sea's depth around the player, in six sizes that reach 1 km at most. For each of them,
    /// every frame, it draws the sea floor of every island in the world, though at sea none is near enough to leave a mark.
    /// Here only those that reach into a map are drawn into it, and with none in reach the empty maps are left as they are.
    /// </summary>
    internal static class SeaFloor
    {
        // Room for the snap to whole texels and for the waves' sideways motion, by which an input may be shifted.
        private const float Margin = 50f;

        private static readonly Dictionary<ILodDataInput, Bounds> Near = new Dictionary<ILodDataInput, Bounds>();
        private static readonly Dictionary<ILodDataInput, Renderer> Drawn = new Dictionary<ILodDataInput, Renderer>();
        private const float Spare = 400f;
        private static bool _sorting;
        private static int _nextLook, _inputs;
        private static float _reach;
        private static Vector3 _centre;
        private static Texture _empty;

        internal static void Install(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(LodDataMgrSeaFloorDepth), "BuildCommandBuffer"),
                new HarmonyMethod(typeof(SeaFloor), nameof(Before)), finalizer: new HarmonyMethod(typeof(SeaFloor), nameof(After)));
            harmony.Patch(AccessTools.Method(typeof(RegisterLodDataInputBase), "Draw"), new HarmonyMethod(typeof(SeaFloor), nameof(BeforeDraw)));
        }

        internal static void Clear()
        {
            _sorting = false;
            _empty = null;
            Near.Clear();
            Drawn.Clear();
        }

        private static bool Before(LodDataMgrSeaFloorDepth __instance, OceanRenderer ocean)
        {
            _sorting = false;
            if (!Plugin.NearSeaFloor.Value || !ocean || !ocean.Root)
            {
                _empty = null;
                return true;
            }
            Vector3 centre = ocean.Root.position;
            float reach = 2f * ocean.CalcLodScale(ocean.CurrentLodCount - 1) + Margin;
            RenderTexture map = __instance.DataTexture as RenderTexture;
            var inputs = RegisterLodDataInputBase.GetRegistrar(typeof(LodDataMgrSeaFloorDepth));
            // At sea it is looked at again once a second, or when the player has moved on (or the world has, around them).
            if (Time.frameCount < _nextLook && map && _empty == map && map.IsCreated() && inputs.Count == _inputs && reach <= _reach && (centre - _centre).sqrMagnitude < Spare * Spare / 4f)
                return false;
            Near.Clear();
            bool nearly = false;
            bool other = false;
            if (Drawn.Count > inputs.Count + 50) Drawn.Clear();
            foreach (KeyValuePair<int, ILodDataInput> item in inputs)
            {
                Renderer r = RendererOf(item.Value);
                if (!r) { other = true; continue; }
                Bounds b = r.bounds;
                if (Touches(b, centre, reach)) Near[item.Value] = b;
                else nearly |= Touches(b, centre, reach + Spare);
            }
            if (!nearly && Near.Count == 0 && !other)
            {
                _nextLook = Time.frameCount + 60;
                _inputs = inputs.Count;
                _reach = reach;
                _centre = centre;
            }
            if (Near.Count > 0 || other)
            {
                _empty = null;
                _sorting = true;
                return true;
            }
            // Nothing in reach: emptied once, the maps stay empty.
            if (map && _empty == map && map.IsCreated()) return false;
            _empty = map;
            _sorting = true;
            return true;
        }

        private static void After() => _sorting = false;

        private static bool BeforeDraw(RegisterLodDataInputBase __instance, int lodIdx)
        {
            if (!_sorting) return true;
            Bounds b;
            if (!Near.TryGetValue(__instance, out b)) return !RendererOf(__instance);
            OceanRenderer ocean = OceanRenderer.Instance;
            return Touches(b, ocean.Root.position, 2f * ocean.CalcLodScale(lodIdx) + Margin);
        }

        private static Renderer RendererOf(ILodDataInput input)
        {
            Renderer r;
            if (Drawn.TryGetValue(input, out r) && r) return r;
            var c = input as RegisterSeaFloorDepthInput;
            r = c ? c.GetComponent<Renderer>() : null;
            if (r) Drawn[input] = r;
            return r;
        }

        private static bool Touches(Bounds b, Vector3 centre, float reach) =>
            b.min.x < centre.x + reach && b.max.x > centre.x - reach && b.min.z < centre.z + reach && b.max.z > centre.z - reach;
    }
}
