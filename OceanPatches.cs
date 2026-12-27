using Crest;
using HarmonyLib;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace SailwindPerformance
{
    /// <summary>
    /// Each patch of ocean in view is told, every frame, where the water's maps lie: some 330 times over it works out the same
    /// few numbers. Here they are worked out once a frame, and the patches of one size (they differ in nothing else) share
    /// one set of figures. A patch's bounds follow the waves' height only when that has changed by a step.
    /// </summary>
    internal static class OceanPatches
    {
        private sealed class Figures
        {
            internal LodTransform.RenderData[] From;
            internal int Frame = -1;
            internal Vector3 First, Last;
            internal float Scale;
            internal int Version, Sized;
            internal readonly Vector4[] Places = new Vector4[16], Sizes = new Vector4[16], Fading = new Vector4[16];
        }

        private sealed class Shared
        {
            internal readonly PropertyWrapperMPB Block = new PropertyWrapperMPB();
            internal bool Ready;
            internal int Total, Resolution, Factor;
        }

        private static readonly Figures[] Kept = { new Figures(), new Figures() };
        private static Shared[] _shared = new Shared[0];
        private static Camera _camera;
        private static int _frame, _update, _version;
        private static Vector3 _place;
        private static Material _material;

        private static Func<LodDataMgr, bool, int> _sampler;
        private static Func<int, RenderTexture> _mirrored;
        private static AccessTools.FieldRef<OceanChunkRenderer, int> _lod, _total, _resolution, _factor;
        private static int _reflection, _geometry, _underwater;

        // Bounds.
        private const float Step = 0.5f;
        private static float _side, _up, _scale;
        private static int _boundsFrame, _changedFrame;

        internal static void Install(Harmony harmony)
        {
            foreach (Type t in typeof(LodDataMgr).Assembly.GetTypes())
                if (typeof(LodDataMgr).IsAssignableFrom(t) && t != typeof(LodDataMgr) && t != typeof(LodDataMgrAnimWaves)
                    && t.GetMethod("BindData", AccessTools.all | System.Reflection.BindingFlags.DeclaredOnly) != null)
                    throw new Exception(t.Name + " binds its own data");
            _sampler = (Func<LodDataMgr, bool, int>)Delegate.CreateDelegate(typeof(Func<LodDataMgr, bool, int>), AccessTools.Method(typeof(LodDataMgr), "GetParamIdSampler"));
            _mirrored = (Func<int, RenderTexture>)Delegate.CreateDelegate(typeof(Func<int, RenderTexture>),
                AccessTools.Method(AccessTools.TypeByName("Crest.PreparedReflections"), "GetRenderTexture"));
            _lod = AccessTools.FieldRefAccess<OceanChunkRenderer, int>("_lodIndex");
            _total = AccessTools.FieldRefAccess<OceanChunkRenderer, int>("_totalLodCount");
            _resolution = AccessTools.FieldRefAccess<OceanChunkRenderer, int>("_lodDataResolution");
            _factor = AccessTools.FieldRefAccess<OceanChunkRenderer, int>("_geoDownSampleFactor");
            _reflection = Shader.PropertyToID("_ReflectionTex");
            _geometry = Shader.PropertyToID("_GeomData");
            _underwater = Shader.PropertyToID("_ForceUnderwater");
            harmony.Patch(AccessTools.Method(typeof(LodDataMgr), "BindData"), new HarmonyMethod(typeof(OceanPatches), nameof(BeforeBind)));
            harmony.Patch(AccessTools.Method(typeof(LodDataMgrAnimWaves), "BindData"), new HarmonyMethod(typeof(OceanPatches), nameof(BeforeBindWaves)));
            harmony.Patch(AccessTools.Method(typeof(OceanChunkRenderer), "OnWillRenderObject"), new HarmonyMethod(typeof(OceanPatches), nameof(BeforeDraw)));
            harmony.Patch(AccessTools.Method(typeof(OceanChunkRenderer), "Update"), new HarmonyMethod(typeof(OceanPatches), nameof(BeforeBounds)));
        }

        internal static void Clear()
        {
            _shared = new Shared[0];
            _camera = null;
            _material = null;
            Kept[0] = new Figures();
            Kept[1] = new Figures();
        }

        /// <summary>The figures for these maps as they stand now, worked out again only when they have moved.</summary>
        private static Figures Of(LodTransform.RenderData[] data, OceanRenderer ocean, int count)
        {
            Figures f = Kept[0].From == data ? Kept[0] : Kept[1].From == data ? Kept[1] : null;
            Vector3 first = data[0]._posSnapped, last = data[count - 1]._posSnapped;
            float scale = ocean.Scale;
            if (f != null && f.Frame == data[0]._frame && f.Scale == scale && Same(f.First, first) && Same(f.Last, last)) return f;
            if (f == null)
            {
                // The older of the two gives way.
                f = Kept[0].From == null || Kept[0].Frame < Kept[1].Frame ? Kept[0] : Kept[1];
                f.From = data;
            }
            f.Frame = data[0]._frame;
            f.Scale = scale;
            f.First = first;
            f.Last = last;
            f.Version = ++_version;
            bool sized = false;
            float fade = ocean.ScaleCouldDecrease ? ocean.ViewerAltitudeLevelAlpha : 1f;
            for (int i = 0; i < count; i++)
            {
                Vector3 p = data[i]._posSnapped;
                float texel = data[i]._texelWidth, res = data[i]._textureRes;
                f.Places[i] = new Vector4(p.x, p.z, ocean.CalcLodScale(i), 0f);
                sized |= f.Sizes[i].x != texel || f.Sizes[i].y != res;
                f.Sizes[i] = new Vector4(texel, res, 1f, 1f / res);
                f.Fading[i] = new Vector4(texel, res, i == count - 1 ? fade : 1f, 1f / res);
            }
            f.Places[count] = f.Places[count - 1];
            f.Sizes[count] = f.Sizes[count - 1];
            f.Sizes[count].z = 0f;
            f.Fading[count] = f.Sizes[count];
            if (sized || f.Sized == 0) f.Sized = f.Version;
            return f;
        }

        /// <summary>Tells a material where the maps lie, as far as it has not been told yet.</summary>
        internal static void Place(Material material, OceanRenderer ocean, ref int places, ref int sizes)
        {
            var data = ocean._lodTransform._renderData;
            Figures f = Of(data, ocean, ocean.CurrentLodCount);
            if (places != f.Version) material.SetVectorArray(LodTransform.ParamIdPosScale(), f.Places);
            if (sizes != f.Sized) material.SetVectorArray(LodTransform.ParamIdOcean(), f.Sizes);
            places = f.Version;
            sizes = f.Sized;
        }

        private static bool Same(Vector3 a, Vector3 b) => a.x == b.x && a.y == b.y && a.z == b.z;

        private static bool Usable(LodTransform.RenderData[] data, OceanRenderer ocean, out int count)
        {
            count = 0;
            if (!Plugin.SharedOcean.Value || (object)ocean == null || data == null) return false;
            count = ocean.CurrentLodCount;
            return count > 0 && count < 16 && data.Length >= count;
        }

        private static bool BeforeBind(LodDataMgr __instance, IPropertyWrapper properties, Texture applyData, ref LodTransform.RenderData[] renderData, bool sourceLod) =>
            Bind(__instance, properties, applyData, renderData, sourceLod, false);

        // Without blending it is the plain figures the waves use, but with what lies past the last map still at nought.
        private static bool BeforeBindWaves(LodDataMgr __instance, IPropertyWrapper properties, Texture applyData, bool blendOut, ref LodTransform.RenderData[] renderData, bool sourceLod) =>
            Bind(__instance, properties, applyData, renderData, sourceLod, blendOut);

        private static bool Bind(LodDataMgr maps, IPropertyWrapper properties, Texture texture, LodTransform.RenderData[] data, bool source, bool fading)
        {
            OceanRenderer ocean = OceanRenderer.Instance;
            int count;
            if (!Usable(data, ocean, out count)) return true;
            Figures f = Of(data, ocean, count);
            if (texture) properties.SetTexture(_sampler(maps, source), texture);
            properties.SetVectorArray(LodTransform.ParamIdPosScale(source), f.Places);
            properties.SetVectorArray(LodTransform.ParamIdOcean(source), fading ? f.Fading : f.Sizes);
            return false;
        }

        private static bool BeforeDraw(OceanChunkRenderer __instance)
        {
            OceanRenderer ocean = OceanRenderer.Instance;
            if (!Plugin.SharedOcean.Value || !ocean || ocean._lodTransform == null) return true;
            Camera camera = Camera.current;
            Renderer r = __instance.Rend;
            if ((object)camera == null || (object)r == null) return true;
            var data = ocean._lodTransform._renderData;
            if (_frame != Time.frameCount || (object)_camera != camera || _update != data[0]._frame || !Same(_place, data[0]._posSnapped))
            {
                _frame = Time.frameCount;
                _camera = camera;
                _update = data[0]._frame;
                _place = data[0]._posSnapped;
                _material = ocean.OceanMaterial;
                camera.depthTextureMode |= DepthTextureMode.Depth;
                foreach (Shared s in _shared) if (s != null) s.Ready = false;
            }
            int lod = _lod(__instance);
            if (lod < 0) return true;
            if (lod >= _shared.Length) Array.Resize(ref _shared, lod + 1);
            Shared mine = _shared[lod] ?? (_shared[lod] = new Shared());
            int total = _total(__instance), resolution = _resolution(__instance), factor = _factor(__instance);
            if (!mine.Ready || mine.Total != total || mine.Resolution != resolution || mine.Factor != factor)
            {
                mine.Total = total;
                mine.Resolution = resolution;
                mine.Factor = factor;
                Fill(mine.Block, ocean, lod, total, resolution, factor, camera);
                mine.Ready = true;
            }
            if ((object)r.sharedMaterial != _material) r.sharedMaterial = _material;
            r.SetPropertyBlock(mine.Block.materialPropertyBlock);
            return false;
        }

        // As the ocean does it for each patch.
        private static void Fill(PropertyWrapperMPB block, OceanRenderer ocean, int lod, int total, int resolution, int factor, Camera camera)
        {
            float x = lod == 0 && ocean.ScaleCouldIncrease ? ocean.ViewerAltitudeLevelAlpha : 0f;
            float y = lod == total - 1 && ocean.ScaleCouldDecrease ? ocean.ViewerAltitudeLevelAlpha : 1f;
            block.SetVector(OceanChunkRenderer.sp_InstanceData, new Vector3(x, y, lod));
            float grid = ocean.CalcLodScale(lod) / (0.25f * resolution / factor);
            float texel = grid / factor;
            block.SetVector(_geometry, new Vector4(texel, grid,
                Mathf.Pow(Mathf.Log(1f + 2f * texel) * 1.875f, 1.4f), Mathf.Pow(Mathf.Log(1f + 4f * texel) * 1.875f, 1.4f)));
            block.SetInt(LodDataMgr.sp_LD_SliceIndex, lod);
            ocean._lodDataAnimWaves?.BindResultData(block);
            if (ocean._lodDataFlow != null) ocean._lodDataFlow.BindResultData(block); else LodDataMgrFlow.BindNull(block);
            if (ocean._lodDataFoam != null) ocean._lodDataFoam.BindResultData(block); else LodDataMgrFoam.BindNull(block);
            if (ocean._lodDataSeaDepths != null) ocean._lodDataSeaDepths.BindResultData(block); else LodDataMgrSeaFloorDepth.BindNull(block);
            if (ocean._lodDataClipSurface != null) ocean._lodDataClipSurface.BindResultData(block); else LodDataMgrClipSurface.BindNull(block);
            if (ocean._lodDataShadow != null) ocean._lodDataShadow.BindResultData(block); else LodDataMgrShadow.BindNull(block);
            RenderTexture reflection = _mirrored(camera.GetHashCode());
            block.SetTexture(_reflection, reflection ? (Texture)reflection : Texture2D.blackTexture);
            block.SetFloat(_underwater, ocean.ViewerHeightAboveWater < -2f ? 1f : 0f);
        }

        private static bool BeforeBounds()
        {
            int frame = Time.frameCount;
            if (_boundsFrame != frame)
            {
                _boundsFrame = frame;
                OceanRenderer ocean = OceanRenderer.Instance;
                if (!Plugin.SharedOcean.Value || !ocean) { _changedFrame = frame; return true; }
                float side = ocean.MaxHorizDisplacement, up = ocean.MaxVertDisplacement, scale = ocean.Scale;
                // Below by up to a step is no matter: the ocean allows 5 m over the waves.
                if (side > _side || up > _up || side < _side - Step || up < _up - Step || scale != _scale)
                {
                    _side = side + Step * 0.5f;
                    _up = up + Step * 0.5f;
                    _scale = scale;
                    _changedFrame = frame;
                }
                // Now and then all the same: a patch may have been put up since.
                if (frame % 120 == 0) _changedFrame = frame;
            }
            return frame == _changedFrame;
        }
    }
}
