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
            => Apply(leftEye, rightEye, mouth, 0f, 0f, 0f);

        /// <summary>
        /// Poses the face, crossfading each changed part over its duration
        /// (seconds, measured on the caller's clock <paramref name="now"/>).
        /// </summary>
        public bool Apply(string leftEye, string rightEye, string mouth, float now, float eyeFade, float mouthFade)
        {
            foreach (string key in new[] { leftEye, rightEye, mouth })
            {
                if (!string.IsNullOrEmpty(key) && !_clips.ContainsKey(key))
                {
                    Debug.LogWarning($"[face] no clip {key}");
                    return false;
                }
            }

            EnsureGraph();
            // Discontinuous timeline jumps (initial pose, scrubbing, --seek) must snap
            // directly to the target expression rather than stalling at fade alpha = 0.
            bool snap = float.IsNaN(_lastNow) || now < _lastNow - 0.001f || (now - _lastNow) > 0.25f;
            _lastNow = now;
            if (snap)
            {
                eyeFade = 0f;
                mouthFade = 0f;
            }
            SetPart(_parts[0], mouth, now, mouthFade);
            SetPart(_parts[1], rightEye, now, eyeFade);
            SetPart(_parts[2], leftEye, now, eyeFade);
            UpdateWeights(now);
            _graph.Evaluate(0f);
            return true;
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
            if (p.Set && string.Equals(p.Key, key, StringComparison.Ordinal)) return;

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

        void UpdateWeights(float now)
        {
            foreach (var p in _parts)
            {
                float w = 1f;
                if (p.Duration > 0f && now >= p.Start)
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
