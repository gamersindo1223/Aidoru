using System;
using System.Collections.Generic;
using System.IO;
using CGSSViewer.Assets;
using CGSSViewer.Generated;
using UnityEngine;

namespace CGSSViewer.App
{
    /// <summary>
    /// Searchable catalog of every cached CGSS story script cross-referenced
    /// with master tables (<c>story_detail.json</c> and <c>story_category.json</c>)
    /// and voice-bank availability (<c>c/story_&lt;id&gt;.acb</c>).
    /// </summary>
    public sealed class StoryCatalog
    {
        public enum CategoryKind
        {
            All = 0,
            Main = 1,
            Event = 2,
            Idol = 3,
            Memorial = 4,
            Extra = 5,
        }

        public static readonly string[] CategoryLabels =
        {
            "All", "Main", "Event", "Idol", "Mem", "Extra",
        };

        public sealed class Entry
        {
            public int StoryId;
            public string BundleName;
            public CategoryKind Kind;
            public string CategoryTag;
            public string CategoryTitle;
            public string Title;
            public string SubTitle;
            public int Chapter;
            public int CharaId;
            public bool HasVoice;
            public string DisplayTitle;
            public string DisplaySub;
            public string SearchBlob;
        }

        [Serializable]
        sealed class DetailRow
        {
            public int id;
            public int category_id;
            public int story_detail_type;
            public int chapter;
            public string title;
            public string sub_title;
            public int disp_order;
            public int dialog_id;
            public int open_chara_id;
        }

        [Serializable]
        sealed class DetailTable
        {
            public DetailRow[] rows;
        }

        [Serializable]
        sealed class CategoryRow
        {
            public int id;
            public int type;
            public int chara_id;
            public string title;
            public string sub_title;
            public int disp_order;
        }

        [Serializable]
        sealed class CategoryTable
        {
            public CategoryRow[] rows;
        }

        readonly List<Entry> _entries = new List<Entry>();
        readonly Dictionary<int, Entry> _byId = new Dictionary<int, Entry>();
        readonly int[] _counts = new int[CategoryLabels.Length];

        public IReadOnlyList<Entry> Entries => _entries;

        public int CountOf(CategoryKind kind)
        {
            int idx = (int)kind;
            return idx >= 0 && idx < _counts.Length ? _counts[idx] : 0;
        }

        public Entry FindById(int storyId) => _byId.TryGetValue(storyId, out Entry e) ? e : null;

        public Entry FindByBundle(string bundleName)
        {
            int id = ParseStoryId(bundleName);
            return id > 0 ? FindById(id) : null;
        }

        public static StoryCatalog Load(IReadOnlyList<string> cachedBundles, BundleHost host, string masterDir)
        {
            var catalog = new StoryCatalog();
            if (cachedBundles == null || cachedBundles.Count == 0) return catalog;

            var cachedById = new Dictionary<int, string>(cachedBundles.Count);
            for (int i = 0; i < cachedBundles.Count; i++)
            {
                int id = ParseStoryId(cachedBundles[i]);
                if (id > 0 && !cachedById.ContainsKey(id))
                    cachedById[id] = cachedBundles[i];
            }

            var categories = LoadCategories(Path.Combine(masterDir, "tables", "story_category.json"));
            var details = LoadDetails(Path.Combine(masterDir, "tables", "story_detail.json"));

            var usedIds = new HashSet<int>();
            if (details != null)
            {
                for (int i = 0; i < details.Length; i++)
                {
                    DetailRow d = details[i];
                    if (d == null || d.dialog_id <= 0) continue;
                    if (!cachedById.TryGetValue(d.dialog_id, out string bundle)) continue;
                    if (!usedIds.Add(d.dialog_id)) continue;

                    categories.TryGetValue(d.category_id, out CategoryRow cat);
                    CategoryKind kind = ClassifyKind(d.story_detail_type, cat != null ? cat.type : 0, d.dialog_id);
                    string catTitle = (cat?.title ?? "").Trim();
                    string title = (d.title ?? "").Trim();
                    string sub = (d.sub_title ?? "").Trim();

                    string displayTitle = BuildDisplayTitle(kind, catTitle, title, sub, d.dialog_id);
                    string displaySub = BuildDisplaySub(kind, catTitle, title, sub, d.dialog_id);
                    bool hasVoice = host != null && host.Has($"c/story_{d.dialog_id:D7}.acb");

                    var entry = new Entry
                    {
                        StoryId = d.dialog_id,
                        BundleName = bundle,
                        Kind = kind,
                        CategoryTag = TagOf(kind),
                        CategoryTitle = catTitle,
                        Title = title,
                        SubTitle = sub,
                        Chapter = d.chapter,
                        CharaId = cat != null && cat.chara_id > 0 ? cat.chara_id : d.open_chara_id,
                        HasVoice = hasVoice,
                        DisplayTitle = displayTitle,
                        DisplaySub = displaySub,
                        SearchBlob = $"{d.dialog_id} {TagOf(kind)} {catTitle} {title} {sub}",
                    };
                    catalog.Add(entry);
                }
            }

            // Include any cached story scripts that did not appear in story_detail.json.
            foreach (var kv in cachedById)
            {
                if (usedIds.Contains(kv.Key)) continue;
                CategoryKind kind = ClassifyByIdPrefix(kv.Key);
                bool hasVoice = host != null && host.Has($"c/story_{kv.Key:D7}.acb");
                catalog.Add(new Entry
                {
                    StoryId = kv.Key,
                    BundleName = kv.Value,
                    Kind = kind,
                    CategoryTag = TagOf(kind),
                    Title = $"Story {kv.Key:D7}",
                    SubTitle = kv.Value,
                    HasVoice = hasVoice,
                    DisplayTitle = $"Story #{kv.Key:D7}",
                    DisplaySub = kv.Value,
                    SearchBlob = $"{kv.Key} {TagOf(kind)} {kv.Value}",
                });
            }

            catalog._entries.Sort((a, b) =>
            {
                int ko = KindSortOrder(a.Kind).CompareTo(KindSortOrder(b.Kind));
                if (ko != 0) return ko;
                return a.StoryId.CompareTo(b.StoryId);
            });

            Debug.Log($"[story-catalog] {catalog._entries.Count} stories " +
                      $"(Main:{catalog.CountOf(CategoryKind.Main)} Event:{catalog.CountOf(CategoryKind.Event)} " +
                      $"Idol:{catalog.CountOf(CategoryKind.Idol)} Mem:{catalog.CountOf(CategoryKind.Memorial)} " +
                      $"Extra:{catalog.CountOf(CategoryKind.Extra)})");
            return catalog;
        }

        void Add(Entry entry)
        {
            _entries.Add(entry);
            _byId[entry.StoryId] = entry;
            _counts[(int)CategoryKind.All]++;
            _counts[(int)entry.Kind]++;
        }

        public void Filter(CategoryKind kind, string query, bool voicedOnly, List<Entry> results)
        {
            results.Clear();
            string q = (query ?? "").Trim();
            for (int i = 0; i < _entries.Count; i++)
            {
                Entry e = _entries[i];
                if (kind != CategoryKind.All && e.Kind != kind) continue;
                if (voicedOnly && !e.HasVoice) continue;
                if (q.Length > 0 && e.SearchBlob.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                results.Add(e);
            }
        }

        static Dictionary<int, CategoryRow> LoadCategories(string path)
        {
            var map = new Dictionary<int, CategoryRow>();
            if (!File.Exists(path)) return map;
            try
            {
                string raw = File.ReadAllText(path);
                var table = JsonUtility.FromJson<CategoryTable>("{\"rows\":" + raw + "}");
                if (table?.rows != null)
                {
                    for (int i = 0; i < table.rows.Length; i++)
                        if (table.rows[i] != null) map[table.rows[i].id] = table.rows[i];
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[story-catalog] {path}: {e.Message}");
            }
            return map;
        }

        static DetailRow[] LoadDetails(string path)
        {
            if (!File.Exists(path)) return null;
            try
            {
                string raw = File.ReadAllText(path);
                var table = JsonUtility.FromJson<DetailTable>("{\"rows\":" + raw + "}");
                return table?.rows;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[story-catalog] {path}: {e.Message}");
                return null;
            }
        }

        static CategoryKind ClassifyKind(int detailType, int categoryType, int dialogId)
        {
            switch (detailType)
            {
                case 1: return CategoryKind.Main;
                case 2: return CategoryKind.Idol;
                case 3: return CategoryKind.Memorial;
                case 11:
                case 12:
                case 13:
                case 14:
                case 15:
                case 16:
                case 17:
                    return CategoryKind.Event;
                case 4:
                case 5:
                case 6:
                case 7:
                case 8:
                    return CategoryKind.Extra;
            }

            switch (categoryType)
            {
                case 1: return CategoryKind.Main;
                case 2: return CategoryKind.Idol;
                case 3: return CategoryKind.Event;
                case 4:
                case 5:
                case 6:
                case 7:
                case 8:
                    return CategoryKind.Extra;
            }

            return ClassifyByIdPrefix(dialogId);
        }

        static CategoryKind ClassifyByIdPrefix(int dialogId)
        {
            int lead = dialogId / 1000000;
            switch (lead)
            {
                case 1: return CategoryKind.Main;
                case 2: return CategoryKind.Idol;
                case 3: return CategoryKind.Memorial;
                case 5: return CategoryKind.Event;
                default: return CategoryKind.Extra;
            }
        }

        static int KindSortOrder(CategoryKind k)
        {
            switch (k)
            {
                case CategoryKind.Main: return 0;
                case CategoryKind.Event: return 1;
                case CategoryKind.Idol: return 2;
                case CategoryKind.Memorial: return 3;
                default: return 4;
            }
        }

        static string TagOf(CategoryKind k)
        {
            switch (k)
            {
                case CategoryKind.Main: return "MAIN";
                case CategoryKind.Event: return "EVENT";
                case CategoryKind.Idol: return "IDOL";
                case CategoryKind.Memorial: return "MEM";
                default: return "EXTRA";
            }
        }

        static string BuildDisplayTitle(CategoryKind kind, string cat, string title, string sub, int id)
        {
            switch (kind)
            {
                case CategoryKind.Main:
                    return !string.IsNullOrEmpty(sub) ? $"{title} {sub}" : (title.Length > 0 ? title : $"Main #{id}");
                case CategoryKind.Event:
                    if (!string.IsNullOrEmpty(cat) && !string.IsNullOrEmpty(title))
                        return $"{cat} — {title}";
                    return !string.IsNullOrEmpty(title) ? title : $"Event #{id}";
                case CategoryKind.Memorial:
                    if (!string.IsNullOrEmpty(cat) && !string.IsNullOrEmpty(title))
                        return $"{cat} {title}";
                    return !string.IsNullOrEmpty(sub) ? sub : $"Memorial #{id}";
                case CategoryKind.Idol:
                    return !string.IsNullOrEmpty(title) ? title : (!string.IsNullOrEmpty(cat) ? cat : $"Idol #{id}");
                default:
                    if (!string.IsNullOrEmpty(title)) return title;
                    if (!string.IsNullOrEmpty(cat)) return cat;
                    return $"Story #{id}";
            }
        }

        static string BuildDisplaySub(CategoryKind kind, string cat, string title, string sub, int id)
        {
            if (kind == CategoryKind.Event && !string.IsNullOrEmpty(sub) &&
                !string.Equals(sub, cat, StringComparison.Ordinal))
                return $"{sub}  ·  #{id}";
            if (!string.IsNullOrEmpty(sub) && !string.Equals(sub, title, StringComparison.Ordinal))
                return $"{sub}  ·  #{id}";
            if (!string.IsNullOrEmpty(cat) && !string.Equals(cat, title, StringComparison.Ordinal))
                return $"{cat}  ·  #{id}";
            return $"#{id}";
        }

        static int ParseStoryId(string bundleName)
        {
            string prefix = CgssBundles.StoryScriptPrefix;
            if (string.IsNullOrEmpty(bundleName) || !bundleName.StartsWith(prefix, StringComparison.Ordinal))
                return 0;
            int end = bundleName.LastIndexOf('.');
            if (end < 0) end = bundleName.Length;
            return int.TryParse(bundleName.Substring(prefix.Length, end - prefix.Length), out int id) ? id : 0;
        }
    }
}
