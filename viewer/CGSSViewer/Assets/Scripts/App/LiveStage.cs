using System;
using System.Collections.Generic;
using System.Linq;
using CGSSViewer.Assets;
using CGSSViewer.Generated;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace CGSSViewer.App
{
    /// <summary>
    /// One live song: the game's own dance clip, played on an assembled idol.
    ///
    /// The song table is a TextAsset inside 3d_live.unity3d -- a CSV whose
    /// columns name the choreography prefab (cutt), the camera animation
    /// (camera) and the dance clip (chara_motion). Each names a bundle:
    /// 3d_cutt_Cutt, 3d_cutt_ac_camera, 3d_cutt_an_motion. This is why the
    /// viewer can list songs without the game's master data: the stage ships
    /// its own list.
    /// </summary>
    public sealed class LiveStage : IDisposable
    {
        /// <summary>One row of the song table.</summary>
        public sealed class Song
        {
            public int Id;
            public int MusicId;
            public string Cutt;
            public string Camera;
            public string Motion;
            public int Background;

            public string Label => Id + "  " + Cutt;
        }

        readonly BundleHost _host;
        readonly BundleIndex _index;

        Animation _anim;
        AnimationState _state;
        AnimationClip _clip;
        bool _playing;

        GameObject _stage;
        Animation _stageAnim;
        AnimationState _cameraState;
        Transform _cameraPos;
        Transform _cameraLook;
        GameObject _cameraRoot;
        AnimationClip _cameraClip;
        UnityEngine.Playables.PlayableGraph _cameraGraph;
        UnityEngine.Animations.AnimationClipPlayable _cameraPlayable;

        /// <summary>True when a stage prefab is in the scene.</summary>
        public bool HasStage => _stage != null;

        /// <summary>The stage root, for effects that ride with the geometry.</summary>
        public GameObject StageRoot => _stage;

        public IReadOnlyList<Song> Songs { get; private set; } = Array.Empty<Song>();
        public Song Current { get; private set; }
        public float Time { get; private set; }
        public float Length => _clip == null ? 0f : _clip.length;
        public string ClipName => _clip != null ? _clip.name : null;
        public bool Playing => _playing;
        public bool Loop { get; set; } = true;
        public float Speed { get; set; } = 1f;
        public string Error { get; private set; }

        public LiveStage(BundleIndex index, BundleHost host)
        {
            _index = index;
            _host = host;
        }

        /// <summary>Reads the song table out of the stage bundle.</summary>
        public bool LoadCatalog()
        {
            Error = null;
            var bundle = _host.Load(CgssBundles.LiveTableBundle);
            if (bundle == null)
            {
                Error = "3d_live.unity3d: will not load";
                return false;
            }

            var text = bundle.LoadAllAssets().OfType<TextAsset>().FirstOrDefault();
            if (text == null)
            {
                Error = "3d_live.unity3d: no song table inside";
                return false;
            }

            var songs = new List<Song>();
            var lines = text.text.Split('\n');
            if (lines.Length < 2)
            {
                Error = "song table is empty";
                return false;
            }

            var columns = Split(lines[0]);
            int Column(string name)
            {
                for (int i = 0; i < columns.Count; i++)
                    if (string.Equals(columns[i].Trim(), name, StringComparison.OrdinalIgnoreCase)) return i;
                return -1;
            }

            // The master music id column is not always called the same thing
            // across seasons, so look for a column whose name carries both
            // "music" and "id" rather than naming one exact header.
            int ColumnLike(params string[] parts)
            {
                for (int i = 0; i < columns.Count; i++)
                {
                    string name = columns[i].Trim();
                    bool all = true;
                    foreach (string part in parts)
                        if (name.IndexOf(part, StringComparison.OrdinalIgnoreCase) < 0) { all = false; break; }
                    if (all) return i;
                }
                return -1;
            }

            int id = Column("id"), cutt = Column("cutt"), camera = Column("camera"),
                motion = Column("chara_motion"), background = Column("bg");
            int music = ColumnLike("music", "id");
            if (music < 0) music = id;
            if (id < 0 || cutt < 0 || motion < 0)
            {
                Error = "song table has no id/cutt/chara_motion columns";
                return false;
            }

            foreach (string line in lines.Skip(1))
            {
                if (line.Trim().Length == 0) continue;
                var cells = Split(line);
                if (cells.Count <= Math.Max(id, Math.Max(cutt, motion))) continue;
                if (!int.TryParse(cells[id].Trim(), out int songId)) continue;

                string cuttName = cells[cutt].Trim();
                string motionName = cells[motion].Trim();
                if (cuttName.Length == 0 || motionName.Length == 0) continue;

                int musicId = 0;
                if (music >= 0 && music < cells.Count &&
                    int.TryParse(cells[music].Trim(), out int parsedMusic)) musicId = parsedMusic;

                songs.Add(new Song
                {
                    Id = songId,
                    MusicId = musicId,
                    Cutt = cuttName,
                    Camera = camera >= 0 && camera < cells.Count ? cells[camera].Trim() : "",
                    Motion = motionName,
                    Background = background >= 0 && background < cells.Count &&
                                 int.TryParse(cells[background].Trim(), out int bg) ? bg : 0,
                });
            }

            songs.Sort((a, b) => a.Id.CompareTo(b.Id));
            Songs = songs;
            if (songs.Count == 0)
            {
                Error = "song table had no usable rows";
                return false;
            }

            return true;
        }

        static List<string> Split(string line)
        {
            var cells = new List<string>();
            bool quoted = false;
            var cell = new System.Text.StringBuilder();
            foreach (char c in line)
            {
                if (c == '"') { quoted = !quoted; continue; }
                if (c == ',' && !quoted) { cells.Add(cell.ToString()); cell.Clear(); continue; }
                if (c == '\r') continue;
                cell.Append(c);
            }
            cells.Add(cell.ToString());
            return cells;
        }

        /// <summary>
        /// Plays a song on the character. The dance clip is authored against the
        /// body's own hierarchy, so the body prefab is the animation root -- the
        /// head rides along because it is parented under the body's neck.
        /// </summary>
        public bool Play(Song song, GameObject body)
        {
            Error = null;
            Stop();

            if (song == null) { Error = "no song"; return false; }
            if (body == null) { Error = "no body to dance"; return false; }

            // The motion column already carries the game's an_ prefix, so the
            // bundle is 3d_cutt_ + motion (3d_cutt_an_chr_son1001_01_legacy).
            string bundleName = "3d_cutt_" + song.Motion + ".unity3d";
            if (!_index.TryGet(bundleName, out var info) || !info.Present)
            {
                Error = bundleName + ": not in the cache";
                return false;
            }

            AssetBundle bundle;
            try
            {
                bundle = _host.Load(bundleName);
            }
            catch (Exception e)
            {
                Error = bundleName + ": " + e.Message;
                return false;
            }

            if (bundle == null)
            {
                Error = bundleName + ": will not load";
                return false;
            }

            _clip = bundle.LoadAllAssets().OfType<AnimationClip>().FirstOrDefault();
            if (_clip == null)
            {
                Error = bundleName + ": no AnimationClip inside";
                return false;
            }

            // Dance clips are marked legacy, and Playables refuse those, so the
            // clip is driven by the legacy Animation component instead. Its
            // bindings are paths under the body prefab, which is why the body
            // is the animation root.
            _anim = body.GetComponent<Animation>();
            if (_anim == null) _anim = body.AddComponent<Animation>();
            _anim.playAutomatically = false;
            _anim.wrapMode = Loop ? WrapMode.Loop : WrapMode.ClampForever;
            _anim.AddClip(_clip, "live");
            _anim.Play("live");

            _state = _anim["live"];
            _state.time = 0f;
            _state.speed = Mathf.Clamp(Speed, 0.1f, 4f);
            _anim.Sample();
            _playing = true;

            Current = song;
            Time = 0f;
            return true;
        }

        public void Pause() => _playing = false;

        public void Resume() => _playing = true;

        /// <summary>Moves the playhead, so the viewer can scrub.</summary>
        public void Seek(float time)
        {
            if (_anim == null || _state == null) return;
            Time = Mathf.Clamp(time, 0f, _clip.length);
            _state.time = Time;
            _anim.Sample();
            TickCamera();
        }

        /// <summary>Advances the clock. Called once a frame while playing.</summary>
        public void Tick(float delta)
        {
            if (_anim == null || _state == null) return;

            // The Animation component owns the clock while it runs, so pausing
            // is a matter of freezing its speed and reading the time back.
            _anim.wrapMode = Loop ? WrapMode.Loop : WrapMode.ClampForever;
            _state.speed = _playing ? Mathf.Clamp(Speed, 0.1f, 4f) : 0f;
            if (!Loop && _playing && _clip != null && _state.time >= _clip.length)
            {
                _playing = false;
                _state.speed = 0f;
            }
            Time = _state.time;
            TickCamera();
        }

        public void Stop()
        {
            if (_anim != null)
            {
                _anim.Stop();
                UnityEngine.Object.Destroy(_anim);
            }
            _anim = null;
            _state = null;
            _clip = null;
            _playing = false;
            Current = null;
            Time = 0f;
        }

        /// <summary>
        /// Puts the song's stage in the scene: the choreography rig (which holds
        /// the dancer slots and the camera rig) and the stage geometry.
        ///
        /// The camera animation is played on the rig at the same playhead as the
        /// dance, so <see cref="CameraPose"/> gives the shot the game would cut
        /// to at that moment in the song.
        /// </summary>
        public bool LoadStage(Song song)
        {
            ClearStage();
            if (song == null) return false;

            var rigBundle = TryLoad(CuttBundle(song));
            var rigPrefab = rigBundle?.LoadAllAssets().OfType<GameObject>().FirstOrDefault();
            if (rigPrefab != null)
            {
                _stage = UnityEngine.Object.Instantiate(rigPrefab);
                _stage.name = "live rig";
                foreach (var renderer in _stage.GetComponentsInChildren<Renderer>(true))
                    renderer.enabled = false;                       // bones only

                // The clip's binding paths are CameraRig/Positions and
                // CameraRig/LookAt, so its Animator must sit on the prefab root.
                _cameraRoot = _stage;
                _cameraPos = Descend(_stage.transform, "CameraRig", "Positions");
                _cameraLook = Descend(_stage.transform, "CameraRig", "LookAt");
                LoadCameraClip(song);
            }

            string stageName = "3d_stage_" + song.Background + ".unity3d";
            var stageBundle = TryLoad(stageName);
            var stagePrefab = stageBundle?.LoadAllAssets().OfType<GameObject>().FirstOrDefault();
            if (stagePrefab != null)
            {
                var geometry = UnityEngine.Object.Instantiate(stagePrefab);
                geometry.name = "live stage " + song.Background;

                var textures = _host.Textures(stageName);
                foreach (var renderer in geometry.GetComponentsInChildren<Renderer>(true))
                {
                    var material = CharacterBuilder.NewMaterial(textures.FirstOrDefault());
                    var slots = Mathf.Max(1, renderer.sharedMaterials.Length);
                    renderer.sharedMaterials = Enumerable.Repeat(material, slots).ToArray();
                }

                if (_stage == null) _stage = geometry;
                else geometry.transform.SetParent(_stage.transform, false);
            }

            Debug.Log($"[live] stage rig={(_stage != null)} geometry={stagePrefab != null} " +
                      $"camera={(_cameraClip != null ? _cameraClip.name : "none")}");
            return _stage != null;
        }

        /// <summary>
        /// The camera's pose at the current playhead. False when the song has no
        /// camera animation, in which case the viewer keeps its own orbit.
        /// </summary>
        public bool CameraPose(out Vector3 position, out Quaternion rotation)
        {
            position = Vector3.zero;
            rotation = Quaternion.identity;
            if (_cameraPos == null) return false;

            position = _cameraPos.position;
            Vector3 look = _cameraLook != null ? _cameraLook.position : Vector3.zero;
            Vector3 forward = look - position;
            if (forward.sqrMagnitude < 1e-5f) return false;

            rotation = Quaternion.LookRotation(forward, Vector3.up);
            return true;
        }

        void LoadCameraClip(Song song)
        {
            if (string.IsNullOrEmpty(song.Camera)) return;

            var bundle = TryLoad("3d_cutt_ac_" + song.Camera + ".unity3d");
            if (bundle == null) return;

            var assets = bundle.LoadAllAssets();
            _cameraClip = assets.OfType<AnimationClip>().FirstOrDefault();
            if (_cameraClip == null)
                _cameraClip = assets.OfType<RuntimeAnimatorController>()
                    .SelectMany(c => c.animationClips).FirstOrDefault();
            if (_cameraClip == null) return;

            var root = _cameraRoot != null ? _cameraRoot : _stage;

            if (_cameraClip.legacy)
            {
                _stageAnim = root.GetComponent<Animation>();
                if (_stageAnim == null) _stageAnim = root.AddComponent<Animation>();
                _stageAnim.playAutomatically = false;
                _stageAnim.wrapMode = WrapMode.Loop;
                _stageAnim.AddClip(_cameraClip, "camera");
                _stageAnim.Play("camera");
                _cameraState = _stageAnim["camera"];
                _cameraState.speed = 0f;
            }
            else
            {
                var animator = root.GetComponent<Animator>();
                if (animator == null) animator = root.AddComponent<Animator>();
                _cameraGraph = UnityEngine.Playables.PlayableGraph.Create("camera");
                _cameraPlayable = UnityEngine.Animations.AnimationClipPlayable.Create(_cameraGraph, _cameraClip);
                var output = UnityEngine.Animations.AnimationPlayableOutput.Create(_cameraGraph, "cam", animator);
                output.SetSourcePlayable(_cameraPlayable);
                _cameraGraph.Play();
                _cameraGraph.Evaluate(0f);
            }

            Debug.Log($"[cam] {_cameraClip.name} len={_cameraClip.length:F2}s legacy={_cameraClip.legacy} " +
                      $"root={root.name} state={(_cameraState != null ? "legacy" : "graph")}");

            // Prove the clip actually drives the rig: a still camera means the
            // bindings do not resolve against this hierarchy.
            for (int i = 0; i < 2; i++)
            {
                float t = i == 0 ? 0f : Mathf.Min(_cameraClip.length * 0.5f, 30f);
                if (_cameraState != null) { _cameraState.time = t; _stageAnim.Sample(); }
                else { _cameraPlayable.SetTime(t); _cameraGraph.Evaluate(0f); }

                Debug.Log($"[cam]   t={t:F1} pos={(_cameraPos != null ? _cameraPos.position.ToString() : "none")} " +
                          $"look={(_cameraLook != null ? _cameraLook.position.ToString() : "none")}");
            }

            if (_cameraState != null) { _cameraState.time = 0f; _stageAnim.Sample(); }
            else { _cameraPlayable.SetTime(0f); _cameraGraph.Evaluate(0f); }
        }

        /// <summary>Moves the stage's camera to the song's playhead.</summary>
        void TickCamera()
        {
            if (_cameraClip == null) return;

            float t = Mathf.Repeat(Time, Mathf.Max(0.01f, _cameraClip.length));
            if (_cameraGraph.IsValid())
            {
                _cameraPlayable.SetTime(t);
                _cameraGraph.Evaluate(0f);
            }
            else if (_cameraState != null)
            {
                _cameraState.time = t;
                _stageAnim.Sample();
            }
        }

        public void ClearStage()
        {
            if (_cameraGraph.IsValid()) _cameraGraph.Destroy();
            _cameraGraph = default;

            if (_stage != null) UnityEngine.Object.Destroy(_stage);
            _stage = null;
            _stageAnim = null;
            _cameraState = null;
            _cameraClip = null;
            _cameraPos = null;
            _cameraLook = null;
            _cameraRoot = null;
        }

        /// <summary>
        /// The formation the choreography expects: where each dancer stands.
        /// The rig carries a CharacterStandPos node with a child per slot.
        /// </summary>
        public IReadOnlyList<(string name, Vector3 position)> Formation()
        {
            var result = new List<(string, Vector3)>();
            if (_stage == null) return result;

            var stand = _stage.GetComponentsInChildren<Transform>(true)
                .FirstOrDefault(t => t.name == "CharacterStandPos");
            if (stand == null) return result;

            for (int i = 0; i < stand.childCount; i++)
            {
                var child = stand.GetChild(i);
                result.Add((child.name, child.localPosition));
            }

            return result;
        }

        /// <summary>Cutt_Absolute -> 3d_cutt_absolute.unity3d.</summary>
        static string CuttBundle(Song song)
        {
            string key = song.Cutt;
            if (key.StartsWith("Cutt_", StringComparison.OrdinalIgnoreCase)) key = key.Substring(5);
            return "3d_cutt_" + key.ToLowerInvariant() + ".unity3d";
        }

        static Transform Descend(Transform root, params string[] path)
        {
            var at = root;
            foreach (string name in path)
            {
                if (at == null) return null;
                at = at.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == name);
            }
            return at;
        }

        AssetBundle TryLoad(string name)
        {
            try
            {
                if (!_index.TryGet(name, out var info) || !info.Present) return null;
                return _host.Load(name);
            }
            catch (Exception)
            {
                return null;
            }
        }

        public void Dispose()
        {
            Stop();
            ClearStage();
        }
    }
}
