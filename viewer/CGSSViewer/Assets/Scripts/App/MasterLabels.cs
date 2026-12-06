using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using CGSSViewer.Generated;
using UnityEngine;

namespace CGSSViewer.App
{
    /// <summary>
    /// Human-readable names for idols and songs, read from the master dump.
    ///
    /// The dump deliberately contains every table that has an id-like and a
    /// name-like column, not just the two tables the viewer happens to need.
    /// Rather than naming those tables in code, this loader keeps the tables
    /// that actually contain the ids the viewer asks for and picks the one with
    /// the best coverage (smallest table wins a tie). A new master table with
    /// better coverage is picked up without a code change.
    ///
    /// <c>labels.bin</c> is the fast path: a flat index the dumper writes beside
    /// the canonical <c>labels.json</c>. Parsing half a million JSON objects at
    /// startup costs about a minute, which is not acceptable for a viewer.
    /// </summary>
    public sealed class MasterLabels
    {
        readonly Dictionary<string, string> _idols = new Dictionary<string, string>(StringComparer.Ordinal);
        readonly Dictionary<string, string> _songs = new Dictionary<string, string>(StringComparer.Ordinal);

        public int IdolCount => _idols.Count;
        public int SongCount => _songs.Count;
        public string IdolTable { get; private set; }
        public string SongTable { get; private set; }

        public string IdolName(string charaId)
        {
            string key = NormalizeId(charaId);
            return key != null && _idols.TryGetValue(key, out string name) ? name : null;
        }

        public string SongName(int musicId)
        {
            if (musicId <= 0) return null;
            string key = musicId.ToString(CultureInfo.InvariantCulture);
            return _songs.TryGetValue(key, out string name) ? name : null;
        }

        /// <summary>
        /// Loads the binary index when present, otherwise falls back to the
        /// JSON dump (slow, but keeps a labels-only install working).
        /// </summary>
        public static MasterLabels Load(string binPath, string jsonPath,
                                        IEnumerable<string> idolIds, IEnumerable<int> songIds)
        {
            var labels = new MasterLabels();
            var wantedIdols = new HashSet<string>(StringComparer.Ordinal);
            if (idolIds != null)
                foreach (string id in idolIds)
                {
                    string key = NormalizeId(id);
                    if (!string.IsNullOrEmpty(key)) wantedIdols.Add(key);
                }

            var wantedSongs = new HashSet<string>(StringComparer.Ordinal);
            if (songIds != null)
                foreach (int id in songIds)
                    if (id > 0) wantedSongs.Add(id.ToString(CultureInfo.InvariantCulture));

            if (File.Exists(binPath))
            {
                try
                {
                    if (labels.LoadBinary(binPath, wantedIdols, wantedSongs)) return labels;
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                    Debug.Log("[labels] " + binPath + " is unreadable; falling back to JSON");
                }
            }
            else
            {
                Debug.Log("[labels] no " + binPath + "; falling back to " + jsonPath);
            }

            labels.LoadJson(jsonPath, wantedIdols, wantedSongs);
            return labels;
        }

        /// <summary>
        /// Reads <c>labels.bin</c>: CGLB, version, table names, then
        /// (table index, int64 id, name length, UTF-8 name) per entry.
        /// </summary>
        bool LoadBinary(string path, HashSet<string> wantedIdols, HashSet<string> wantedSongs)
        {
            byte[] data = File.ReadAllBytes(path);
            string magic = data.Length >= 4 ? Encoding.ASCII.GetString(data, 0, 4) : "";
            if (data.Length < 12 || magic != CgssFormat.LabelIndexMagic)
            {
                Debug.Log("[labels] " + path + " is not a CGLB index");
                return false;
            }

            int at = 4;
            uint version = ReadU32(data, ref at);
            if (version != CgssFormat.LabelIndexVersion)
            {
                Debug.Log("[labels] " + path + " has unsupported version " + version);
                return false;
            }

            uint tableCount = ReadU32(data, ref at);
            if (tableCount > 100000)
            {
                Debug.Log("[labels] " + path + " has implausible table count " + tableCount);
                return false;
            }

            var tables = new string[tableCount];
            for (int i = 0; i < tableCount; i++)
            {
                uint length = ReadU32(data, ref at);
                if (length > data.Length - at) throw new InvalidDataException("table name past end");
                tables[i] = Encoding.UTF8.GetString(data, at, (int)length);
                at += (int)length;
            }

            uint entryCount = ReadU32(data, ref at);
            var tableCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            var idolCandidates = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            var songCandidates = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);

            for (uint i = 0; i < entryCount; i++)
            {
                uint table = ReadU32(data, ref at);
                long id = ReadI64(data, ref at);
                uint length = ReadU32(data, ref at);
                if (length > data.Length - at) throw new InvalidDataException("label name past end");

                string tableName = table < tableCount ? tables[table] : null;
                if (tableName != null)
                {
                    tableCounts.TryGetValue(tableName, out int count);
                    tableCounts[tableName] = count + 1;
                }

                string key = id.ToString(CultureInfo.InvariantCulture);
                bool wantIdol = wantedIdols.Contains(key);
                bool wantSong = wantedSongs.Contains(key);
                if (tableName != null && (wantIdol || wantSong))
                {
                    string name = CleanName(Encoding.UTF8.GetString(data, at, (int)length));
                    if (wantIdol) AddCandidate(idolCandidates, tableName, key, name);
                    if (wantSong) AddCandidate(songCandidates, tableName, key, name);
                }

                at += (int)length;
            }

            Assign(idolCandidates, songCandidates, tableCounts);
            Debug.Log($"[labels] {entryCount:N0} indexed pairs from {path}; " +
                      $"idols {IdolTable ?? "none"} {IdolCount}/{wantedIdols.Count}, " +
                      $"songs {SongTable ?? "none"} {SongCount}/{wantedSongs.Count}");
            return true;
        }

        /// <summary>
        /// Fallback for a dump that only has <c>labels.json</c>. It is one
        /// indented object per six lines, so it is read a line at a time
        /// instead of building a full JSON DOM.
        /// </summary>
        void LoadJson(string path, HashSet<string> wantedIdols, HashSet<string> wantedSongs)
        {
            if (!File.Exists(path))
            {
                Debug.Log("[labels] no " + path);
                return;
            }

            var idolCandidates = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            var songCandidates = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            var tableCounts = new Dictionary<string, int>(StringComparer.Ordinal);

            int entries = 0;
            try
            {
                using (var reader = new StreamReader(path, Encoding.UTF8))
                {
                    string table = null, id = null, name = null;
                    bool wantIdol = false, wantSong = false;
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (line.StartsWith("  \"table\": \"", StringComparison.Ordinal))
                        {
                            table = Field(line);
                            tableCounts.TryGetValue(table, out int count);
                            tableCounts[table] = count + 1;
                        }
                        else if (line.StartsWith("  \"id\": \"", StringComparison.Ordinal))
                        {
                            id = NormalizeId(Field(line));
                            wantIdol = id != null && wantedIdols.Contains(id);
                            wantSong = id != null && wantedSongs.Contains(id);
                        }
                        else if (line.StartsWith("  \"name\": \"", StringComparison.Ordinal) &&
                                 (wantIdol || wantSong))
                        {
                            name = CleanName(Unescape(Field(line)));
                        }
                        else if (line == " }" || line == " },")
                        {
                            if (table != null && id != null)
                            {
                                entries++;
                                if (name != null)
                                {
                                    if (wantIdol) AddCandidate(idolCandidates, table, id, name);
                                    if (wantSong) AddCandidate(songCandidates, table, id, name);
                                }
                            }

                            table = null;
                            id = null;
                            name = null;
                            wantIdol = false;
                            wantSong = false;
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                return;
            }

            Assign(idolCandidates, songCandidates, tableCounts);
            Debug.Log($"[labels] {entries:N0} pairs from {path}; " +
                      $"idols {IdolTable ?? "none"} {IdolCount}/{wantedIdols.Count}, " +
                      $"songs {SongTable ?? "none"} {SongCount}/{wantedSongs.Count}");
        }

        void Assign(Dictionary<string, Dictionary<string, string>> idolCandidates,
                    Dictionary<string, Dictionary<string, string>> songCandidates,
                    IDictionary<string, int> tableCounts)
        {
            IdolTable = Choose(idolCandidates, tableCounts, out Dictionary<string, string> idols);
            SongTable = Choose(songCandidates, tableCounts, out Dictionary<string, string> songs);
            foreach (var pair in idols) _idols[pair.Key] = pair.Value;
            foreach (var pair in songs) _songs[pair.Key] = pair.Value;
        }

        static void AddCandidate(Dictionary<string, Dictionary<string, string>> candidates,
                                 string table, string id, string name)
        {
            if (!candidates.TryGetValue(table, out Dictionary<string, string> map))
                candidates[table] = map = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!map.ContainsKey(id)) map[id] = name;
        }

        /// <summary>
        /// Picks the table that covers the most requested ids; a smaller table
        /// wins a coverage tie, which keeps a broad table (cards, items, skill
        /// names) from shadowing the canonical character or song table.
        /// </summary>
        static string Choose(Dictionary<string, Dictionary<string, string>> candidates,
                             IDictionary<string, int> tableCounts,
                             out Dictionary<string, string> chosen)
        {
            chosen = new Dictionary<string, string>(StringComparer.Ordinal);
            string bestTable = null;
            int bestCoverage = -1;
            int bestCount = int.MaxValue;

            foreach (var pair in candidates)
            {
                int coverage = pair.Value.Count;
                int count = tableCounts.TryGetValue(pair.Key, out int n) ? n : int.MaxValue;
                if (coverage > bestCoverage || (coverage == bestCoverage && count < bestCount))
                {
                    bestTable = pair.Key;
                    bestCoverage = coverage;
                    bestCount = count;
                    chosen = pair.Value;
                }
            }

            return bestTable;
        }

        static string NormalizeId(string id)
        {
            if (id == null) return null;
            id = id.Trim();
            if (id.Length == 0) return id;

            int start = 0;
            while (start < id.Length - 1 && id[start] == '0') start++;
            return start == 0 ? id : id.Substring(start);
        }

        static string CleanName(string name)
        {
            if (name == null) return null;
            // Some master names use a literal backslash-n as a display break.
            return name.Replace("\\n", " ").Replace('\r', ' ').Replace('\n', ' ').Trim();
        }

        static uint ReadU32(byte[] data, ref int at)
        {
            if (data.Length - at < 4) throw new InvalidDataException("truncated uint32");
            uint value = (uint)(data[at] | data[at + 1] << 8 | data[at + 2] << 16 | data[at + 3] << 24);
            at += 4;
            return value;
        }

        static long ReadI64(byte[] data, ref int at)
        {
            if (data.Length - at < 8) throw new InvalidDataException("truncated int64");
            ulong low = (uint)(data[at] | data[at + 1] << 8 | data[at + 2] << 16 | data[at + 3] << 24);
            ulong high = (uint)(data[at + 4] | data[at + 5] << 8 | data[at + 6] << 16 | data[at + 7] << 24);
            at += 8;
            return unchecked((long)(low | high << 32));
        }

        /// <summary>Value of a `"key": "value"` line, still JSON-escaped.</summary>
        static string Field(string line)
        {
            int colon = line.IndexOf(':');
            int first = colon < 0 ? -1 : line.IndexOf('"', colon + 1);
            int last = line.LastIndexOf('"');
            return first >= 0 && last > first ? line.Substring(first + 1, last - first - 1) : null;
        }

        static string Unescape(string raw)
        {
            if (raw == null || raw.IndexOf('\\') < 0) return raw;

            var value = new StringBuilder(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (c != '\\' || i + 1 >= raw.Length)
                {
                    value.Append(c);
                    continue;
                }

                char escape = raw[++i];
                switch (escape)
                {
                    case '"': value.Append('"'); break;
                    case '\\': value.Append('\\'); break;
                    case '/': value.Append('/'); break;
                    case 'b': value.Append('\b'); break;
                    case 'f': value.Append('\f'); break;
                    case 'n': value.Append('\n'); break;
                    case 'r': value.Append('\r'); break;
                    case 't': value.Append('\t'); break;
                    case 'u':
                        if (i + 4 < raw.Length &&
                            ushort.TryParse(raw.Substring(i + 1, 4), NumberStyles.HexNumber,
                                            CultureInfo.InvariantCulture, out ushort code))
                        {
                            value.Append((char)code);
                            i += 4;
                        }
                        break;
                    default: value.Append(escape); break;
                }
            }

            return value.ToString();
        }
    }
}
