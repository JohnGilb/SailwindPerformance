using PsychoticLab;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SailwindPerformance
{
    /// <summary>
    /// A port a mile off is drawn down to the gears of the clocks in its shops, each far smaller than a pixel. The game
    /// puts its items in LOD groups, which stop drawing them once they are small, but leaves out the parts they are made
    /// of, the boats' fittings and the people. This gives those a group too. The engine does the measuring, so a
    /// spyglass brings everything back, and nothing but drawing changes.
    /// </summary>
    internal static class TinyThings
    {
        private struct Group { internal LODGroup Lod; internal Renderer Renderer; internal float Height; }

        // Everything in the world is walked a few objects a frame, over and over, since ports and other mods bring and
        // take things away all the time. A pass takes a few seconds.
        private const int PerFrame = 40;
        // Once it has been round, with no island come or gone lately, there is little new to find.
        private const int PerFrameLater = 10;
        private const float Rest = 15f;
        // Larger things never get that small before their island is gone (m).
        private const float Largest = 4f;

        private static readonly Stack<Transform> Walk = new Stack<Transform>();
        // The ship under the player's feet, walked for her people only.
        private static readonly Stack<Transform> Own = new Stack<Transform>();
        private static readonly List<GameObject> Roots = new List<GameObject>();
        private static readonly List<Group> Groups = new List<Group>();
        // Renderers with a group and the game's own groups, by instance id.
        private static readonly HashSet<int> Done = new HashSet<int>();
        private static readonly HashSet<int> Known = new HashSet<int>();
        private static bool _on;
        private static float _height, _nextPass;
        private static int _check, _rounds, _scenes;

        internal static int Count => Groups.Count;

        internal static void Update()
        {
            float pixels = Plugin.SkipUnderPixels.Value;
            _height = pixels / Mathf.Max(1, Screen.height) * QualitySettings.lodBias;
            People.Update(_height);
            if (pixels <= 0f && _on) Clear();
            _on = pixels > 0f;
            if (!_on && !Plugin.MergePeople.Value) return;

            if (Walk.Count == 0 && Own.Count == 0 && Time.unscaledTime >= _nextPass && GameState.playing)
            {
                Begin();
                _nextPass = Time.unscaledTime + Rest;
            }
            if (_scenes != SceneManager.sceneCount)
            {
                _scenes = SceneManager.sceneCount;
                _rounds = 0;
                // The pass on its way does not have the island that came.
                Walk.Clear();
                _nextPass = Mathf.Min(_nextPass, Time.unscaledTime + 1f);
            }
            for (int i = _rounds < 2 ? PerFrame : (Time.frameCount & 1) * PerFrameLater; i > 0 && Walk.Count > 0; i--)
            {
                Visit(Walk.Pop());
                if (Walk.Count > 0) continue;
                _nextPass = Time.unscaledTime + Rest;
                _rounds++;
            }
            for (int i = 0; i < PerFrame && Own.Count > 0; i++)
            {
                Transform t = Own.Pop();
                if (!t || !t.gameObject.activeInHierarchy) continue;
                var person = t.GetComponent<CharacterCustomizer>();
                if (person) People.Meet(person);
                else for (int c = t.childCount - 1; c >= 0; c--) Own.Push(t.GetChild(c));
            }
            Camera camera = Groups.Count > 0 ? Camera.main : null;
            if (!camera) return;
            Vector3 eye = camera.transform.position;
            // How far off a thing 1 m across is when it gets too small.
            float reach = QualitySettings.lodBias / (2f * Mathf.Tan(camera.fieldOfView * 0.5f * Mathf.Deg2Rad) * _height);
            for (int i = 0; i < 4 && Groups.Count > 0; i++)
                Check(eye, reach);
        }

        internal static void Clear()
        {
            Walk.Clear();
            Own.Clear();
            foreach (Group g in Groups)
                if (g.Lod) Object.Destroy(g.Lod);
            Groups.Clear();
            Done.Clear();
            Known.Clear();
            _nextPass = 0f;
            _rounds = 0;
            _on = false;
        }

        /// <summary>Takes a part out of its group, for one that gets a group of another kind.</summary>
        internal static void Release(Renderer renderer)
        {
            for (int i = Groups.Count - 1; i >= 0; i--)
            {
                if (Groups[i].Renderer != renderer) continue;
                if (Groups[i].Lod) Object.DestroyImmediate(Groups[i].Lod);
                Groups[i] = Groups[Groups.Count - 1];
                Groups.RemoveAt(Groups.Count - 1);
            }
            Done.Add(renderer.GetInstanceID());
        }

        // The islands' own scenes, and in the ocean's scene only the world: not the player, the cameras or the menus.
        private static void Begin()
        {
            Transform world = FloatingOriginManager.instance ? FloatingOriginManager.instance.transform : null;
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded) continue;
                scene.GetRootGameObjects(Roots);
                bool ocean = world && scene == world.gameObject.scene || scene == SceneManager.GetActiveScene();
                // The ropes of Hanging Hammocks, each with a hook and two knots, lie loose beside the world.
                foreach (GameObject root in Roots)
                    if (!ocean || root.name.StartsWith("HammockRope", System.StringComparison.Ordinal)) Walk.Push(root.transform);
            }
            if (world) Walk.Push(world);
            foreach (Transform ship in FreeShips.Ships)
                if (ship) Walk.Push(ship);
        }

        private static void Visit(Transform t)
        {
            // The ship under the player's feet is never far off, and moving its parts' groups along costs time.
            // Her people are merged like anyone else.
            if (!t || !t.gameObject.activeInHierarchy) return;
            if (t == GameState.currentBoat || t == GameState.lastBoat)
            {
                if (Plugin.MergePeople.Value) Own.Push(t);
                return;
            }
            if (Plugin.MergePeople.Value)
            {
                var person = t.GetComponent<CharacterCustomizer>();
                if (person) People.Meet(person);
            }
            for (int i = t.childCount - 1; i >= 0; i--)
                Walk.Push(t.GetChild(i));

            if (!_on) return;
            var existing = t.GetComponent<LODGroup>();
            if (existing)
            {
                if (Known.Add(existing.GetInstanceID()))
                    foreach (LOD lod in existing.GetLODs())
                        if (lod.renderers != null)
                            foreach (Renderer r in lod.renderers)
                                if (r) Done.Add(r.GetInstanceID());
                return;
            }
            var renderer = t.GetComponent<Renderer>();
            if (!renderer || !renderer.enabled || !(renderer is MeshRenderer || renderer is SkinnedMeshRenderer) || Done.Contains(renderer.GetInstanceID()))
                return;
            // An item gets its group from the game, which fails if there is one already. Sails and ropes are cloth, which
            // grows as it is let out.
            if (t.GetComponent<ShipItem>() || t.GetComponent<Cloth>() || People.IsMerged(renderer)) return;
            float size = Largest3(renderer.bounds.size);
            if (size < 0.001f || size > Largest) return;

            Make(renderer);
        }

        /// <summary>Gives a part a group of its own; for one that has none.</summary>
        internal static LODGroup Make(Renderer renderer)
        {
            var group = renderer.gameObject.AddComponent<LODGroup>();
            if (!group) return null;
            group.SetLODs(new[] { new LOD(_height, new[] { renderer }) });
            group.RecalculateBounds();
            Done.Add(renderer.GetInstanceID());
            Known.Add(group.GetInstanceID());
            Groups.Add(new Group { Lod = group, Renderer = renderer, Height = _height });
            return group;
        }

        // One group at a time: gone with its island, set for another resolution, its mesh has grown, or it is so near that
        // measuring it is a waste.
        private static void Check(Vector3 eye, float reach)
        {
            if (_check >= Groups.Count) _check = 0;
            Group g = Groups[_check];
            if (!g.Lod || !g.Renderer)
            {
                Groups[_check] = Groups[Groups.Count - 1];
                Groups.RemoveAt(Groups.Count - 1);
                return;
            }
            Bounds bounds = g.Renderer.bounds;
            float known = g.Lod.size * Largest3(g.Lod.transform.lossyScale);
            if (Largest3(bounds.size) > known * 2f)
                g.Lod.RecalculateBounds();
            float gone = known * reach;
            float away = (bounds.center - eye).magnitude;
            // One that is hidden behind something is shown again by Hidden.
            bool wanted = away > gone * (g.Lod.enabled ? 0.5f : 0.75f);
            if (wanted != g.Lod.enabled && !Hidden.Holds(g.Lod))
                g.Lod.enabled = wanted;
            if (g.Height != _height)
            {
                g.Lod.SetLODs(new[] { new LOD(_height, new[] { g.Renderer }) });
                g.Height = _height;
                Groups[_check] = g;
            }
            _check++;
        }

        private static float Largest3(Vector3 v) => Mathf.Max(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z));
    }
}
