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
            : $"{Path.GetFileName(_file)} {_source.time:F1}/{_source.clip.length:F1}s" +
              (_source.isPlaying ? "" : " (paused)");

        /// <summary>Loads and starts one song; missing audio is not an error.</summary>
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
                _source.time = 0f;
                _source.Play();
                Debug.Log($"[audio] {Path.GetFileName(_file)} {clip.length:F2}s");
            }
        }

        /// <summary>Keeps audio aligned with the animation transport.</summary>
        public void Sync(bool playing, float time)
        {
            if (_source.clip == null) return;
            if (playing && !_source.isPlaying) _source.Play();
            else if (!playing && _source.isPlaying) _source.Pause();

            if (Mathf.Abs(_source.time - time) > 0.3f && time < _source.clip.length)
                _source.time = Mathf.Max(0f, time);
        }

        public void Stop()
        {
            _source.Stop();
            _source.clip = null;
            _file = null;
        }
    }
}
