using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;

namespace CGSSViewer.App
{
    /// <summary>
    /// Captures clean, HUD-free video frames directly from a Unity <see cref="Camera"/>.
    ///
    /// Pipes raw RGBA32 frames to <c>ffmpeg</c> (discovered dynamically via <c>PATH</c> or
    /// <c>FFMPEG_PATH</c>) on a dedicated background writer thread to encode H.264 <c>.mp4</c>
    /// (<c>yuv420p</c>, <c>+faststart</c>), optionally muxing the active song's OGG audio track
    /// on stop with frame-accurate start offset.
    ///
    /// Interactive recordings use wall-clock pacing + <see cref="AsyncGPUReadback"/> ring
    /// buffers so preview and live audio stay at smooth 1x speed without GPU/CPU stalls.
    /// Headless CLI recordings can pass <c>useFixedTimestep: true</c> for deterministic
    /// frame-by-frame capture. Falls back cleanly to a PNG frame sequence when <c>ffmpeg</c>
    /// is absent.
    /// </summary>
    public sealed class VideoRecorder : IDisposable
    {
        const int ReadbackSlotCount = 4;
        const int MaxBufferedFrames = 16;

        struct PendingReadback
        {
            public AsyncGPUReadbackRequest Request;
            public int SlotIndex;
            public int RepeatCount;
        }

        struct QueuedFrame
        {
            public byte[] Data;
            public int RepeatCount;
        }

        static bool _ffmpegProbed;
        static string _ffmpegPath;

        Camera _cam;
        RenderTexture _hdrRt;
        RenderTexture[] _ldrSlots;
        bool[] _slotInUse;
        Texture2D _readTex;

        bool _useAsyncReadback;
        bool _useFixedTimestep;
        int _frameByteCount;

        readonly Queue<PendingReadback> _pendingReadbacks = new Queue<PendingReadback>();

        // Real-time wall-clock pacing (used when !_useFixedTimestep)
        readonly Stopwatch _clock = new Stopwatch();
        double _clockSkipSec;
        int _submittedFrames;

        // Background ffmpeg writer thread + bounded buffer pool
        readonly object _queueLock = new object();
        readonly Queue<QueuedFrame> _writeQueue = new Queue<QueuedFrame>();
        readonly Stack<byte[]> _bufferPool = new Stack<byte[]>();
        AutoResetEvent _writerSignal;
        Thread _writerThread;
        int _allocatedBuffers;
        volatile bool _writerStop;
        volatile bool _writerAbort;
        volatile bool _writerFailed;
        string _writerError;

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
            bool useFixedTimestep = false)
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
            _submittedFrames = 0;
            _clockSkipSec = 0.0;
            _clock.Reset();
            _useFixedTimestep = useFixedTimestep;
            _frameByteCount = _width * _height * 4;

            string fullOut = Path.GetFullPath(outPath);
            string outDir = Path.GetDirectoryName(fullOut);
            if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);

            _outputPath = fullOut;
            _audioPath = (!string.IsNullOrEmpty(audioPath) && File.Exists(audioPath)) ? Path.GetFullPath(audioPath) : null;
            _audioOffsetSec = Mathf.Max(0f, audioOffsetSec);
            _pngDir = null;

            bool useFfmpeg = HasFfmpeg;
            _useAsyncReadback = useFfmpeg && !useFixedTimestep && SystemInfo.supportsAsyncGPUReadback;

            try
            {
                int slotCount = _useAsyncReadback ? ReadbackSlotCount : 1;
                if (_cam.allowHDR)
                {
                    _hdrRt = new RenderTexture(_width, _height, 24, RenderTextureFormat.DefaultHDR);
                    _hdrRt.Create();
                }
                else
                {
                    _hdrRt = null;
                }

                _ldrSlots = new RenderTexture[slotCount];
                _slotInUse = new bool[slotCount];
                int ldrDepth = _hdrRt != null ? 0 : 24;
                for (int i = 0; i < slotCount; i++)
                {
                    var rt = new RenderTexture(_width, _height, ldrDepth, RenderTextureFormat.ARGB32);
                    rt.Create();
                    _ldrSlots[i] = rt;
                }

                if (!_useAsyncReadback)
                {
                    _readTex = new Texture2D(_width, _height, TextureFormat.RGBA32, false);
                }

                if (useFfmpeg)
                {
                    _videoTargetPath = _audioPath != null
                        ? _outputPath + ".video.tmp.mp4"
                        : _outputPath;

                    if (!StartFfmpegEncoder(_videoTargetPath))
                    {
                        CleanupBuffers();
                        return false;
                    }
                    StartWriterThread();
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
                if (_useFixedTimestep)
                    Time.captureFramerate = _fps;

                _active = true;
                Debug.Log($"[record] started {_width}x{_height}@{_fps}fps " +
                          $"({(_useFixedTimestep ? "fixed" : "realtime")}/{(_useAsyncReadback ? "async-gpu" : "sync")}) -> {_outputPath}" +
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

            // Both Texture2D.ReadPixels and AsyncGPUReadback on a Camera-rendered RenderTexture
            // return bottom-up rows in Unity (even on D3D11 where render-into-texture flips Y),
            // so always apply -vf vflip.
            string args = string.Format(
                CultureInfo.InvariantCulture,
                "-y -hide_banner -loglevel error -f rawvideo -pix_fmt rgba -s {0}x{1} -r {2} -i - " +
                "-vf vflip -c:v libx264 -preset veryfast -crf 18 -pix_fmt yuv420p -movflags +faststart \"{3}\"",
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

        void StartWriterThread()
        {
            lock (_queueLock)
            {
                _writeQueue.Clear();
                _bufferPool.Clear();
                _allocatedBuffers = 0;
            }
            _writerStop = false;
            _writerAbort = false;
            _writerFailed = false;
            _writerError = null;
            _writerSignal = new AutoResetEvent(false);
            _writerThread = new Thread(WriterLoop)
            {
                IsBackground = true,
                Name = "VideoRecorderWriter",
            };
            _writerThread.Start();
        }

        void WriterLoop()
        {
            try
            {
                while (true)
                {
                    QueuedFrame item;
                    bool hasItem = false;
                    lock (_queueLock)
                    {
                        if (_writeQueue.Count > 0)
                        {
                            item = _writeQueue.Dequeue();
                            hasItem = true;
                        }
                        else
                        {
                            item = default;
                            if (_writerStop || _writerAbort)
                                break;
                        }
                    }

                    if (!hasItem)
                    {
                        _writerSignal.WaitOne(50);
                        continue;
                    }

                    try
                    {
                        if (!_writerAbort && _ffmpegStdin != null)
                        {
                            int reps = Math.Max(1, item.RepeatCount);
                            for (int r = 0; r < reps; r++)
                            {
                                if (_writerAbort) break;
                                _ffmpegStdin.Write(item.Data, 0, item.Data.Length);
                            }
                        }
                    }
                    finally
                    {
                        lock (_queueLock)
                        {
                            if (_bufferPool.Count < MaxBufferedFrames)
                                _bufferPool.Push(item.Data);
                        }
                    }
                }
            }
            catch (Exception e)
            {
                if (!_writerAbort)
                {
                    _writerError = e.GetType().Name + ": " + e.Message;
                    _writerFailed = true;
                }
            }
        }

        byte[] RentBuffer()
        {
            lock (_queueLock)
            {
                if (_bufferPool.Count > 0)
                    return _bufferPool.Pop();
                if (_allocatedBuffers < MaxBufferedFrames)
                {
                    _allocatedBuffers++;
                    return new byte[_frameByteCount];
                }
            }
            return null;
        }

        bool EnqueueFrameForWriter(NativeArray<byte> raw, int repeatCount)
        {
            if (_writerFailed)
            {
                LastError = "ffmpeg write failed: " + (_writerError ?? DrainError());
                return false;
            }
            if (_ffmpeg != null && _ffmpeg.HasExited)
            {
                LastError = "ffmpeg exited early: " + DrainError();
                return false;
            }

            byte[] buf = RentBuffer();
            if (buf == null)
            {
                // Bounded queue full (ffmpeg temporarily catching up); wait briefly for a slot.
                for (int i = 0; i < 20 && buf == null && !_writerFailed; i++)
                {
                    Thread.Sleep(2);
                    buf = RentBuffer();
                }
                if (buf == null)
                    buf = new byte[_frameByteCount];
            }

            if (raw.Length != buf.Length)
            {
                lock (_queueLock)
                {
                    if (_bufferPool.Count < MaxBufferedFrames)
                        _bufferPool.Push(buf);
                }
                LastError = $"unexpected frame size {raw.Length} != {buf.Length}";
                return false;
            }

            raw.CopyTo(buf);
            lock (_queueLock)
            {
                _writeQueue.Enqueue(new QueuedFrame { Data = buf, RepeatCount = repeatCount });
            }
            _writerSignal?.Set();
            _frameCount += repeatCount;
            return true;
        }

        bool PollAsyncReadbacks(bool waitAll = false)
        {
            if (waitAll && _pendingReadbacks.Count > 0)
                AsyncGPUReadback.WaitAllRequests();

            while (_pendingReadbacks.Count > 0)
            {
                var head = _pendingReadbacks.Peek();
                if (!head.Request.done)
                {
                    if (!waitAll) break;
                    head.Request.WaitForCompletion();
                }

                _pendingReadbacks.Dequeue();
                if (_slotInUse != null && head.SlotIndex >= 0 && head.SlotIndex < _slotInUse.Length)
                    _slotInUse[head.SlotIndex] = false;

                if (head.Request.hasError)
                {
                    Debug.LogWarning("[record] AsyncGPUReadback error on frame; skipping");
                    continue;
                }

                NativeArray<byte> data = head.Request.GetData<byte>();
                if (!EnqueueFrameForWriter(data, head.RepeatCount))
                    return false;
            }
            return true;
        }

        int AcquireReadbackSlot()
        {
            for (int i = 0; i < _slotInUse.Length; i++)
            {
                if (!_slotInUse[i])
                    return i;
            }

            // All slots in flight: wait only for the oldest GPU readback to free its slot.
            if (_pendingReadbacks.Count > 0)
            {
                var oldest = _pendingReadbacks.Peek();
                oldest.Request.WaitForCompletion();
                if (!PollAsyncReadbacks(false))
                    return -1;
            }

            for (int i = 0; i < _slotInUse.Length; i++)
            {
                if (!_slotInUse[i])
                    return i;
            }
            return 0;
        }

        bool ComputeRealtimeRepeat(out int repeatCount)
        {
            repeatCount = 1;
            if (_useFixedTimestep)
                return true;

            double frameInterval = 1.0 / _fps;
            if (_submittedFrames == 0)
            {
                _clock.Restart();
                _clockSkipSec = 0.0;
                return true;
            }

            double elapsed = _clock.Elapsed.TotalSeconds - _clockSkipSec;
            double due = elapsed - (_submittedFrames * frameInterval);

            // Not yet time for the next output video frame (e.g. 60/120Hz monitor recording at 30fps).
            if (due < -frameInterval * 0.35)
                return false;

            if (due >= frameInterval)
            {
                int extra = (int)Math.Floor(due / frameInterval);
                if (extra > 3)
                {
                    // Cap catch-up duplicates on long hitches (e.g. alt-tab / window drag) and re-anchor clock.
                    _clockSkipSec += (extra - 3) * frameInterval;
                    extra = 3;
                }
                repeatCount = 1 + extra;
            }
            return true;
        }

        public bool CaptureFrame()
        {
            if (!_active || _cam == null) return false;

            if (_useAsyncReadback && !PollAsyncReadbacks(false))
            {
                Stop(out _, out _);
                return false;
            }

            if (!ComputeRealtimeRepeat(out int repeatCount))
                return true;

            RenderTexture prevTarget = _cam.targetTexture;
            RenderTexture prevActive = RenderTexture.active;
            try
            {
                if (_useAsyncReadback)
                {
                    int slot = AcquireReadbackSlot();
                    if (slot < 0)
                    {
                        Stop(out _, out _);
                        return false;
                    }

                    RenderTexture slotRt = _ldrSlots[slot];
                    RenderTexture renderRt = _hdrRt != null ? _hdrRt : slotRt;
                    _cam.targetTexture = renderRt;
                    _cam.Render();
                    _cam.targetTexture = prevTarget;

                    if (_hdrRt != null)
                        Graphics.Blit(_hdrRt, slotRt);
                    RenderTexture.active = prevActive;

                    _slotInUse[slot] = true;
                    var req = AsyncGPUReadback.Request(slotRt, 0, TextureFormat.RGBA32);
                    _pendingReadbacks.Enqueue(new PendingReadback
                    {
                        Request = req,
                        SlotIndex = slot,
                        RepeatCount = repeatCount,
                    });
                    _submittedFrames += repeatCount;
                    return true;
                }

                // Synchronous path (CLI fixed-timestep, PNG sequence, or GPUs without AsyncGPUReadback)
                RenderTexture syncLdr = _ldrSlots[0];
                RenderTexture syncRenderRt = _hdrRt != null ? _hdrRt : syncLdr;
                _cam.targetTexture = syncRenderRt;
                _cam.Render();
                _cam.targetTexture = prevTarget;

                // Bind destination before blit (avoids reading from active render surface)
                RenderTexture.active = syncLdr;
                if (_hdrRt != null)
                    Graphics.Blit(_hdrRt, syncLdr);

                _readTex.ReadPixels(new Rect(0, 0, _width, _height), 0, 0, false);
                RenderTexture.active = prevActive;

                if (_ffmpegStdin != null)
                {
                    NativeArray<byte> raw = _readTex.GetRawTextureData<byte>();
                    if (!EnqueueFrameForWriter(raw, repeatCount))
                    {
                        Stop(out _, out _);
                        return false;
                    }
                    _submittedFrames += repeatCount;
                }
                else if (!string.IsNullOrEmpty(_pngDir))
                {
                    _readTex.Apply(false, false);
                    byte[] png = _readTex.EncodeToPNG();
                    for (int r = 0; r < repeatCount; r++)
                    {
                        string frameFile = Path.Combine(_pngDir, $"frame_{_frameCount + 1:D6}.png");
                        File.WriteAllBytes(frameFile, png);
                        _frameCount++;
                    }
                    _submittedFrames += repeatCount;
                }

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

        void StopWriterThread(bool abort)
        {
            if (_writerThread == null) return;
            _writerStop = true;
            if (abort) _writerAbort = true;
            _writerSignal?.Set();
            try
            {
                if (!_writerThread.Join(15000))
                {
                    _writerAbort = true;
                    _writerSignal?.Set();
                    _writerThread.Join(2000);
                }
            }
            catch (Exception) { }
            _writerThread = null;
            try { _writerSignal?.Dispose(); } catch (Exception) { }
            _writerSignal = null;
            lock (_queueLock)
            {
                _writeQueue.Clear();
                _bufferPool.Clear();
                _allocatedBuffers = 0;
            }
        }

        public bool Stop(out string finalPath, out string error)
        {
            finalPath = _outputPath;
            error = LastError;

            if (!_active && _ffmpeg == null && _ldrSlots == null)
                return false;

            _active = false;
            _clock.Stop();
            if (_useFixedTimestep)
                Time.captureFramerate = _prevCaptureFramerate;

            bool ok = true;

            if (_useAsyncReadback && _pendingReadbacks.Count > 0)
            {
                try
                {
                    if (!PollAsyncReadbacks(true) && string.IsNullOrEmpty(error))
                        error = LastError;
                }
                catch (Exception e)
                {
                    if (string.IsNullOrEmpty(error))
                        error = e.GetType().Name + ": " + e.Message;
                }
            }
            _pendingReadbacks.Clear();

            StopWriterThread(abort: false);
            if (_writerFailed)
            {
                ok = false;
                if (string.IsNullOrEmpty(error))
                    error = "ffmpeg writer failed: " + (_writerError ?? DrainError());
            }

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
            _pendingReadbacks.Clear();
            if (_hdrRt != null)
            {
                _hdrRt.Release();
                UnityEngine.Object.DestroyImmediate(_hdrRt);
                _hdrRt = null;
            }
            if (_ldrSlots != null)
            {
                for (int i = 0; i < _ldrSlots.Length; i++)
                {
                    if (_ldrSlots[i] != null)
                    {
                        _ldrSlots[i].Release();
                        UnityEngine.Object.DestroyImmediate(_ldrSlots[i]);
                        _ldrSlots[i] = null;
                    }
                }
                _ldrSlots = null;
                _slotInUse = null;
            }
            if (_readTex != null)
            {
                UnityEngine.Object.DestroyImmediate(_readTex);
                _readTex = null;
            }
        }

        void CleanupAll()
        {
            if (_active)
            {
                _active = false;
                _clock.Stop();
                if (_useFixedTimestep)
                    Time.captureFramerate = _prevCaptureFramerate;
            }
            StopWriterThread(abort: true);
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
