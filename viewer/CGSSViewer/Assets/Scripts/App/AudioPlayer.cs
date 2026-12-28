using System;
using System.Collections;
using System.IO;
using CGSSViewer.Assets;
using UnityEngine;
using UnityEngine.Networking;

namespace CGSSViewer.App
{
    /// <summary>
    /// Plays a song's pre-decoded audio beside the MV.
    ///
    /// The game's `l/song_*.acb` files hold CRI HCA streams, which Unity cannot
    /// decode. `tools/export_song_audio.py` converts them to OGG Vorbis once,
    /// offline; this class just streams those files from `viewer/Data/audio`.
    /// No ACB/audio decoder is needed at runtime.
    /// </summary>
    public sealed class AudioPlayer
    {
        readonly AudioSource _source;
        string _file;

        public AudioPlayer(GameObject host)
        {
            _source = host.AddComponent<AudioSource>();
            _source.playOnAwake = false;
            _source.loop = false;
            _source.volume = 0.8f;
        }

        public bool HasAudio(int musicId) => File.Exists(PathFor(musicId));
        public bool HasClip => _source.clip != null;

        public static string PathFor(int musicId) =>
            Path.Combine(ViewerPaths.Data, "audio", $"song_{musicId:D4}.ogg");

        public string Status => _source.clip == null
            ? "no audio"
            : $"{Path.GetFileName(_file)} {_source.time:F3}/{_source.clip.length:F1}s" +
              (_source.isPlaying ? "" : " (paused)");

        /// <summary>Load the clip; Sync starts it at the current transport position.</summary>
        public IEnumerator Play(int musicId)
        {
            _source.Stop();
            _source.clip = null;
            _file = PathFor(musicId);
            if (!File.Exists(_file))
            {
                Debug.Log($"[audio] no {_file}; run tools/export_song_audio.py");
                yield break;
            }

            var uri = new Uri(Path.GetFullPath(_file)).AbsoluteUri;
            using (var request = UnityWebRequestMultimedia.GetAudioClip(uri, AudioType.OGGVORBIS))
            {
                yield return request.SendWebRequest();
                if (request.result != UnityWebRequest.Result.Success)
                {
                    Debug.Log($"[audio] {_file}: {request.error}");
                    yield break;
                }

                var clip = DownloadHandlerAudioClip.GetContent(request);
                if (clip == null)
                {
                    Debug.Log($"[audio] {_file}: no clip");
                    yield break;
                }

                _source.clip = clip;
                Debug.Log($"[audio] {Path.GetFileName(_file)} {clip.length:F2}s");
            }
        }

        /// <summary>Keeps audio aligned with the animation transport.</summary>
        public void Sync(bool playing, float time, float speed)
        {
            var clip = _source.clip;
            if (!clip) return;
            // Dance clips can outlast the recording. Never replay the intro in the tail.
            if (!playing || time >= clip.length)
            {
                if (_source.isPlaying) _source.Pause();
                return;
            }
            _source.pitch = speed;
            int sample = Mathf.Clamp(Mathf.RoundToInt(time * clip.frequency), 0, clip.samples - 1);
            // Allow two video frames of mixer jitter, also at slow playback speeds.
            if (!_source.isPlaying || Mathf.Abs(_source.timeSamples - sample) > clip.frequency * speed * 2f / CuttTimeline.TargetFps)
                _source.timeSamples = sample;
            if (!_source.isPlaying) _source.Play();
        }

        public void Stop()
        {
            _source.Stop();
            _source.clip = null;
            _file = null;
        }
    }
}
