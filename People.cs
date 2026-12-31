using HarmonyLib;
using PsychoticLab;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;

namespace SailwindPerformance
{
    /// <summary>
    /// The game's people are put together from 13 to 17 meshes each, and each is moved, sorted and drawn by itself, though
    /// all wear one material. This makes one mesh of each person. The parts are switched off meanwhile: even undrawn, each
    /// costs time every frame. Those who switch or read the parts themselves get them back first. They are also in a level
    /// of detail that is never reached, with the whole person in the one below it, so a part switched on is not drawn twice.
    /// </summary>
    internal static class People
    {
        // No real level of detail is this near; it also marks a group as ours when a person has been copied.
        private const float Never = 4321f;
        internal const string MergedName = "SP whole person";

        private sealed class Person
        {
            internal int Id;
            internal CharacterCustomizer Root;
            internal LODGroup Lod;
            internal SkinnedMeshRenderer Whole;
            internal Mesh Mesh;
            internal Material Material;
            internal float Height;
            internal readonly List<SkinnedMeshRenderer> Parts = new List<SkinnedMeshRenderer>();
            internal readonly List<Mesh> Meshes = new List<Mesh>();
            internal readonly List<Spare> Spares = new List<Spare>();
            internal int Stored, Look;
            internal bool Stores, Settled;
            internal bool Below;              // under a deck and out of sight, so nobody sees the shadow
            internal StillCrew.Copy Still;    // of Virtual Crew's own only
        }

        /// <summary>A piece of clothing a person does not wear, and where in their wardrobe it belongs.</summary>
        private struct Spare
        {
            internal Transform Piece, Rack;
            internal int Place;
        }

        // Everyone carries all 700 pieces of clothing there are, all but a dozen switched off. Unity still goes through them
        // whenever the ship they stand on moves, so those of merged people are kept elsewhere meanwhile.
        private const int StoredAtOnce = 60;
        private const int LookedAtOnce = 40;
        private static Transform _store;

        private static readonly Dictionary<int, Person> Known = new Dictionary<int, Person>();
        private static readonly List<Person> All = new List<Person>();
        private static readonly Queue<KeyValuePair<int, CharacterCustomizer>> Waiting = new Queue<KeyValuePair<int, CharacterCustomizer>>();
        private static readonly HashSet<int> Queued = new HashSet<int>();
        // Those who could not be merged, and when to try again.
        private static readonly Dictionary<int, float> Refused = new Dictionary<int, float>();
        // Those who have just changed, to be looked at again without waiting for the walk to come round.
        private static readonly List<CharacterCustomizer> Again = new List<CharacterCustomizer>();
        private static readonly List<SkinnedMeshRenderer> Found = new List<SkinnedMeshRenderer>();
        private static readonly MeshReader Reader = new MeshReader();
        private static IEnumerator _merge;
        // Everyone within a quarter of a second or so, even with several crews about.
        private const int StillAtOnce = 5;
        private static int _check, _still;
        private static float _height;
        private static FieldInfo _template;
        private static bool _templateLooked;
        private static FieldInfo _bodyRoot, _bodyFaded;

        internal static int Count => All.Count;
        internal static int StoredPieces => All.Sum(p => p.Stored);

        internal static void Install(Harmony harmony)
        {
            // Player Model dresses its bodies, the crew's too, by switching parts: undo the merge first, then look again.
            Type looks = AccessTools.TypeByName("SailwindPlayerModel.PlayerAppearance");
            if (looks != null) foreach (MethodInfo m in AccessTools.GetDeclaredMethods(looks))
            {
                if (m.Name != "Apply" && m.Name != "ApplyLive") continue;
                ParameterInfo[] p = m.GetParameters();
                if (p.Length == 0) continue;
                if (p[0].ParameterType == typeof(GameObject)) harmony.Patch(m, new HarmonyMethod(typeof(People), nameof(BeforeBody)));
                else if (p[0].ParameterType == typeof(CharacterCustomizer)) harmony.Patch(m, new HarmonyMethod(typeof(People), nameof(BeforeCustomizer)));
            }
            foreach (string name in new[] { "BuildLists", "UpdateModel" }) Before(harmony, typeof(CharacterCustomizer), name, nameof(BeforeOwn));
            // It also hides the player's body, and fades it out around the eyes, part by part.
            Type body = AccessTools.TypeByName("SailwindPlayerModel.SyntyBody");
            if (body != null)
            {
                _bodyRoot = AccessTools.Field(body, "_instance");
                _bodyFaded = AccessTools.Field(body, "_fadeSaved");
                Before(harmony, body, "SetRenderersEnabled", nameof(BeforeShown));
                Before(harmony, body, "SetChestFade", nameof(BeforeFade));
                Before(harmony, body, "ClearChestFade", nameof(BeforeFadeEnds));
            }
            // Virtual Crew dresses its townspeople in what the people here have on, which it tells by what is switched on.
            Type townsfolk = AccessTools.TypeByName("SailwindVirtualCrew.CitizenLooks");
            MethodInfo donor = townsfolk != null ? AccessTools.Method(townsfolk, "AddDonor", new[] { typeof(GameObject) }) : null;
            if (donor != null)
                harmony.Patch(donor, new HarmonyMethod(typeof(People), nameof(Lend)), finalizer: new HarmonyMethod(typeof(People), nameof(TakeBack)));
        }

        private static void Before(Harmony harmony, Type type, string method, string ours)
        {
            MethodInfo m = AccessTools.Method(type, method);
            if (m != null) harmony.Patch(m, new HarmonyMethod(typeof(People), ours));
        }

        private static void BeforeOwn(CharacterCustomizer __instance)
        {
            Person person;
            if (Known.TryGetValue(__instance.GetInstanceID(), out person) && person.Stored > 0) BeforeCustomizer(__instance);
        }

        private static void BeforeShown(object __instance) => GiveBack(__instance);

        // Called every frame while it lasts; only the first changes anything.
        private static void BeforeFade(object __instance)
        {
            if (_bodyFaded != null && _bodyFaded.GetValue(__instance) == null) GiveBack(__instance);
        }

        private static void BeforeFadeEnds(object __instance)
        {
            if (_bodyFaded != null && _bodyFaded.GetValue(__instance) != null) GiveBack(__instance);
        }

        private static void GiveBack(object body)
        {
            var root = _bodyRoot != null ? _bodyRoot.GetValue(body) as GameObject : null;
            CharacterCustomizer who = root ? root.GetComponentInChildren<CharacterCustomizer>(true) : null;
            if (!who) return;
            BeforeCustomizer(who);
            if (!Again.Contains(who)) Again.Add(who);
        }

        private static void Lend(GameObject __0, out Person __state)
        {
            __state = null;
            CharacterCustomizer who = __0 ? __0.GetComponentInChildren<CharacterCustomizer>(true) : null;
            if (who && Known.TryGetValue(who.GetInstanceID(), out __state)) Switch(__state, true);
        }

        private static void TakeBack(Person __state)
        {
            if (__state != null && Known.ContainsKey(__state.Id)) Switch(__state, false);
        }

        private static void Switch(Person p, bool on)
        {
            foreach (SkinnedMeshRenderer r in p.Parts)
                if (r && r.enabled != on) r.enabled = on;
        }

        private static void BeforeBody(GameObject __0)
        {
            if (__0) BeforeCustomizer(__0.GetComponentInChildren<CharacterCustomizer>(true));
        }

        private static void BeforeCustomizer(CharacterCustomizer __0)
        {
            if (!__0) return;
            Person person;
            if (Known.TryGetValue(__0.GetInstanceID(), out person)) Undo(person);
            else DropCopy(__0);
            Refused[__0.GetInstanceID()] = Time.unscaledTime + 1f;   // the parts change over the next frames
            // The walk through the world can take minutes to come by a crew that has just appeared, and until then each of
            // them has every piece of clothing there is aboard.
            if (Figure(__0.transform) && !Again.Contains(__0)) Again.Add(__0);
        }

        /// <summary>Called for everyone met on the walk through the world.</summary>
        internal static void Meet(CharacterCustomizer who)
        {
            int id = who.GetInstanceID();
            float until;
            if (Known.ContainsKey(id) || Queued.Contains(id)) return;
            if (Refused.TryGetValue(id, out until) && Time.unscaledTime < until) return;
            Queued.Add(id);
            Waiting.Enqueue(new KeyValuePair<int, CharacterCustomizer>(id, who));
        }

        internal static bool IsMerged(Renderer part) => part && part.name == MergedName;

        internal static void Update(float smallest)
        {
            if (!Plugin.MergePeople.Value)
            {
                if (All.Count > 0 || Waiting.Count > 0) Clear();
                return;
            }
            _height = Mathf.Max(smallest, 0.00001f);
            for (int i = Again.Count - 1; i >= 0; i--)
            {
                CharacterCustomizer who = Again[i];
                float until;
                if (who && Refused.TryGetValue(who.GetInstanceID(), out until) && Time.unscaledTime < until) continue;
                Again.RemoveAt(i);
                if (who && who.gameObject.activeInHierarchy) Meet(who);
            }
            if (Waiting.Count > 0 && Ready()) Step();
            for (int i = All.Count - 1; i >= 0; i--)
            {
                Person p = All[i];
                if (!p.Root || !p.Whole || !p.Lod)
                {
                    if (p.Root) Undo(p);
                    else Forget(p);
                }
            }
            if (All.Count == 0) return;
            for (int i = Mathf.Min(StillAtOnce, All.Count); i > 0; i--)
            {
                if (++_still >= All.Count) _still = 0;
                Person far = All[_still];
                if (far.Still == null) continue;
                bool made = far.Still.Shown;
                StillCrew.Look(far.Still, far.Whole, far.Root.transform);
                if (!made && far.Still.Shown) SetLevels(far);
            }
            // In turns: the rays of the one, the parts of the other.
            int turn = Time.frameCount & 7;
            if (turn == 0) Shade();
            if ((turn & 3) != 2) return;
            if (++_check >= All.Count) _check = 0;
            Person one = All[_check];
            if (Changed(one)) Undo(one);
            else if (one.Height != _height) SetLevels(one);
        }

        internal static void Clear()
        {
            while (All.Count > 0) Undo(All[All.Count - 1]);
            Again.Clear();
            Waiting.Clear();
            Queued.Clear();
            Refused.Clear();
            _merge = null;
            Reader.Destroy();
        }

        // Player Model keeps one person as the pattern for every body it makes; let it take an untouched one.
        private static bool Ready()
        {
            if (!_templateLooked)
            {
                _templateLooked = true;
                Type t = AccessTools.TypeByName("SailwindPlayerModel.BodyTemplate");
                _template = t != null ? AccessTools.Field(t, "_template") : null;
            }
            return _template == null || _template.GetValue(null) as GameObject;
        }

        // ---------------------------------------------------------------- merging, a little each frame

        private static void Step()
        {
            KeyValuePair<int, CharacterCustomizer> next = Waiting.Peek();
            bool more = false;
            try
            {
                if (_merge == null) _merge = Merge(next.Key, next.Value);
                more = _merge.MoveNext();
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Could not merge a person: " + e);
                Refused[next.Key] = float.MaxValue;
            }
            if (more) return;
            _merge = null;
            Waiting.Dequeue();
            Queued.Remove(next.Key);
        }

        private static IEnumerator Merge(int id, CharacterCustomizer who)
        {
            if (!who || !who.gameObject.activeInHierarchy) yield break;
            DropCopy(who);
            if (OwnBody(who.transform) || who.GetComponent<LODGroup>()) { Refused[id] = float.MaxValue; yield break; }

            List<SkinnedMeshRenderer> parts = Worn(who);
            if (parts.Count < 4) { Refused[id] = Time.unscaledTime + 30f; yield break; }
            var sources = new List<MeshReader.Part>();
            foreach (SkinnedMeshRenderer r in parts)
            {
                if (!r || !r.sharedMesh) yield break;
                Mesh mesh = r.sharedMesh;
                if (!Reader.Has(mesh))
                {
                    IEnumerator read = Reader.Read(r);
                    while (read.MoveNext()) yield return null;
                    yield return null;
                }
                MeshReader.Part part = Reader.Get(mesh);
                if (part == null) { Refused[id] = float.MaxValue; yield break; }
                sources.Add(part);
            }
            // Dressed differently in the meantime: again later.
            if (!who || !who.gameObject.activeInHierarchy || !Worn(who).SequenceEqual(parts)) yield break;
            for (int i = 0; i < parts.Count; i++)
                if (parts[i].sharedMesh != sources[i].Source) yield break;

            SkinnedMeshRenderer like = parts[0];
            var person = new Person { Id = id, Root = who, Material = like.sharedMaterial };
            person.Parts.AddRange(parts);
            person.Meshes.AddRange(sources.Select(s => s.Source));
            Transform[] bones;
            person.Mesh = Build(parts, sources, out bones);
            Transform hips = bones.FirstOrDefault(b => b.name == "Hips") ?? like.rootBone;
            if (!hips)
            {
                UnityEngine.Object.Destroy(person.Mesh);
                Refused[id] = float.MaxValue;
                yield break;
            }

            var holder = new GameObject(MergedName) { layer = like.gameObject.layer };
            holder.transform.SetParent(who.transform, false);
            SkinnedMeshRenderer whole = person.Whole = holder.AddComponent<SkinnedMeshRenderer>();
            whole.sharedMesh = person.Mesh;
            whole.bones = bones;
            whole.rootBone = hips;
            whole.sharedMaterial = person.Material;
            whole.quality = like.quality;
            whole.shadowCastingMode = like.shadowCastingMode;
            whole.receiveShadows = like.receiveShadows;
            whole.lightProbeUsage = like.lightProbeUsage;
            whole.reflectionProbeUsage = like.reflectionProbeUsage;
            whole.probeAnchor = like.probeAnchor;
            whole.motionVectorGenerationMode = like.motionVectorGenerationMode;
            whole.skinnedMotionVectors = like.skinnedMotionVectors;
            whole.allowOcclusionWhenDynamic = like.allowOcclusionWhenDynamic;
            whole.updateWhenOffscreen = false;
            // Room for any pose, arms over the head or lying in a bunk.
            whole.localBounds = new Bounds(Vector3.zero, Vector3.one * (2.8f / Mathf.Max(0.0001f, Largest(hips.lossyScale))));

            foreach (SkinnedMeshRenderer r in parts) TinyThings.Release(r);
            person.Lod = who.gameObject.AddComponent<LODGroup>();
            person.Lod.localReferencePoint = who.transform.InverseTransformPoint(hips.position);
            person.Lod.size = 1.8f / Mathf.Max(0.0001f, Largest(who.transform.lossyScale));
            SetLevels(person);
            Switch(person, false);
            Known[id] = person;
            All.Add(person);

            Transform figure = Figure(who.transform);
            person.Stores = figure;
            if (figure) person.Still = new StillCrew.Copy { Figure = figure, At = figure.localPosition };
            if (!person.Stores || !Plugin.StoreClothes.Value)
            {
                person.Settled = true;
                yield break;
            }
            yield return null;
            if (!Kept(person)) yield break;
            foreach (SkinnedMeshRenderer r in who.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                Transform t = r.transform;
                if (!r.gameObject.activeSelf && t.childCount == 0 && t.parent && t.parent != who.transform && r != whole)
                    person.Spares.Add(new Spare { Piece = t, Rack = t.parent, Place = t.GetSiblingIndex() });
            }
            if (!_store)
            {
                _store = new GameObject("SP spare clothes").transform;
                _store.gameObject.SetActive(false);
            }
            while (person.Stored < person.Spares.Count)
            {
                yield return null;
                if (!Kept(person) || !_store) yield break;
                for (int end = Mathf.Min(person.Stored + StoredAtOnce, person.Spares.Count); person.Stored < end; person.Stored++)
                {
                    Transform t = person.Spares[person.Stored].Piece;
                    if (t) t.SetParent(_store, false);
                }
            }
            person.Settled = true;
        }

        // Virtual Crew's own. Nobody copies those; the people of the land are copied by several mods, which want them whole.
        private static Transform Figure(Transform t)
        {
            for (; t; t = t.parent)
                if (t.name.StartsWith("VC_VisualCrew_", StringComparison.Ordinal)) return t;
            return null;
        }

        // The player's own, from Player Model. Tamarack dresses it in coats and hats, which it shows only while the renderer
        // of the head is on; merged, they were gone. It is only one person, so it stays in parts.
        private static bool OwnBody(Transform t) => t.root.name == "LocalPlayerBodyRoot";

        private static bool Kept(Person p)
        {
            Person known;
            return p.Root && Known.TryGetValue(p.Id, out known) && known == p;
        }

        // Each piece goes back to its own place: Player Model picks clothes by their number. Those of one rack were noted down
        // in order, so what comes before a piece is there again when its turn comes.
        private static void Unpack(Person p)
        {
            for (int i = 0; i < p.Stored; i++)
            {
                Spare s = p.Spares[i];
                if (!s.Piece) continue;
                if (s.Rack)
                {
                    s.Piece.SetParent(s.Rack, false);
                    s.Piece.SetSiblingIndex(s.Place);
                }
                else UnityEngine.Object.Destroy(s.Piece.gameObject);
            }
            p.Stored = 0;
            p.Spares.Clear();
        }

        private static void SetLevels(Person p)
        {
            p.Height = _height;
            float size = p.Lod.size;
            Vector3 centre = p.Lod.localReferencePoint;
            p.Lod.SetLODs(new[]
            {
                new LOD(Never, p.Parts.Where(r => r).Cast<Renderer>().ToArray()),
                new LOD(_height, p.Still != null && p.Still.Shown ? new Renderer[] { p.Whole, p.Still.Shown } : new Renderer[] { p.Whole }),
            });
            p.Lod.size = size;
            p.Lod.localReferencePoint = centre;
        }

        // What a person has on: the plain parts of one material. Anything odd is left as it is.
        private static List<SkinnedMeshRenderer> Worn(CharacterCustomizer who)
        {
            who.GetComponentsInChildren(false, Found);
            List<SkinnedMeshRenderer> plain = Found.Where(r => r.sharedMesh && r.enabled && !IsMerged(r) && !r.HasPropertyBlock()
                && r.sharedMaterial && r.sharedMaterials.Length == 1 && r.sharedMesh.subMeshCount == 1 && r.sharedMesh.blendShapeCount == 0
                && !r.GetComponent<Cloth>() && !r.GetComponent<GoPointerButton>()).ToList();
            if (plain.Count == 0) return plain;
            Material common = plain.GroupBy(r => r.sharedMaterial).OrderByDescending(g => g.Count()).First().Key;
            int layer = plain[0].gameObject.layer;
            return plain.Where(r => r.sharedMaterial == common && r.gameObject.layer == layer).ToList();
        }

        private static bool Changed(Person p)
        {
            if (!p.Root.gameObject.activeInHierarchy) return false;
            int worn = 0;
            p.Root.GetComponentsInChildren(false, Found);
            foreach (SkinnedMeshRenderer r in Found)
                if (r != p.Whole && r.sharedMaterial == p.Material && r.sharedMesh && !r.HasPropertyBlock()) worn++;
            if (worn != p.Parts.Count) return true;
            for (int i = 0; i < p.Parts.Count; i++)
            {
                SkinnedMeshRenderer r = p.Parts[i];
                if (!r || !r.gameObject.activeInHierarchy || r.enabled || r.sharedMesh != p.Meshes[i] || r.sharedMaterial != p.Material || r.HasPropertyBlock())
                    return true;
            }
            // Somebody put on a piece that is not there.
            for (int i = 0; i < LookedAtOnce && p.Stored > 0; i++)
            {
                p.Look = (p.Look + 1) % p.Stored;
                Transform t = p.Spares[p.Look].Piece;
                if (!t || t.gameObject.activeSelf) return true;
            }
            if (p.Stores && p.Settled && p.Stored > 0 != Plugin.StoreClothes.Value) return true;
            int layer = p.Parts[0].gameObject.layer;
            if (p.Whole.gameObject.layer != layer) p.Whole.gameObject.layer = layer;
            SetShadow(p);
            return false;
        }

        private static void SetShadow(Person p)
        {
            ShadowCastingMode mode = p.Below ? ShadowCastingMode.Off : p.Parts[0].shadowCastingMode;
            if (p.Whole.shadowCastingMode != mode) p.Whole.shadowCastingMode = mode;
            if (p.Still != null) StillCrew.Match(p.Still, p.Whole);
        }

        // Whatever a ray meets by default, less the capsule around the ship's hull (layer 13), which people are inside of.
        private const int CoverMask = Physics.DefaultRaycastLayers & ~(1 << 13);
        private const float CoverHeight = 12f;
        private static readonly RaycastHit[] Hits = new RaycastHit[8];
        private static int _shade;

        // One person at a time: a shadow that is a second late below deck is not missed.
        private static void Shade()
        {
            if (++_shade >= All.Count) _shade = 0;
            Person p = All[_shade];
            Camera camera = Camera.main;
            if (!p.Root || !p.Whole || p.Parts.Count == 0 || !p.Parts[0] || !camera) return;
            bool below = false;
            if (Plugin.NoHiddenShadows.Value)
            {
                Transform root = p.Root.transform;
                Vector3 up = root.up, middle = root.position + up, eye = camera.transform.position;
                below = Blocked(middle + up * 0.8f, Vector3.up, CoverHeight, root)
                    && Hidden(eye, middle, root) && Hidden(eye, middle + up * 0.7f, root) && Hidden(eye, middle - up * 0.75f, root);
            }
            if (below == p.Below) return;
            p.Below = below;
            SetShadow(p);
        }

        private static bool Hidden(Vector3 eye, Vector3 point, Transform self)
        {
            Vector3 way = point - eye;
            float far = way.magnitude;
            return far > 1f && Blocked(eye, way / far, far - 0.4f, self);
        }

        private static bool Blocked(Vector3 from, Vector3 way, float far, Transform self)
        {
            int n = Physics.RaycastNonAlloc(from, way, Hits, far, CoverMask, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                Collider c = Hits[i].collider;
                if (c && !c.transform.IsChildOf(self)) return true;
            }
            return false;
        }

        // The parts are drawn again at once.
        private static void Undo(Person p)
        {
            if (p.Lod) UnityEngine.Object.DestroyImmediate(p.Lod);
            if (p.Still != null) StillCrew.Drop(p.Still);
            if (p.Whole) UnityEngine.Object.DestroyImmediate(p.Whole.gameObject);
            Unpack(p);
            Switch(p, true);
            Refused[p.Id] = Time.unscaledTime + 1f;
            if (p.Root) Again.Add(p.Root);
            Forget(p);
        }

        private static void Forget(Person p)
        {
            All.Remove(p);
            Known.Remove(p.Id);
            if (p.Still != null) StillCrew.Drop(p.Still);
            Unpack(p);
            if (p.Mesh) UnityEngine.Object.Destroy(p.Mesh);
        }

        // Someone copied from a merged person has our pieces, which nobody looks after.
        private static void DropCopy(CharacterCustomizer who)
        {
            Transform whole = who.transform.Find(MergedName);
            var group = who.GetComponent<LODGroup>();
            if (group)
            {
                // A copied group may have had its odd height put right, so the mesh beside it tells as well.
                LOD[] levels = group.GetLODs();
                if (whole || levels.Length > 0 && levels[0].screenRelativeTransitionHeight > 1f)
                {
                    if (levels.Length > 0)
                        foreach (Renderer r in levels[0].renderers)
                            if (r && !IsMerged(r)) r.enabled = true;
                    UnityEngine.Object.DestroyImmediate(group);
                }
            }
            if (whole) UnityEngine.Object.DestroyImmediate(whole.gameObject);
        }

        private static Mesh Build(List<SkinnedMeshRenderer> parts, List<MeshReader.Part> sources, out Transform[] bones)
        {
            int vertices = sources.Sum(s => s.Vertices.Length), corners = sources.Sum(s => s.Triangles.Length);
            var positions = new Vector3[vertices];
            var normals = new Vector3[vertices];
            var uv = new Vector2[vertices];
            var weights = new BoneWeight[vertices];
            var triangles = new int[corners];
            Vector4[] tangents = sources.All(s => s.Tangents != null) ? new Vector4[vertices] : null;
            Color32[] colours = sources.Any(s => s.Colours != null) ? new Color32[vertices] : null;
            Vector2[] uv2 = sources.Any(s => s.Uv2 != null) ? new Vector2[vertices] : null;
            var all = new List<Transform>();
            var poses = new List<Matrix4x4>();
            int v = 0, c = 0;
            for (int p = 0; p < parts.Count; p++)
            {
                MeshReader.Part s = sources[p];
                // Parts share bones; the same bone bound another way counts as another.
                Transform[] own = parts[p].bones;
                var map = new int[s.Bindposes.Length];
                for (int b = 0; b < map.Length; b++)
                {
                    int at = -1;
                    for (int i = 0; i < all.Count && at < 0; i++)
                        if (all[i] == own[b] && Alike(poses[i], s.Bindposes[b])) at = i;
                    if (at < 0)
                    {
                        at = all.Count;
                        all.Add(own[b]);
                        poses.Add(s.Bindposes[b]);
                    }
                    map[b] = at;
                }
                int n = s.Vertices.Length;
                Array.Copy(s.Vertices, 0, positions, v, n);
                Array.Copy(s.Normals, 0, normals, v, n);
                Array.Copy(s.Uv, 0, uv, v, n);
                if (tangents != null) Array.Copy(s.Tangents, 0, tangents, v, n);
                if (uv2 != null && s.Uv2 != null) Array.Copy(s.Uv2, 0, uv2, v, n);
                for (int i = 0; i < n; i++)
                {
                    if (colours != null) colours[v + i] = s.Colours != null ? s.Colours[i] : new Color32(255, 255, 255, 255);
                    BoneWeight w = s.Weights[i];
                    w.boneIndex0 = map[w.boneIndex0];
                    w.boneIndex1 = map[w.boneIndex1];
                    w.boneIndex2 = map[w.boneIndex2];
                    w.boneIndex3 = map[w.boneIndex3];
                    weights[v + i] = w;
                }
                for (int i = 0; i < s.Triangles.Length; i++) triangles[c + i] = s.Triangles[i] + v;
                v += n;
                c += s.Triangles.Length;
            }
            var mesh = new Mesh { name = MergedName };
            if (vertices > 65535) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.vertices = positions;
            mesh.normals = normals;
            if (tangents != null) mesh.tangents = tangents;
            mesh.uv = uv;
            if (uv2 != null) mesh.uv2 = uv2;
            if (colours != null) mesh.colors32 = colours;
            mesh.boneWeights = weights;
            mesh.bindposes = poses.ToArray();
            mesh.triangles = triangles;
            mesh.UploadMeshData(true);
            bones = all.ToArray();
            return mesh;
        }

        private static bool Alike(Matrix4x4 a, Matrix4x4 b)
        {
            for (int i = 0; i < 16; i++)
                if (Mathf.Abs(a[i] - b[i]) > (i >= 12 ? 0.01f : 0.0005f)) return false;
            return true;
        }

        private static float Largest(Vector3 v) => Mathf.Max(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z));
    }
}
