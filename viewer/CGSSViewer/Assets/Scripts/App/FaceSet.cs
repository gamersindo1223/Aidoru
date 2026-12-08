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
    /// A head bundle holds 58 AnimationClips named
    /// <c>an_&lt;head&gt;_face00_eyeL_close</c>, <c>..._mouth_a</c> and so on,
    /// all one frame long. The clips translate the face bones, so an expression
    /// is a choice of three clips — left eye, right eye, mouth — played
    /// together. Unity never exposes those clips by name, but the head's
    /// AnimatorController references every one of them, and loading the
    /// controller loads the clips with it.
    /// </summary>
    public sealed class FaceSet : IDisposable
    {
        /// <summary>Short name -> clip, e.g. face00_eyeL_close.</summary>
        readonly Dictionary<string, AnimationClip> _clips = new Dictionary<string, AnimationClip>(StringComparer.Ordinal);

        readonly Animator _animator;
        readonly Transform[] _bones;
        readonly Vector3[] _restPositions;
        readonly Quaternion[] _restRotations;
        readonly Vector3[] _restScales;

        PlayableGraph _graph;
        bool _playing;
        string _curL, _curR, _curM;
        bool _hasApplied;

        FaceSet(Animator animator, IEnumerable<AnimationClip> clips)
        {
            _animator = animator;
            foreach (var clip in clips)
            {
                string key = ShortName(clip.name);
                if (key != null) _clips[key] = clip;
            }

            // Every bone the face clips can touch, with its resting pose, so a
            // new expression starts from the same place the last one ended.
            var bones = new List<Transform>();
            foreach (var t in animator.GetComponentsInChildren<Transform>(true))
                if (IsFaceBone(t.name)) bones.Add(t);

            _bones = bones.ToArray();
            _restPositions = _bones.Select(t => t.localPosition).ToArray();
            _restRotations = _bones.Select(t => t.localRotation).ToArray();
            _restScales = _bones.Select(t => t.localScale).ToArray();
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

        public bool HasClip(string key) => !string.IsNullOrEmpty(key) && _clips.ContainsKey(key);

        /// <summary>
        /// The expressions the viewer offers, each a clip triple. face00 is the
        /// head's own set of eye and mouth shapes; the numbered sets (01, 02,
        /// 10, 11, 12) are fixed alternative faces — a wink, a closed smile —
        /// that come as a package rather than as separate parts.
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
        /// Poses the face with three clips. Each may be null to leave that part
        /// at rest. Returns false when a clip is missing.
        /// </summary>
        public bool Apply(string leftEye, string rightEye, string mouth)
        {
            if (_hasApplied && leftEye == _curL && rightEye == _curR && mouth == _curM)
                return true;

            var chosen = new List<AnimationClip>();
            foreach (string key in new[] { leftEye, rightEye, mouth })
            {
                if (string.IsNullOrEmpty(key)) continue;
                if (!_clips.TryGetValue(key, out var clip))
                {
                    Debug.LogWarning($"[face] no clip {key}");
                    return false;
                }
                chosen.Add(clip);
            }

            Stop();
            Restore();
            _curL = leftEye;
            _curR = rightEye;
            _curM = mouth;
            _hasApplied = true;

            if (chosen.Count == 0) return true;

            _graph = PlayableGraph.Create("face");
            var mixer = AnimationLayerMixerPlayable.Create(_graph, chosen.Count);
            for (int i = 0; i < chosen.Count; i++)
            {
                var playable = AnimationClipPlayable.Create(_graph, chosen[i]);
                playable.SetApplyFootIK(false);
                _graph.Connect(playable, 0, mixer, i);
                mixer.SetInputWeight(i, 1f);
            }

            var output = AnimationPlayableOutput.Create(_graph, "face", _animator);
            output.SetSourcePlayable(mixer);
            _graph.Play();
            _graph.Evaluate(chosen.Max(c => c.length) * 0.5f);
            _playing = true;
            return true;
        }

        void Restore()
        {
            for (int i = 0; i < _bones.Length; i++)
            {
                var bone = _bones[i];
                if (bone == null) continue;
                bone.localPosition = _restPositions[i];
                bone.localRotation = _restRotations[i];
                bone.localScale = _restScales[i];
            }
        }

        void Stop()
        {
            if (_playing && _graph.IsValid())
            {
                _graph.Stop();
                _graph.Destroy();
            }
            _playing = false;
        }

        public void Dispose()
        {
            Stop();
            if (_graph.IsValid()) _graph.Destroy();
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

        static bool IsFaceBone(string name)
        {
            return name.StartsWith("Eye", StringComparison.Ordinal) ||
                   name.StartsWith("Eyebrow", StringComparison.Ordinal) ||
                   name.StartsWith("Eyelashes", StringComparison.Ordinal) ||
                   name.StartsWith("Mouth", StringComparison.Ordinal) ||
                   name.StartsWith("Tooth", StringComparison.Ordinal) ||
                   name.StartsWith("Cheek", StringComparison.Ordinal) ||
                   name == "Nose";
        }
    }
}
