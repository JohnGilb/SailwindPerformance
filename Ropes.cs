using HarmonyLib;
using System.Collections.Generic;
using UnityEngine;

namespace SailwindPerformance
{
    /// <summary>
    /// The game bends every rope into shape again each frame, turning its eleven bones one call at a time, then writes
    /// the same curve into a line that is not shown while cloth ropes are on. This works the same shape out in one go,
    /// and leaves a rope alone while neither of its ends has moved against what it is tied to. On a rolling ship that is hardly
    /// ever, so one that nobody sees is looked at only now and then.
    /// </summary>
    internal static class Ropes
    {
        private sealed class State
        {
            internal bool Plain;              // the ends are separate objects, so turning one does not move the other
            internal bool Shaped;
            internal float Until;             // shaped again by then whatever happens
            internal Vector3 One, Two, Up;    // the ends and the sky, seen from what the rope hangs on
            internal Quaternion SelfTurn, AttachedTurn;   // as they were left; some ends are turned by others as well
            internal float Slack, Length, Width;
            internal Transform Attachment, Parent;
            internal ClothRope Cloth;
            internal SkinnedMeshRenderer Skin;
            internal bool Unseen;             // left alone since it was last on screen
            internal float LookAt;            // an unseen one is looked at again then
            internal float ShapedAt;
        }

        // Well under what can be seen: a fifth of a millimetre at the ends, a twentieth of a degree of heel.
        private const float Moved = 0.0002f * 0.0002f;
        private const float Tilted = 0.0009f * 0.0009f;
        // An unseen rope is looked at again after this long (s), or sooner if its ends would move further than this (m) by then:
        // the first frame it is back on screen shows it as it was left.
        private const float UnseenFor = 0.12f;
        private const float UnseenMoves = 0.01f;
        private const int Sections = 11;

        private static readonly AccessTools.FieldRef<RopeEffect, Transform> EndOne = AccessTools.FieldRefAccess<RopeEffect, Transform>("attachmentOne");
        private static readonly AccessTools.FieldRef<RopeEffect, Transform> EndTwo = AccessTools.FieldRefAccess<RopeEffect, Transform>("attachmentTwo");
        private static readonly AccessTools.FieldRef<RopeEffect, LineRenderer> Line = AccessTools.FieldRefAccess<RopeEffect, LineRenderer>("lineRenderer");
        private static readonly AccessTools.FieldRef<RopeEffect, ClothRope> Cloth = AccessTools.FieldRefAccess<RopeEffect, ClothRope>("clothRope");
        private static readonly AccessTools.FieldRef<RopeEffect, float> Timer = AccessTools.FieldRefAccess<RopeEffect, float>("distanceCheckTimer");
        private static readonly AccessTools.FieldRef<RopeEffect, bool> OutOfRange = AccessTools.FieldRefAccess<RopeEffect, bool>("outOfRange");

        private static readonly Dictionary<RopeEffect, State> States = new Dictionary<RopeEffect, State>();
        private static readonly List<RopeEffect> Gone = new List<RopeEffect>();
        private static float _nextPurge;
        private static bool _othersChecked, _others;

        internal static void Install(Harmony harmony) =>
            harmony.Patch(AccessTools.Method(typeof(RopeEffect), "LateUpdate"), new HarmonyMethod(typeof(Ropes), nameof(Before)));

        internal static void Clear() => States.Clear();

        internal static void Update()
        {
            if (Time.unscaledTime < _nextPurge) return;
            _nextPurge = Time.unscaledTime + 60f;
            foreach (RopeEffect rope in States.Keys)
                if (!rope) Gone.Add(rope);
            foreach (RopeEffect rope in Gone) States.Remove(rope);
            Gone.Clear();
        }

        // Another mod that changes one of the steps in between would be left out, so then the game's own way stays.
        private static bool PatchedByOthers()
        {
            if (_othersChecked) return _others;
            _othersChecked = true;
            foreach (string step in new[] { "CheckDistance", "UpdateAttachments", "ApplyLimits", "UpdateTension", "GetSagRates", "DisplayRope" })
                _others |= Harmony.GetPatchInfo(AccessTools.Method(typeof(RopeEffect), step)) != null;
            _others |= Harmony.GetPatchInfo(AccessTools.Method(typeof(ClothRope), "UpdateRope")) != null;
            _others |= Harmony.GetPatchInfo(AccessTools.Method(typeof(BezierCurve), "GetBezierCurve")) != null;
            if (_others) Plugin.Log.LogInfo("Another mod changes how ropes are drawn; leaving ropes to the game.");
            return _others;
        }

        private static bool Before(RopeEffect __instance)
        {
            RopeEffect rope = __instance;
            // Everything unusual is the game's: no attachment, too far off, not a cloth rope, just made, time to look at the distance.
            if (!Plugin.CheaperRopes.Value || !Settings.clothRopes || OutOfRange(rope) || Timer(rope) <= 0f || GameState.shipyardUpdatingOrder) return Own(rope);
            Transform attachment = rope.attachment;
            ClothRope cloth = Cloth(rope);
            if (!attachment || !cloth || PatchedByOthers()) return Own(rope);

            Transform self = rope.transform;
            Transform parent = cloth.transform.parent;
            State state;
            if (!States.TryGetValue(rope, out state)) States[rope] = state = new State();
            if (!state.Shaped || state.Attachment != attachment || state.Cloth != cloth || state.Parent != parent)
            {
                // The game shapes it once, which also sizes the rope to its sail.
                state.Attachment = attachment;
                state.Cloth = cloth;
                state.Skin = cloth.skinned;
                state.Parent = parent;
                state.Plain = parent && !attachment.IsChildOf(self) && !self.IsChildOf(attachment) && cloth.bones != null && cloth.bones.Length == Sections;
                state.Shaped = true;
                state.Until = 0f;
                return true;
            }
            if (!state.Plain) return true;
            Timer(rope) -= Time.deltaTime;
            float length = rope.currentRopeLength = Mathf.Clamp01(rope.currentRopeLength);
            float now = Time.unscaledTime;
            // Nor does any lamp draw it for its shadow.
            bool unseen = now < state.Until && state.Skin && !state.Skin.isVisible;
            if (unseen && state.Unseen && now < state.LookAt) return false;
            state.Unseen = unseen;

            Vector3 selfAt = self.position, attachedAt = attachment.position;
            Quaternion back = Quaternion.Inverse(parent.rotation);
            Vector3 parentAt = parent.position;
            Vector3 one = back * (selfAt - parentAt), two = back * (attachedAt - parentAt), up = back * Vector3.up;
            if (unseen)
            {
                float moved = Mathf.Sqrt(Mathf.Max((one - state.One).sqrMagnitude, (two - state.Two).sqrMagnitude));
                float speed = moved / Mathf.Max(now - state.ShapedAt, 0.001f);
                state.LookAt = now + Mathf.Min(UnseenFor * Random.Range(0.7f, 1f), UnseenMoves / Mathf.Max(speed, 0.001f));
            }
            if (now < state.Until && length == state.Length && rope.totalRopeLength == state.Slack && rope.ropeWidth == state.Width
                && (one - state.One).sqrMagnitude < Moved && (two - state.Two).sqrMagnitude < Moved && (up - state.Up).sqrMagnitude < Tilted
                && self.localRotation == state.SelfTurn && attachment.localRotation == state.AttachedTurn)
                return false;
            state.One = one;
            state.Two = two;
            state.Up = up;
            state.Length = length;
            state.Slack = rope.totalRopeLength;
            state.Width = rope.ropeWidth;
            state.Until = now + 2f;
            state.ShapedAt = now;

            LineRenderer line = Line(rope);
            if (line && line.enabled) line.enabled = false;
            Shape(rope, cloth, self, attachment, selfAt, attachedAt);
            state.SelfTurn = self.localRotation;
            state.AttachedTurn = attachment.localRotation;
            if (!cloth.gameObject.activeSelf) cloth.gameObject.SetActive(true);
            return false;
        }

        // The game has the rope this frame: whatever was known about it may be stale afterwards.
        private static bool Own(RopeEffect rope)
        {
            State state;
            if (States.TryGetValue(rope, out state)) state.Until = 0f;
            return true;
        }

        private static readonly Vector3[] Points = new Vector3[Sections];

        // UpdateAttachments, UpdateTension, DisplayRope and ClothRope.UpdateRope, without the calls in between.
        private static void Shape(RopeEffect rope, ClothRope cloth, Transform self, Transform attachment, Vector3 selfAt, Vector3 attachedAt)
        {
            bool selfFirst = !rope.sheet && !rope.jibSheet && selfAt.y >= attachedAt.y;
            Transform first = selfFirst ? self : attachment, second = selfFirst ? attachment : self;
            Vector3 a = selfFirst ? selfAt : attachedAt, d = selfFirst ? attachedAt : selfAt;
            EndOne(rope) = first;
            EndTwo(rope) = second;

            Vector3 way = d - a;
            float apart = way.magnitude;
            Quaternion turnA = apart > 1e-5f ? Quaternion.LookRotation(way) : first.rotation;
            Quaternion turnD = apart > 1e-5f ? Quaternion.LookRotation(-way) : second.rotation;
            float free = 1f - rope.totalRopeLength;
            float curve = rope.curveRate = free * rope.currentRopeLength * 0.75f;
            float steep = (90f - Vector3.Angle(turnD * Vector3.forward, Vector3.up)) / 90f;
            float bend = free * 180f;
            turnA = turnA * Quaternion.AngleAxis((0.5f - 0.5f * steep) * bend, Vector3.right);
            turnD = turnD * Quaternion.AngleAxis((0.5f + 0.5f * steep) * bend, Vector3.right);
            first.rotation = turnA;
            second.rotation = turnD;

            Vector3 b = a + turnA * Vector3.forward * (apart * curve);
            Vector3 c = d + turnD * Vector3.forward * (apart * curve);
            List<Vector3> sections = rope.allRopeSections;
            sections.Clear();
            for (int i = 0; i < Sections; i++)
            {
                float t = i / (Sections - 1f), s = 1f - t;
                Vector3 p = i == Sections - 1 ? d : s * s * s * a + 3f * s * s * t * b + 3f * s * t * t * c + t * t * t * d;
                Points[i] = p;
                sections.Add(p);
            }

            if (rope.attachedSailArea != 0f) cloth.UpdateScaleOnce(rope);
            Transform[] bones = cloth.bones;
            bool thin = rope.ropeWidth < 0.05f;
            for (int i = 0; i < Sections; i++)
            {
                Vector3 toward = i == 0 ? Points[1] - Points[0] : Points[i - 1] - Points[i];
                if (toward.sqrMagnitude > 1e-10f)
                    bones[i].SetPositionAndRotation(Points[i], Quaternion.LookRotation(toward) * (i == 0 ? Right : Left));
                else
                    bones[i].position = Points[i];
                if (thin) bones[i].localScale = Vector3.one * rope.ropeWidth * 30f;
            }
        }

        private static readonly Quaternion Left = Quaternion.AngleAxis(-90f, Vector3.up), Right = Quaternion.AngleAxis(90f, Vector3.up);
        private static readonly AccessTools.FieldRef<ClothRope, bool> ScaleSet = AccessTools.FieldRefAccess<ClothRope, bool>("scaleSet");

        private static void UpdateScaleOnce(this ClothRope cloth, RopeEffect rope)
        {
            if (!ScaleSet(cloth)) cloth.MatchScaleToSail(rope.attachedSailArea);
        }
    }
}
