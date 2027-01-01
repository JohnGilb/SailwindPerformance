using HarmonyLib;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace SailwindPerformance
{
    /// <summary>
    /// A cloth rope hangs on eleven bones, and Unity bends all its points round them again in every frame, though most ropes
    /// keep their shape for seconds. Such a rope is drawn as a plain thing of the shape it has, and made anew when it is bent.
    /// </summary>
    internal static class StillRopes
    {
        internal sealed class Still
        {
            internal ClothRope Rope;
            internal SkinnedMeshRenderer Skin;
            internal GameObject Object;
            internal MeshRenderer Picture;
            internal Mesh Mesh;
            internal bool On;
            internal bool Never;       // drawn in some way this can't follow
            internal float Bent = float.MinValue, Heat, Measured;
            // For RopeBundles: drawn with others, by this; where it is aboard and since when; how often it left.
            internal bool Bundled;
            internal MeshRenderer Together;
            internal Matrix4x4 Place;
            internal float Placed = -1f;
            internal int Left;
            internal Vector3[] Shape;    // as it was when last it took another
            internal float Shaped;
            internal Vector3 Size;       // of the bent one, when last it was baked
        }

        private const float QuietFor = 0.5f;       // s
        // One bent more often than this (a second) for a while is left to Unity.
        private const float Often = 8f, Burst = 6f;
        private const int MadeAtOnce = 3;

        private static readonly Dictionary<ClothRope, Still> Known = new Dictionary<ClothRope, Still>();
        private static readonly List<Still> All = new List<Still>();
        private static readonly HashSet<int> Pictures = new HashSet<int>();
        private static readonly MaterialPropertyBlock Block = new MaterialPropertyBlock();
        private static bool _on;
        private static int _next;
        private static float _nextLook;

        /// <summary>For looking at it from outside.</summary>
        internal static int Count { get { int n = 0; foreach (Still s in All) if (s.On) n++; return n; } }

        internal static bool IsOurs(Renderer r) => Pictures.Contains(r.GetInstanceID()) || RopeBundles.IsOurs(r);

        /// <summary>What shows a rope at the moment.</summary>
        internal static Renderer Shown(ClothRope rope, SkinnedMeshRenderer skin)
        {
            Still s;
            return _on && rope && Known.TryGetValue(rope, out s) && s.On && s.Picture ? (s.Bundled ? s.Together : s.Picture) : (Renderer)skin;
        }

        internal static void Install(Harmony harmony) =>
            harmony.Patch(AccessTools.Method(typeof(ClothRope), "UpdateRope"), postfix: new HarmonyMethod(typeof(StillRopes), nameof(Bent)) { priority = Priority.Last });

        /// <summary>Called once every mod is there. Performance Tweaks asks the bent rope whether it was seen.</summary>
        internal static void FindOthers(Harmony harmony)
        {
            System.Type t = AccessTools.TypeByName("PerformanceTweaks.Runtime.HiddenRopePauser");
            MethodInfo m = t != null ? AccessTools.DeclaredMethod(t, "IsHidden3DRope", new[] { typeof(RopeEffect) }) : null;
            if (m != null && m.IsStatic && m.ReturnType == typeof(bool)) harmony.Patch(m, new HarmonyMethod(typeof(StillRopes), nameof(Unseen)));
        }

        private static bool Unseen(RopeEffect __0, ref bool __result)
        {
            if (!_on || !__0) return true;
            ClothRope rope = Ropes.ClothOf(__0);
            Still s;
            // One the mod draws flat has its cloth switched off.
            if (!rope || !rope.gameObject.activeSelf || !Known.TryGetValue(rope, out s) || !s.On || !s.Picture) return true;
            __result = !(s.Bundled ? s.Together : s.Picture).isVisible;
            return false;
        }

        /// <summary>Whether a rope that hangs still was measured so lately that it can wait for the next frame.</summary>
        internal static bool MayWait(ClothRope rope, float every)
        {
            Still s;
            if (!_on || ReferenceEquals(rope, null) || !Known.TryGetValue(rope, out s) || !s.On || Time.time - s.Bent < QuietFor || !rope.gameObject.activeInHierarchy) return false;
            float now = Time.unscaledTime;
            if (now - s.Measured < every) return true;
            s.Measured = now;
            return false;
        }

        internal static void Update()
        {
            bool on = Plugin.StillRopePictures.Value && GameState.playing && !GameState.currentlyLoading;
            if (on != _on)
            {
                if (!on) Clear();
                _on = on;
            }
            if (!on) return;
            float now = Time.time;
            if (Time.unscaledTime >= _nextLook)
            {
                // Those that were not bent since this was switched on.
                _nextLook = Time.unscaledTime + 5f;
                Ropes.EachCloth(Meet);
            }
            int made = 0;
            for (int n = Mathf.Min(All.Count, 1 + All.Count / 8); n > 0 && All.Count > 0; n--)
            {
                if (++_next >= All.Count) _next = 0;
                Still s = All[_next];
                if (!s.Rope || !s.Skin)
                {
                    Remove(s);
                    continue;
                }
                if (s.On)
                {
                    // Someone else has switched the bent one on, or changed it.
                    if (s.Skin.enabled || !s.Picture || InHand(s)) { Loosen(s); s.Bent = now; }
                    else Dress(s);
                }
                else if (!s.Never && made < MadeAtOnce && now - s.Bent > QuietFor && s.Skin.enabled && !InHand(s) && s.Rope.gameObject.activeInHierarchy)
                {
                    made++;
                    Make(s);
                }
            }
            RopeBundles.Update(All);
        }

        /// <summary>A rope was given a new shape.</summary>
        internal static void Bent(ClothRope __instance)
        {
            if (!_on) return;
            Still s;
            float now = Time.time;
            if (!Known.TryGetValue(__instance, out s))
            {
                Meet(__instance);
                return;
            }
            s.Heat = Mathf.Max(0f, s.Heat - (now - s.Bent) * Often) + 1f;
            s.Bent = now;
            if (!s.On) return;
            if (s.Heat > Burst || !s.Picture || !s.Skin || InHand(s)) Loosen(s);
            else if (Bake(s)) RopeBundles.Leave(s);
        }

        // Sailwind Player Model bends the end of a held rope to the hand just before the picture is taken, and back after it.
        private static bool InHand(Still s) => s.Skin.forceMatrixRecalculationPerRender;

        private static void Meet(ClothRope rope)
        {
            if (Known.ContainsKey(rope) || !rope.skinned) return;
            var s = new Still { Rope = rope, Skin = rope.skinned, Bent = Time.time };
            Known[rope] = s;
            All.Add(s);
        }

        private static void Make(Still s)
        {
            // Swan draws more strands over some ropes, on the same bones.
            if (s.Skin.transform.childCount > (s.Object ? 1 : 0) || s.Skin.GetComponent<Cloth>()) { s.Never = true; return; }
            Transform at = s.Skin.transform;
            if (!s.Object)
            {
                Vector3 size = at.lossyScale;
                if (Mathf.Min(Mathf.Abs(size.x), Mathf.Min(Mathf.Abs(size.y), Mathf.Abs(size.z))) < 1e-4f) { s.Never = true; return; }
                s.Object = new GameObject("still rope");
                s.Object.transform.SetParent(at, false);
                Fit(s);
                s.Mesh = new Mesh { name = "still rope" };
                s.Mesh.MarkDynamic();
                s.Object.AddComponent<MeshFilter>().sharedMesh = s.Mesh;
                s.Picture = s.Object.AddComponent<MeshRenderer>();
                Pictures.Add(s.Picture.GetInstanceID());
            }
            Matrix4x4 m = s.Object.transform.localToWorldMatrix;
            Vector3 x = m.GetColumn(0), y = m.GetColumn(1), z = m.GetColumn(2);
            if (Mathf.Abs(x.magnitude - 1f) > 0.01f || Mathf.Abs(y.magnitude - 1f) > 0.01f || Mathf.Abs(z.magnitude - 1f) > 0.01f
                || Mathf.Abs(Vector3.Dot(x, y)) > 0.01f || Mathf.Abs(Vector3.Dot(y, z)) > 0.01f || Mathf.Abs(Vector3.Dot(z, x)) > 0.01f || Vector3.Dot(Vector3.Cross(x, y), z) < 0f)
            {
                s.Never = true;
                DropPicture(s);
                return;
            }
            Bake(s);
            Dress(s);
            s.Heat = 0f;
            s.Skin.enabled = false;
            s.Picture.enabled = true;
            s.On = true;
        }

        // Ropes are often bent to the shape they have, or to it from the other end: another mod goes round them all every few seconds.
        private const float SameShape = 0.003f, PerMetre = 0.001f;   // m
        private static readonly List<Vector3> Points = new List<Vector3>();

        /// <summary>Whether it has another shape than before.</summary>
        private static bool Bake(Still s)
        {
            Fit(s);
            s.Skin.BakeMesh(s.Mesh);
            s.Mesh.GetVertices(Points);
            float slack = SameShape + PerMetre * s.Mesh.bounds.size.magnitude;
            slack *= slack;
            bool same = s.Shape != null && s.Shape.Length == Points.Count;
            for (int i = 0; same && i < s.Shape.Length; i++)
                same = (Points[i] - s.Shape[i]).sqrMagnitude < slack || Beside(s.Shape, Points[i], slack);
            if (same) return false;
            if (s.Shape != null && s.Shape.Length == Points.Count) Points.CopyTo(s.Shape);
            else s.Shape = Points.ToArray();
            s.Shaped = Time.time;
            return true;
        }

        // What Unity bakes has the size in it already, and a sail can be made larger in a yard.
        private static void Fit(Still s)
        {
            Vector3 size = s.Skin.transform.lossyScale;
            if (size == s.Size || Mathf.Min(Mathf.Abs(size.x), Mathf.Min(Mathf.Abs(size.y), Mathf.Abs(size.z))) < 1e-4f) return;
            s.Size = size;
            s.Object.transform.localScale = new Vector3(1f / size.x, 1f / size.y, 1f / size.z);
        }

        private static bool Beside(Vector3[] shape, Vector3 point, float slack)
        {
            for (int i = 0; i < shape.Length; i++)
                if ((shape[i] - point).sqrMagnitude < slack) return true;
            return false;
        }

        private static void Dress(Still s)
        {
            MeshRenderer p = s.Picture;
            SkinnedMeshRenderer k = s.Skin;
            if (p.sharedMaterial != k.sharedMaterial) p.sharedMaterials = k.sharedMaterials;
            if (p.shadowCastingMode != k.shadowCastingMode) p.shadowCastingMode = k.shadowCastingMode;
            if (p.receiveShadows != k.receiveShadows) p.receiveShadows = k.receiveShadows;
            if (p.gameObject.layer != k.gameObject.layer) p.gameObject.layer = k.gameObject.layer;
            if (k.HasPropertyBlock())
            {
                k.GetPropertyBlock(Block);
                p.SetPropertyBlock(Block);
            }
        }

        private static void Loosen(Still s)
        {
            RopeBundles.Leave(s);
            s.On = false;
            if (s.Picture) s.Picture.enabled = false;
            if (s.Skin) s.Skin.enabled = true;
        }

        private static void DropPicture(Still s)
        {
            if (!ReferenceEquals(s.Picture, null)) Pictures.Remove(s.Picture.GetInstanceID());
            if (s.Object) Object.Destroy(s.Object);
            if (s.Mesh) Object.Destroy(s.Mesh);
            s.Object = null;
            s.Size = Vector3.zero;
            s.Picture = null;
            s.Mesh = null;
        }

        private static void Remove(Still s)
        {
            if (s.On) Loosen(s);
            DropPicture(s);
            All.Remove(s);
            Known.Remove(s.Rope);
        }

        internal static void Clear()
        {
            RopeBundles.Clear();
            foreach (Still s in All)
            {
                if (s.On) Loosen(s);
                DropPicture(s);
            }
            All.Clear();
            Known.Clear();
            Pictures.Clear();
            _on = false;
            _nextLook = 0f;
        }
    }
}
