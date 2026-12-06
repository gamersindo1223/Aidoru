using System;
using System.Collections.Generic;
using System.Text;
using CGSSViewer.Generated;

namespace CGSSViewer.App
{
    /// <summary>
    /// The script inside a <c>story_storydata_*.unity3d</c> TextAsset.
    ///
    /// It is neither text nor compressed: it is a flat list of big-endian
    /// command records. A row starts with a u16 command id, then a sequence of
    /// u32-length-prefixed arguments, then a zero length. Each argument's bytes
    /// have every third byte inverted (XOR 0xFF); the result is Base64 of UTF-8.
    /// There is no key beyond that fixed position.
    ///
    ///     row  := u16be id  arg*  u32be 0
    ///     arg  := u32be length  payload[length]
    ///     text := utf8(base64(invertEveryThird(payload)))
    ///
    /// The command ids are game data, so dialogue is selected by argument shape
    /// (a speaker plus a line, or a lone narration) rather than by a hardcoded
    /// id. Short control values such as ids and bgm paths are not dialogue.
    /// </summary>
    public sealed class StoryScript
    {
        public sealed class Row
        {
            public int Command;
            public string[] Args;
        }

        public sealed class Line
        {
            public string Speaker;
            public string Text;

            /// <summary>Voice cue name from the row before the line, e.g. "voice_3".</summary>
            public string Voice;

            /// <summary>BGM path in force when the line is shown, e.g. "bgm/bgm_commu_regular".</summary>
            public string Bgm;

            /// <summary>Index into <see cref="Rows"/> of the dialogue row.</summary>
            public int RowIndex;

            public string Label => Speaker != null ? Speaker + ": " + Text : Text;

            /// <summary>The numeric part of <see cref="Voice"/>, or -1.</summary>
            public int VoiceCue
            {
                get
                {
                    if (Voice == null || !Voice.StartsWith("voice_", StringComparison.Ordinal)) return -1;
                    return int.TryParse(Voice.Substring(6), out int cue) ? cue : -1;
                }
            }
        }

        readonly List<Row> _rows = new List<Row>();
        readonly List<Line> _lines = new List<Line>();

        public IReadOnlyList<Row> Rows => _rows;
        public IReadOnlyList<Line> Lines => _lines;
        public string Error { get; private set; }

        /// <summary>Parses one TextAsset; returns false only for a malformed blob.</summary>
        public bool Parse(byte[] data)
        {
            _rows.Clear();
            _lines.Clear();
            Error = null;

            if (data == null || data.Length < 6)
            {
                Error = "story script is empty";
                return false;
            }

            int at = 0;
            string pendingVoice = null;
            string currentBgm = null;
            while (at + 2 <= data.Length)
            {
                int command = (data[at] << 8) | data[at + 1];
                at += 2;

                var args = new List<string>();
                bool complete = false;
                while (at + 4 <= data.Length)
                {
                    int length = (data[at] << 24) | (data[at + 1] << 16) |
                                 (data[at + 2] << 8) | data[at + 3];
                    at += 4;
                    if (length == 0) { complete = true; break; }
                    if (length > data.Length - at)
                    {
                        Error = $"argument of {length} bytes runs past end at {at - 4}";
                        return false;
                    }

                    byte[] payload = new byte[length];
                    Buffer.BlockCopy(data, at, payload, 0, length);
                    at += length;
                    args.Add(DecodeArg(payload));
                }

                if (!complete)
                {
                    Error = "story row has no terminator";
                    return false;
                }

                int rowIndex = _rows.Count;
                _rows.Add(new Row { Command = command, Args = args.ToArray() });

                // Voice and music are named resources, not dialogue. They are
                // attached to the next line so the reader can play the cue that
                // belongs to what is on screen.
                if (args.Count == 1)
                {
                    string arg = args[0];
                    if (arg != null && arg.StartsWith("voice_", StringComparison.Ordinal))
                        pendingVoice = arg;
                    else if (arg != null &&
                             (arg.StartsWith("bgm/", StringComparison.Ordinal) ||
                              arg.StartsWith("se/", StringComparison.Ordinal)))
                        currentBgm = arg;
                }

                if (AddLine(args, pendingVoice, currentBgm, rowIndex))
                    pendingVoice = null;
            }

            if (at != data.Length)
            {
                Error = $"{data.Length - at} trailing bytes";
                return false;
            }

            return true;
        }

        /// <summary>Inverts every third byte, then Base64 and UTF-8 decode.</summary>
        static string DecodeArg(byte[] payload)
        {
            byte[] raw = (byte[])payload.Clone();
            for (int i = 0; i < raw.Length; i += CgssFormat.StoryXorStride)
                raw[i] ^= CgssFormat.StoryXorMask;

            try
            {
                string text = Encoding.UTF8.GetString(
                    Convert.FromBase64String(Encoding.ASCII.GetString(raw)));
                // The script marks line breaks as a literal backslash-n.
                return text.Replace("\\n", "\n");
            }
            catch (Exception)
            {
                return null;
            }
        }

        bool AddLine(List<string> args, string voice, string bgm, int rowIndex)
        {
            if (args.Count >= 2 && IsProse(args[1], 2))
            {
                _lines.Add(new Line
                {
                    Speaker = args[0], Text = args[1], Voice = voice,
                    Bgm = bgm, RowIndex = rowIndex,
                });
                return true;
            }

            if (args.Count == 1 && IsProse(args[0], 4))
            {
                _lines.Add(new Line { Text = args[0], Voice = voice, Bgm = bgm, RowIndex = rowIndex });
                return true;
            }

            return false;
        }

        /// <summary>
        /// Command rows also carry ids, paths, stage names and numbers. Those
        /// are never a line of dialogue: an id is all digits, and a resource
        /// name contains a path separator.
        /// </summary>
        static bool IsProse(string text, int minLength)
        {
            if (string.IsNullOrEmpty(text) || text.Length < minLength) return false;
            if (text.IndexOf('/') >= 0 || text.IndexOf('\\') >= 0) return false;

            bool digits = true;
            bool values = true;
            bool token = text.IndexOf('_') >= 0;
            foreach (char c in text)
            {
                if (!char.IsDigit(c)) digits = false;
                if (!(char.IsDigit(c) || c == ':' || c == ',' || c == '.' || c == ' ' || c == '-'))
                    values = false;
                if (!(c < 128 && (char.IsLetterOrDigit(c) || c == '_' || c == '-'))) token = false;
            }
            return !digits && !values && !token;
        }
    }
}
