using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using Unity.Collections;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace CGSSViewer.App
{
    /// <summary>
    /// Captures clean, HUD-free video frames directly from a Unity <see cref="Camera"/>.
    ///
    /// Pipes raw RGB24 frames to <c>ffmpeg</c> (discovered dynamically via <c>PATH</c> or
    /// <c>FFMPEG_PATH</c>) to encode H.264 <c>.mp4</c> (<c>yuv420p</c>, <c>+faststart</c>),
    /// optionally muxing the active song's OGG audio track on stop with frame-accurate
    /// start offset. Falls back cleanly to a PNG frame sequence when <c>ffmpeg</c> is absent.
    /// </summary>
    public sealed class VideoRecorder : IDisposable
    {
        static bool _ffmpegProbed;
        static string _ffmpegPath;

        Camera _cam;
        RenderTexture _hdrRt;
        RenderTexture _ldrRt;
        Texture2D _readTex;
        byte[] _frameBytes;

        Process _ffmpeg;
        Stream _ffmpegStdin;
        readonly StringBuilder _ffmpegErr = new StringBuilder();
        readonly object _errLock = new object();

        string _outputPath;
        string _videoTargetPath;
        string _audioPath;
        float _audioOffsetSec;
        string _pngDir;

        int _width;
        int _height;
        int _fps;
        int _frameCount;
        int _prevCaptureFramerate;
        bool _active;

        public bool IsRecording => _active;
        public int FrameCount => _frameCount;
        public int Fps => _fps;
        public int Width => _width;
        public int Height => _height;
        public float ElapsedSeconds => _fps > 0 ? (float)_frameCount / _fps : 0f;
        public string OutputPath => _outputPath;
        public bool HasMuxedAudio { get; private set; }
        public string LastError { get; private set; }

        public static string FfmpegPath
        {
            get
            {
                if (!_ffmpegProbed)
                {
                    _ffmpegProbed = true;
                    _ffmpegPath = LocateFfmpeg();
                }
                return _ffmpegPath;
            }
        }

        public static bool HasFfmpeg => !string.IsNullOrEmpty(FfmpegPath);

        static string LocateFfmpeg()
        {
            string envOverride = Environment.GetEnvironmentVariable("FFMPEG_PATH");
            if (!string.IsNullOrEmpty(envOverride) && File.Exists(envOverride))
                return envOverride;

            bool isWin = Path.DirectorySeparatorChar == '\\';
            string[] names = isWin ? new[] { "ffmpeg.exe", "ffmpeg" } : new[] { "ffmpeg" };

            // App-relative portable fallback
            string appDir = Path.GetDirectoryName(Application.dataPath);
            if (!string.IsNullOrEmpty(appDir))
            {
                foreach (string n in names)
                {
                    string cand = Path.Combine(appDir, n);
                    if (File.Exists(cand)) return cand;
                }
            }

            // Standard PATH search
            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string rawDir in pathEnv.Split(Path.PathSeparator))
            {
                string dir = rawDir.Trim().Trim('"');
                if (string.IsNullOrEmpty(dir)) continue;
                foreach (string n in names)
                {
                    try
                    {
                        string cand = Path.Combine(dir, n);
                        if (File.Exists(cand)) return cand;
                    }
                    catch (Exception) { }
                }
            }
            return null;
        }

        public bool Start(
            Camera cam,
            string outPath,
            int width = 1280,
            int height = 720,
            int fps = 30,
            string audioPath = null,
            float audioOffsetSec = 0f,
            bool useFixedTimestep = true)
        {
            if (_active)
            {
                LastError = "recording already in progress";
                return false;
            }
            if (cam == null)
            {
                LastError = "no camera available";
                return false;
            }

            LastError = null;
            HasMuxedAudio = false;
            _cam = cam;
            _width = Mathf.Max(64, width & ~1);
            _height = Mathf.Max(64, height & ~1);
            _fps = Mathf.Clamp(fps, 10, 120);
            _frameCount = 0;

            string fullOut = Path.GetFullPath(outPath);
            string outDir = Path.GetDirectoryName(fullOut);
            if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);

            _outputPath = fullOut;
            _audioPath = (!string.IsNullOrEmpty(audioPath) && File.Exists(audioPath)) ? Path.GetFullPath(audioPath) : null;
            _audioOffsetSec = Mathf.Max(0f, audioOffsetSec);
            _pngDir = null;

            try
            {
                if (_cam.allowHDR)
                {
                    _hdrRt = new RenderTexture(_width, _height, 24, RenderTextureFormat.DefaultHDR);
                    _hdrRt.Create();
                    _ldrRt = new RenderTexture(_width, _height, 0, RenderTextureFormat.ARGB32);
                    _ldrRt.Create();
                }
                else
                {
                    _hdrRt = null;
                    _ldrRt = new RenderTexture(_width, _height, 24, RenderTextureFormat.ARGB32);
                    _ldrRt.Create();
                }

                _readTex = new Texture2D(_width, _height, TextureFormat.RGB24, false);
                _frameBytes = new byte[_width * _height * 3];

                if (HasFfmpeg)
                {
                    _videoTargetPath = _audioPath != null
                        ? _outputPath + ".video.tmp.mp4"
                        : _outputPath;

                    if (!StartFfmpegEncoder(_videoTargetPath))
                    {
                        CleanupBuffers();
                        return false;
                    }
                }
                else
                {
                    string stem = Path.GetFileNameWithoutExtension(_outputPath);
                    _pngDir = Path.Combine(outDir ?? ".", stem + "_frames");
                    Directory.CreateDirectory(_pngDir);
                    _outputPath = _pngDir;
                    _videoTargetPath = null;
                    Debug.LogWarning($"[record] ffmpeg not found on PATH; saving PNG sequence to {_pngDir}");
                }

                _prevCaptureFramerate = Time.captureFramerate;
                if (useFixedTimestep)
                    Time.captureFramerate = _fps;

                _active = true;
                Debug.Log($"[record] started {_width}x{_height}@{_fps}fps -> {_outputPath}" +
                          (_audioPath != null ? $" (audio={Path.GetFileName(_audioPath)} @{_audioOffsetSec:F2}s)" : ""));
                return true;
            }
            catch (Exception e)
            {
                LastError = e.GetType().Name + ": " + e.Message;
                Debug.LogException(e);
                CleanupAll();
                return false;
            }
        }

        bool StartFfmpegEncoder(string videoPath)
        {
            lock (_errLock) _ffmpegErr.Clear();

            string args = string.Format(
                CultureInfo.InvariantCulture,
                "-y -hide_banner -loglevel error -f rawvideo -pix_fmt rgb24 -s {0}x{1} -r {2} -i - " +
                "-vf vflip -c:v libx264 -preset fast -crf 18 -pix_fmt yuv420p -movflags +faststart \"{3}\"",
                _width, _height, _fps, videoPath);

            var psi = new ProcessStartInfo
            {
                FileName = FfmpegPath,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardError = true,
                RedirectStandardOutput = false,
            };

            _ffmpeg = new Process { StartInfo = psi };
            _ffmpeg.ErrorDataReceived += (_, ev) =>
            {
                if (string.IsNullOrEmpty(ev.Data)) return;
                lock (_errLock)
                {
                    if (_ffmpegErr.Length < 4096)
                        _ffmpegErr.AppendLine(ev.Data);
                }
            };

            if (!_ffmpeg.Start())
            {
                LastError = "failed to launch ffmpeg";
                return false;
            }
            _ffmpeg.BeginErrorReadLine();
            _ffmpegStdin = _ffmpeg.StandardInput.BaseStream;
            return true;
        }

        public bool CaptureFrame()
        {
            if (!_active || _cam == null) return false;

            RenderTexture prevTarget = _cam.targetTexture;
            RenderTexture prevActive = RenderTexture.active;
            try
            {
                RenderTexture renderRt = _hdrRt != null ? _hdrRt : _ldrRt;
                _cam.targetTexture = renderRt;
                _cam.Render();
                _cam.targetTexture = prevTarget;

                // Bind destination before blit (avoids reading from active render surface)
                RenderTexture.active = _ldrRt;
                if (_hdrRt != null)
                    Graphics.Blit(_hdrRt, _ldrRt);

                _readTex.ReadPixels(new Rect(0, 0, _width, _height), 0, 0, false);
                RenderTexture.active = prevActive;

                if (_ffmpegStdin != null)
                {
                    if (_ffmpeg != null && _ffmpeg.HasExited)
                    {
                        LastError = "ffmpeg exited early: " + DrainError();
                        Stop(out _, out _);
                        return false;
                    }

                    NativeArray<byte> raw = _readTex.GetRawTextureData<byte>();
                    raw.CopyTo(_frameBytes);
                    _ffmpegStdin.Write(_frameBytes, 0, _frameBytes.Length);
                }
                else if (!string.IsNullOrEmpty(_pngDir))
                {
                    _readTex.Apply(false, false);
                    string frameFile = Path.Combine(_pngDir, $"frame_{_frameCount + 1:D6}.png");
                    File.WriteAllBytes(frameFile, _readTex.EncodeToPNG());
                }

                _frameCount++;
                return true;
            }
            catch (Exception e)
            {
                _cam.targetTexture = prevTarget;
                RenderTexture.active = prevActive;
                LastError = e.GetType().Name + ": " + e.Message;
                Debug.LogWarning($"[record] frame {_frameCount} error: {LastError}");
                Stop(out _, out _);
                return false;
            }
        }

        public bool Stop(out string finalPath, out string error)
        {
            finalPath = _outputPath;
            error = LastError;

            if (!_active && _ffmpeg == null && _ldrRt == null)
                return false;

            _active = false;
            Time.captureFramerate = _prevCaptureFramerate;

            bool ok = true;
            if (_ffmpeg != null)
            {
                try
                {
                    if (_ffmpegStdin != null)
                    {
                        try { _ffmpegStdin.Flush(); } catch (Exception) { }
                        try { _ffmpegStdin.Close(); } catch (Exception) { }
                        _ffmpegStdin = null;
                    }

                    if (!_ffmpeg.WaitForExit(30000))
                    {
                        try { _ffmpeg.Kill(); } catch (Exception) { }
                        error = "ffmpeg timed out finalizing video";
                        ok = false;
                    }
                    else if (_ffmpeg.ExitCode != 0)
                    {
                        string stderr = DrainError();
                        error = $"ffmpeg exited {_ffmpeg.ExitCode}" + (string.IsNullOrEmpty(stderr) ? "" : ": " + stderr);
                        ok = false;
                    }
                }
                catch (Exception e)
                {
                    error = e.GetType().Name + ": " + e.Message;
                    ok = false;
                }
                finally
                {
                    try { _ffmpeg.Dispose(); } catch (Exception) { }
                    _ffmpeg = null;
                }

                if (ok && _audioPath != null && _videoTargetPath != _outputPath && File.Exists(_videoTargetPath))
                {
                    if (MuxAudio(_videoTargetPath, _audioPath, _audioOffsetSec, _outputPath, out string muxErr))
                    {
                        HasMuxedAudio = true;
                        TryDelete(_videoTargetPath);
                    }
                    else
                    {
                        Debug.LogWarning($"[record] audio mux failed ({muxErr}); keeping video-only MP4");
                        TryDelete(_outputPath);
                        File.Move(_videoTargetPath, _outputPath);
                    }
                }
                else if (!ok && _videoTargetPath != _outputPath)
                {
                    TryDelete(_videoTargetPath);
                }
            }

            CleanupBuffers();

            if (ok && _frameCount == 0)
            {
                ok = false;
                error = "no frames captured";
            }

            LastError = error;
            finalPath = _outputPath;

            if (ok)
            {
                Debug.Log($"[record] wrote {finalPath} ({_frameCount} frames, {ElapsedSeconds:F2}s" +
                          (HasMuxedAudio ? ", +audio)" : ")"));
            }
            else
            {
                Debug.LogError($"[record] failed: {error}");
            }
            return ok;
        }

        static bool MuxAudio(string videoPath, string audioPath, float offsetSec, string outPath, out string error)
        {
            error = null;
            string args = string.Format(
                CultureInfo.InvariantCulture,
                "-y -hide_banner -loglevel error -i \"{0}\" -ss {1:F3} -i \"{2}\" " +
                "-map 0:v:0 -map 1:a:0 -c:v copy -c:a aac -b:a 192k -shortest -movflags +faststart \"{3}\"",
                videoPath, offsetSec, audioPath, outPath);

            var psi = new ProcessStartInfo
            {
                FileName = FfmpegPath,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = false,
            };

            try
            {
                using (var proc = Process.Start(psi))
                {
                    if (proc == null) { error = "failed to launch ffmpeg mux"; return false; }
                    string stderr = proc.StandardError.ReadToEnd();
                    if (!proc.WaitForExit(30000))
                    {
                        try { proc.Kill(); } catch (Exception) { }
                        error = "ffmpeg mux timed out";
                        return false;
                    }
                    if (proc.ExitCode != 0 || !File.Exists(outPath))
                    {
                        error = $"exit {proc.ExitCode}: {stderr.Trim()}";
                        return false;
                    }
                    return true;
                }
            }
            catch (Exception e)
            {
                error = e.GetType().Name + ": " + e.Message;
                return false;
            }
        }

        string DrainError()
        {
            lock (_errLock) return _ffmpegErr.ToString().Trim();
        }

        static void TryDelete(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try { if (File.Exists(path)) File.Delete(path); }
            catch (Exception) { }
        }

        void CleanupBuffers()
        {
            if (_hdrRt != null)
            {
                _hdrRt.Release();
                UnityEngine.Object.DestroyImmediate(_hdrRt);
                _hdrRt = null;
            }
            if (_ldrRt != null)
            {
                _ldrRt.Release();
                UnityEngine.Object.DestroyImmediate(_ldrRt);
                _ldrRt = null;
            }
            if (_readTex != null)
            {
                UnityEngine.Object.DestroyImmediate(_readTex);
                _readTex = null;
            }
            _frameBytes = null;
        }

        void CleanupAll()
        {
            if (_active)
            {
                _active = false;
                Time.captureFramerate = _prevCaptureFramerate;
            }
            if (_ffmpegStdin != null)
            {
                try { _ffmpegStdin.Close(); } catch (Exception) { }
                _ffmpegStdin = null;
            }
            if (_ffmpeg != null)
            {
                try { if (!_ffmpeg.HasExited) _ffmpeg.Kill(); } catch (Exception) { }
                try { _ffmpeg.Dispose(); } catch (Exception) { }
                _ffmpeg = null;
            }
            CleanupBuffers();
        }

        public void Dispose()
        {
            if (_active) Stop(out _, out _);
            else CleanupAll();
        }
    }
}
