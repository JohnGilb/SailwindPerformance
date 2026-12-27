using Crest;
using HarmonyLib;
using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace SailwindPerformance
{
    /// <summary>
    /// The ocean hands its drawing to the graphics card in the middle of the frame's scripts, and Unity then brings everything
    /// that moved up to date for drawing, only to do it again for the camera. Here the same work is prepared at the same moment
    /// but handed over when the first camera starts to draw, so that happens once.
    /// </summary>
    internal static class OceanTiming
    {
        private static Action<BuildCommandBuffer, OceanRenderer, CommandBuffer> _build;
        private static AccessTools.FieldRef<int> _lastFrame;
        private static CommandBuffer _buffer;
        private static bool _held;

        internal static void Install(Harmony harmony)
        {
            _build = (Action<BuildCommandBuffer, OceanRenderer, CommandBuffer>)Delegate.CreateDelegate(
                typeof(Action<BuildCommandBuffer, OceanRenderer, CommandBuffer>), AccessTools.Method(typeof(BuildCommandBuffer), "BuildLodData"));
            _lastFrame = AccessTools.StaticFieldRefAccess<int>(AccessTools.Field(typeof(BuildCommandBufferBase), "_lastUpdateFrame"));
            harmony.Patch(AccessTools.Method(typeof(BuildCommandBuffer), "BuildAndExecute"), new HarmonyMethod(typeof(OceanTiming), nameof(Before)));
            Camera.onPreRender += HandOver;
        }

        internal static void Clear()
        {
            Camera.onPreRender -= HandOver;
            HandOver(null);
            _buffer?.Release();
            _buffer = null;
        }

        private static bool Before(BuildCommandBuffer __instance)
        {
            // Left from a frame in which no camera drew: each step of the foam and wakes builds on the one before.
            HandOver(null);
            OceanRenderer ocean = OceanRenderer.Instance;
            if (!Plugin.LateOcean.Value || !ocean) return true;
            if (_buffer == null) _buffer = new CommandBuffer { name = "CrestLodData" };
            _buffer.Clear();
            _build(__instance, ocean, _buffer);
            _lastFrame() = OceanRenderer.FrameCount;
            _held = true;
            return false;
        }

        private static void HandOver(Camera camera)
        {
            if (!_held) return;
            _held = false;
            // The ocean was taken down meanwhile (back to the menu), and its maps with it.
            if (OceanRenderer.Instance) Graphics.ExecuteCommandBuffer(_buffer);
        }
    }
}
