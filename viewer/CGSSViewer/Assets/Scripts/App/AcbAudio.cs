using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using CGSSViewer.Generated;
using ClHcaSharp;
using CriWareFormats;
using UnityEngine;

namespace CGSSViewer.App
{
    /// <summary>
    /// Decodes CRI ACB containers (embedded AFS2 + HCA) into AudioClips at runtime.
    ///
    /// Story voice and BGM ship as `*.acb` files whose streams are HCA, which Unity
    /// cannot decode. ClHcaSharp is a pure C# decoder and CriWareFormats reads the
    /// ACB/AFS2 container; this class glues them to Unity's audio pipeline so no
    /// pre-exported OGG is needed. Every member must be called on the main thread:
    /// <see cref="Decode"/> creates an AudioClip.
    /// </summary>
    public sealed class AcbAudio : IDisposable
    {
        /// <summary>
        /// CRI HCA cipher-56 decryption key extracted from pinned client assets
        /// (<c>assets/bin/Data/level0 :: CriWareInitializer.decrypterConfig.key</c>),
        /// generated into <see cref="CgssFormat.CriHcaKey"/> with optional
        /// <c>CGSS_HCA_KEY</c> environment override.
        /// </summary>
        static readonly ulong HcaKey = ResolveHcaKey();

        readonly string _label;
        readonly Stream _stream;
        readonly AcbReader _acb;   // null when only the AFS2 chunk could be parsed
        readonly AwbReader _awb;
        readonly string[] _names;
        readonly HcaInfo[] _infos;
        readonly bool[] _infoTried;
        readonly int _threadId;

        Dictionary<string, int> _nameIndex;
        bool _namesUnavailable;
        bool _disposed;

        static ulong ResolveHcaKey()
        {
            string env = Environment.GetEnvironmentVariable("CGSS_HCA_KEY");
            if (!string.IsNullOrWhiteSpace(env))
            {
                string trimmed = env.Trim();
                if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
                    ulong.TryParse(trimmed.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong hexKey))
                    return hexKey;
                if (ulong.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong decKey))
                    return decKey;
            }
            return CgssFormat.CriHcaKey;
        }

        AcbAudio(string label, Stream stream, AcbReader acb, AwbReader awb)
        {
            _label = label;
            _stream = stream;
            _acb = acb;
            _awb = awb;
            _names = new string[awb.Waves.Count];
            _infos = new HcaInfo[awb.Waves.Count];
            _infoTried = new bool[awb.Waves.Count];
            _threadId = Thread.CurrentThread.ManagedThreadId;
        }

        /// <summary>
        /// Opens an ACB held in memory. Falls back to scanning for the embedded AFS2
        /// chunk when the ACB header tables cannot be parsed; cue names are then lost.
        /// </summary>
        public static AcbAudio FromBytes(byte[] data, string name = null)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));

            string label = string.IsNullOrEmpty(name) ? "acb" : name;
            var stream = new MemoryStream(data, false);

            AcbReader acb = null;
            AwbReader awb = null;
            try
            {
                acb = new AcbReader(stream);
                awb = acb.GetAwb();
            }
            catch (Exception error)
            {
                if (awb != null) awb.Dispose();
                if (acb != null) acb.Dispose();
                else stream.Dispose();

                long afs2 = FindAfs2(data);
                if (afs2 < 0)
                    throw new InvalidDataException(
                        $"[acb] {label}: neither an ACB header nor an AFS2 chunk was found", error);

                stream = new MemoryStream(data, false);
                awb = new AwbReader(new SpliceStream(stream, afs2, stream.Length - afs2), true);
            }

            var audio = new AcbAudio(label, stream, acb, awb);
            Debug.Log($"[acb] {label}: {audio.Count} streams" +
                      (acb == null ? " (AFS2 scan, no cue names)" : ""));
            return audio;
        }

        public int Count => _awb.Waves.Count;

        /// <summary>Cue name of a stream (e.g. story_1000001_001), else its wave id.</summary>
        public string NameOf(int index)
        {
            Wave wave = WaveAt(index);

            string name = _names[index];
            if (name == null)
            {
                name = CueName(wave.WaveId);
                if (string.IsNullOrEmpty(name)) name = wave.WaveId.ToString();
                _names[index] = name;
            }
            return name;
        }

        /// <summary>Length in seconds from the HCA header, without decoding.</summary>
        public float DurationOf(int index)
        {
            WaveAt(index);

            HcaInfo info = InfoOf(index);
            return info == null ? 0f : info.SampleCount / (float)info.SamplingRate;
        }

        /// <summary>Decodes one stream into a 16-bit-backed float AudioClip.</summary>
        public AudioClip Decode(int index)
        {
            if (Thread.CurrentThread.ManagedThreadId != _threadId)
                throw new InvalidOperationException(
                    "AcbAudio.Decode creates an AudioClip and must be called on the thread that opened the ACB.");

            WaveAt(index);

            HcaInfo info = InfoOf(index);
            if (info == null)
                throw new InvalidDataException($"[acb] {_label}: stream {index} has no readable HCA header");

            int channels = info.ChannelCount;
            int sampleRate = info.SamplingRate;
            int sampleCount = info.SampleCount;
            if (sampleCount <= 0 || channels <= 0 || sampleRate <= 0)
                throw new InvalidDataException(
                    $"[acb] {_label}: stream {index} is empty ({sampleCount} samples, {channels} ch, {sampleRate} Hz)");

            var pcm = new float[sampleCount * channels];
            DecodePcm(index, info, pcm);

            float peak = 0f;
            double sumSq = 0.0;
            for (int i = 0; i < pcm.Length; i++)
            {
                float a = Mathf.Abs(pcm[i]);
                if (a > peak) peak = a;
                sumSq += (double)pcm[i] * pcm[i];
            }
            float rms = pcm.Length > 0 ? Mathf.Sqrt((float)(sumSq / pcm.Length)) : 0f;

            string clipName = NameOf(index);
            AudioClip clip = AudioClip.Create(clipName, sampleCount, channels, sampleRate, false);
            clip.SetData(pcm, 0);

            Debug.Log($"[acb] {_label}: {clipName} {sampleCount} samples " +
                      $"{sampleRate} Hz {(channels == 1 ? "mono" : channels + "ch")} " +
                      $"{sampleCount / (float)sampleRate:F3}s peak={peak:F3} rms={rms:F3}");
            return clip;
        }

        /// <summary>Decodes the stream with the given cue name; null when it is absent.</summary>
        public AudioClip DecodeByName(string name)
        {
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("Stream name is required.", nameof(name));

            if (_nameIndex == null)
            {
                _nameIndex = new Dictionary<string, int>(Count, StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < Count; i++)
                {
                    string n = NameOf(i);
                    if (!string.IsNullOrEmpty(n) && !_nameIndex.ContainsKey(n))
                        _nameIndex[n] = i;
                }
            }

            if (_nameIndex.TryGetValue(name, out int idx))
                return Decode(idx);

            Debug.Log($"[acb] {_label}: no stream named '{name}'");
            return null;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            _awb.Dispose();
            if (_acb != null) _acb.Dispose();   // closes the MemoryStream
            else _stream.Dispose();
        }

        Wave WaveAt(int index)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(AcbAudio));
            if ((uint)index >= (uint)_awb.Waves.Count)
                throw new ArgumentOutOfRangeException(nameof(index), index, $"[acb] {_label} has {Count} streams");
            return _awb.Waves[index];
        }

        string CueName(int waveId)
        {
            if (_acb == null || _namesUnavailable) return null;

            try
            {
                string name = _acb.GetWaveName(waveId, -1, true);
                return string.IsNullOrEmpty(name) ? null : name;
            }
            catch (Exception error)
            {
                // Not every ACB layout carries the cue tables the name loader walks.
                _namesUnavailable = true;
                Debug.Log($"[acb] {_label}: cue names unavailable " +
                          $"({error.GetType().Name}: {error.Message}); using wave ids");
                return null;
            }
        }

        HcaInfo InfoOf(int index)
        {
            if (_infoTried[index]) return _infos[index];
            _infoTried[index] = true;

            try
            {
                using (Stream sub = _awb.GetWaveSubfileStream(_awb.Waves[index]))
                {
                    var decoder = new HcaDecoder(sub, HcaKey);
                    _infos[index] = decoder.GetInfo();
                }
            }
            catch (Exception error)
            {
                Debug.Log($"[acb] {_label}: stream {index} unreadable " +
                          $"({error.GetType().Name}: {error.Message})");
                _infos[index] = null;
            }
            return _infos[index];
        }

        void DecodePcm(int index, HcaInfo info, float[] pcm)
        {
            int channels = info.ChannelCount;
            int blockSamples = info.SamplesPerBlock;
            int delay = info.EncoderDelay;
            int total = pcm.Length / channels;

            using (Stream sub = _awb.GetWaveSubfileStream(_awb.Waves[index]))
            {
                var decoder = new HcaDecoder(sub, HcaKey);
                var block = new short[blockSamples * channels];

                int decoded = 0;   // frames produced by the decoder, delay included
                int written = 0;   // frames copied into pcm, delay excluded

                for (int b = 0; b < info.BlockCount && written < total; b++)
                {
                    byte[] frame = ReadFrame(sub, info.BlockSize);
                    if (frame == null) break;   // truncated stream: leave the tail silent

                    decoder.DecodeBlock(frame);
                    decoder.ReadSamples16(block);   // interleaved: sample * channels + ch

                    int start = 0;
                    if (decoded + blockSamples <= delay)
                    {
                        decoded += blockSamples;
                        continue;
                    }
                    if (decoded < delay) start = delay - decoded;

                    int copy = Math.Min(blockSamples - start, total - written);
                    int src = start * channels;
                    int dst = written * channels;
                    for (int i = 0; i < copy * channels; i++)
                        pcm[dst + i] = block[src + i] / 32768f;

                    written += copy;
                    decoded += blockSamples;
                }
            }
        }

        /// <summary>Reads one whole HCA frame, or null when the subfile ends short.</summary>
        static byte[] ReadFrame(Stream stream, int count)
        {
            if (stream.Length - stream.Position < count) return null;

            var buffer = new byte[count];
            int read = 0;
            while (read < count)
            {
                int got = stream.Read(buffer, read, count - read);
                if (got <= 0) return null;
                read += got;
            }
            return buffer;
        }

        /// <summary>Locates the embedded AFS2 header for ACBs the UTF tables cannot open.</summary>
        static long FindAfs2(byte[] data)
        {
            for (int i = 0; i + 0x10 <= data.Length; i++)
            {
                if (data[i] != (byte)'A' || data[i + 1] != (byte)'F' ||
                    data[i + 2] != (byte)'S' || data[i + 3] != (byte)'2') continue;

                int offsetSize = data[i + 5];
                int subsongs = BitConverter.ToInt32(data, i + 8);
                if ((offsetSize == 2 || offsetSize == 4) && subsongs > 0 && subsongs <= 0xFFFF)
                    return i;
            }
            return -1;
        }
    }
}
