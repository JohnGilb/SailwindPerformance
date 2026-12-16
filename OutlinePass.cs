using cakeslice;
using HarmonyLib;
using System.Collections.Generic;
using UnityEngine;

namespace SailwindPerformance
{
    /// <summary>The two helper cameras that run every frame with nothing to draw: item outlines and hull painting.</summary>
    internal static class OutlinePass
    {
        private static readonly AccessTools.FieldRef<OutlineEffect, LinkedSet<Outline>> Outlines = AccessTools.FieldRefAccess<OutlineEffect, LinkedSet<Outline>>("outlines");
        private static readonly AccessTools.FieldRef<LinkedSet<Outline>, LinkedList<Outline>> Items = AccessTools.FieldRefAccess<LinkedSet<Outline>, LinkedList<Outline>>("list");
        // The texture each effect was last left empty in. Skipping starts after one full pass with nothing outlined,
        // which clears the last outline away.
        private static readonly Dictionary<OutlineEffect, RenderTexture> Cleared = new Dictionary<OutlineEffect, RenderTexture>();
        private static bool _paintCameraOff;

        internal static void Install(Harmony harmony) =>
            harmony.Patch(AccessTools.Method(typeof(OutlineEffect), "OnPreRender"), new HarmonyMethod(typeof(OutlinePass), nameof(BeforeOutlines)));

        private static bool BeforeOutlines(OutlineEffect __instance)
        {
            RenderTexture target = __instance.renderTexture;
            Camera source = __instance.sourceCamera;
            if (!Plugin.SkipIdleOutline.Value || Items(Outlines(__instance)).Count > 0 || !target || !target.IsCreated() || !source
                || target.width != source.pixelWidth || target.height != source.pixelHeight)
            {
                Cleared.Remove(__instance);
                return true;
            }
            RenderTexture seen;
            if (Cleared.TryGetValue(__instance, out seen) && seen == target) return false;
            Cleared[__instance] = target;
            return true;
        }

        /// <summary>Painting and cleaning blit straight into textures; the camera they sit on draws nothing anyone sees.</summary>
        internal static void UpdatePaintCamera()
        {
            MasterPainter painter = MasterPainter.instance;
            if (!painter) return;
            Camera camera = painter.GetComponent<Camera>();
            if (!camera) return;
            if (Plugin.SkipPaintCamera.Value)
            {
                if (camera.enabled) { camera.enabled = false; _paintCameraOff = true; }
            }
            else if (_paintCameraOff) { camera.enabled = true; _paintCameraOff = false; }
        }

        internal static void RestorePaintCamera()
        {
            if (!_paintCameraOff || !MasterPainter.instance) return;
            Camera camera = MasterPainter.instance.GetComponent<Camera>();
            if (camera) camera.enabled = true;
            _paintCameraOff = false;
        }
    }
}
