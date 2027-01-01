using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.XR;

namespace SailwindPerformance
{
    /// <summary>
    /// Unity leaves out what is outside the view, but not what is behind a house or below a deck; for that it wants a map
    /// made in its editor, which a world that shifts and sails about cannot have. The game makes a picture of how far off
    /// everything on screen is, for the sea. This takes a small copy of it every few frames, finds out on another thread
    /// what lies wholly behind what is seen, and has Unity skip that. Whatever may throw a shadow into view stays.
    /// It is done through LOD groups: a renderer switched off would look to other scripts as if the thing were not there.
    /// </summary>
    internal static class Hidden
    {
        private sealed class Thing
        {
            internal int Id;
            internal Transform At;
            internal Renderer[] Parts;
            internal SkinnedMeshRenderer Skin;
            internal Mesh Mesh;
            internal LODGroup Group;
            internal int Root = -1;
            internal bool Active, Moving, Off, WasOff, Hopeless;
            internal int Steady;              // refreshed without having moved
            internal int Clear;               // pictures in a row it was hidden in
            internal Vector3 From;            // where the eye was when it was last found hidden
            internal float When;
        }

        /// <summary>A box as seen from the root of the tree it is in, so that a ship or the shifting world can move under it.</summary>
        private struct Box { internal Vector3 Centre, X, Y, Z; internal int Root; internal bool Active, NoShadow; }
        private struct Lamp { internal Vector3 At; internal float Range; internal bool Seen; }

        private const byte InSight = 0, Behind = 1, Outside = 2;
        // Every sample of the copy stands for 4 by 4 pixels and is taken at another of them each time, so that this many
        // pictures in a row have looked at every pixel.
        private const int Step = 4, Pictures = Step * Step;
        private const float Reach = 700f, ShadowReach = 520f;
        private const int WalkedAtOnce = 40, WalkedLater = 10, LookedAtOnce = 60;
        private const int HiddenAtOnce = 40, MadeAtOnce = 3;
        private const float Rest = 15f;
        // At sea there is hardly anything to hide. With fewer than this to gain, nothing is, and it is looked for seldom.
        private const int Enough = 60, TooFew = 30;
        private const float Seldom = 0.25f;
        private static bool _worthIt;

        private enum Stage { Idle, Wanted, Taking, Reading, Working, Done }

        private static readonly List<Thing> Things = new List<Thing>();
        private static Box[] _boxes = new Box[4096];
        private static byte[] _found = new byte[4096];
        private static readonly Dictionary<int, Thing> ByRenderer = new Dictionary<int, Thing>();
        private static readonly HashSet<LODGroup> Held = new HashSet<LODGroup>();
        private static readonly List<Light> Lights = new List<Light>();
        private static readonly HashSet<int> LightsKnown = new HashSet<int>();
        private static readonly Dictionary<Transform, int> RootOf = new Dictionary<Transform, int>();
        private static readonly List<Transform> Roots = new List<Transform>();
        private static Vector3[] _rootAt = new Vector3[256];
        private static Quaternion[] _rootTurn = new Quaternion[256];

        private static readonly Stack<Transform> Walk = new Stack<Transform>();
        private static readonly List<GameObject> SceneRoots = new List<GameObject>();
        private static float _nextWalk;
        private static int _walks, _scenes, _look;

        private static volatile Stage _stage;
        private static int _job;
        private static bool _hooked, _broken;
        private static Camera _camera;
        private static CommandBuffer _copy;
        private static RenderTexture _small;
        private static float[] _depth;
        private static int _wide, _high, _turn;
        private static float _pausedUntil;
        private static Camera[] _cameras = new Camera[8];

        // How fast the eye goes, by itself and aboard the ship it is on (m/s).
        private static Vector3 _lastEye, _lastAboard;
        private static Transform _lastShip;
        private static float _speed, _speedAboard;

        // For the other thread, set when the picture is taken.
        private static Matrix4x4 _view;
        private static Vector3 _eye, _forward, _right, _up, _sun;
        private static float _near, _far, _slopeX, _slopeY, _sea, _slip, _slipAboard, _shadowReach;
        private static bool _day, _aboard;
        private static int _count, _shiftX, _shiftY;
        private static Lamp[] _lamps = new Lamp[64];
        private static int _lampCount;
        private static Exception _failure;

        // ---- For tests.
        internal static int OffCount { get; private set; }
        internal static int Known => Things.Count;
        internal static int Taken { get; private set; }
        internal static int AllShown { get; private set; }
        internal static double WorkMs { get; private set; }
        internal static double Cycle { get; private set; }
        internal static int KeptBySun, KeptByLamps, FoundBehind;
        private static float _takenAt, _started;

        /// <summary>Whether a group is switched on because its thing is hidden, and must be left alone.</summary>
        internal static bool Holds(LODGroup group) => Held.Count > 0 && Held.Contains(group) || ItemParts.Holds(group);

        /// <summary>Shows a thing again and leaves its group to <see cref="ItemParts"/>.</summary>
        internal static void LetGo(Renderer r)
        {
            Thing t;
            if (ByRenderer.TryGetValue(r.GetInstanceID(), out t) && t.Off) Show(t);
        }

        internal static void Update()
        {
            if (_stage == Stage.Done) Apply();
            if (!Plugin.SkipHidden.Value || _broken || !GameState.playing || GameState.currentlyLoading)
            {
                if (Things.Count > 0) Clear();
                return;
            }
            _camera = Camera.main;
            if (!Possible())
            {
                if (OffCount > 0) ShowAll();
                return;
            }
            Hook();
            Follow();
            // A camera that was changed for another, or a picture that never came.
            if ((_stage == Stage.Wanted || _stage == Stage.Taking || _stage == Stage.Reading) && Time.unscaledTime - _started > 2f)
            {
                _job++;
                if (_copy != null) _camera.RemoveCommandBuffer(CameraEvent.AfterForwardOpaque, _copy);
                _stage = Stage.Idle;
            }
            if (_stage == Stage.Working || _stage == Stage.Taking) return;   // the other thread is reading the boxes
            WalkOn();
            LookRound();
            if (_stage == Stage.Idle && Things.Count > 0 && (_worthIt || Time.unscaledTime - _started > Seldom))
            {
                _stage = Stage.Wanted;
                _started = Time.unscaledTime;
            }
        }

        private static bool Possible()
        {
            if (!_camera || Time.unscaledTime < _pausedUntil || GameState.currentShipyard || XRSettings.enabled
                || (_camera.depthTextureMode & DepthTextureMode.Depth) == 0 || _camera.orthographic || _camera.targetTexture) return false;
            // A spyglass sees round other corners.
            if (_cameras.Length < Camera.allCamerasCount) _cameras = new Camera[Camera.allCamerasCount];
            for (int i = Camera.GetAllCameras(_cameras) - 1; i >= 0; i--)
                if (_cameras[i] != _camera && (_cameras[i].cullingMask & 1) != 0) return false;
            return true;
        }

        private static void Hook()
        {
            if (_hooked) return;
            _hooked = true;
            Camera.onPreCull += BeforeCamera;
            Camera.onPostRender += AfterCamera;
        }

        internal static void Clear()
        {
            if (_hooked)
            {
                Camera.onPreCull -= BeforeCamera;
                Camera.onPostRender -= AfterCamera;
                _hooked = false;
            }
            ShowAll();
            _job++;   // whatever is still on its way is too late
            for (int i = 0; _stage == Stage.Working && i < 200; i++) Thread.Sleep(1);
            if (_copy != null && _camera) _camera.RemoveCommandBuffer(CameraEvent.AfterForwardOpaque, _copy);
            _stage = Stage.Idle;
            Things.Clear();
            ByRenderer.Clear();
            Lights.Clear();
            LightsKnown.Clear();
            Roots.Clear();
            RootOf.Clear();
            Walk.Clear();
            _nextWalk = 0f;
            _walks = 0;
            _worthIt = false;
        }

        // ---- Hiding and showing.

        private static void ShowAll()
        {
            if (OffCount == 0) return;
            AllShown++;
            foreach (Thing t in Things)
            {
                if (t.Off) Show(t);
                t.Clear = 0;
            }
        }

        private static void Show(Thing t)
        {
            t.Off = false;
            t.Clear = 0;
            OffCount--;
            if (!ReferenceEquals(t.Group, null)) Held.Remove(t.Group);
            if (!t.Group) return;
            t.Group.ForceLOD(-1);
            if (t.WasOff) t.Group.enabled = false;
        }

        private static bool Hide(Thing t, ref int made)
        {
            // Destroyed since it was last looked at; the next look round takes it off the list.
            foreach (Renderer r in t.Parts)
                if (!r) return false;
            if (t.Group && ItemParts.Holds(t.Group)) return false;
            if (!t.Group)
            {
                if (made >= MadeAtOnce) return false;
                t.Group = GroupOf(t, ref made);
                if (!t.Group)
                {
                    t.Hopeless = true;
                    return false;
                }
            }
            if (ItemParts.Holds(t.Group)) return false;
            t.WasOff = !t.Group.enabled;
            if (t.WasOff) t.Group.enabled = true;
            t.Group.ForceLOD(t.Group.lodCount);
            Held.Add(t.Group);
            t.Off = true;
            OffCount++;
            return true;
        }

        private static LODGroup GroupOf(Thing t, ref int made)
        {
            Renderer r = t.Parts[0];
            foreach (LODGroup g in r.GetComponentsInParent<LODGroup>(true))
                foreach (LOD level in g.GetLODs())
                    if (level.renderers != null && Array.IndexOf(level.renderers, r) >= 0)
                        return OnlyOf(t, g) ? g : null;
            // An item gets its group from the game, which fails if there is one already.
            if (r.GetComponent<LODGroup>() || r.GetComponent<ShipItem>()) return null;
            made++;
            return TinyThings.Make(r);
        }

        // A group found late may hold more than the one thing looked at.
        private static bool OnlyOf(Thing t, LODGroup g)
        {
            foreach (LOD level in g.GetLODs())
                foreach (Renderer r in level.renderers ?? new Renderer[0])
                    if (r && r.enabled && Array.IndexOf(t.Parts, r) < 0) return false;
            return true;
        }

        // ---- What there is, walked through a few objects a frame.

        private static void WalkOn()
        {
            if (_scenes != SceneManager.sceneCount)
            {
                _scenes = SceneManager.sceneCount;
                _walks = 0;
                Walk.Clear();
                _nextWalk = Mathf.Min(_nextWalk, Time.unscaledTime + 1f);
            }
            if (Walk.Count == 0)
            {
                if (Time.unscaledTime < _nextWalk) return;
                Transform world = FloatingOriginManager.instance ? FloatingOriginManager.instance.transform : null;
                for (int i = 0; i < SceneManager.sceneCount; i++)
                {
                    Scene scene = SceneManager.GetSceneAt(i);
                    if (!scene.isLoaded) continue;
                    scene.GetRootGameObjects(SceneRoots);
                    bool ocean = world && scene == world.gameObject.scene || scene == SceneManager.GetActiveScene();
                    foreach (GameObject root in SceneRoots)
                        if (!ocean || root.name.StartsWith("HammockRope", StringComparison.Ordinal)) Walk.Push(root.transform);
                }
                if (world) Walk.Push(world);
                foreach (Transform ship in FreeShips.Ships)
                    if (ship) Walk.Push(ship);
            }
            for (int i = _walks < 2 ? WalkedAtOnce : WalkedLater; i > 0 && Walk.Count > 0; i--)
            {
                Visit(Walk.Pop());
                if (Walk.Count > 0) continue;
                _nextWalk = Time.unscaledTime + Rest;
                _walks++;
            }
        }

        private static void Visit(Transform t)
        {
            if (!t || !t.gameObject.activeInHierarchy) return;
            for (int i = t.childCount - 1; i >= 0; i--) Walk.Push(t.GetChild(i));

            var light = t.GetComponent<Light>();
            if (light && light.type != LightType.Directional && LightsKnown.Add(light.GetInstanceID())) Lights.Add(light);

            var group = t.GetComponent<LODGroup>();
            if (group)
            {
                AddGroup(group);
                return;
            }
            var renderer = t.GetComponent<Renderer>();
            if (Fit(renderer) && !ByRenderer.ContainsKey(renderer.GetInstanceID())) Add(null, new[] { renderer });
        }

        // Cloth is left alone: the game sets a sail back to its first shape whenever it goes out of sight.
        private static bool Fit(Renderer r) => r && (r is MeshRenderer || r is SkinnedMeshRenderer) && !r.GetComponent<Cloth>();

        private static readonly List<Renderer> Members = new List<Renderer>();

        private static void AddGroup(LODGroup group)
        {
            Members.Clear();
            Thing known = null;
            foreach (LOD level in group.GetLODs())
            {
                if (level.renderers == null) continue;
                foreach (Renderer r in level.renderers)
                {
                    if (!r) continue;
                    if (!Fit(r)) return;
                    Members.Add(r);
                    Thing t;
                    if (known == null && ByRenderer.TryGetValue(r.GetInstanceID(), out t)) known = t;
                }
            }
            if (Members.Count == 0) return;
            if (known == null)
            {
                Add(group, Members.ToArray());
                return;
            }
            if (known.Group == group && Same(known.Parts, Members)) return;
            if (known.Off) Show(known);
            Set(known, group, Members.ToArray());
        }

        private static bool Same(Renderer[] parts, List<Renderer> now)
        {
            if (parts.Length != now.Count) return false;
            for (int i = 0; i < parts.Length; i++)
                if (parts[i] != now[i]) return false;
            return true;
        }

        private static void Add(LODGroup group, Renderer[] parts)
        {
            var t = new Thing { Id = Things.Count };
            Things.Add(t);
            if (Things.Count > _boxes.Length)
            {
                Array.Resize(ref _boxes, _boxes.Length * 2);
                Array.Resize(ref _found, _boxes.Length);
            }
            Set(t, group, parts);
        }

        private static void Set(Thing t, LODGroup group, Renderer[] parts)
        {
            t.Group = group;
            t.Parts = parts;
            t.At = parts[0].transform;
            t.Skin = parts.Length == 1 ? parts[0] as SkinnedMeshRenderer : null;
            t.Mesh = null;
            t.Clear = 0;
            t.Hopeless = false;
            foreach (Renderer r in parts) ByRenderer[r.GetInstanceID()] = t;
            Measure(t);
        }

        private static void Remove(int i)
        {
            Thing t = Things[i], last = Things[Things.Count - 1];
            if (t.Off) Show(t);
            foreach (Renderer r in t.Parts)
                if (!ReferenceEquals(r, null))
                {
                    Thing own;
                    int id = r.GetInstanceID();
                    if (ByRenderer.TryGetValue(id, out own) && own == t) ByRenderer.Remove(id);
                }
            Things[i] = last;
            last.Id = i;
            _boxes[i] = _boxes[Things.Count - 1];
            Things.RemoveAt(Things.Count - 1);
        }

        private static void LookRound()
        {
            for (int i = Mathf.Min(Mathf.Clamp(Mathf.CeilToInt(Time.unscaledDeltaTime * (_worthIt ? 3000f : 800f)), 1, LookedAtOnce), Things.Count); i > 0 && Things.Count > 0; i--)
            {
                if (_look >= Things.Count) _look = 0;
                Thing t = Things[_look];
                bool gone = !t.At;
                foreach (Renderer r in t.Parts) gone |= !r;
                if (gone)
                {
                    Remove(_look);
                    continue;
                }
                Measure(t);
                _look++;
            }
        }

        // Where a thing is now, and whether it is worth a look.
        private static void Measure(Thing t)
        {
            if (t.Off && !t.Group) Show(t);   // its group is gone, so it is drawn
            int layers = _camera ? _camera.cullingMask : -1;
            Renderer one = null;
            int on = 0;
            bool shadow = false;
            if (t.At.gameObject.activeInHierarchy)
                foreach (Renderer r in t.Parts)
                {
                    if (!r || !r.enabled || (layers & (1 << r.gameObject.layer)) == 0) continue;
                    one = r;
                    on++;
                    shadow |= r.shadowCastingMode != ShadowCastingMode.Off;
                }
            Vector3 centre = default(Vector3), x = default(Vector3), y = default(Vector3), z = default(Vector3);
            if (on == 1)
            {
                var skin = one as SkinnedMeshRenderer;
                Bounds own;
                Transform at = one.transform;
                bool plain = false;
                if (skin)
                {
                    own = skin.localBounds;
                    if (skin.rootBone) at = skin.rootBone;
                    plain = true;
                }
                else
                {
                    if (!t.Mesh && !one.isPartOfStaticBatch)
                    {
                        var filter = one.GetComponent<MeshFilter>();
                        t.Mesh = filter ? filter.sharedMesh : null;
                    }
                    plain = t.Mesh && !one.isPartOfStaticBatch;
                    own = plain ? t.Mesh.bounds : one.bounds;
                }
                if (plain)
                {
                    Matrix4x4 m = at.localToWorldMatrix;
                    Vector3 half = own.extents;
                    centre = m.MultiplyPoint3x4(own.center);
                    x = m.MultiplyVector(new Vector3(half.x, 0f, 0f));
                    y = m.MultiplyVector(new Vector3(0f, half.y, 0f));
                    z = m.MultiplyVector(new Vector3(0f, 0f, half.z));
                }
                else Upright(own, out centre, out x, out y, out z);
            }
            else if (on > 1)
            {
                Bounds all = one.bounds;
                foreach (Renderer r in t.Parts)
                    if (r && r.enabled) all.Encapsulate(r.bounds);
                Upright(all, out centre, out x, out y, out z);
            }
            bool active = on > 0 && (centre - _lastEye).sqrMagnitude < Reach * Reach;
            if (!active)
            {
                _boxes[t.Id].Active = false;
                t.Active = t.Moving = false;
                if (t.Off) Show(t);
                return;
            }
            Transform root = t.At.root;
            int place;
            bool fresh = false;
            if (!RootOf.TryGetValue(root, out place))
            {
                place = Roots.Count;
                Roots.Add(root);
                RootOf[root] = place;
                fresh = true;
                if (place >= _rootAt.Length)
                {
                    Array.Resize(ref _rootAt, _rootAt.Length * 2);
                    Array.Resize(ref _rootTurn, _rootAt.Length);
                }
            }
            if (fresh)
            {
                // A picture may be on its way already.
                _rootAt[place] = root.position;
                _rootTurn[place] = root.rotation;
            }
            Quaternion back = Quaternion.Inverse(root.rotation);
            var box = new Box { Active = true, NoShadow = !shadow, Root = place, Centre = back * (centre - root.position), X = back * x, Y = back * y, Z = back * z };
            Box before = _boxes[t.Id];
            bool moved = !t.Active || before.Root != place || (box.Centre - before.Centre).sqrMagnitude > 0.0001f || (box.X - before.X).sqrMagnitude > 0.0001f
                || (box.Y - before.Y).sqrMagnitude > 0.0001f || (box.Z - before.Z).sqrMagnitude > 0.0001f;
            t.Steady = moved ? 0 : t.Steady + 1;
            t.Moving = t.Active && t.Steady < 20;
            t.Active = true;
            _boxes[t.Id] = box;
        }

        private static void Upright(Bounds b, out Vector3 centre, out Vector3 x, out Vector3 y, out Vector3 z)
        {
            centre = b.center;
            x = new Vector3(b.extents.x, 0f, 0f);
            y = new Vector3(0f, b.extents.y, 0f);
            z = new Vector3(0f, 0f, b.extents.z);
        }

        // ---- The picture.

        private static void Follow()
        {
            Vector3 eye = _camera.transform.position;
            Transform ship = GameState.currentBoat;
            float time = Mathf.Max(0.001f, Time.unscaledDeltaTime);
            Vector3 aboard = ship ? ship.InverseTransformPoint(eye) : eye;
            float gone = (eye - _lastEye).magnitude, goneAboard = ship && ship == _lastShip ? (aboard - _lastAboard).magnitude : gone;
            // Carried off elsewhere: nothing found out before holds there.
            if (goneAboard > 1.5f) ShowAll();
            float keep = Mathf.Exp(-time * 6f);
            _speed = Mathf.Min(20f, Mathf.Max(gone / time, _speed * keep));
            _speedAboard = Mathf.Min(20f, Mathf.Max(goneAboard / time, _speedAboard * keep));
            _lastEye = eye;
            _lastAboard = aboard;
            _lastShip = ship;
        }

        private static void BeforeCamera(Camera camera)
        {
            if (camera != _camera)
            {
                // Somebody takes a picture of the world from elsewhere, and is to have all of it.
                if (OffCount > 0 && (camera.cullingMask & 1) != 0)
                {
                    ShowAll();
                    _pausedUntil = Time.unscaledTime + 1f;
                }
                return;
            }
            if (_stage != Stage.Wanted) return;
            try { Take(camera); }
            catch (Exception e) { Fail(e); }
        }

        private static void Take(Camera camera)
        {
            int wide = Mathf.Max(16, camera.pixelWidth / Step), high = Mathf.Max(16, camera.pixelHeight / Step);
            if (!_small || _small.width != wide || _small.height != high)
            {
                if (_small) _small.Release();
                _small = new RenderTexture(wide, high, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear) { filterMode = FilterMode.Point, hideFlags = HideFlags.HideAndDontSave };
                _small.Create();
            }
            if (_copy == null) _copy = new CommandBuffer { name = "SP depth copy" };
            // Every fifth of sixteen, so that neighbours do not follow each other.
            int turn = _turn++ * 5 % Pictures;
            _shiftX = turn % Step;
            _shiftY = turn / Step;
            _copy.Clear();
            _copy.Blit(BuiltinRenderTextureType.Depth, _small, Vector2.one,
                new Vector2((_shiftX + 0.5f - Step * 0.5f) / camera.pixelWidth, (_shiftY + 0.5f - Step * 0.5f) / camera.pixelHeight));
            camera.AddCommandBuffer(CameraEvent.AfterForwardOpaque, _copy);

            for (int i = 0; i < Roots.Count; i++)
            {
                Transform root = Roots[i];
                if (!root) continue;
                _rootAt[i] = root.position;
                _rootTurn[i] = root.rotation;
            }
            _count = Things.Count;
            for (int i = 0; i < _count; i++)
                if (Things[i].Moving && Things[i].At) Measure(Things[i]);
            // Those destroyed are taken off the list elsewhere, and never hidden; this spares the work on them.
            for (int i = _turn % Pictures; i < _count; i += Pictures)
                if (!Things[i].At) _boxes[i].Active = false;

            Transform own = camera.transform;
            _eye = own.position;
            _forward = own.forward;
            _right = own.right;
            _up = own.up;
            _view = camera.projectionMatrix * camera.worldToCameraMatrix;
            _near = camera.nearClipPlane;
            _far = camera.farClipPlane;
            _slopeY = Mathf.Tan(camera.fieldOfView * 0.5f * Mathf.Deg2Rad);
            _slopeX = _slopeY * camera.aspect;
            // How far the eye may get before the next picture has been worked through.
            float ahead = Mathf.Clamp((float)Cycle * 0.001f * 2f, 0.08f, 0.3f);
            _slip = _speed * ahead + 0.02f;
            _slipAboard = _speedAboard * ahead + 0.02f;
            _aboard = GameState.currentBoat;
            Crest.OceanRenderer ocean = Crest.OceanRenderer.Instance;
            _sea = ocean ? ocean.SeaLevel : 0f;

            Light sun = Sun.sun ? Sun.sun.GetComponent<Light>() : null;
            if (!sun) sun = RenderSettings.sun;
            _day = !sun || sun.isActiveAndEnabled && sun.shadows != LightShadows.None && sun.intensity > 0.001f;
            _sun = sun ? sun.transform.forward : Vector3.down;
            _shadowReach = Mathf.Min(ShadowReach, QualitySettings.shadowDistance + 5f);
            _lampCount = 0;
            for (int i = Lights.Count - 1; i >= 0; i--)
            {
                Light l = Lights[i];
                if (!l)
                {
                    if (!ReferenceEquals(l, null)) LightsKnown.Remove(l.GetInstanceID());
                    Lights[i] = Lights[Lights.Count - 1];
                    Lights.RemoveAt(Lights.Count - 1);
                    continue;
                }
                if (!l.isActiveAndEnabled || l.shadows == LightShadows.None || l.intensity < 0.001f) continue;
                Vector3 at = l.transform.position;
                float range = l.range;
                if ((at - _eye).magnitude > Reach + range) continue;
                if (_lampCount == _lamps.Length) Array.Resize(ref _lamps, _lamps.Length * 2);
                _lamps[_lampCount++] = new Lamp { At = at, Range = range };
            }
            _takenAt = Time.unscaledTime;
            _wide = wide;
            _high = high;
            _stage = Stage.Taking;
        }

        private static void AfterCamera(Camera camera)
        {
            if (_stage != Stage.Taking || camera != _camera) return;
            try
            {
                camera.RemoveCommandBuffer(CameraEvent.AfterForwardOpaque, _copy);
                _stage = Stage.Reading;
                int job = _job;
                // In its own format: naming one, even the same, has Unity log an error for every picture.
                AsyncGPUReadback.Request(_small, 0, r => Arrived(r, job));
            }
            catch (Exception e) { Fail(e); }
        }

        private static void Arrived(AsyncGPUReadbackRequest request, int job)
        {
            if (job != _job || _stage != Stage.Reading) return;
            try
            {
                NativeArray<float> data = request.hasError ? default(NativeArray<float>) : request.GetData<float>();
                if (request.hasError || data.Length != _wide * _high)
                {
                    _stage = Stage.Idle;
                    return;
                }
                if (_depth == null || _depth.Length != data.Length) _depth = new float[data.Length];
                data.CopyTo(_depth);
                _stage = Stage.Working;
                ThreadPool.QueueUserWorkItem(Work);
            }
            catch (Exception e) { Fail(e); }
        }

        private static void Fail(Exception e)
        {
            _broken = true;
            _stage = Stage.Idle;
            Plugin.Log.LogError("Skip what is hidden: given up. " + e);
        }

        private static void Apply()
        {
            _stage = Stage.Idle;
            if (_failure != null)
            {
                Fail(_failure);
                _failure = null;
                return;
            }
            Taken++;
            Cycle += ((Time.unscaledTime - _takenAt) * 1000.0 - Cycle) * 0.1;
            _worthIt = FoundBehind - KeptBySun - KeptByLamps >= (_worthIt ? TooFew : Enough);
            if (!_worthIt)
            {
                ShowAll();
                foreach (Thing t in Things) t.Clear = 0;
                return;
            }
            int hide = HiddenAtOnce, made = 0;
            float now = Time.unscaledTime;
            for (int i = Mathf.Min(_count, Things.Count) - 1; i >= 0; i--)
            {
                Thing t = Things[i];
                if (!t.Active) continue;
                byte found = _found[i];
                if (found == Behind)
                {
                    t.From = _eye;
                    t.When = now;
                    t.Clear++;
                    if (!t.Off && !t.Hopeless && t.Clear >= Pictures && hide > 0 && Hide(t, ref made)) hide--;
                }
                else if (found == InSight)
                {
                    if (t.Off) Show(t);
                    else t.Clear = 0;
                }
                // Turning away uncovers nothing; walking does, and so may anything else in time.
                else if (t.Off)
                {
                    if ((t.From - _eye).sqrMagnitude > 0.06f || now - t.When > 5f) Show(t);
                }
                else t.Clear = 0;
            }
        }

        // ---- On the other thread. Nothing of Unity's but its arithmetic.

        private static float[][] _most, _least;
        private static int[] _w, _h;
        private static float[] _sunward;
        private const int SunCells = 1048;   // of 1 m, around the eye
        private const int Side = 12, Ways = 6 * Side * Side;
        private static Vector3[] _ways;
        private static float[] _lit = new float[0];

        private static void Work(object state)
        {
            var clock = Stopwatch.StartNew();
            try
            {
                Levels();
                Vector3 across = Vector3.Cross(_sun, Mathf.Abs(_sun.y) < 0.9f ? Vector3.up : Vector3.right).normalized, along = Vector3.Cross(_sun, across);
                if (_day) SeenBySun(across, along);
                SeenByLamps();
                int sun = 0, lamps = 0, behind = 0;
                for (int i = 0; i < _count; i++)
                {
                    if (!_boxes[i].Active) continue;
                    Box b = _boxes[i];
                    Quaternion turn = _rootTurn[b.Root];
                    Vector3 centre = _rootAt[b.Root] + turn * b.Centre, x = turn * b.X, y = turn * b.Y, z = turn * b.Z;
                    byte found = Look(centre, x, y, z);
                    if (found == Behind)
                    {
                        behind++;
                        if (!b.NoShadow)
                        {
                            if (_day && ShadowSeen(centre, x, y, z, across, along)) { found = InSight; sun++; }
                            else if (_lampCount > 0 && LampShadowSeen(centre, Mathf.Sqrt(x.sqrMagnitude + y.sqrMagnitude + z.sqrMagnitude))) { found = InSight; lamps++; }
                        }
                    }
                    _found[i] = found;
                }
                KeptBySun = sun;
                KeptByLamps = lamps;
                FoundBehind = behind;
            }
            catch (Exception e) { _failure = e; }
            WorkMs += (clock.Elapsed.TotalMilliseconds - WorkMs) * 0.1;
            _stage = Stage.Done;
        }

        // The picture in metres, and the farthest and nearest of every four, over and over.
        private static void Levels()
        {
            if (_most == null || _w[0] != _wide || _h[0] != _high)
            {
                var w = new List<int> { _wide };
                var h = new List<int> { _high };
                while (w[w.Count - 1] > 1 || h[h.Count - 1] > 1)
                {
                    w.Add((w[w.Count - 1] + 1) / 2);
                    h.Add((h[h.Count - 1] + 1) / 2);
                }
                _w = w.ToArray();
                _h = h.ToArray();
                _most = new float[_w.Length][];
                _least = new float[_w.Length][];
                for (int i = 0; i < _w.Length; i++)
                {
                    _most[i] = new float[_w[i] * _h[i]];
                    _least[i] = i == 0 ? _most[0] : new float[_w[i] * _h[i]];
                }
            }
            float[] metres = _most[0], depth = _depth;
            float both = _near * _far, span = _far - _near, near = _near;
            for (int i = 0; i < metres.Length; i++) metres[i] = both / (near + depth[i] * span);
            for (int l = 1; l < _w.Length; l++)
            {
                float[] most = _most[l], least = _least[l], below = _most[l - 1], belowLeast = _least[l - 1];
                int w = _w[l], h = _h[l], bw = _w[l - 1], bh = _h[l - 1];
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int x1 = Math.Min(x * 2 + 1, bw - 1), a = y * 2 * bw, b = Math.Min(y * 2 + 1, bh - 1) * bw;
                        float p = below[a + x * 2], q = below[a + x1], r = below[b + x * 2], s = below[b + x1];
                        if (q > p) p = q;
                        if (s > r) r = s;
                        most[y * w + x] = p > r ? p : r;
                        p = belowLeast[a + x * 2]; q = belowLeast[a + x1]; r = belowLeast[b + x * 2]; s = belowLeast[b + x1];
                        if (q < p) p = q;
                        if (s < r) r = s;
                        least[y * w + x] = p < r ? p : r;
                    }
            }
        }

        private static byte Look(Vector3 centre, Vector3 x, Vector3 y, Vector3 z)
        {
            float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue, nearest = float.MaxValue;
            int back = 0;
            for (int i = 0; i < 8; i++)
            {
                Vector3 p = centre + ((i & 1) == 0 ? x : -x) + ((i & 2) == 0 ? y : -y) + ((i & 4) == 0 ? z : -z);
                float w = _view.m30 * p.x + _view.m31 * p.y + _view.m32 * p.z + _view.m33;
                if (w < nearest) nearest = w;
                if (w < 0.3f)
                {
                    back++;
                    continue;
                }
                float sx = (_view.m00 * p.x + _view.m01 * p.y + _view.m02 * p.z + _view.m03) / w, sy = (_view.m10 * p.x + _view.m11 * p.y + _view.m12 * p.z + _view.m13) / w;
                if (sx < x0) x0 = sx;
                if (sx > x1) x1 = sx;
                if (sy < y0) y0 = sy;
                if (sy > y1) y1 = sy;
            }
            if (back == 8) return Outside;
            if (back > 0) return InSight;
            if (x1 < -1f || x0 > 1f || y1 < -1f || y0 > 1f) return Outside;
            // As samples of the picture, one more all round.
            x0 = (x0 + 1f) * 0.5f * _wide - 1.5f;
            x1 = (x1 + 1f) * 0.5f * _wide + 1.5f;
            y0 = (y0 + 1f) * 0.5f * _high - 1.5f;
            y1 = (y1 + 1f) * 0.5f * _high + 1.5f;
            nearest -= 0.03f;
            if (!Covered(x0, y0, x1, y1, nearest)) return InSight;
            // The nearer what hides it, the more a step aside uncovers.
            float cover = Math.Max(0.1f, Nearest(x0, y0, x1, y1));
            float one = _high * 0.5f / _slopeY;
            float grow = _aboard ? one * (_slipAboard / cover + _slip / Math.Max(cover, 8f)) : one * _slip * Math.Max(0f, 1f / cover - 1f / nearest);
            x0 -= grow;
            x1 += grow;
            y0 -= grow;
            y1 += grow;
            if (!Covered(x0, y0, x1, y1, nearest)) return InSight;
            // Part of it is where the picture does not reach.
            return x0 < 0f || y0 < 0f || x1 >= _wide || y1 >= _high ? Outside : Behind;
        }

        private static bool Covered(float x0, float y0, float x1, float y1, float nearest)
        {
            int a = Math.Max(0, (int)x0), b = Math.Min(_wide - 1, (int)x1), c = Math.Max(0, (int)y0), d = Math.Min(_high - 1, (int)y1);
            if (a > b || c > d) return true;
            int level = 0;
            while (level < _w.Length - 1 && ((b >> level) - (a >> level) > 1 || (d >> level) - (c >> level) > 1)) level++;
            for (int y = c >> level; y <= d >> level; y++)
                for (int x = a >> level; x <= b >> level; x++)
                    if (!Under(level, x, y, a, b, c, d, nearest)) return false;
            return true;
        }

        private static bool Under(int level, int x, int y, int a, int b, int c, int d, float nearest)
        {
            if (_most[level][y * _w[level] + x] < nearest) return true;
            if (level == 0) return false;
            level--;
            for (int v = Math.Max(y * 2, c >> level); v <= Math.Min(y * 2 + 1, d >> level); v++)
                for (int u = Math.Max(x * 2, a >> level); u <= Math.Min(x * 2 + 1, b >> level); u++)
                    if (!Under(level, u, v, a, b, c, d, nearest)) return false;
            return true;
        }

        private static float Nearest(float x0, float y0, float x1, float y1)
        {
            int a = Math.Max(0, (int)x0), b = Math.Min(_wide - 1, (int)x1), c = Math.Max(0, (int)y0), d = Math.Min(_high - 1, (int)y1);
            int level = 0;
            while (level < _w.Length - 1 && ((b >> level) - (a >> level) > 3 || (d >> level) - (c >> level) > 3)) level++;
            float least = float.MaxValue;
            for (int y = c >> level; y <= d >> level; y++)
                for (int x = a >> level; x <= b >> level; x++)
                    least = Math.Min(least, _least[level][y * _w[level] + x]);
            return least;
        }

        // How far down the sun's light the player sees something, in every line of it.
        private static void SeenBySun(Vector3 across, Vector3 along)
        {
            if (_sunward == null) _sunward = new float[SunCells * SunCells];
            float[] cells = _sunward;
            for (int i = 0; i < cells.Length; i++) cells[i] = float.MinValue;
            float fa = Vector3.Dot(_forward, across), fb = Vector3.Dot(_forward, along), fs = Vector3.Dot(_forward, _sun);
            float ra = Vector3.Dot(_right, across), rb = Vector3.Dot(_right, along), rs = Vector3.Dot(_right, _sun);
            float ua = Vector3.Dot(_up, across), ub = Vector3.Dot(_up, along), us = Vector3.Dot(_up, _sun);
            float[] metres = _most[0];
            float over = _eye.y - _sea;
            for (int y = 0; y < _high; y++)
            {
                float v = Upward(y);
                for (int x = 0; x < _wide; x++)
                {
                    float u = Sideward(x), far = metres[y * _wide + x];
                    float a = fa + ra * u + ua * v, b = fb + rb * u + ub * v, s = fs + rs * u + us * v;
                    if (far < _shadowReach) Mark(cells, a * far, b * far, s * far);
                    // The sea is not in the picture; the crests of its waves are nearer than its level.
                    float down = -(_forward.y + _right.y * u + _up.y * v);
                    if (down <= 0f || over <= 0f) continue;
                    float sea = over / down;
                    if (sea < far && sea < _shadowReach) Mark(cells, a * sea, b * sea, s * sea);
                }
            }
        }

        private static float Sideward(int x) => ((x * Step + _shiftX + 0.5f) / (_wide * Step) * 2f - 1f) * _slopeX;
        private static float Upward(int y) => ((y * Step + _shiftY + 0.5f) / (_high * Step) * 2f - 1f) * _slopeY;

        private static void Mark(float[] cells, float a, float b, float s)
        {
            int i = (int)(a + SunCells / 2), j = (int)(b + SunCells / 2);
            if ((uint)i >= SunCells || (uint)j >= SunCells) return;
            i += j * SunCells;
            if (cells[i] < s) cells[i] = s;
        }

        private static bool ShadowSeen(Vector3 centre, Vector3 x, Vector3 y, Vector3 z, Vector3 across, Vector3 along)
        {
            centre -= _eye;
            const float Room = 1f;   // waves, and what has moved since
            float a = Vector3.Dot(centre, across), b = Vector3.Dot(centre, along);
            float ha = Math.Abs(Vector3.Dot(x, across)) + Math.Abs(Vector3.Dot(y, across)) + Math.Abs(Vector3.Dot(z, across)) + Room;
            float hb = Math.Abs(Vector3.Dot(x, along)) + Math.Abs(Vector3.Dot(y, along)) + Math.Abs(Vector3.Dot(z, along)) + Room;
            if (ha > 60f || hb > 60f) return true;
            float start = Vector3.Dot(centre, _sun) - Math.Abs(Vector3.Dot(x, _sun)) - Math.Abs(Vector3.Dot(y, _sun)) - Math.Abs(Vector3.Dot(z, _sun));
            int i0 = Math.Max(0, (int)(a - ha + SunCells / 2)), i1 = Math.Min(SunCells - 1, (int)(a + ha + SunCells / 2));
            int j0 = Math.Max(0, (int)(b - hb + SunCells / 2)), j1 = Math.Min(SunCells - 1, (int)(b + hb + SunCells / 2));
            for (int j = j0; j <= j1; j++)
                for (int i = i0; i <= i1; i++)
                    if (_sunward[j * SunCells + i] > start) return true;
            return false;
        }

        // How far each lamp's light goes to the last thing the player sees, each way.
        private static void SeenByLamps()
        {
            if (_ways == null)
            {
                _ways = new Vector3[Ways];
                for (int i = 0; i < Ways; i++)
                {
                    int face = i / (Side * Side);
                    float u = (i % Side + 0.5f) / Side * 2f - 1f, v = (i / Side % Side + 0.5f) / Side * 2f - 1f, w = (face & 1) == 0 ? 1f : -1f;
                    _ways[i] = (face < 2 ? new Vector3(w, u, v) : face < 4 ? new Vector3(u, w, v) : new Vector3(u, v, w)).normalized;
                }
            }
            if (_lit.Length < _lampCount * Ways) _lit = new float[_lampCount * Ways];
            float[] metres = _most[0];
            for (int k = 0; k < _lampCount; k++)
            {
                for (int i = k * Ways; i < (k + 1) * Ways; i++) _lit[i] = 0f;
                Vector3 to = _lamps[k].At - _eye;
                float range = _lamps[k].Range, off = Vector3.Dot(to, _forward);
                _lamps[k].Seen = false;
                if (off < -range) continue;
                int x0 = 0, y0 = 0, x1 = _wide - 1, y1 = _high - 1;
                if (off - range > 0.3f)
                {
                    float near = off - range, sx = Vector3.Dot(to, _right), sy = Vector3.Dot(to, _up);
                    float l = sx - range, r = sx + range, b = sy - range, t = sy + range, farther = off + range;
                    x0 = Math.Max(0, (int)(((l / (l < 0f ? near : farther)) / _slopeX + 1f) * 0.5f * _wide) - 1);
                    x1 = Math.Min(x1, (int)(((r / (r > 0f ? near : farther)) / _slopeX + 1f) * 0.5f * _wide) + 1);
                    y0 = Math.Max(0, (int)(((b / (b < 0f ? near : farther)) / _slopeY + 1f) * 0.5f * _high) - 1);
                    y1 = Math.Min(y1, (int)(((t / (t > 0f ? near : farther)) / _slopeY + 1f) * 0.5f * _high) + 1);
                }
                if (x0 > x1 || y0 > y1) continue;
                int skip = 1;
                while ((x1 - x0) / skip * ((y1 - y0) / skip) > 10000) skip++;
                float range2 = range * range;
                for (int y = y0 + _turn % skip; y <= y1; y += skip)
                {
                    float v = Upward(y);
                    for (int x = x0 + _turn / skip % skip; x <= x1; x += skip)
                    {
                        float far = metres[y * _wide + x];
                        if (far < off - range || far > off + range) continue;
                        float u = Sideward(x);
                        float dx = (_forward.x + _right.x * u + _up.x * v) * far - to.x, dy = (_forward.y + _right.y * u + _up.y * v) * far - to.y, dz = (_forward.z + _right.z * u + _up.z * v) * far - to.z;
                        float d2 = dx * dx + dy * dy + dz * dz;
                        if (d2 > range2) continue;
                        _lamps[k].Seen = true;
                        int way = k * Ways + Way(dx, dy, dz);
                        if (_lit[way] < d2) _lit[way] = d2;
                    }
                }
            }
        }

        private static int Way(float x, float y, float z)
        {
            float ax = Math.Abs(x), ay = Math.Abs(y), az = Math.Abs(z), u, v, most;
            int face;
            if (ax >= ay && ax >= az) { face = x > 0f ? 0 : 1; most = ax; u = y; v = z; }
            else if (ay >= az) { face = y > 0f ? 2 : 3; most = ay; u = x; v = z; }
            else { face = z > 0f ? 4 : 5; most = az; u = x; v = y; }
            if (most <= 0f) return 0;
            int i = Math.Min(Side - 1, (int)((u / most + 1f) * 0.5f * Side)), j = Math.Min(Side - 1, (int)((v / most + 1f) * 0.5f * Side));
            return (face * Side + j) * Side + i;
        }

        private static bool LampShadowSeen(Vector3 centre, float size)
        {
            size += 0.2f;
            for (int k = 0; k < _lampCount; k++)
            {
                if (!_lamps[k].Seen) continue;
                Vector3 to = centre - _lamps[k].At;
                float away = to.magnitude;
                if (away - size > _lamps[k].Range) continue;
                if (away <= size * 1.02f) return true;
                float angle = Mathf.Asin(size / away) + 0.13f;   // and half a cell
                float cos = angle >= 3.1f ? -1f : Mathf.Cos(angle), first = away - size;
                first = first > 0f ? first * first : 0f;
                to /= away;
                for (int i = 0, n = k * Ways; i < Ways; i++, n++)
                    if (_lit[n] > first && _ways[i].x * to.x + _ways[i].y * to.y + _ways[i].z * to.z > cos) return true;
            }
            return false;
        }
    }
}
