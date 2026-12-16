using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SailwindPerformance
{
    /// <summary>
    /// Reads a character mesh the processor has no copy of: a skinned renderer can bake it into one that can be read, and
    /// baking again with a bone moved tells how far each vertex follows that bone.
    /// </summary>
    internal sealed class MeshReader
    {
        internal sealed class Part
        {
            internal Mesh Source;
            internal Vector3[] Vertices, Normals;
            internal Vector4[] Tangents;
            internal Vector2[] Uv, Uv2;
            internal Color32[] Colours;
            internal int[] Triangles;
            internal BoneWeight[] Weights;
            internal Matrix4x4[] Bindposes;
        }

        // How far a bone is moved to read its weights (the meshes are in centimetres).
        private const float Move = 100f;

        private readonly Dictionary<Mesh, Part> _parts = new Dictionary<Mesh, Part>();
        private readonly List<Transform> _bones = new List<Transform>();
        private readonly List<Vector3> _rest = new List<Vector3>(), _moved = new List<Vector3>();
        private GameObject _host;
        private SkinnedMeshRenderer _renderer;
        private Mesh _baked;

        internal bool Has(Mesh mesh) => _parts.ContainsKey(mesh);

        internal Part Get(Mesh mesh)
        {
            Part p;
            return _parts.TryGetValue(mesh, out p) ? p : null;
        }

        internal void Destroy()
        {
            _parts.Clear();
            _bones.Clear();
            if (_host) Object.Destroy(_host);
            if (_baked) Object.Destroy(_baked);
            _host = null;
            _baked = null;
        }

        /// <summary>Reads one mesh over a few frames. Afterwards <see cref="Has"/> is true, and <see cref="Get"/> null if it can't be read.</summary>
        internal IEnumerator Read(SkinnedMeshRenderer from)
        {
            Mesh mesh = from.sharedMesh;
            _parts[mesh] = null;
            Matrix4x4[] bind = mesh.bindposes;
            Transform[] own = from.bones;
            int n = bind.Length;
            if (n == 0 || own.Length != n || own.Any(b => !b)) yield break;
            Host(n);
            for (int i = 0; i < n; i++) Pose(i, bind[i].inverse);
            _renderer.sharedMesh = mesh;
            _renderer.bones = _bones.Take(n).ToArray();
            Bake(_rest);
            int count = _rest.Count;
            if (count == 0 || count != mesh.vertexCount) yield break;
            var part = new Part
            {
                Source = mesh,
                Bindposes = bind,
                Vertices = _rest.ToArray(),
                Normals = _baked.normals,
                Uv = _baked.uv,
                Triangles = _baked.triangles,
                Tangents = Full(_baked.tangents, count),
                Uv2 = Full(_baked.uv2, count),
                Colours = Full(_baked.colors32, count),
            };
            if (part.Normals.Length != count || part.Uv.Length != count) yield break;

            var weight = new float[count * n];
            // Three bones a bake: one moved along each axis.
            for (int first = 0, bakes = 1; first < n; first += 3, bakes++)
            {
                if (bakes % 4 == 0)
                {
                    yield return null;
                    if (!mesh || !_host) yield break;
                }
                for (int k = 0; k < 3 && first + k < n; k++)
                    _bones[first + k].localPosition += Axis(k) * Move;
                Bake(_moved);
                for (int k = 0; k < 3 && first + k < n; k++)
                {
                    for (int v = 0; v < count; v++)
                        weight[v * n + first + k] = Mathf.Max(0f, (_moved[v][k] - part.Vertices[v][k]) / Move);
                    Pose(first + k, bind[first + k].inverse);
                }
            }
            part.Weights = new BoneWeight[count];
            for (int v = 0; v < count; v++)
                part.Weights[v] = Heaviest(weight, v * n, n);
            _renderer.sharedMesh = null;
            _parts[mesh] = part;
        }

        private static T[] Full<T>(T[] values, int count) => values.Length == count ? values : null;

        private static BoneWeight Heaviest(float[] weight, int at, int n)
        {
            int a = 0, b = 0, c = 0, d = 0;
            float wa = 0f, wb = 0f, wc = 0f, wd = 0f;
            for (int i = 0; i < n; i++)
            {
                float w = weight[at + i];
                if (w < 0.004f) continue;   // below what the bakes can tell apart
                if (w > wa) { d = c; wd = wc; c = b; wc = wb; b = a; wb = wa; a = i; wa = w; }
                else if (w > wb) { d = c; wd = wc; c = b; wc = wb; b = i; wb = w; }
                else if (w > wc) { d = c; wd = wc; c = i; wc = w; }
                else if (w > wd) { d = i; wd = w; }
            }
            float sum = wa + wb + wc + wd;
            if (sum <= 0f) return new BoneWeight { weight0 = 1f };
            return new BoneWeight
            {
                boneIndex0 = a, weight0 = wa / sum, boneIndex1 = b, weight1 = wb / sum,
                boneIndex2 = c, weight2 = wc / sum, boneIndex3 = d, weight3 = wd / sum,
            };
        }

        private void Bake(List<Vector3> into)
        {
            _renderer.BakeMesh(_baked);
            _baked.GetVertices(into);
        }

        private void Host(int bones)
        {
            if (!_host)
            {
                _bones.Clear();
                _host = new GameObject("SP mesh reader");
                Object.DontDestroyOnLoad(_host);
                _renderer = _host.AddComponent<SkinnedMeshRenderer>();
                _renderer.enabled = false;
                _renderer.quality = SkinQuality.Bone4;
                _baked = new Mesh { name = "SP bake" };
            }
            while (_bones.Count < bones)
            {
                Transform t = new GameObject("bone").transform;
                t.SetParent(_host.transform, false);
                _bones.Add(t);
            }
        }

        private void Pose(int bone, Matrix4x4 m)
        {
            _bones[bone].localPosition = m.GetColumn(3);
            _bones[bone].localRotation = m.rotation;
            _bones[bone].localScale = m.lossyScale;
        }

        private static Vector3 Axis(int k) => k == 0 ? Vector3.right : k == 1 ? Vector3.up : Vector3.forward;
    }
}
