using System;
using System.Collections.Generic;
using System.Text;
using CGSSViewer.Generated;

namespace CGSSViewer.App
{
    /// <summary>
    /// Parses a CGSS <c>story_storydata_*.unity3d</c> binary TextAsset into
    /// raw command rows and complete, merged dialogue bubbles with full stage
    /// state (background, 2D character cast/expressions, active speaker, BGM,
    /// SE, voice cue, and interactive branching choices).
    ///
    /// Binary wire format (big-endian):
    /// <code>
    ///   row  := u16be commandId  arg*  u32be 0
    ///   arg  := u32be length  payload[length]
    ///   text := utf8(base64(invertEveryThirdByte(payload)))
    /// </code>
    /// </summary>
    public sealed class StoryScript
    {
        // Verified CGSS Story.Data command IDs (11.7.0 / Story.Command.*)
        public const int CmdTitle = 0;
        public const int CmdSynopsis = 1;
        public const int CmdCharaDisp = 2;       // [charaId, slot, costume, face]
        public const int CmdCharaChange = 4;     // [charaId, costume, (opt face)]
        public const int CmdCharaFace = 5;       // [charaId, faceId, ...]
        public const int CmdSpeakerFocus = 6;    // [charaId] ("0" = Producer / none)
        public const int CmdBackground = 7;      // [bgId] -> bg_c<id>.unity3d
        public const int CmdPrint = 8;           // [speaker, textChunk]
        public const int CmdLabel = 9;           // [labelId]
        public const int CmdJump = 10;           // [labelId]
        public const int CmdBgm = 11;            // [bgmPath | "stop"]
        public const int CmdWaitTouch = 12;      // [] -> flush dialogue bubble
        public const int CmdChoice = 13;         // [choiceLabel, targetLabelId]
        public const int CmdVoice = 14;          // ["voice_N"]
        public const int CmdCharaShow = 20;      // ["id1:id2:..."]
        public const int CmdCharaHide = 21;      // [] clears all; ["id1:id2"] hides listed
        public const int CmdSe = 30;             // [seBank, seCue]
        public const int CmdLocation = 36;       // [locationCaption]
        public const int CmdVoiceBank = 61;      // [storyId] -> c/story_<id>.acb

        public sealed class Row
        {
            public int Command;
            public string[] Args;
        }

        public sealed class ChoiceOption
        {
            public string Text;
            public string TargetLabel;
        }

        public sealed class StageChara
        {
            public string CharaId;
            public string Slot;
            public int Costume;
            public int Face;
            public bool IsActive;
        }

        public sealed class Line
        {
            public string Speaker;
            public string Text;

            /// <summary>Voice cue name for this bubble, e.g. "voice_3".</summary>
            public string Voice;

            /// <summary>BGM path in force when the line is shown, e.g. "bgm/bgm_commu_regular".</summary>
            public string Bgm;

            /// <summary>True when a BGM stop command fired right before this line.</summary>
            public bool StopBgm;

            /// <summary>Optional sound-effect ACB bank and cue triggered on this line.</summary>
            public string SeBank;
            public string SeCue;

            /// <summary>Background id from <c>cmd=7</c> (e.g. "3011" -> <c>bg_c3011.unity3d</c>).</summary>
            public string BackgroundId;

            /// <summary>Scene location caption from <c>cmd=36</c> (e.g. "事務所").</summary>
            public string Location;

            /// <summary>Active speaker character id from <c>cmd=6</c>, or null for Producer / narration.</summary>
            public string ActiveSpeakerId;

            /// <summary>Snapshot of visible 2D characters on stage at this line (sorted left to right).</summary>
            public StageChara[] Cast;

            /// <summary>Interactive player choices immediately following this line, if any.</summary>
            public List<ChoiceOption> Choices;

            /// <summary>Branch rejoin jump target from <c>cmd=10</c> after this line, if any.</summary>
            public string JumpTargetLabel;

            /// <summary>Index into <see cref="Rows"/> of the dialogue's first print row.</summary>
            public int RowIndex;

            public string Label => !string.IsNullOrEmpty(Speaker) ? Speaker + ": " + Text : Text;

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

        sealed class CharaState
        {
            public string CharaId;
            public string Slot;
            public int Costume;
            public int Face;
            public bool Visible;
        }

        readonly List<Row> _rows = new List<Row>();
        readonly List<Line> _lines = new List<Line>();
        readonly Dictionary<string, int> _labelToLine = new Dictionary<string, int>(StringComparer.Ordinal);

        public IReadOnlyList<Row> Rows => _rows;
        public IReadOnlyList<Line> Lines => _lines;
        public IReadOnlyDictionary<string, int> LabelToLine => _labelToLine;
        public string Title { get; private set; }
        public string Synopsis { get; private set; }
        public int VoiceBankId { get; private set; }
        public string Error { get; private set; }

        /// <summary>Parses one TextAsset; returns false only for a malformed blob.</summary>
        public bool Parse(byte[] data)
        {
            _rows.Clear();
            _lines.Clear();
            _labelToLine.Clear();
            Title = null;
            Synopsis = null;
            VoiceBankId = 0;
            Error = null;

            if (data == null || data.Length < 6)
            {
                Error = "story script is empty";
                return false;
            }

            int at = 0;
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

                _rows.Add(new Row { Command = command, Args = args.ToArray() });
            }

            if (at != data.Length)
            {
                Error = $"{data.Length - at} trailing bytes";
                return false;
            }

            BuildLinesFromCommands();
            if (_lines.Count == 0)
                BuildFallbackLines();

            return true;
        }

        void BuildLinesFromCommands()
        {
            var cast = new Dictionary<string, CharaState>(StringComparer.Ordinal);
            var castOrder = new List<string>();
            var pendingLabels = new List<string>();
            var textBuf = new StringBuilder();

            string currentBgm = null;
            bool pendingStopBgm = false;
            string pendingVoice = null;
            string pendingSeBank = null;
            string pendingSeCue = null;
            string currentBgId = null;
            string currentLocation = null;
            string activeSpeakerId = null;

            string bufSpeaker = null;
            int bufRowIndex = -1;

            void FlushBubble()
            {
                if (textBuf.Length == 0) return;

                string body = CleanText(textBuf.ToString()).Trim();
                textBuf.Length = 0;
                if (body.Length == 0)
                {
                    bufSpeaker = null;
                    bufRowIndex = -1;
                    return;
                }

                int lineIdx = _lines.Count;
                for (int i = 0; i < pendingLabels.Count; i++)
                {
                    if (!_labelToLine.ContainsKey(pendingLabels[i]))
                        _labelToLine[pendingLabels[i]] = lineIdx;
                }
                pendingLabels.Clear();

                _lines.Add(new Line
                {
                    Speaker = CleanSpeaker(bufSpeaker),
                    Text = body,
                    Voice = pendingVoice,
                    Bgm = currentBgm,
                    StopBgm = pendingStopBgm,
                    SeBank = pendingSeBank,
                    SeCue = pendingSeCue,
                    BackgroundId = currentBgId,
                    Location = currentLocation,
                    ActiveSpeakerId = activeSpeakerId,
                    Cast = SnapshotCast(cast, castOrder, activeSpeakerId),
                    RowIndex = bufRowIndex >= 0 ? bufRowIndex : 0,
                });

                pendingVoice = null;
                pendingStopBgm = false;
                pendingSeBank = null;
                pendingSeCue = null;
                bufSpeaker = null;
                bufRowIndex = -1;
            }

            for (int r = 0; r < _rows.Count; r++)
            {
                Row row = _rows[r];
                string[] args = row.Args;

                switch (row.Command)
                {
                    case CmdTitle:
                        if (args.Length >= 1 && !string.IsNullOrEmpty(args[0]))
                            Title = CleanText(args[0]).Trim();
                        break;

                    case CmdSynopsis:
                        if (args.Length >= 1 && !string.IsNullOrEmpty(args[0]))
                            Synopsis = CleanText(args[0]).Trim();
                        break;

                    case CmdVoiceBank:
                        if (args.Length >= 1 && int.TryParse(args[0], out int vbId) && vbId > 0)
                            VoiceBankId = vbId;
                        break;

                    case CmdLocation:
                        if (args.Length >= 1 && !string.IsNullOrEmpty(args[0]))
                            currentLocation = CleanText(args[0]).Trim();
                        break;

                    case CmdBackground:
                        if (args.Length >= 1 && !string.IsNullOrEmpty(args[0]))
                            currentBgId = args[0].Trim();
                        break;

                    case CmdBgm:
                        if (args.Length == 0 || string.IsNullOrWhiteSpace(args[0]) ||
                            string.Equals(args[0].Trim(), "stop", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(args[0].Trim(), "none", StringComparison.OrdinalIgnoreCase))
                        {
                            currentBgm = null;
                            pendingStopBgm = true;
                        }
                        else
                        {
                            currentBgm = args[0].Trim();
                            pendingStopBgm = false;
                        }
                        break;

                    case CmdSe:
                        if (args.Length >= 2)
                        {
                            pendingSeBank = args[0]?.Trim();
                            pendingSeCue = args[1]?.Trim();
                        }
                        else if (args.Length == 1 && !string.IsNullOrEmpty(args[0]))
                        {
                            pendingSeBank = args[0].Trim();
                            pendingSeCue = null;
                        }
                        break;

                    case CmdVoice:
                        if (args.Length >= 1 && !string.IsNullOrEmpty(args[0]) &&
                            args[0].StartsWith("voice_", StringComparison.Ordinal))
                        {
                            pendingVoice = args[0].Trim();
                        }
                        break;

                    case CmdCharaDisp:
                        if (args.Length >= 2)
                        {
                            string cid = NormalizeCharaId(args[0]);
                            string slot = (args[1] ?? "C").Trim().ToUpperInvariant();
                            int costume = args.Length >= 3 && int.TryParse(args[2], out int co) ? co : 0;
                            int face = args.Length >= 4 && int.TryParse(args[3], out int fa) ? fa : 0;
                            if (!string.IsNullOrEmpty(cid))
                            {
                                // Evict any other visible character currently in the exact same slot.
                                foreach (var kv in cast)
                                {
                                    if (!string.Equals(kv.Key, cid, StringComparison.Ordinal) &&
                                        kv.Value.Visible &&
                                        string.Equals(kv.Value.Slot, slot, StringComparison.Ordinal))
                                    {
                                        kv.Value.Visible = false;
                                    }
                                }

                                if (!cast.TryGetValue(cid, out CharaState st))
                                {
                                    st = new CharaState { CharaId = cid };
                                    cast[cid] = st;
                                    castOrder.Add(cid);
                                }
                                st.Slot = slot;
                                st.Costume = costume;
                                st.Face = face;
                                st.Visible = true;
                            }
                        }
                        break;

                    case CmdCharaChange:
                        if (args.Length >= 2)
                        {
                            string cid = NormalizeCharaId(args[0]);
                            if (!string.IsNullOrEmpty(cid) && cast.TryGetValue(cid, out CharaState st))
                            {
                                if (int.TryParse(args[1], out int newCostume))
                                {
                                    st.Costume = newCostume;
                                    st.Face = args.Length >= 3 && int.TryParse(args[2], out int newFace) ? newFace : 0;
                                }
                            }
                        }
                        break;

                    case CmdCharaFace:
                        if (args.Length >= 2)
                        {
                            string cid = NormalizeCharaId(args[0]);
                            if (!string.IsNullOrEmpty(cid) &&
                                cast.TryGetValue(cid, out CharaState st) &&
                                int.TryParse(args[1], out int faceId))
                            {
                                st.Face = faceId;
                            }
                        }
                        break;

                    case CmdSpeakerFocus:
                        if (args.Length >= 1)
                        {
                            string cid = NormalizeCharaId(args[0]);
                            activeSpeakerId = (string.IsNullOrEmpty(cid) || cid == "0") ? null : cid;
                        }
                        break;

                    case CmdCharaShow:
                        if (args.Length >= 1 && !string.IsNullOrEmpty(args[0]))
                        {
                            string[] ids = args[0].Split(':');
                            for (int i = 0; i < ids.Length; i++)
                            {
                                string cid = NormalizeCharaId(ids[i]);
                                if (string.IsNullOrEmpty(cid)) continue;
                                if (cast.TryGetValue(cid, out CharaState st))
                                    st.Visible = true;
                            }
                        }
                        break;

                    case CmdCharaHide:
                        if (args.Length == 0 || string.IsNullOrEmpty(args[0]))
                        {
                            foreach (var st in cast.Values) st.Visible = false;
                        }
                        else
                        {
                            string[] ids = args[0].Split(':');
                            for (int i = 0; i < ids.Length; i++)
                            {
                                string cid = NormalizeCharaId(ids[i]);
                                if (!string.IsNullOrEmpty(cid) && cast.TryGetValue(cid, out CharaState st))
                                    st.Visible = false;
                            }
                        }
                        break;

                    case CmdPrint:
                        if (args.Length >= 2)
                        {
                            string sp = args[0];
                            string chunk = args[1] ?? "";
                            if (textBuf.Length > 0 &&
                                !string.IsNullOrEmpty(bufSpeaker) &&
                                !string.IsNullOrEmpty(sp) &&
                                !string.Equals(bufSpeaker, sp, StringComparison.Ordinal))
                            {
                                FlushBubble();
                            }
                            if (bufRowIndex < 0) bufRowIndex = r;
                            if (string.IsNullOrEmpty(bufSpeaker)) bufSpeaker = sp;
                            textBuf.Append(chunk);
                        }
                        else if (args.Length == 1 && !string.IsNullOrEmpty(args[0]))
                        {
                            if (bufRowIndex < 0) bufRowIndex = r;
                            textBuf.Append(args[0]);
                        }
                        break;

                    case CmdWaitTouch:
                        FlushBubble();
                        break;

                    case CmdChoice:
                        FlushBubble();
                        if (args.Length >= 2 && !string.IsNullOrEmpty(args[0]))
                        {
                            if (_lines.Count == 0)
                            {
                                _lines.Add(new Line
                                {
                                    Text = "選択肢を選んでください",
                                    Bgm = currentBgm,
                                    BackgroundId = currentBgId,
                                    Location = currentLocation,
                                    Cast = SnapshotCast(cast, castOrder, activeSpeakerId),
                                    RowIndex = r,
                                });
                            }
                            Line hostLine = _lines[_lines.Count - 1];
                            if (hostLine.Choices == null)
                                hostLine.Choices = new List<ChoiceOption>();
                            hostLine.Choices.Add(new ChoiceOption
                            {
                                Text = CleanText(args[0]).Replace("\n", " ").Trim(),
                                TargetLabel = args[1]?.Trim(),
                            });
                        }
                        break;

                    case CmdLabel:
                        FlushBubble();
                        if (args.Length >= 1 && !string.IsNullOrEmpty(args[0]))
                            pendingLabels.Add(args[0].Trim());
                        break;

                    case CmdJump:
                        FlushBubble();
                        if (args.Length >= 1 && !string.IsNullOrEmpty(args[0]) && _lines.Count > 0)
                        {
                            Line prev = _lines[_lines.Count - 1];
                            if (string.IsNullOrEmpty(prev.JumpTargetLabel))
                                prev.JumpTargetLabel = args[0].Trim();
                        }
                        break;
                }
            }

            FlushBubble();

            // Any label declared after the final line maps to end-of-script.
            for (int i = 0; i < pendingLabels.Count; i++)
            {
                if (!_labelToLine.ContainsKey(pendingLabels[i]))
                    _labelToLine[pendingLabels[i]] = _lines.Count;
            }
        }

        void BuildFallbackLines()
        {
            string pendingVoice = null;
            string currentBgm = null;

            for (int i = 0; i < _rows.Count; i++)
            {
                Row row = _rows[i];
                string[] args = row.Args;
                if (args.Length == 1 && args[0] != null)
                {
                    if (args[0].StartsWith("voice_", StringComparison.Ordinal))
                    {
                        pendingVoice = args[0];
                        continue;
                    }
                    if (args[0].StartsWith("bgm/", StringComparison.Ordinal))
                    {
                        currentBgm = args[0];
                        continue;
                    }
                }

                if (args.Length >= 2 && IsProse(args[1], 2))
                {
                    _lines.Add(new Line
                    {
                        Speaker = CleanSpeaker(args[0]),
                        Text = CleanText(args[1]).Trim(),
                        Voice = pendingVoice,
                        Bgm = currentBgm,
                        RowIndex = i,
                    });
                    pendingVoice = null;
                }
                else if (args.Length == 1 && IsProse(args[0], 4))
                {
                    _lines.Add(new Line
                    {
                        Text = CleanText(args[0]).Trim(),
                        Voice = pendingVoice,
                        Bgm = currentBgm,
                        RowIndex = i,
                    });
                    pendingVoice = null;
                }
            }
        }

        static StageChara[] SnapshotCast(
            Dictionary<string, CharaState> cast, List<string> order, string activeSpeakerId)
        {
            var list = new List<StageChara>();
            for (int i = 0; i < order.Count; i++)
            {
                if (!cast.TryGetValue(order[i], out CharaState st) || !st.Visible) continue;
                list.Add(new StageChara
                {
                    CharaId = st.CharaId,
                    Slot = st.Slot,
                    Costume = st.Costume,
                    Face = st.Face,
                    IsActive = !string.IsNullOrEmpty(activeSpeakerId) &&
                               string.Equals(st.CharaId, activeSpeakerId, StringComparison.Ordinal),
                });
            }
            list.Sort((a, b) => SlotSortOrder(a.Slot).CompareTo(SlotSortOrder(b.Slot)));
            return list.Count > 0 ? list.ToArray() : Array.Empty<StageChara>();
        }

        static int SlotSortOrder(string slot)
        {
            switch (slot)
            {
                case "LL": return 0;
                case "L":  return 1;
                case "LC": return 2;
                case "C":  return 3;
                case "RC": return 4;
                case "R":  return 5;
                case "RR": return 6;
                default:   return 3;
            }
        }

        static string NormalizeCharaId(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string s = raw.Trim();
            if (string.Equals(s, "leader", StringComparison.OrdinalIgnoreCase))
                return "101";
            return s;
        }

        static string CleanSpeaker(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string s = CleanText(raw).Trim();
            return s.Length == 0 ? null : s;
        }

        /// <summary>Replaces CGSS player-name placeholders with a readable Producer label.</summary>
        static string CleanText(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return string.Empty;
            string s = raw;
            if (s.IndexOf('{') >= 0)
            {
                s = s.Replace("{0}P", "プロデューサー");
                s = s.Replace("{0}Ｐ", "プロデューサー");
                s = s.Replace("{0}", "プロデューサー");
            }
            return s;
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
                return text.Replace("\\n", "\n");
            }
            catch (Exception)
            {
                return null;
            }
        }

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
