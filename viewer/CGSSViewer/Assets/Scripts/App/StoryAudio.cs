using System;
using System.Collections.Generic;
using System.IO;
using CGSSViewer.Assets;
using UnityEngine;

namespace CGSSViewer.App
{
    /// <summary>
    /// Plays BGM, character voice, and SE cues for CGSS story scripts.
    ///
    /// CGSS stores story voice in <c>c/story_&lt;id&gt;.acb</c> (indexed by
    /// <c>voice_N</c>), BGM in <c>b/bgm_*.acb</c>, and commu sound effects in
    /// <c>s/se_*.acb</c>. All three use CRI HCA cipher-56 decrypted at runtime
    /// by <see cref="AcbAudio"/> using <c>CgssFormat.CriHcaKey</c>.
    /// </summary>
    public sealed class StoryAudio : IDisposable
    {
        const int MaxCachedSeClips = 64;

        readonly BundleHost _host;
        readonly AudioSource _bgm;
        readonly AudioSource _voice;
        readonly AudioSource _se;

        readonly Dictionary<int, AudioClip> _voiceClips = new Dictionary<int, AudioClip>();
        readonly Dictionary<string, AcbAudio> _seBanks = new Dictionary<string, AcbAudio>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, AudioClip> _seClips = new Dictionary<string, AudioClip>(StringComparer.OrdinalIgnoreCase);
        readonly Queue<string> _seClipOrder = new Queue<string>();

        AcbAudio _bank;
        int _bankStoryId = -1;
        int _lastVoiceCue = -1;
        string _bgmName;
        AudioClip _bgmClip;
        bool _muted;
        float _bgmVolume = 0.40f;
        float _voiceVolume = 1.0f;
        float _seVolume = 0.70f;

        public string Status { get; private set; } = "story audio idle";
        public bool HasVoiceBank => _bank != null;
        public int VoiceCueCount => _bank?.Count ?? 0;
        public bool HasBgm => _bgmClip != null && _bgm != null && _bgm.isPlaying;
        public string CurrentBgmName => _bgmName;
        public bool IsVoicePlaying => _voice != null && _voice.isPlaying;
        public bool HasCurrentVoice => _lastVoiceCue >= 0 && _bank != null && _lastVoiceCue < _bank.Count;

        public bool Muted
        {
            get => _muted;
            set
            {
                _muted = value;
                ApplyVolumes();
            }
        }

        public float BgmVolume
        {
            get => _bgmVolume;
            set { _bgmVolume = Mathf.Clamp01(value); ApplyVolumes(); }
        }

        public float VoiceVolume
        {
            get => _voiceVolume;
            set { _voiceVolume = Mathf.Clamp01(value); ApplyVolumes(); }
        }

        public StoryAudio(GameObject host, BundleHost bundleHost)
        {
            _host = bundleHost;

            _bgm = host.AddComponent<AudioSource>();
            _bgm.playOnAwake = false;
            _bgm.loop = true;

            _voice = host.AddComponent<AudioSource>();
            _voice.playOnAwake = false;
            _voice.loop = false;

            _se = host.AddComponent<AudioSource>();
            _se.playOnAwake = false;
            _se.loop = false;

            ApplyVolumes();
        }

        void ApplyVolumes()
        {
            if (_bgm != null) _bgm.volume = _muted ? 0f : _bgmVolume;
            if (_voice != null) _voice.volume = _muted ? 0f : _voiceVolume;
            if (_se != null) _se.volume = _muted ? 0f : _seVolume;
        }

        /// <summary>
        /// Opens the story's voice bank once, preferring <paramref name="voiceBankOverride"/>
        /// (from script <c>cmd=61</c>) when present and falling back to <paramref name="storyId"/>.
        /// </summary>
        public void LoadStory(int storyId, int voiceBankOverride = 0)
        {
            int targetId = voiceBankOverride > 0 ? voiceBankOverride : storyId;
            if (targetId <= 0) return;

            Stop();
            _lastVoiceCue = -1;

            if (targetId == _bankStoryId && _bank != null)
            {
                Status = $"story_{targetId:D7}.acb: {_bank.Count} voice cues";
                return;
            }

            ClearVoiceClips();
            _bank?.Dispose();
            _bank = null;
            _bankStoryId = targetId;

            string name = $"c/story_{targetId:D7}.acb";
            if (!_host.Has(name) && storyId > 0 && storyId != targetId)
            {
                string fallback = $"c/story_{storyId:D7}.acb";
                if (_host.Has(fallback))
                {
                    name = fallback;
                    _bankStoryId = storyId;
                }
            }

            if (!_host.Has(name))
            {
                Status = $"{Path.GetFileName(name)}: no voice bank in cache";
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

        /// <summary>Synchronizes BGM, plays any SE cue, and starts/stops voice for the active line.</summary>
        public void PlayLine(StoryScript.Line line)
        {
            if (line == null) return;

            if (line.StopBgm)
            {
                StopBgm();
            }
            else if (!string.IsNullOrEmpty(line.Bgm))
            {
                string targetBundle = BgmBundle(line.Bgm);
                if (!string.IsNullOrEmpty(targetBundle) &&
                    (!string.Equals(targetBundle, _bgmName, StringComparison.OrdinalIgnoreCase) || !_bgm.isPlaying))
                {
                    PlayBgm(line.Bgm);
                }
            }

            if (!string.IsNullOrEmpty(line.SeBank))
                PlaySe(line.SeBank, line.SeCue);

            if (line.VoiceCue >= 0)
            {
                _lastVoiceCue = line.VoiceCue;
                PlayVoice(line.VoiceCue);
            }
            else
            {
                _lastVoiceCue = -1;
                if (_voice != null && _voice.isPlaying) _voice.Stop();
            }
        }

        public bool ReplayVoice()
        {
            return _lastVoiceCue >= 0 && PlayVoice(_lastVoiceCue);
        }

        public bool PlayBgm(string resource)
        {
            string name = BgmBundle(resource);
            if (name == null)
            {
                Debug.Log($"[story-audio] no BGM mapping for '{resource}'");
                return false;
            }

            if (string.Equals(name, _bgmName, StringComparison.OrdinalIgnoreCase) && _bgm.isPlaying)
                return true;

            StopBgm();
            _bgmName = name;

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
            ApplyVolumes();
            Status = $"{Path.GetFileName(name)}  ·  {_bgmClip.length:F1}s";
            Debug.Log("[story-audio] BGM " + Status);
            return true;
        }

        public void StopBgm()
        {
            if (_bgm != null)
            {
                _bgm.Stop();
                _bgm.clip = null;
            }
            _bgmName = null;
            if (_bgmClip != null)
            {
                UnityEngine.Object.Destroy(_bgmClip);
                _bgmClip = null;
            }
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
            ApplyVolumes();
            _voice.Play();
            return true;
        }

        public bool PlaySe(string seBank, string cueName)
        {
            string bundle = SeBundle(seBank);
            if (string.IsNullOrEmpty(bundle) || !_host.Has(bundle)) return false;

            string key = bundle + "|" + (cueName ?? "0");
            if (!_seClips.TryGetValue(key, out AudioClip clip))
            {
                if (!_seBanks.TryGetValue(bundle, out AcbAudio bank))
                {
                    try
                    {
                        bank = AcbAudio.FromBytes(_host.ReadRaw(bundle), bundle);
                        _seBanks[bundle] = bank;
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning($"[story-audio] SE bank {bundle}: {e.Message}");
                        return false;
                    }
                }

                if (bank == null || bank.Count == 0) return false;

                try
                {
                    clip = !string.IsNullOrEmpty(cueName)
                        ? bank.DecodeByName(cueName)
                        : bank.Decode(0);
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[story-audio] SE {bundle}/{cueName}: {e.Message}");
                    return false;
                }

                if (clip == null) return false;

                if (_seClips.Count >= MaxCachedSeClips && _seClipOrder.Count > 0)
                {
                    string oldest = _seClipOrder.Dequeue();
                    if (_seClips.TryGetValue(oldest, out AudioClip oldClip))
                    {
                        _seClips.Remove(oldest);
                        if (oldClip != null) UnityEngine.Object.Destroy(oldClip);
                    }
                }
                _seClips[key] = clip;
                _seClipOrder.Enqueue(key);
            }

            ApplyVolumes();
            _se.PlayOneShot(clip, _muted ? 0f : _seVolume);
            return true;
        }

        public void Stop()
        {
            StopBgm();
            if (_voice != null)
            {
                _voice.Stop();
                _voice.clip = null;
            }
            if (_se != null)
                _se.Stop();
            _lastVoiceCue = -1;
        }

        void ClearVoiceClips()
        {
            foreach (var clip in _voiceClips.Values)
                if (clip != null) UnityEngine.Object.Destroy(clip);
            _voiceClips.Clear();
        }

        void ClearSeCache()
        {
            foreach (var clip in _seClips.Values)
                if (clip != null) UnityEngine.Object.Destroy(clip);
            _seClips.Clear();
            _seClipOrder.Clear();

            foreach (var bank in _seBanks.Values)
                bank?.Dispose();
            _seBanks.Clear();
        }

        /// <summary>
        /// Maps a script BGM path to a cache ACB path:
        /// <c>bgm/bgm_commu_regular</c> -> <c>b/bgm_commu_regular.acb</c>.
        /// </summary>
        public static string BgmBundle(string resource)
        {
            if (string.IsNullOrEmpty(resource)) return null;
            string name = resource.Trim();
            if (name.Length == 0 ||
                string.Equals(name, "stop", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "none", StringComparison.OrdinalIgnoreCase))
                return null;

            if (name.EndsWith(".acb", StringComparison.OrdinalIgnoreCase))
                return name;
            if (name.StartsWith("bgm/", StringComparison.OrdinalIgnoreCase))
                return "b/" + name.Substring(4) + ".acb";
            if (name.StartsWith("se/", StringComparison.OrdinalIgnoreCase))
                return "s/" + name.Substring(3) + ".acb";
            if (name.StartsWith("b/", StringComparison.OrdinalIgnoreCase))
                return name + ".acb";
            return "b/" + name + ".acb";
        }

        public static string SeBundle(string seBank)
        {
            if (string.IsNullOrEmpty(seBank)) return null;
            string name = seBank.Trim();
            if (name.Length == 0) return null;
            if (name.EndsWith(".acb", StringComparison.OrdinalIgnoreCase))
                return name;
            if (name.StartsWith("se/", StringComparison.OrdinalIgnoreCase))
                return "s/" + name.Substring(3) + ".acb";
            if (name.StartsWith("s/", StringComparison.OrdinalIgnoreCase))
                return name + ".acb";
            return "s/" + name + ".acb";
        }

        public void Dispose()
        {
            Stop();
            ClearVoiceClips();
            ClearSeCache();
            _bank?.Dispose();
            _bank = null;
        }
    }
}
