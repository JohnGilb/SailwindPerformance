using BepInEx.Configuration;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;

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
            internal Transform Self, ClothAt, Attachment, Parent;
            internal ClothRope Cloth;
            internal SkinnedMeshRenderer Skin;
            internal bool NoShadow;
            internal bool ByUs;               // we tell Unity where it is
            internal bool Unseen;             // left alone since it was last on screen
            internal bool Far;
            internal float LookAt;            // one unseen or far off is looked at again then
            internal float ShapedAt;
        }

        // Well under what can be seen: a fifth of a millimetre at the ends, a twentieth of a degree of heel.
        private const float Moved = 0.0002f * 0.0002f;
        private const float Tilted = 0.0009f * 0.0009f;
        // An unseen rope is looked at again after this long (s), or sooner if its ends would move further than this (m) by then:
        // the first frame it is back on screen shows it as it was left.
        private const float UnseenFor = 0.12f;
        private const float UnseenMoves = 0.01f;
        // Beyond this (m) a rope need not be in place to a hair.
        private const float FarOff = 40f;
        private const float FarMoves = 0.03f;
        private const int Sections = 11;
        private static Vector3 _eye;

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

        internal static ClothRope ClothOf(RopeEffect rope) => Cloth(rope);

        internal static void EachCloth(Action<ClothRope> to)
        {
            foreach (State state in States.Values)
                if (state.Cloth) to(state.Cloth);
        }

        internal static void Install(Harmony harmony) =>
            harmony.Patch(AccessTools.Method(typeof(RopeEffect), "LateUpdate"), new HarmonyMethod(typeof(Ropes), nameof(Before)));

        internal static void Clear()
        {
            foreach (var away in Away)
                if (away.Key) away.Key.enabled = true;
            Away.Clear();
            foreach (State state in States.Values)
            {
                Measured(state, true);
                Shadow(state, true);
            }
            _bare = _theirs = false;
            _nextTheirs = 0f;
            States.Clear();
        }

        // The game has Unity bend every rope anew in every frame, seen or not, to learn where it is. Where it can reach is known
        // from its curve, so Unity need not look.
        private static void Measured(State state, bool byUnity)
        {
            if (state.ByUs == !byUnity || !state.Skin) return;
            state.ByUs = !byUnity;
            state.Skin.updateWhenOffscreen = byUnity;
            if (state.Skin.transform.childCount > 0) Strands(state, byUnity);
        }

        // Swan draws the strands of some ropes over them, on the same bones.
        private static readonly List<SkinnedMeshRenderer> Over = new List<SkinnedMeshRenderer>();
        private static void Strands(State state, bool byUnity)
        {
            state.Skin.GetComponentsInChildren(true, Over);
            foreach (SkinnedMeshRenderer over in Over)
            {
                if (over == state.Skin || over.rootBone != state.Skin.rootBone) continue;
                if (!byUnity) over.localBounds = state.Skin.localBounds;
                over.updateWhenOffscreen = byUnity;
            }
            Over.Clear();
        }

        // Half the thickness of the thickest rope, with room to spare.
        private const float Thick = 0.08f;

        private static void Bound(State state)
        {
            Transform root = state.Skin.rootBone;
            if (!root) return;
            Vector3 size = root.lossyScale;
            float least = Mathf.Min(Mathf.Abs(size.x), Mathf.Min(Mathf.Abs(size.y), Mathf.Abs(size.z)));
            if (least < 1e-3f) return;
            Matrix4x4 into = root.worldToLocalMatrix;
            Vector3 low = into.MultiplyPoint3x4(Points[0]), high = low;
            for (int i = 1; i < Sections; i++)
            {
                Vector3 p = into.MultiplyPoint3x4(Points[i]);
                low = Vector3.Min(low, p);
                high = Vector3.Max(high, p);
            }
            var bounds = new Bounds();
            bounds.SetMinMax(low, high);
            bounds.Expand(2f * Thick / least);
            state.Skin.localBounds = bounds;
            Measured(state, false);
            if (state.Skin.transform.childCount > 0) Strands(state, false);
        }

        // Ropes too far off to be drawn look at how far that is every 5 to 8 seconds; until then they need not run at all.
        private static readonly List<KeyValuePair<RopeEffect, float>> Away = new List<KeyValuePair<RopeEffect, float>>();
        private static int _next;

        private static void WatchAway()
        {
            float now = Time.time;
            bool all = !Plugin.CheaperRopes.Value || GameState.shipyardUpdatingOrder;
            for (int n = all ? Away.Count : Mathf.Min(Away.Count, 12); n > 0 && Away.Count > 0; n--)
            {
                if (--_next < 0 || _next >= Away.Count) _next = Away.Count - 1;
                RopeEffect rope = Away[_next].Key;
                if (rope && !rope.enabled)
                {
                    if (!all && now < Away[_next].Value && OutOfRange(rope) && rope.attachment) continue;
                    if (now >= Away[_next].Value) Timer(rope) = 0f;
                    rope.enabled = true;
                }
                Away[_next] = Away[Away.Count - 1];
                Away.RemoveAt(Away.Count - 1);
            }
        }

        // The game has seen to it that it is not drawn before it is left.
        private static bool Leave(RopeEffect rope)
        {
            float left = Timer(rope);
            ClothRope cloth = Cloth(rope);
            LineRenderer line = Line(rope);
            if (!OutOfRange(rope) || left <= 0.5f || !rope.attachment || GameState.shipyardUpdatingOrder || !cloth || cloth.gameObject.activeSelf || !line || line.enabled)
                return false;
            Away.Add(new KeyValuePair<RopeEffect, float>(rope, Time.time + left));
            rope.enabled = false;
            return true;
        }

        // Performance Tweaks does the same work, and both would do it for every rope, each undoing what the other has just done. The
        // player has settings there for how ropes look, so it keeps them while it leaves unchanged ropes alone as well.
        private static Func<bool> _tweaks;
        private static bool _theirs;
        private static float _nextTheirs;

        /// <summary>Called once every mod is there.</summary>
        internal static void FindOthers()
        {
            Type settings = AccessTools.TypeByName("PerformanceTweaks.Configuration.ModConfig"), guard = AccessTools.TypeByName("PerformanceTweaks.Runtime.RopeLodGuard");
            MethodInfo skip = settings != null ? AccessTools.PropertyGetter(settings, "SkipUnchangedRopes") : null;
            MethodInfo stopped = guard != null ? AccessTools.PropertyGetter(guard, "IsStopped") : null;
            if (skip == null || skip.ReturnType != typeof(ConfigEntry<bool>) || stopped == null || stopped.ReturnType != typeof(bool)) return;
            _tweaks = () => skip.Invoke(null, null) is ConfigEntry<bool> on && on.Value && !(bool)stopped.Invoke(null, null);
        }

        private static void AskOthers()
        {
            if (_tweaks == null || Time.unscaledTime < _nextTheirs) return;
            _nextTheirs = Time.unscaledTime + 1f;
            bool theirs = _tweaks();
            if (theirs == _theirs) return;
            Clear();
            _theirs = theirs;
            Plugin.Log.LogInfo(theirs ? "Performance Tweaks sees to the ropes; ours are left to it." : "Ropes are ours again.");
        }

        // Only what Dusk needs.
        private static void Note(RopeEffect rope)
        {
            State state;
            if (!States.TryGetValue(rope, out state)) States[rope] = state = new State { Self = rope.transform };
            ClothRope cloth = Cloth(rope);
            if (ReferenceEquals(state.Cloth, cloth)) return;
            state.Cloth = cloth;
            state.Skin = cloth ? cloth.skinned : null;
            state.NoShadow = false;
        }

        internal static void Update()
        {
            AskOthers();
            WatchAway();
            Camera camera = Camera.main;
            if (camera) _eye = camera.transform.position;
            if (Time.unscaledTime >= _nextDusk) Dusk();
            if (Time.unscaledTime < _nextPurge) return;
            _nextPurge = Time.unscaledTime + 60f;
            foreach (RopeEffect rope in States.Keys)
                if (!rope) Gone.Add(rope);
            foreach (RopeEffect rope in Gone) States.Remove(rope);
            Gone.Clear();
        }

        // By night only lamps throw the shadow of a rope, one by one.
        private static float _nextDusk;
        private static bool _bare;

        private static void Dusk()
        {
            _nextDusk = Time.unscaledTime + 2f;
            bool bare = Plugin.NoRopeShadows.Value && Sun.sun && Sun.sun.GetNightLerp() > 0.9f;
            if (!bare && !_bare) return;
            _bare = bare;
            foreach (State state in States.Values) Shadow(state, !bare);
        }

        private static void Shadow(State state, bool on)
        {
            if (state.NoShadow != on || !state.Skin) return;
            state.NoShadow = !on;
            state.Skin.shadowCastingMode = on ? ShadowCastingMode.On : ShadowCastingMode.Off;
        }

        // Another mod that changes one of the steps in between would be left out, so then the game's own way stays. Not so for
        // CheckDistance: whenever that is due the game has the rope for that frame, and what was added to it with it (Swan's
        // rope pattern).
        private static bool PatchedByOthers()
        {
            if (_othersChecked) return _others;
            _othersChecked = true;
            foreach (string step in new[] { "UpdateAttachments", "ApplyLimits", "UpdateTension", "GetSagRates", "DisplayRope" })
                _others |= Harmony.GetPatchInfo(AccessTools.Method(typeof(RopeEffect), step)) != null;
            Patches bend = Harmony.GetPatchInfo(AccessTools.Method(typeof(ClothRope), "UpdateRope"));
            if (bend != null)
                foreach (string owner in bend.Owners) _others |= owner != Plugin.PLUGIN_ID;
            _others |= Harmony.GetPatchInfo(AccessTools.Method(typeof(BezierCurve), "GetBezierCurve")) != null;
            if (_others) Plugin.Log.LogInfo("Another mod changes how ropes are drawn; leaving ropes to the game.");
            return _others;
        }

        private static bool Before(RopeEffect __instance)
        {
            RopeEffect rope = __instance;
            if (_theirs)
            {
                Note(rope);
                return true;
            }
            if (Plugin.CheaperRopes.Value && Settings.clothRopes && Time.timeScale > 0f && OutOfRange(rope) && Leave(rope)) return false;
            State state;
            if (!States.TryGetValue(rope, out state)) States[rope] = state = new State { Self = rope.transform };
            float now = Time.unscaledTime;
            if (state.Far && now < state.LookAt && now < state.Until && Plugin.CheaperRopes.Value && Settings.clothRopes && !GameState.shipyardUpdatingOrder && Timer(rope) > Time.deltaTime)
            {
                Timer(rope) -= Time.deltaTime;
                return false;
            }
            // Everything unusual is the game's: no attachment, too far off, not a cloth rope, just made, time to look at the distance.
            if (!Plugin.CheaperRopes.Value || !Settings.clothRopes || OutOfRange(rope) || Timer(rope) <= 0f || GameState.shipyardUpdatingOrder) return Own(rope);
            Transform attachment = rope.attachment;
            ClothRope cloth = Cloth(rope);
            if (!attachment || !cloth || PatchedByOthers()) return Own(rope);

            if (!ReferenceEquals(state.Cloth, cloth)) state.ClothAt = cloth.transform;
            Transform self = state.Self;
            Transform parent = state.ClothAt.parent;
            if (!state.Shaped || state.Attachment != attachment || state.Cloth != cloth || state.Parent != parent)
            {
                // The game shapes it once, which also sizes the rope to its sail.
                Measured(state, true);
                Shadow(state, true);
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
            // Unity also calls one visible that only a lamp draws, for its shadow.
            Renderer shown = StillRopes.Shown(cloth, state.Skin);
            bool unseen = now < state.Until && shown && (!shown.isVisible || !InView(shown.bounds));
            if (unseen && state.Unseen && now < state.LookAt) return false;
            state.Unseen = unseen;

            Vector3 selfAt = self.position, attachedAt = attachment.position;
            Quaternion back = Quaternion.Inverse(parent.rotation);
            Vector3 parentAt = parent.position;
            Vector3 one = back * (selfAt - parentAt), two = back * (attachedAt - parentAt), up = back * Vector3.up;
            // How far it may be off: nothing to speak of near by, and from afar less than a player can see through any glass.
            float off = Mathf.Sqrt(Mathf.Min((selfAt - _eye).sqrMagnitude, (attachedAt - _eye).sqrMagnitude));
            state.Far = off > FarOff;
            float allowed = unseen ? UnseenMoves : state.Far ? Mathf.Min(off * 2f * FarIslands.PerMetre(), FarMoves) : 0f;
            float least = allowed > 0f && !unseen ? Mathf.Max(allowed * allowed * 0.25f, Moved) : Moved;
            if (allowed > 0f)
            {
                float moved = Mathf.Sqrt(Mathf.Max((one - state.One).sqrMagnitude, (two - state.Two).sqrMagnitude));
                float speed = moved / Mathf.Max(now - state.ShapedAt, 0.001f);
                state.LookAt = now + Mathf.Min(UnseenFor * UnityEngine.Random.Range(0.7f, 1f), allowed / Mathf.Max(speed, 0.001f));
            }
            if (now < state.Until && length == state.Length && rope.totalRopeLength == state.Slack && rope.ropeWidth == state.Width
                && (one - state.One).sqrMagnitude < least && (two - state.Two).sqrMagnitude < least && (up - state.Up).sqrMagnitude < Tilted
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
            if (state.Skin) Bound(state);
            state.SelfTurn = self.localRotation;
            state.AttachedTurn = attachment.localRotation;
            if (!cloth.gameObject.activeSelf) cloth.gameObject.SetActive(true);
            return false;
        }

        private static bool InView(Bounds bounds) => Hammocks.InView(bounds.center, bounds.extents.magnitude);

        // The game has the rope this frame: whatever was known about it may be stale afterwards.
        private static bool Own(RopeEffect rope)
        {
            State state;
            if (States.TryGetValue(rope, out state))
            {
                state.Until = 0f;
                Measured(state, true);
            }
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
            StillRopes.Bent(cloth);
        }

        private static readonly Quaternion Left = Quaternion.AngleAxis(-90f, Vector3.up), Right = Quaternion.AngleAxis(90f, Vector3.up);
        private static readonly AccessTools.FieldRef<ClothRope, bool> ScaleSet = AccessTools.FieldRefAccess<ClothRope, bool>("scaleSet");

        private static void UpdateScaleOnce(this ClothRope cloth, RopeEffect rope)
        {
            if (!ScaleSet(cloth)) cloth.MatchScaleToSail(rope.attachedSailArea);
        }
    }
}
