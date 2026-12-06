using System;
using System.Collections.Generic;
using System.IO;
using CGSSViewer.Assets;
using UnityEngine;

namespace CGSSViewer.App
{
    /// <summary>
    /// Plays the BGM and voice cues a story script names.
    ///
    /// CGSS keeps story voice in one ACB per story (`c/story_&lt;id&gt;.acb`)
    /// whose subsong index is the `voice_N` cue, and BGM in `b/bgm_*.acb`.
    /// Both are decoded on demand by <see cref="AcbAudio"/>; nothing is
    /// pre-exported and no CRI runtime ships with the game.
    /// </summary>
    public sealed class StoryAudio : IDisposable
    {
        readonly BundleHost _host;
        readonly AudioSource _bgm;
        readonly AudioSource _voice;
        readonly Dictionary<int, AudioClip> _voiceClips = new Dictionary<int, AudioClip>();

        AcbAudio _bank;
        int _storyId = -1;
        string _bgmName;
        AudioClip _bgmClip;

        public string Status { get; private set; } = "story audio idle";
        public bool HasVoiceBank => _bank != null;
        public bool HasBgm => _bgmClip != null;

        public StoryAudio(GameObject host, BundleHost bundleHost)
        {
            _host = bundleHost;
            _bgm = host.AddComponent<AudioSource>();
            _bgm.playOnAwake = false;
            _bgm.loop = true;
            _bgm.volume = 0.45f;

            _voice = host.AddComponent<AudioSource>();
            _voice.playOnAwake = false;
            _voice.loop = false;
            _voice.volume = 1f;
        }

        /// <summary>Opens the story's voice bank once; a missing bank is not fatal.</summary>
        public void LoadStory(int storyId)
        {
            if (storyId <= 0 || storyId == _storyId) return;

            Stop();
            ClearVoiceClips();
            _bank?.Dispose();
            _bank = null;
            _storyId = storyId;

            string name = $"c/story_{storyId:D7}.acb";
            if (!_host.Has(name))
            {
                Status = $"{name}: no voice bank in the cache";
                Debug.Log("[story-audio] " + Status);
                return;
            }

            try
            {
                _bank = AcbAudio.FromBytes(_host.ReadRaw(name), name);
                Status = $"{Path.GetFileName(name)}: {_bank.Count} voice cues";
                Debug.Log("[story-audio] " + Status);
            }
            catch (Exception e)
            {
                Status = $"{name}: {e.Message}";
                Debug.LogWarning("[story-audio] " + Status);
            }
        }

        /// <summary>Starts the line's BGM (when it changes) and its voice cue.</summary>
        public void PlayLine(StoryScript.Line line)
        {
            if (line == null) return;

            if (!string.IsNullOrEmpty(line.Bgm) &&
                !string.Equals(line.Bgm, _bgmName, StringComparison.Ordinal))
                PlayBgm(line.Bgm);

            if (line.VoiceCue >= 0) PlayVoice(line.VoiceCue);
        }

        public bool PlayBgm(string resource)
        {
            string name = BgmBundle(resource);
            if (name == null)
            {
                Debug.Log($"[story-audio] no BGM mapping for {resource}");
                return false;
            }

            if (string.Equals(name, _bgmName, StringComparison.Ordinal) && _bgm.isPlaying)
                return true;

            _bgm.Stop();
            _bgmName = name;
            if (_bgmClip != null)
            {
                UnityEngine.Object.Destroy(_bgmClip);
                _bgmClip = null;
            }

            if (!_host.Has(name))
            {
                Debug.Log($"[story-audio] {name}: not in the cache");
                return false;
            }

            try
            {
                using (var bank = AcbAudio.FromBytes(_host.ReadRaw(name), name))
                {
                    if (bank.Count == 0) return false;
                    _bgmClip = bank.Decode(0);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[story-audio] {name}: {e.Message}");
                return false;
            }

            if (_bgmClip == null) return false;
            _bgm.clip = _bgmClip;
            _bgm.Play();
            Status = $"{Path.GetFileName(name)}  ·  {_bgmClip.length:F1}s";
            Debug.Log("[story-audio] BGM " + Status);
            return true;
        }

        public bool PlayVoice(int cue)
        {
            if (_bank == null || cue < 0 || cue >= _bank.Count) return false;

            if (!_voiceClips.TryGetValue(cue, out AudioClip clip))
            {
                try
                {
                    clip = _bank.Decode(cue);
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[story-audio] voice {cue}: {e.Message}");
                    return false;
                }

                if (clip == null) return false;
                _voiceClips[cue] = clip;
            }

            _voice.Stop();
            _voice.clip = clip;
            _voice.Play();
            return true;
        }

        public void Stop()
        {
            _bgm.Stop();
            _voice.Stop();
            _bgm.clip = null;
            _voice.clip = null;
            _bgmName = null;
        }

        void ClearVoiceClips()
        {
            foreach (var clip in _voiceClips.Values)
                if (clip != null) UnityEngine.Object.Destroy(clip);
            _voiceClips.Clear();
        }

        /// <summary>
        /// `bgm/bgm_commu_regular` -> `b/bgm_commu_regular.acb`;
        /// `se/foo` -> `s/foo.acb`. Anything already ending in `.acb` is left alone.
        /// </summary>
        public static string BgmBundle(string resource)
        {
            if (string.IsNullOrEmpty(resource)) return null;
            string name = resource.Trim();
            if (name.EndsWith(".acb", StringComparison.OrdinalIgnoreCase))
                return name;

            if (name.StartsWith("bgm/", StringComparison.Ordinal))
                return "b/" + name.Substring(4) + ".acb";
            if (name.StartsWith("se/", StringComparison.Ordinal))
                return "s/" + name.Substring(3) + ".acb";
            if (name.StartsWith("b/", StringComparison.Ordinal))
                return name + ".acb";
            return "b/" + name + ".acb";
        }

        public void Dispose()
        {
            Stop();
            ClearVoiceClips();
            _bank?.Dispose();
            _bank = null;
            if (_bgmClip != null)
            {
                UnityEngine.Object.Destroy(_bgmClip);
                _bgmClip = null;
            }
        }
    }
}
