using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace SailwindPerformance
{
    /// <summary>
    /// A tarp hangs on a dozen ropes, and a ship can have dozens more that hang still for hours. Those aboard the player's ship that
    /// have kept their shape and place for a while are drawn a dozen at a time. As soon as one is bent, or has moved
    /// against the ship, it is drawn by itself again and the rest of its dozen without it. See <see cref="StillRopes"/>.
    /// </summary>
    internal static class RopeBundles
    {
        private sealed class Bundle
        {
            internal StillRopes.Still[] Ropes;
            internal GameObject Object;
            internal MeshRenderer Renderer;
            internal Mesh Mesh;
            internal ShadowCastingMode Shadow;
            internal bool Lit;
            internal Material Material;
            internal int Layer;
        }

        private const int Least = 3, Most = 12;
        private const float StillFor = 4f;          // s; longer for each time it left a bundle
        private const float LongestWait = 300f;
        private const float NoticeWithin = 0.1f;    // s
        private const float GatherEvery = 1f;       // s
        // Unity picks the lamps that light a thing for the thing as a whole, so those of a bundle hang close together.
        private const float Within = 3f;            // m
        private const float Slack = 0.002f;         // m

        private static readonly List<Bundle> Bundles = new List<Bundle>();
        private static readonly HashSet<int> Ours = new HashSet<int>();
        private static readonly List<StillRopes.Still> Ready = new List<StillRopes.Still>();
        private static readonly List<StillRopes.Still> Gone = new List<StillRopes.Still>();
        private static Transform _ship;
        private static float _nextGather;
        private static int _check, _place;

        /// <summary>For tests: off draws every rope by itself.</summary>
        internal static bool Allowed = true;
        internal static int Count => Bundles.Count;
        internal static bool IsOurs(Renderer r) => Ours.Count > 0 && Ours.Contains(r.GetInstanceID());

        internal static void Update(List<StillRopes.Still> all)
        {
            Transform ship = GameState.currentBoat;
            if (!Allowed || !ship || GameState.currentShipyard || ship != _ship)
            {
                Clear();
                _ship = ship;
                if (!Allowed || !ship || GameState.currentShipyard) { _ship = null; return; }
            }
            float now = Time.time;
            Matrix4x4 back = ship.worldToLocalMatrix;
            Watch(ref back);
            // Where the others are, a few in a frame.
            for (int n = Mathf.Min(all.Count, 2); n > 0; n--)
            {
                if (++_place >= all.Count) _place = 0;
                StillRopes.Still s = all[_place];
                if (s.Bundled || !s.On || !s.Object) continue;
                Matrix4x4 at = back * s.Object.transform.localToWorldMatrix;
                if (s.Placed < 0f || !Near(ref at, ref s.Place))
                {
                    s.Place = at;
                    s.Placed = now;
                }
            }
            if (now < _nextGather && now > _nextGather - 2f * GatherEvery) return;
            _nextGather = now + GatherEvery;
            Gather(all, ship, now);
        }

        private static void Watch(ref Matrix4x4 back)
        {
            int count = 0;
            foreach (Bundle b in Bundles) count += b.Ropes.Length;
            if (count == 0) return;
            // Whole bundles at a time, so that each rope has its turn in time.
            int look = Mathf.CeilToInt(count * Mathf.Clamp(Time.unscaledDeltaTime / NoticeWithin, 0.05f, 1f));
            for (int tried = Bundles.Count; look > 0 && tried > 0; tried--)
            {
                if (--_check < 0 || _check >= Bundles.Count) _check = Bundles.Count - 1;
                Bundle b = Bundles[_check];
                look -= b.Ropes.Length;
                if (Same(b, ref back)) continue;
                Without(b);
            }
        }

        private static bool Same(Bundle b, ref Matrix4x4 back)
        {
            if (!b.Renderer) return false;
            bool same = true;
            Gone.Clear();
            foreach (StillRopes.Still s in b.Ropes)
            {
                if (s.On && s.Object && s.Object.activeInHierarchy && s.Skin && !s.Skin.enabled)
                {
                    Matrix4x4 at = back * s.Object.transform.localToWorldMatrix;
                    if (Near(ref at, ref s.Place) && Alike(b, s)) continue;
                }
                Gone.Add(s);
                same = false;
            }
            return same;
        }

        private static bool Alike(Bundle b, StillRopes.Still s) => ReferenceEquals(s.Skin.sharedMaterial, b.Material) && s.Skin.shadowCastingMode == b.Shadow
            && s.Skin.receiveShadows == b.Lit && s.Skin.gameObject.layer == b.Layer;

        private static bool Near(ref Matrix4x4 a, ref Matrix4x4 b)
        {
            // The ropes are about a metre from where they are measured, so a turn shows as much as a step does.
            return Mathf.Abs(a.m03 - b.m03) < Slack && Mathf.Abs(a.m13 - b.m13) < Slack && Mathf.Abs(a.m23 - b.m23) < Slack
                && Mathf.Abs(a.m00 - b.m00) < Slack && Mathf.Abs(a.m11 - b.m11) < Slack && Mathf.Abs(a.m22 - b.m22) < Slack
                && Mathf.Abs(a.m01 - b.m01) < Slack && Mathf.Abs(a.m02 - b.m02) < Slack && Mathf.Abs(a.m12 - b.m12) < Slack;
        }

        private static void Gather(List<StillRopes.Still> all, Transform ship, float now)
        {
            Ready.Clear();
            StillRopes.Still first = null;
            foreach (StillRopes.Still s in all)
            {
                if (s.Bundled || !s.On || s.Placed < 0f || !s.Object || !s.Skin || !s.Mesh) continue;
                float wait = Mathf.Min(LongestWait, StillFor * (1 << Mathf.Min(s.Left, 10)));
                if (now - s.Shaped < wait || now - s.Placed < wait || !s.Object.activeInHierarchy) continue;
                if (s.Mesh.subMeshCount != 1 || s.Mesh.vertexCount == 0 || s.Skin.HasPropertyBlock() || !s.Object.transform.IsChildOf(ship)) continue;
                if (first == null) first = s;
                else if (!ReferenceEquals(s.Skin.sharedMaterial, first.Skin.sharedMaterial) || s.Skin.shadowCastingMode != first.Skin.shadowCastingMode
                    || (Middle(s) - Middle(first)).sqrMagnitude > Within * Within || s.Skin.receiveShadows != first.Skin.receiveShadows || s.Skin.gameObject.layer != first.Skin.gameObject.layer) continue;
                Ready.Add(s);
                if (Ready.Count == Most) break;
            }
            if (Ready.Count >= Least) Make(ship);
            // A kind with too few ropes must not keep the others from their turn.
            else if (first != null) first.Placed = now + 30f;
            Ready.Clear();
        }

        private static Vector3 Middle(StillRopes.Still s) => s.Place.MultiplyPoint3x4(s.Mesh.bounds.center);

        private static void Make(Transform ship)
        {
            var pieces = new CombineInstance[Ready.Count];
            int count = 0;
            for (int i = 0; i < pieces.Length; i++)
            {
                StillRopes.Still s = Ready[i];
                pieces[i] = new CombineInstance { mesh = s.Mesh, transform = s.Place };
                count += s.Mesh.vertexCount;
            }
            var b = new Bundle { Ropes = Ready.ToArray() };
            b.Mesh = new Mesh { name = "still ropes", indexFormat = count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            b.Mesh.CombineMeshes(pieces, true, true);
            if (b.Mesh.vertexCount != count)
            {
                Object.Destroy(b.Mesh);
                foreach (StillRopes.Still s in b.Ropes) s.Left = 10;
                return;
            }
            b.Mesh.UploadMeshData(true);
            SkinnedMeshRenderer like = b.Ropes[0].Skin;
            MeshRenderer one = b.Ropes[0].Picture;
            b.Material = like.sharedMaterial;
            b.Shadow = like.shadowCastingMode;
            b.Lit = like.receiveShadows;
            b.Layer = like.gameObject.layer;
            b.Object = new GameObject("still ropes") { layer = b.Layer };
            b.Object.transform.SetParent(ship, false);
            b.Object.AddComponent<MeshFilter>().sharedMesh = b.Mesh;
            b.Renderer = b.Object.AddComponent<MeshRenderer>();
            b.Renderer.sharedMaterials = one.sharedMaterials;
            b.Renderer.shadowCastingMode = b.Shadow;
            b.Renderer.receiveShadows = b.Lit;
            b.Renderer.lightProbeUsage = one.lightProbeUsage;
            b.Renderer.reflectionProbeUsage = one.reflectionProbeUsage;
            Ours.Add(b.Renderer.GetInstanceID());
            foreach (StillRopes.Still s in b.Ropes)
            {
                s.Bundled = true;
                s.Together = b.Renderer;
                s.Picture.enabled = false;
            }
            Bundles.Add(b);
        }

        /// <summary>A rope that was bent, or is to be shown by itself for another reason.</summary>
        internal static void Leave(StillRopes.Still s)
        {
            if (!s.Bundled) return;
            Gone.Clear();
            Gone.Add(s);
            foreach (Bundle b in Bundles)
                if (ReferenceEquals(b.Renderer, s.Together))
                {
                    Without(b);
                    return;
                }
        }

        private static void Without(Bundle b)
        {
            Ready.Clear();
            foreach (StillRopes.Still s in b.Ropes)
                if (!Gone.Contains(s)) Ready.Add(s);
            Part(b);
            foreach (StillRopes.Still s in Gone)
            {
                s.Left++;
                s.Placed = -1f;
            }
            Gone.Clear();
            if (Ready.Count >= Least && b.Renderer && _ship) Make(_ship);
            Ready.Clear();
        }

        private static void Part(Bundle b)
        {
            Bundles.Remove(b);
            foreach (StillRopes.Still s in b.Ropes)
            {
                s.Bundled = false;
                s.Together = null;
                if (s.On && s.Picture) s.Picture.enabled = true;
            }
            if (!ReferenceEquals(b.Renderer, null)) Ours.Remove(b.Renderer.GetInstanceID());
            if (b.Renderer) b.Renderer.enabled = false;   // gone from the picture in this frame already
            if (b.Object) Object.Destroy(b.Object);
            if (b.Mesh) Object.Destroy(b.Mesh);
        }

        internal static void Clear()
        {
            while (Bundles.Count > 0) Part(Bundles[Bundles.Count - 1]);
            Ours.Clear();
            _ship = null;
        }
    }
}
