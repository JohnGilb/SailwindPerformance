using System;
using System.Collections.Generic;
using UnityEngine;

namespace SailwindPerformance
{
    /// <summary>
    /// Says in the top right corner what is still being loaded in the background, and when it is done. It asks the parts
    /// that do the loading a few times a second, and draws nothing at all while there is nothing to say.
    /// </summary>
    internal static class Notice
    {
        private const float LookEvery = 0.25f;
        private const float DoneFor = 5f;
        // Shorter work is not worth a word, and a shorter gap between two pieces of work is not the end of it.
        private const float WorthSaying = 0.5f, Gap = 1f;

        private static readonly List<string> Now = new List<string>();
        private static Box _box;
        private static float _nextLook, _since = -1f, _lastBusy = -1f, _doneUntil = -1f;
        private static bool _saying;

        internal static string Shown => _box && _box.enabled ? _box.Text : "";

        internal static void Update()
        {
            float now = Time.unscaledTime;
            if (now < _nextLook) return;
            _nextLook = now + LookEvery;

            if (!Plugin.ShowLoading.Value) { Quiet(); return; }
            Now.Clear();
            Bundles.Describe(Now);
            // Behind the loading screen nothing is in the background.
            if (GameState.playing && !GameState.currentlyLoading && !GameState.justStarted)
            {
                IslandBuilds.Describe(Now);
                CapeArrivals.Describe(Now);
            }

            if (Now.Count > 0)
            {
                if (_since < 0f) { _since = now; IslandBuilds.Failed.Clear(); }
                _lastBusy = now;
                _doneUntil = -1f;
                if (now - _since < WorthSaying && !_saying) return;
                _saying = true;
                Say("Loading in the background\n" + string.Join("\n", Now.ToArray()));
                return;
            }
            if (_since >= 0f)
            {
                if (now - _lastBusy < Gap) return;
                _since = -1f;
                if (!_saying) return;
                _saying = false;
                _doneUntil = now + DoneFor;
                Say(IslandBuilds.Failed.Count == 0 ? "Loading in the background\nDone!"
                    : "Loading in the background\nNot loaded: " + string.Join(", ", IslandBuilds.Failed.ToArray()) + " (see the log)");
            }
            else if (_doneUntil >= 0f && now >= _doneUntil) Quiet();
        }

        private static void Say(string text)
        {
            if (!_box)
            {
                var host = new GameObject("Sailwind Performance notice");
                UnityEngine.Object.DontDestroyOnLoad(host);
                _box = host.AddComponent<Box>();
                _box.useGUILayout = false;
            }
            _box.Text = text;
            _box.enabled = true;
        }

        private static void Quiet()
        {
            _saying = false;
            _since = _doneUntil = -1f;
            if (_box) _box.enabled = false;
        }

        internal static void Clear()
        {
            Quiet();
            if (_box) UnityEngine.Object.Destroy(_box.gameObject);
            _box = null;
        }

        private sealed class Box : MonoBehaviour
        {
            private readonly GUIContent _content = new GUIContent();
            private GUIStyle _style;
            private Vector2 _size;
            private int _height;

            internal string Text
            {
                get => _content.text;
                set { if (_content.text == value) return; _content.text = value; _height = 0; }
            }

            private void OnGUI()
            {
                if (Event.current.type != EventType.Repaint) return;
                if (_style == null) _style = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.UpperRight, wordWrap = false };
                if (_height != Screen.height)
                {
                    _height = Screen.height;
                    _style.fontSize = Mathf.Max(11, Mathf.RoundToInt(_height * 0.0155f));
                    int pad = _style.fontSize / 2;
                    _style.padding = new RectOffset(pad + 4, pad + 4, pad, pad);
                    _size = _style.CalcSize(_content);
                }
                float edge = _height * 0.015f;
                var place = new Rect(Screen.width - _size.x - edge, edge, _size.x, _size.y);
                Color was = GUI.color;
                GUI.color = new Color(0f, 0f, 0f, 0.55f);
                GUI.DrawTexture(place, Texture2D.whiteTexture);
                GUI.color = was;
                _style.normal.textColor = new Color(0.95f, 0.91f, 0.80f);
                _style.Draw(place, _content, false, false, false, false);
            }
        }
    }
}
