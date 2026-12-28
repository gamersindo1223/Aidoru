using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace CGSSViewer.App
{
    /// <summary>
    /// The expression clips a head carries, and the rig they pose.
    ///
    /// A head bundle holds ~60 one-frame AnimationClips named
    /// <c>an_&lt;head&gt;_face00_eyeL_close</c>, <c>..._mouth_a</c> and so on.
    /// An expression is three clips — left eye, right eye, mouth — each on its
    /// own layer, exactly like the head's AnimatorController (Mouth / Eye R /
    /// Eye L layers). Changing a part crossfades from the previous clip, like
    /// the controller's AnyState transitions do, instead of snapping.
    /// </summary>
    public sealed class FaceSet : IDisposable
    {
        /// <summary>Short name -> clip, e.g. face00_eyeL_close.</summary>
        readonly Dictionary<string, AnimationClip> _clips = new Dictionary<string, AnimationClip>(StringComparer.Ordinal);

        readonly Animator _animator;
        readonly Transform _leftEye, _rightEye;
        readonly Vector3 _leftRest, _rightRest;
        readonly Vector3 _eyeRightLocal = Vector3.right, _eyeUpLocal = Vector3.up, _eyeFwdLocal = Vector3.forward;

        sealed class Part
        {
            public AnimationMixerPlayable Mixer;
            public AnimationClipPlayable Prev;
            public AnimationClipPlayable Cur;
            public string Key;
            public bool Set;
            public float Start;
            public float Duration;
        }

        PlayableGraph _graph;
        readonly Part[] _parts = { new Part(), new Part(), new Part() };
        float _lastNow = float.NaN;

        FaceSet(Animator animator, IEnumerable<AnimationClip> clips)
        {
            _animator = animator;
            var bones = animator.GetComponentsInChildren<Transform>(true);
            _leftEye = Array.Find(bones, b => b.name == "Eye_L");
            _rightEye = Array.Find(bones, b => b.name == "Eye_R");
            if (_leftEye && _rightEye)
            {
                _leftRest = _leftEye.localPosition;
                _rightRest = _rightEye.localPosition;
                var head = _leftEye.parent;
                Vector3 span = _rightRest - _leftRest;
                if (head && span.sqrMagnitude > 1e-8f)
                {
                    _eyeRightLocal = span.normalized;
                    var eyeUp = Array.Find(bones, b => b.name == "Eye_up_01_L" && b.parent == head);
                    var eyeBot = Array.Find(bones, b => b.name == "Eye_bottom_L" && b.parent == head);
                    Vector3 rawUp = (eyeUp && eyeBot)
                        ? (eyeUp.localPosition - eyeBot.localPosition)
                        : head.InverseTransformDirection(Vector3.up);
                    rawUp -= Vector3.Dot(rawUp, _eyeRightLocal) * _eyeRightLocal;
                    _eyeUpLocal = rawUp.sqrMagnitude > 1e-8f ? rawUp.normalized : Vector3.up;
                    Vector3 fwd = Vector3.Cross(_eyeRightLocal, _eyeUpLocal);
                    if (fwd.sqrMagnitude > 1e-8f)
                    {
                        fwd.Normalize();
                        Vector3 mid = (_leftRest + _rightRest) * 0.5f;
                        if (Vector3.Dot(fwd, mid) < 0f) fwd = -fwd;
                        _eyeFwdLocal = fwd;
                    }
                }
            }
            foreach (var clip in clips)
            {
                string key = ShortName(clip.name);
                if (key != null) _clips[key] = clip;
            }
        }

        /// <summary>
        /// Collects the expression clips of an instantiated head, or null when
        /// the head carries none. The controller comes from the bundle rather
        /// than the prefab: the prefab's Animator leaves it unassigned, but the
        /// controller is what references — and therefore loads — every clip.
        /// </summary>
        public static FaceSet From(Transform headRoot, RuntimeAnimatorController controller)
        {
            if (headRoot == null || controller == null) return null;

            var clips = controller.animationClips;
            if (clips == null || clips.Length == 0) return null;

            var animator = headRoot.GetComponentInChildren<Animator>(true);
            if (animator == null) return null;

            return new FaceSet(animator, clips);
        }

        public int Count => _clips.Count;

        public (string Left, string Right, string Mouth) CurrentKeys =>
            (_parts[2].Key, _parts[1].Key, _parts[0].Key);

        public bool HasClip(string key) => !string.IsNullOrEmpty(key) && _clips.ContainsKey(key);

        /// <summary>
        /// The expressions the viewer offers, each a clip triple. face00 is the
        /// head's own set of eye and mouth shapes; the numbered sets (01, 02,
        /// 10, 11, 12) are fixed alternative faces that come as a package.
        /// </summary>
        public static readonly (string Name, string Left, string Right, string Mouth)[] Presets =
        {
            ("normal", "face00_eyeL_open", "face00_eyeR_open", "face00_mouth_close"),
            ("smile", "face00_eyeL_closeSmile", "face00_eyeR_closeSmile", "face00_mouth_smile"),
            ("laugh", "face00_eyeL_openLaugh", "face00_eyeR_openLaugh", "face00_mouth_laugh"),
            ("wink", "face00_eyeL_openWink", "face00_eyeR_closeWink", "face00_mouth_smile"),
            ("surprised", "face00_eyeL_openBig", "face00_eyeR_openBig", "face00_mouth_o"),
            ("sad", "face00_eyeL_halfDeep", "face00_eyeR_halfDeep", "face00_mouth_close"),
            ("shout", "face00_eyeL_open", "face00_eyeR_open", "face00_mouth_a"),
            ("blink", "face00_eyeL_close", "face00_eyeR_close", "face00_mouth_close"),
            ("serious", "face00_eyeL_half", "face00_eyeR_half", "face00_mouth_i"),
            ("face01", "face01_eyeL_close", "face01_eyeR_close", "face01_mouth_close"),
            ("face02", "face02_eyeL_close", "face02_eyeR_close", "face02_mouth_close"),
            ("face10", "face10_eyeL_open", "face10_eyeR_open", "face10_mouth_close"),
            ("face11_wink", "face11_eyeL_wink", "face11_eyeR_wink", "face11_mouth_close"),
            ("face12", "face12_eyeL_close", "face12_eyeR_close", "face12_mouth_close"),
        };

        /// <summary>Applies a preset by name; unknown names leave the face alone.</summary>
        public bool ApplyPreset(string name)
        {
            foreach (var preset in Presets)
                if (string.Equals(preset.Name, name, StringComparison.OrdinalIgnoreCase))
                    return Apply(preset.Left, preset.Right, preset.Mouth);
            return false;
        }

        /// <summary>Clip keys of one group, sorted: face00_eyeL_close, ...</summary>
        public IReadOnlyList<string> Keys(string group)
        {
            string suffix = "_" + group + "_";
            return _clips.Keys
                .Where(k => k.Contains(suffix, StringComparison.Ordinal))
                .OrderBy(k => k, StringComparer.Ordinal)
                .ToArray();
        }

        /// <summary>
        /// Poses the face instantly with three clips. Each may be null to leave
        /// that part at rest. Returns false when a clip is missing.
        /// </summary>
        public bool Apply(string leftEye, string rightEye, string mouth)
            => Apply(leftEye, rightEye, mouth, 0f, 0f, null, 1f);

        public bool Apply(string leftEye, string rightEye, string mouth, float now, float eyeFade,
                          string fromMouth, float mouthBlend)
        {
            foreach (string key in new[] { leftEye, rightEye, mouth, fromMouth })
            {
                if (!string.IsNullOrEmpty(key) && !_clips.ContainsKey(key))
                {
                    Debug.LogWarning($"[face] no clip {key}");
                    return false;
                }
            }

            EnsureGraph();
            if (_leftEye && _rightEye)
            {
                _leftEye.localPosition = _leftRest;
                _rightEye.localPosition = _rightRest;
            }
            if (float.IsNaN(_lastNow) || now < _lastNow || now - _lastNow > 0.25f) eyeFade = 0f;
            _lastNow = now;

            // A seek can land mid-syllable without ever playing the previous clip.
            var lips = _parts[0];
            if (mouthBlend < 1f && fromMouth != mouth && !string.IsNullOrEmpty(fromMouth))
            {
                if (lips.Key != mouth || !lips.Prev.IsValid() || lips.Prev.GetAnimationClip() != _clips[fromMouth])
                {
                    SetPart(lips, fromMouth, now, 0f);
                    SetPart(lips, mouth, now, 1f);
                }
            }
            else SetPart(lips, mouth, now, 0f);
            SetPart(_parts[1], rightEye, now, eyeFade);
            SetPart(_parts[2], leftEye, now, eyeFade);
            UpdateWeights(now, fromMouth == mouth || string.IsNullOrEmpty(fromMouth) ? 1f : mouthBlend);
            _graph.Evaluate(0f);
            return true;
        }

        public void ResetFades() => _lastNow = float.NaN;

        public void ApplyGaze(CuttTimeline timeline, int slot, float time, IReadOnlyList<Transform> dancers, Vector3 camera)
        {
            if (!_leftEye || !_rightEye || _leftEye.parent != _rightEye.parent) return;
            Vector3 offset = timeline.EvaluateGaze(slot, time, dancers, camera, _leftEye.parent,
                (_leftRest + _rightRest) * 0.5f, _eyeRightLocal, _eyeUpLocal, _eyeFwdLocal);
            _leftEye.localPosition = _leftRest + offset;
            _rightEye.localPosition = _rightRest + offset;
        }

        void EnsureGraph()
        {
            if (_graph.IsValid()) return;

            _graph = PlayableGraph.Create("face");
            var layers = AnimationLayerMixerPlayable.Create(_graph, _parts.Length);
            for (int i = 0; i < _parts.Length; i++)
            {
                var p = _parts[i];
                p.Mixer = AnimationMixerPlayable.Create(_graph, 2);
                p.Key = null;
                p.Set = false;
                _graph.Connect(p.Mixer, 0, layers, i);
                layers.SetInputWeight(i, 1f);
            }

            var output = AnimationPlayableOutput.Create(_graph, "face", _animator);
            output.SetSourcePlayable(layers);
            _animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            _graph.Play();
        }

        AnimationClipPlayable MakeClip(string key)
        {
            var playable = AnimationClipPlayable.Create(_graph, _clips[key]);
            playable.SetApplyFootIK(false);
            // Pose clips: hold one sample, never let the graph advance time.
            playable.SetTime(0.0);
            playable.SetSpeed(0.0);
            return playable;
        }

        void SetPart(Part p, string key, float now, float fade)
        {
            if (p.Set && string.Equals(p.Key, key, StringComparison.Ordinal))
            {
                if (fade <= 0f) p.Duration = 0f;
                return;
            }

            if (p.Prev.IsValid())
            {
                _graph.Disconnect(p.Mixer, 0);
                p.Prev.Destroy();
            }
            p.Prev = default;

            if (p.Cur.IsValid())
            {
                _graph.Disconnect(p.Mixer, 1);
                // A part changing mid-fade just restarts from the clip it was heading to.
                if (p.Set && fade > 0f)
                {
                    p.Prev = p.Cur;
                    _graph.Connect(p.Prev, 0, p.Mixer, 0);
                }
                else
                {
                    p.Cur.Destroy();
                }
            }
            p.Cur = default;

            if (!string.IsNullOrEmpty(key))
            {
                p.Cur = MakeClip(key);
                _graph.Connect(p.Cur, 0, p.Mixer, 1);
            }

            p.Key = key;
            p.Set = true;
            p.Start = now;
            p.Duration = Mathf.Max(0f, fade);
        }

        void UpdateWeights(float now, float mouthBlend)
        {
            foreach (var p in _parts)
            {
                float w = 1f;
                if (p == _parts[0]) w = mouthBlend;
                else if (p.Duration > 0f && now >= p.Start)
                    w = Mathf.Clamp01((now - p.Start) / p.Duration);
                p.Mixer.SetInputWeight(0, p.Prev.IsValid() ? 1f - w : 0f);
                p.Mixer.SetInputWeight(1, p.Cur.IsValid() ? w : 0f);
                if (w >= 1f && p.Prev.IsValid())
                {
                    _graph.Disconnect(p.Mixer, 0);
                    p.Prev.Destroy();
                    p.Prev = default;
                }
            }
        }

        public void Dispose()
        {
            if (_graph.IsValid()) _graph.Destroy();
            _lastNow = float.NaN;
            foreach (var p in _parts)
            {
                p.Prev = default;
                p.Cur = default;
                p.Set = false;
                p.Key = null;
            }
        }

        /// <summary>
        /// <c>an_chr0020_9001_face00_eyeL_close</c> becomes
        /// <c>face00_eyeL_close</c>; anything else is not an expression clip.
        /// </summary>
        static string ShortName(string clipName)
        {
            const string prefix = "an_";
            if (string.IsNullOrEmpty(clipName) || !clipName.StartsWith(prefix, StringComparison.Ordinal))
                return null;

            int face = clipName.IndexOf("_face", StringComparison.Ordinal);
            return face < 0 ? null : clipName.Substring(face + 1);
        }
    }
}
