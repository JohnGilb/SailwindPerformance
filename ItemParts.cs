using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace SailwindPerformance
{
    /// <summary>
    /// A clock, a compass or a dish of meat is made of a dozen or more parts, each drawn by itself, though most of them never
    /// move and have the same paint. Aboard the player's ship, parts of one item that have lain still against it for a while are drawn
    /// as one. The parts stay as they are, left out of the picture by a LOD group (see <see cref="Hidden"/>), so to other scripts nothing
    /// has changed. Each is looked at many times a second, and as soon as one has moved or changed all are drawn by themselves again.
    /// </summary>
    internal static class ItemParts
    {
        private struct Pose
        {
            internal Transform At;
            internal Vector3 Position, Scale;
            internal Quaternion Turn;

            internal Pose(Transform t) { At = t; Position = t.localPosition; Turn = t.localRotation; Scale = t.localScale; }
            internal bool Same => At && At.localPosition == Position && At.localRotation == Turn && At.localScale == Scale;
        }

        private sealed class Part
        {
            internal MeshRenderer Renderer;
            internal MeshFilter Filter;
            internal Mesh Mesh;
            internal Material Material;
            internal int Layer;
            internal GameObject Object;
            internal LODGroup Group;
            internal bool GroupWasOff;
        }

        private sealed class Whole
        {
            internal Transform At;          // the item
            internal Part[] Parts;
            internal Pose[] Poses;          // of the parts and whatever is between them and the item
            internal GameObject Object;
            internal MeshRenderer Renderer;
            internal Mesh Mesh;
        }

        /// <summary>What was found in an item, to see some seconds later whether it is still so.</summary>
        private sealed class Found
        {
            internal List<Part> Parts;
            internal List<Pose> Poses;
            internal float When;
        }

        private const float StillFor = 4f;
        private const float LookEvery = 8f;         // s, at each item
        private const float NoticeWithin = 0.1f;    // s
        private const int Least = 3;
        private const int MostVertices = 20000;
        // A part that has moved is left out for so long, and for good once it has done so a few times.
        private const float Restless = 60f;
        private const int Moves = 3;

        private static readonly List<Transform> Items = new List<Transform>();
        private static readonly Dictionary<Transform, Found> Waiting = new Dictionary<Transform, Found>();
        private static readonly Dictionary<Transform, float> NextLook = new Dictionary<Transform, float>();
        private static readonly List<Whole> Wholes = new List<Whole>();
        private static readonly HashSet<LODGroup> Held = new HashSet<LODGroup>();
        private static readonly HashSet<int> Ours = new HashSet<int>();
        private static readonly Dictionary<Mesh, Mesh> Read = new Dictionary<Mesh, Mesh>();   // null: can't be read
        private static readonly Dictionary<int, KeyValuePair<int, float>> Moved = new Dictionary<int, KeyValuePair<int, float>>();
        private static readonly List<MeshRenderer> Renderers = new List<MeshRenderer>();
        private static Transform _ship;
        private static float _nextScan;
        private static int _item, _check;
        private static GameObject _host;
        private static SkinnedMeshRenderer _reader;

        /// <summary>For looking at it from outside.</summary>
        internal static int Count => Wholes.Count;
        internal static int PartCount => Held.Count;

        /// <summary>Draws the parts by themselves for a moment and as one again, to measure what it saves.</summary>
        internal static void Swap(bool asOne)
        {
            foreach (Whole w in Wholes)
            {
                if (w.Renderer) w.Renderer.enabled = asOne;
                foreach (Part p in w.Parts)
                    if (p.Group)
                    {
                        p.Group.ForceLOD(asOne ? p.Group.lodCount : -1);
                        p.Group.enabled = asOne || !p.GroupWasOff;
                    }
            }
        }

        internal static bool Holds(LODGroup group) => Held.Count > 0 && Held.Contains(group);
        internal static bool IsOurs(Renderer r) => Ours.Count > 0 && Ours.Contains(r.GetInstanceID());

        internal static void Update()
        {
            Transform ship = GameState.currentBoat;
            if (!Plugin.MergeItemParts.Value || !GameState.playing || GameState.currentlyLoading || GameState.currentShipyard || !ship)
            {
                if (Wholes.Count > 0 || _ship) Clear();
                return;
            }
            if (ship != _ship)
            {
                Clear();
                _ship = ship;
            }
            Watch();
            float now = Time.unscaledTime;
            if (now >= _nextScan)
            {
                _nextScan = now + LookEvery;
                Items.Clear();
                foreach (Transform child in ship)
                {
                    if (child.GetComponent<ShipItem>()) Items.Add(child);
                }
                _item = 0;
            }
            else if (_item < Items.Count)
                Look(Items[_item++], now);
        }

        // ---- Whether all is as it was.

        private static void Watch()
        {
            if (Wholes.Count == 0) return;
            for (int n = Mathf.CeilToInt(Wholes.Count * Mathf.Clamp(Time.unscaledDeltaTime / NoticeWithin, 0.05f, 1f)); n > 0 && Wholes.Count > 0; n--)
            {
                if (--_check < 0 || _check >= Wholes.Count) _check = Wholes.Count - 1;
                Whole w = Wholes[_check];
                if (Same(w)) continue;
                Wholes[_check] = Wholes[Wholes.Count - 1];
                Wholes.RemoveAt(Wholes.Count - 1);
                Undo(w);
            }
        }

        private static bool Same(Whole w)
        {
            if (!w.At || !w.Renderer) return false;
            bool same = true;
            for (int i = 0; i < w.Poses.Length; i++)
                if (!w.Poses[i].Same)
                {
                    same = false;
                    if (!ReferenceEquals(w.Poses[i].At, null)) Note(w.Poses[i].At.GetInstanceID());
                }
            if (!same) return false;
            bool shadow = false;
            foreach (Part p in w.Parts)
            {
                if (!Fits(p) || !p.Group) { Note(p.Object); return false; }
                shadow |= p.Renderer.shadowCastingMode != ShadowCastingMode.Off;
            }
            // Ship shadows are merged on their own, which takes the shadow of a part away and gives it back.
            ShadowCastingMode mode = shadow ? ShadowCastingMode.On : ShadowCastingMode.Off;
            if (w.Renderer.shadowCastingMode != mode) w.Renderer.shadowCastingMode = mode;
            return true;
        }

        private static bool Fits(Part p) => p.Renderer && p.Filter && p.Renderer.enabled && p.Object.activeInHierarchy && p.Object.layer == p.Layer
            && ReferenceEquals(p.Renderer.sharedMaterial, p.Material) && ReferenceEquals(p.Filter.sharedMesh, p.Mesh)
            && !p.Renderer.HasPropertyBlock();

        private static void Note(GameObject o)
        {
            if (!ReferenceEquals(o, null) && o) Note(o.transform.GetInstanceID());
        }

        private static void Note(int id)
        {
            KeyValuePair<int, float> before;
            Moved.TryGetValue(id, out before);
            Moved[id] = new KeyValuePair<int, float>(before.Key + 1, Time.unscaledTime);
        }

        private static bool IsRestless(Transform t)
        {
            KeyValuePair<int, float> before;
            return Moved.TryGetValue(t.GetInstanceID(), out before) && (before.Key >= Moves || Time.unscaledTime - before.Value < Restless);
        }

        // ---- What could be drawn as one.

        private static void Look(Transform item, float now)
        {
            if (!item) return;
            Found before;
            if (Waiting.TryGetValue(item, out before))
            {
                if (now - before.When < StillFor) return;
                Waiting.Remove(item);
                for (int i = 0; i < before.Poses.Count; i++)
                    if (!before.Poses[i].Same)
                    {
                        if (before.Poses[i].At) Note(before.Poses[i].At.GetInstanceID());
                        return;
                    }
                before.Parts.RemoveAll(p => !Fits(p) || !p.Object || !p.Object.transform.IsChildOf(item));
                foreach (var alike in before.Parts.GroupBy(p => new { p.Material, p.Layer, p.Renderer.receiveShadows, Casts = Casts(p.Renderer) }))
                    if (alike.Count() >= Least) Make(item, alike.ToList(), before.Poses);
                return;
            }
            float next;
            var thing = item.GetComponent<ShipItem>();
            if (!thing || thing.held || !thing.sold || NextLook.TryGetValue(item, out next) && now < next) return;
            foreach (Whole w in Wholes)
                if (w.At == item) return;
            var found = Find(item);
            if (found == null)
            {
                // Most items are of one or two parts.
                NextLook[item] = now + 30f;
                return;
            }
            found.When = now;
            Waiting[item] = found;
        }

        private static Found Find(Transform top)
        {
            top.GetComponentsInChildren(false, Renderers);
            if (Renderers.Count <= Least) return null;
            var parts = new List<Part>();
            foreach (MeshRenderer r in Renderers)
            {
                Part p = Take(r, top);
                if (p != null) parts.Add(p);
            }
            Renderers.Clear();
            if (parts.Count < Least) return null;
            var poses = new List<Pose>();
            var seen = new HashSet<Transform>();
            foreach (Part p in parts)
                for (Transform t = p.Object.transform; t && t != top && seen.Add(t); t = t.parent) poses.Add(new Pose(t));
            return new Found { Parts = parts, Poses = poses };
        }

        private static bool Casts(Renderer r) => r.shadowCastingMode != ShadowCastingMode.Off || ShipShadows.Took(r);

        private static Part Take(MeshRenderer r, Transform top)
        {
            // The item's own picture is in a group the game gave it.
            if (!r.enabled || r.transform == top || r.GetComponent<ShipItem>() || r.isPartOfStaticBatch || IsOurs(r) || StillRopes.IsOurs(r)) return null;
            Material material = r.sharedMaterial;
            if (!material || material.renderQueue >= (int)RenderQueue.Transparent || r.HasPropertyBlock()) return null;
            if (r.shadowCastingMode != ShadowCastingMode.On && r.shadowCastingMode != ShadowCastingMode.Off) return null;
            var filter = r.GetComponent<MeshFilter>();
            Mesh mesh = filter ? filter.sharedMesh : null;
            if (!mesh || mesh.subMeshCount != 1 || mesh.vertexCount == 0 || r.sharedMaterials.Length != 1) return null;
            for (Transform t = r.transform; t && t != top; t = t.parent)
                if (IsRestless(t) || t.GetComponent<ShipItem>()) return null;
            LODGroup group = r.GetComponent<LODGroup>();
            if (group)
            {
                if (Holds(group) || !Alone(group, r)) return null;
            }
            else
            {
                LODGroup above = r.GetComponentInParent<LODGroup>();
                if (above && !Without(above, r)) return null;
            }
            if (Readable(mesh) == null) return null;
            return new Part { Renderer = r, Filter = filter, Mesh = mesh, Material = material, Object = r.gameObject, Layer = r.gameObject.layer, Group = group };
        }

        private static bool Alone(LODGroup group, Renderer r)
        {
            foreach (LOD level in group.GetLODs())
                foreach (Renderer other in level.renderers)
                    if (other && other != r) return false;
            return group.lodCount > 0;
        }

        private static bool Without(LODGroup group, Renderer r)
        {
            foreach (LOD level in group.GetLODs())
                if (level.renderers != null && System.Array.IndexOf(level.renderers, r) >= 0) return false;
            return true;
        }

        private static void Make(Transform top, List<Part> parts, List<Pose> poses)
        {
            Matrix4x4 back = top.worldToLocalMatrix;
            var pieces = new List<CombineInstance>();
            int count = 0;
            for (int i = parts.Count - 1; i >= 0; i--)
            {
                Mesh mesh = Readable(parts[i].Mesh);
                Matrix4x4 to = back * parts[i].Object.transform.localToWorldMatrix;
                // One turned inside out would show its back.
                if (mesh == null || to.determinant <= 0f || count + mesh.vertexCount > MostVertices || !GroupFor(parts[i]))
                {
                    parts.RemoveAt(i);
                    continue;
                }
                count += mesh.vertexCount;
                pieces.Add(new CombineInstance { mesh = mesh, transform = to });
            }
            if (parts.Count < Least) return;
            var w = new Whole { At = top, Parts = parts.ToArray() };
            w.Mesh = new Mesh { name = "parts as one", indexFormat = IndexFormat.UInt16 };
            w.Mesh.CombineMeshes(pieces.ToArray(), true, true);
            if (w.Mesh.vertexCount != count)
            {
                Object.Destroy(w.Mesh);
                return;
            }
            w.Mesh.UploadMeshData(true);

            var used = new HashSet<Transform>();
            foreach (Part p in parts)
                for (Transform t = p.Object.transform; t && t != top && used.Add(t); t = t.parent) { }
            w.Poses = poses.Where(p => used.Contains(p.At)).ToArray();

            MeshRenderer first = parts[0].Renderer;
            w.Object = new GameObject("parts as one") { layer = parts[0].Layer };
            w.Object.transform.SetParent(top, false);
            w.Object.AddComponent<MeshFilter>().sharedMesh = w.Mesh;
            w.Renderer = w.Object.AddComponent<MeshRenderer>();
            w.Renderer.sharedMaterial = parts[0].Material;
            w.Renderer.receiveShadows = first.receiveShadows;
            w.Renderer.lightProbeUsage = first.lightProbeUsage;
            w.Renderer.reflectionProbeUsage = first.reflectionProbeUsage;
            w.Renderer.shadowCastingMode = parts.Any(p => p.Renderer.shadowCastingMode != ShadowCastingMode.Off) ? ShadowCastingMode.On : ShadowCastingMode.Off;
            Ours.Add(w.Renderer.GetInstanceID());
            foreach (Part p in parts)
            {
                Hidden.LetGo(p.Renderer);
                p.GroupWasOff = !p.Group.enabled;
                p.Group.enabled = true;
                p.Group.ForceLOD(p.Group.lodCount);
                Held.Add(p.Group);
            }
            Wholes.Add(w);
        }

        private static bool GroupFor(Part p)
        {
            if (!p.Group) p.Group = p.Renderer.GetComponent<LODGroup>();
            if (!p.Group) p.Group = TinyThings.Make(p.Renderer);
            return p.Group;
        }

        private static void Undo(Whole w)
        {
            foreach (Part p in w.Parts)
            {
                if (ReferenceEquals(p.Group, null)) continue;
                Held.Remove(p.Group);
                if (!p.Group) continue;
                p.Group.ForceLOD(-1);
                if (p.GroupWasOff) p.Group.enabled = false;
            }
            if (!ReferenceEquals(w.Renderer, null)) Ours.Remove(w.Renderer.GetInstanceID());
            if (w.Object) Object.Destroy(w.Object);
            if (w.Renderer) w.Renderer.enabled = false;   // gone from the picture in this frame already
            if (w.Mesh) Object.Destroy(w.Mesh);
            if (!ReferenceEquals(w.At, null)) NextLook.Remove(w.At);
        }

        // ---- The processor has no copy of most meshes. Of small ones a skinned renderer can make one.

        private static Mesh Readable(Mesh mesh)
        {
            if (mesh.isReadable) return mesh;
            Mesh copy;
            if (Read.TryGetValue(mesh, out copy)) return copy ? copy : null;
            if (!_host)
            {
                _host = new GameObject("SP part reader");
                _reader = _host.AddComponent<SkinnedMeshRenderer>();
                _reader.enabled = false;
            }
            copy = new Mesh();
            _reader.sharedMesh = mesh;
            _reader.BakeMesh(copy);
            _reader.sharedMesh = null;
            if (copy.vertexCount != mesh.vertexCount || copy.normals.Length != copy.vertexCount || copy.triangles.Length == 0 || !Filled(copy, mesh.bounds))
            {
                Object.Destroy(copy);
                copy = null;
            }
            Read[mesh] = copy;
            return copy;
        }

        private static bool Filled(Mesh copy, Bounds wanted)
        {
            Vector3[] points = copy.vertices;
            Vector3 low = points[0], high = low;
            foreach (Vector3 v in points)
            {
                low = Vector3.Min(low, v);
                high = Vector3.Max(high, v);
            }
            float slack = 0.01f * wanted.size.magnitude + 0.001f;
            return (low - wanted.min).magnitude < slack && (high - wanted.max).magnitude < slack;
        }

        internal static void Clear()
        {
            foreach (Whole w in Wholes) Undo(w);
            Wholes.Clear();
            Items.Clear();
            Waiting.Clear();
            NextLook.Clear();
            Held.Clear();
            Ours.Clear();
            Moved.Clear();
            foreach (Mesh m in Read.Values)
                if (m) Object.Destroy(m);
            Read.Clear();
            if (_host) Object.Destroy(_host);
            _host = null;
            _ship = null;
            _nextScan = 0f;
            _item = 0;
        }
    }
}
