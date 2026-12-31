using UnityEngine;
using UnityEngine.Rendering;

namespace SailwindPerformance
{
    /// <summary>
    /// The crew of another ship are bent into their pose again in every frame they are in view, which is most of what a ship
    /// that follows costs. Too small to see them breathe, they are shown as they stood a moment ago instead: a copy that needs
    /// no bending, made anew about once a second. One who walks is left alone, and so is everyone near or in a spyglass.
    /// </summary>
    internal static class StillCrew
    {
        /// <summary>What a person needs for it; one each.</summary>
        internal sealed class Copy
        {
            internal Transform Figure;        // moves with the crew member, whatever the pose
            internal MeshRenderer Shown;
            internal Mesh Mesh;
            internal bool On;
            internal float Until;             // made anew then
            internal Vector3 At;
            internal float Walked = -10f;     // last seen to move about
        }

        // How tall they are in the picture (pixels) when they stop, and when they move again.
        private const float Stops = 24f, Moves = 28f, Tall = 1.8f;
        private const float MadeEvery = 1f, Settled = 2f;
        private const float Stepped = 0.02f * 0.02f;
        private const int MadeAtOnce = 2;
        private static int _frame, _made;

        internal static int Count { get; private set; }

        /// <summary>Called for a few people every frame.</summary>
        internal static void Look(Copy copy, SkinnedMeshRenderer whole, Transform root)
        {
            if (!whole || !copy.Figure) return;
            float now = Time.time;
            Vector3 at = copy.Figure.localPosition;
            if ((at - copy.At).sqrMagnitude > Stepped) copy.Walked = now;
            copy.At = at;

            Camera camera = Camera.main;
            Transform own = GameState.currentBoat ? GameState.currentBoat : GameState.lastBoat;
            bool wanted = Plugin.StillFarCrew.Value && camera && now - copy.Walked > Settled && !(own && own.root == root.root);
            if (wanted)
            {
                float pixels = Tall / Mathf.Max(0.001f, (root.position - camera.transform.position).magnitude * FarIslands.Pixel());
                wanted = pixels < (copy.On ? Moves : Stops);
            }
            if (!wanted)
            {
                if (copy.On) Show(copy, whole, false);
                return;
            }
            if (copy.On && (now < copy.Until || !copy.Shown || !copy.Shown.isVisible)) return;
            if (!copy.On && !whole.isVisible) return;
            if (_frame != Time.frameCount)
            {
                _frame = Time.frameCount;
                _made = 0;
            }
            if (_made >= MadeAtOnce) return;
            _made++;
            if (!copy.Shown) Make(copy, whole);
            whole.BakeMesh(copy.Mesh);
            copy.Until = now + MadeEvery * Random.Range(0.8f, 1.2f);
            if (!copy.On) Show(copy, whole, true);
        }

        private static void Make(Copy copy, SkinnedMeshRenderer whole)
        {
            // Named like the mesh it stands for, so that whoever leaves that alone leaves this alone.
            var holder = new GameObject(People.MergedName) { layer = whole.gameObject.layer };
            Transform t = holder.transform;
            t.SetParent(whole.transform, false);
            // The copy is made to its full size already.
            Vector3 size = whole.transform.lossyScale;
            t.localScale = new Vector3(1f / size.x, 1f / size.y, 1f / size.z);
            if (!copy.Mesh)
            {
                copy.Mesh = new Mesh { name = People.MergedName };
                copy.Mesh.MarkDynamic();
            }
            holder.AddComponent<MeshFilter>().sharedMesh = copy.Mesh;
            MeshRenderer shown = copy.Shown = holder.AddComponent<MeshRenderer>();
            shown.enabled = false;
            shown.sharedMaterial = whole.sharedMaterial;
            shown.receiveShadows = whole.receiveShadows;
            shown.lightProbeUsage = whole.lightProbeUsage;
            shown.reflectionProbeUsage = whole.reflectionProbeUsage;
            shown.probeAnchor = whole.probeAnchor;
            shown.motionVectorGenerationMode = MotionVectorGenerationMode.Camera;
            shown.allowOcclusionWhenDynamic = whole.allowOcclusionWhenDynamic;
        }

        private static void Show(Copy copy, SkinnedMeshRenderer whole, bool on)
        {
            copy.On = on;
            Count += on ? 1 : -1;
            if (copy.Shown)
            {
                if (on) Match(copy, whole);
                copy.Shown.enabled = on;
            }
            if (whole) whole.enabled = !on;
        }

        /// <summary>The layer and the shadow, which are changed on the mesh it stands for.</summary>
        internal static void Match(Copy copy, SkinnedMeshRenderer whole)
        {
            if (!copy.Shown) return;
            ShadowCastingMode mode = whole.shadowCastingMode;
            if (copy.Shown.shadowCastingMode != mode) copy.Shown.shadowCastingMode = mode;
            if (copy.Shown.gameObject.layer != whole.gameObject.layer) copy.Shown.gameObject.layer = whole.gameObject.layer;
        }

        /// <summary>The person is no longer drawn as one mesh.</summary>
        internal static void Drop(Copy copy)
        {
            if (copy.On)
            {
                copy.On = false;
                Count--;
            }
            if (copy.Shown) Object.DestroyImmediate(copy.Shown.gameObject);
            if (copy.Mesh) Object.Destroy(copy.Mesh);
        }
    }
}
