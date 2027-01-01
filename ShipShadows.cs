using HarmonyLib;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace SailwindPerformance
{
    /// <summary>
    /// A lamp's shadow is drawn six times over, once for each way it looks, and every plank, crate and chronometer gear
    /// aboard is handed over by itself each time, for every lamp. The things that lie still on the player's ship cast
    /// their shadows here through a few combined meshes instead. Those are only ever drawn, never put in the world, so
    /// nobody else finds them. Whatever moves, changes or goes casts its own shadow again.
    /// </summary>
    internal static class ShipShadows
    {
        private sealed class Piece
        {
            internal int Id;
            internal MeshRenderer Renderer;
            internal MeshFilter Filter;
            internal Transform At;
            internal Mesh Mesh;
            internal Material Material;
            internal int Layer;
            internal Vector3 Position;        // as seen from the ship
            internal Quaternion Turn;
            internal Vector3 Scale;
            internal float Still, NotBefore;  // since when it has been lying still; when it may be combined
            internal int Moves;
            internal Batch In;
            internal int First, Corners;      // its part of the batch's triangles
        }

        private sealed class Batch
        {
            internal int Layer, Live;
            internal Mesh Mesh;
            internal int[] Triangles;
            internal bool Changed;
            internal readonly List<Piece> Pieces = new List<Piece>();
        }

        /// <summary>Whether its shadow is among the combined ones, so that it casts none itself.</summary>
        internal static bool Took(Renderer r)
        {
            Piece p;
            return Known.TryGetValue(r.GetInstanceID(), out p) && p.In != null;
        }

        private sealed class Source { internal Vector3[] Vertices, Normals; internal int[] Triangles; }

        private const float StillFor = 4f;
        private const float ScanEvery = 5f;
        // Few enough things and it is not worth a batch of their own yet, unless they have waited.
        private const int Enough = 12;
        private const float WaitAtMost = 30f;
        // Small enough that a lamp leaves out the end of the ship it is not looking at.
        private const int VerticesPerBatch = 30000;
        private const int MostBatches = 28;
        // Every piece is looked at once in this many frames.
        private const int Round = 16;                       // all of them in this many frames, or in this many seconds if that is longer
        private const float RoundFor = 0.25f;
        private const float Shifted = 0.005f * 0.005f;
        private const float Turned = 0.99999f;  // cosine of half the angle: about half a degree

        private static readonly Dictionary<int, Piece> Known = new Dictionary<int, Piece>();
        private static readonly List<Piece> Pieces = new List<Piece>();
        private static readonly List<Batch> Batches = new List<Batch>();
        private static readonly Dictionary<Mesh, Source> Sources = new Dictionary<Mesh, Source>();
        private static readonly HashSet<int> FarLevels = new HashSet<int>(), GroupsSeen = new HashSet<int>();
        private static readonly List<MeshRenderer> Found = new List<MeshRenderer>();
        private static readonly List<LODGroup> FoundGroups = new List<LODGroup>();
        private static readonly List<MeshRenderer> Held = new List<MeshRenderer>();

        private static Transform _ship;
        private static Quaternion _back;
        private static Vector3 _shipAt;
        private static float _nextScan, _nextLook;
        private static int _next;
        private static IEnumerator _build;
        private static Mesh _pending;
        private static Material _material;
        private static GameObject _host;
        private static SkinnedMeshRenderer _reader;
        private static bool _drawing;

        /// <summary>Pieces that cast through a batch, and the batches; for tests.</summary>
        internal static int Combined => Batches.Sum(b => b.Pieces.Count);
        internal static int BatchCount => Batches.Count;

        internal static void Install(Harmony harmony) =>
            harmony.Patch(AccessTools.Method(typeof(ShipItem), "OnPickup"), new HarmonyMethod(typeof(ShipShadows), nameof(PickedUp)));

        internal static void Update()
        {
            Transform ship = GameState.currentBoat ? GameState.currentBoat : GameState.lastBoat;
            if (!Plugin.CombineShadows.Value || !GameState.playing || GameState.currentlyLoading || GameState.currentShipyard || !ship
                || !ship.gameObject.activeInHierarchy)
            {
                if (Pieces.Count > 0 || _drawing) Clear();
                return;
            }
            if (ship != _ship)
            {
                Clear();
                _ship = ship;
            }
            if (!_drawing)
            {
                _drawing = true;
                Camera.onPreCull += Draw;
            }
            _shipAt = ship.position;
            _back = Quaternion.Inverse(ship.rotation);
            float now = Time.unscaledTime;
            if (now >= _nextScan)
            {
                _nextScan = now + ScanEvery;
                Scan(now);
            }
            for (int i = Mathf.CeilToInt(Pieces.Count * Mathf.Min(1f / Round, Time.unscaledDeltaTime / RoundFor)); i > 0 && Pieces.Count > 0; i--)
            {
                if (_next >= Pieces.Count) _next = 0;
                if (Check(Pieces[_next], now)) _next++;
            }
            Step(now);
            Tidy();
        }

        internal static void Clear()
        {
            if (_drawing) Camera.onPreCull -= Draw;
            _drawing = false;
            _build = null;
            if (_pending) UnityEngine.Object.Destroy(_pending);
            foreach (Piece p in Pieces)
                if (p.In != null) OwnShadow(p);
            foreach (Batch b in Batches) UnityEngine.Object.Destroy(b.Mesh);
            Batches.Clear();
            Pieces.Clear();
            Known.Clear();
            Sources.Clear();
            FarLevels.Clear();
            GroupsSeen.Clear();
            if (_host) UnityEngine.Object.Destroy(_host);
            if (_material) UnityEngine.Object.Destroy(_material);
            _host = null;
            _reader = null;
            _material = null;
            _ship = null;
            _nextScan = _nextLook = 0f;
            _next = 0;
        }

        // As a camera starts, when everything is where it will be drawn.
        private static void Draw(Camera camera)
        {
            if (!_ship || Batches.Count == 0) return;
            if (!_material) _material = new Material(Shader.Find("Standard"));
            Matrix4x4 at = Matrix4x4.TRS(_ship.position, _ship.rotation, Vector3.one);
            foreach (Batch b in Batches)
                if ((camera.cullingMask & (1 << b.Layer)) != 0)
                    Graphics.DrawMesh(b.Mesh, at, _material, b.Layer, camera, 0, null, ShadowCastingMode.ShadowsOnly, false);
        }

        // At once, rather than when its turn comes round.
        private static void PickedUp(ShipItem __instance)
        {
            if (Batches.Count == 0) return;
            __instance.GetComponentsInChildren(true, Held);
            foreach (MeshRenderer r in Held)
            {
                Piece p;
                if (r && Known.TryGetValue(r.GetInstanceID(), out p) && p.In != null) TakeOut(p, Time.unscaledTime);
            }
            Tidy();
        }

        // ---------------------------------------------------------------- what is aboard

        private static void Scan(float now)
        {
            // Of things with several levels of detail only the nearest counts: the others cast when they are shown.
            _ship.GetComponentsInChildren(false, FoundGroups);
            foreach (LODGroup g in FoundGroups)
            {
                if (!GroupsSeen.Add(g.GetInstanceID())) continue;
                LOD[] levels = g.GetLODs();
                for (int i = 1; i < levels.Length; i++)
                    foreach (Renderer r in levels[i].renderers)
                        if (r && Array.IndexOf(levels[0].renderers, r) < 0) FarLevels.Add(r.GetInstanceID());
            }
            _ship.GetComponentsInChildren(false, Found);
            foreach (MeshRenderer r in Found)
            {
                int id = r.GetInstanceID();
                if (Known.ContainsKey(id) || FarLevels.Contains(id) || !r.enabled || r.shadowCastingMode != ShadowCastingMode.On) continue;
                var filter = r.GetComponent<MeshFilter>();
                if (!filter || !filter.sharedMesh || !Plain(r, filter.sharedMesh)) continue;
                // Sails change shape, and a map's sheet hands its shadow setting on to a stand-in.
                if (r.GetComponentInParent<Sail>() || r.GetComponentInParent<ShipItemFoldable>()) continue;
                var piece = new Piece { Id = id, Renderer = r, Filter = filter, At = r.transform, Still = now };
                Note(piece);
                Known[id] = piece;
                Pieces.Add(piece);
            }
            Found.Clear();
            FoundGroups.Clear();
        }

        // Solid all over and seen from the front only, so any solid material casts the same shadow.
        private static bool Plain(MeshRenderer r, Mesh mesh)
        {
            if (StillRopes.IsOurs(r) || ItemParts.IsOurs(r)) return false;
            Material[] materials = r.sharedMaterials;
            if (materials.Length < mesh.subMeshCount) return false;
            foreach (Material m in materials)
            {
                if (!m || m.renderQueue >= (int)RenderQueue.AlphaTest || m.GetTag("RenderType", true, "") != "Opaque" || !m.GetShaderPassEnabled("ShadowCaster")
                    || m.IsKeywordEnabled("_ALPHATEST_ON") || m.IsKeywordEnabled("_ALPHABLEND_ON") || m.IsKeywordEnabled("_ALPHAPREMULTIPLY_ON")) return false;
                foreach (string cull in Culls)
                    if (m.HasProperty(cull) && m.GetInt(cull) != (int)CullMode.Back) return false;
            }
            for (int i = 0; i < mesh.subMeshCount; i++)
                if (mesh.GetTopology(i) != MeshTopology.Triangles) return false;
            return true;
        }

        private static readonly string[] Culls = { "_Cull", "_CullMode", "_Culling" };

        private static void Note(Piece p)
        {
            p.Mesh = p.Filter.sharedMesh;
            p.Material = p.Renderer.sharedMaterial;
            p.Layer = p.Renderer.gameObject.layer;
            p.Position = _back * (p.At.position - _shipAt);
            p.Turn = _back * p.At.rotation;
            p.Scale = p.At.lossyScale;
        }

        private static bool Same(Piece p)
        {
            if (p.Filter.sharedMesh != p.Mesh || p.Renderer.sharedMaterial != p.Material || p.Renderer.gameObject.layer != p.Layer) return false;
            Quaternion turn = _back * p.At.rotation;
            return (_back * (p.At.position - _shipAt) - p.Position).sqrMagnitude < Shifted && Mathf.Abs(Quaternion.Dot(turn, p.Turn)) > Turned
                && (p.At.lossyScale - p.Scale).sqrMagnitude < 1e-6f;
        }

        // False if the piece is forgotten, which puts another in its place in the list.
        private static bool Check(Piece p, float now)
        {
            bool here = p.Renderer && p.Filter && p.Filter.sharedMesh;
            if (!here || !p.At.IsChildOf(_ship))
            {
                if (p.In != null) TakeOut(p, now);
                Forget(p);
                return false;
            }
            bool shown = p.Renderer.enabled && p.Renderer.gameObject.activeInHierarchy;
            if (p.In != null)
            {
                // Someone else has set its shadow: theirs stands.
                if (p.Renderer.shadowCastingMode != ShadowCastingMode.Off)
                {
                    TakeOut(p, now);
                    Forget(p);
                    return false;
                }
                if (shown && Same(p)) return true;
                TakeOut(p, now);
                Note(p);
                return true;
            }
            if (!shown || !Same(p) || p.Renderer.shadowCastingMode != ShadowCastingMode.On)
            {
                p.Still = now;
                Note(p);
            }
            return true;
        }

        private static void Forget(Piece p)
        {
            Known.Remove(p.Id);
            int i = Pieces.IndexOf(p);
            Pieces[i] = Pieces[Pieces.Count - 1];
            Pieces.RemoveAt(Pieces.Count - 1);
        }

        private static void OwnShadow(Piece p)
        {
            if (p.Renderer && p.Renderer.shadowCastingMode == ShadowCastingMode.Off) p.Renderer.shadowCastingMode = ShadowCastingMode.On;
        }

        private static void TakeOut(Piece p, float now)
        {
            Batch b = p.In;
            Array.Clear(b.Triangles, p.First, p.Corners);
            b.Changed = true;
            b.Live -= p.Corners;
            b.Pieces.Remove(p);
            p.In = null;
            OwnShadow(p);
            // What keeps moving, a wheel or a rudder, is left alone for longer each time.
            p.Still = now;
            p.NotBefore = now + 5f * (1 << Mathf.Min(2 * p.Moves++, 12));
        }

        // Batches that lost something are handed over again, once a frame at most; those with little left are given up.
        private static void Tidy()
        {
            for (int i = Batches.Count - 1; i >= 0; i--)
            {
                Batch b = Batches[i];
                if (!b.Changed) continue;
                b.Changed = false;
                if (b.Live * 3 < b.Triangles.Length) Dissolve(b);
                else b.Mesh.SetTriangles(b.Triangles, 0, false);
            }
        }

        private static void Dissolve(Batch b)
        {
            foreach (Piece p in b.Pieces)
            {
                p.In = null;
                OwnShadow(p);
            }
            UnityEngine.Object.Destroy(b.Mesh);
            Batches.Remove(b);
        }

        // ---------------------------------------------------------------- combining, a little each frame

        private static void Step(float now)
        {
            if (_build == null)
            {
                if (now < _nextLook) return;
                _nextLook = now + 0.5f;
                int ready = 0;
                bool waited = false;
                foreach (Piece p in Pieces)
                    if (Ready(p, now))
                    {
                        ready++;
                        waited |= now - Mathf.Max(p.Still + StillFor, p.NotBefore) > WaitAtMost;
                    }
                if (ready < Enough && !(waited && ready > 1)) return;
                if (Batches.Count >= MostBatches)
                {
                    // Too many small ones: a few of them are made into one again.
                    foreach (Batch b in Batches.OrderBy(x => x.Live).Take(MostBatches / 2).ToList()) Dissolve(b);
                    return;
                }
                _build = Build(Pieces.Where(p => Ready(p, now)).ToList());
            }
            try
            {
                if (!_build.MoveNext()) _build = null;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("Ship shadows are left to the game: " + e);
                Clear();
                Plugin.CombineShadows.Value = false;
            }
        }

        private static bool Ready(Piece p, float now) => p.In == null && now - p.Still >= StillFor && now >= p.NotBefore;

        private static IEnumerator Build(List<Piece> all)
        {
            foreach (Mesh mesh in all.Select(p => p.Mesh).Distinct().ToList())
            {
                if (!mesh || Sources.ContainsKey(mesh)) continue;
                Sources[mesh] = Read(mesh) ?? StandIn(mesh);
                yield return null;
            }
            foreach (Piece p in all)
            {
                Source s;
                // Cannot be read: it goes on casting its own.
                if (!p.Mesh || !Sources.TryGetValue(p.Mesh, out s) || s == null) p.NotBefore = float.MaxValue;
            }
            foreach (IGrouping<int, Piece> layer in all.Where(p => p.NotBefore < float.MaxValue).GroupBy(p => p.Layer))
                foreach (List<Piece> part in Split(layer.ToList()))
                {
                    IEnumerator one = Combine(part, layer.Key);
                    while (one.MoveNext()) yield return null;
                }
        }

        // By where things are, so that a batch has a small box round it.
        private static IEnumerable<List<Piece>> Split(List<Piece> pieces)
        {
            if (pieces.Count < 2 || pieces.Sum(p => p.Mesh ? p.Mesh.vertexCount : 0) <= VerticesPerBatch) return new[] { pieces };
            Vector3 low = pieces[0].Position, high = low;
            foreach (Piece p in pieces)
            {
                low = Vector3.Min(low, p.Position);
                high = Vector3.Max(high, p.Position);
            }
            Vector3 size = high - low;
            int axis = size.x >= size.y && size.x >= size.z ? 0 : size.y >= size.z ? 1 : 2;
            pieces.Sort((a, b) => a.Position[axis].CompareTo(b.Position[axis]));
            int half = pieces.Count / 2;
            return Split(pieces.GetRange(0, half)).Concat(Split(pieces.GetRange(half, pieces.Count - half)));
        }

        private static IEnumerator Combine(List<Piece> pieces, int layer)
        {
            var vertices = new List<Vector3>();
            var normals = new List<Vector3>();
            var triangles = new List<int>();
            var spans = new List<KeyValuePair<Piece, Vector2Int>>();
            int since = 0;
            foreach (Piece p in pieces)
            {
                if (!Unchanged(p)) continue;
                Source s = Sources[p.Mesh];
                Matrix4x4 to = Matrix4x4.TRS(_shipAt, Quaternion.Inverse(_back), Vector3.one).inverse * p.At.localToWorldMatrix;
                Matrix4x4 turn = to.inverse.transpose;
                bool mirrored = to.determinant < 0f;
                int first = vertices.Count, corner = triangles.Count;
                for (int i = 0; i < s.Vertices.Length; i++)
                {
                    vertices.Add(to.MultiplyPoint3x4(s.Vertices[i]));
                    normals.Add(turn.MultiplyVector(s.Normals[i]).normalized);
                }
                for (int i = 0; i < s.Triangles.Length; i += 3)
                {
                    triangles.Add(first + s.Triangles[i]);
                    triangles.Add(first + s.Triangles[mirrored ? i + 2 : i + 1]);
                    triangles.Add(first + s.Triangles[mirrored ? i + 1 : i + 2]);
                }
                spans.Add(new KeyValuePair<Piece, Vector2Int>(p, new Vector2Int(corner, triangles.Count - corner)));
                since += s.Vertices.Length;
                if (since < 3000) continue;
                since = 0;
                yield return null;
            }
            if (spans.Count < 2) yield break;
            Mesh mesh = _pending = new Mesh { name = "SP ship shadows", indexFormat = vertices.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            yield return null;

            var batch = new Batch { Layer = layer, Mesh = mesh, Triangles = triangles.ToArray() };
            batch.Live = batch.Triangles.Length;
            foreach (KeyValuePair<Piece, Vector2Int> span in spans)
            {
                Piece p = span.Key;
                p.First = span.Value.x;
                p.Corners = span.Value.y;
                // Moved while the rest were being placed.
                if (!Unchanged(p))
                {
                    Array.Clear(batch.Triangles, p.First, p.Corners);
                    batch.Live -= p.Corners;
                    continue;
                }
                p.In = batch;
                batch.Pieces.Add(p);
                p.Renderer.shadowCastingMode = ShadowCastingMode.Off;
            }
            mesh.SetTriangles(batch.Triangles, 0, true);
            _pending = null;
            Batches.Add(batch);
        }

        private static bool Unchanged(Piece p) => p.In == null && p.Renderer && p.Filter && p.Renderer.enabled && p.Renderer.gameObject.activeInHierarchy
            && p.Renderer.shadowCastingMode == ShadowCastingMode.On && p.At.IsChildOf(_ship) && Same(p);

        // The game's commonest cargo cannot be read either way. For their shadow a plain box or barrel does, a little within the
        // real one so that it does not darken its recesses.
        private static Source StandIn(Mesh mesh)
        {
            bool box = mesh.name == "crate" || mesh.name == "crate_tobacco", barrel = mesh.name == "barrel_closed" || mesh.name == "barrel_smol";
            Vector3 middle = mesh.bounds.center, half = mesh.bounds.extents * 0.94f;
            if (!box && !barrel || half.x < 0.01f || half.y < 0.01f || half.z < 0.01f) return null;
            // Rings of corners from the bottom up, closed at both ends: four for a box, more for a barrel, which is widest in the middle.
            int round = box ? 4 : 14, rings = box ? 2 : 4;
            var points = new List<Vector3>();
            for (int r = 0; r < rings; r++)
                for (int i = 0; i < round; i++)
                {
                    float up = 2f * r / (rings - 1) - 1f;
                    float turn = (i + 0.5f) * 2f * Mathf.PI / round;
                    float wide = box ? Mathf.Sqrt(2f) : 1f - 0.17f * up * up;
                    points.Add(middle + Vector3.Scale(half, new Vector3(Mathf.Cos(turn) * wide, up, Mathf.Sin(turn) * wide)));
                }
            var corners = new List<int>();
            for (int r = 0; r + 1 < rings; r++)
                for (int i = 0; i < round; i++)
                {
                    int a = r * round + i, b = r * round + (i + 1) % round;
                    corners.AddRange(new[] { a, a + round, b, b, a + round, b + round });
                }
            int top = (rings - 1) * round;
            for (int i = 1; i + 1 < round; i++)
                corners.AddRange(new[] { 0, i, i + 1, top, top + i + 1, top + i });
            var normals = new Vector3[points.Count];
            for (int i = 0; i < normals.Length; i++) normals[i] = (points[i] - middle).normalized;
            return new Source { Vertices = points.ToArray(), Normals = normals, Triangles = corners.ToArray() };
        }

        // The processor has no copy of most of the game's meshes, but a skinned renderer can bake one that can be read.
        private static Source Read(Mesh mesh)
        {
            Mesh from = mesh, baked = null;
            try
            {
                if (!mesh.isReadable)
                {
                    if (!_host)
                    {
                        _host = new GameObject("SP shadow reader");
                        _reader = _host.AddComponent<SkinnedMeshRenderer>();
                        _reader.enabled = false;
                    }
                    from = baked = new Mesh();
                    _reader.sharedMesh = mesh;
                    _reader.BakeMesh(baked);
                    _reader.sharedMesh = null;
                }
                var s = new Source { Vertices = from.vertices, Normals = from.normals, Triangles = from.triangles };
                int count = s.Vertices.Length;
                if (count == 0 || count != mesh.vertexCount || s.Normals.Length != count || s.Triangles.Length == 0) return null;
                Vector3 low = s.Vertices[0], high = low;
                foreach (Vector3 v in s.Vertices)
                {
                    low = Vector3.Min(low, v);
                    high = Vector3.Max(high, v);
                }
                float slack = 0.01f * mesh.bounds.size.magnitude + 0.001f;
                return (low - mesh.bounds.min).magnitude < slack && (high - mesh.bounds.max).magnitude < slack ? s : null;
            }
            finally
            {
                if (baked) UnityEngine.Object.Destroy(baked);
            }
        }
    }
}
