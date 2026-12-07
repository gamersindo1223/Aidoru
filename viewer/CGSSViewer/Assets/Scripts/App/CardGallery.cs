using System;
using System.Collections.Generic;
using System.IO;
using CGSSViewer.Assets;
using UnityEngine;

namespace CGSSViewer.App
{
    /// <summary>
    /// One row of <c>viewer/Data/master/cards.json</c>. Field names match the
    /// JSON exactly because <see cref="JsonUtility"/> binds by name; the file is
    /// written by <c>tools/export_card_data.py</c>.
    /// </summary>
    [Serializable]
    sealed class CardRow
    {
        public int id;
        public string name;
        public int chara_id;
        public string chara_name;
        public int rarity;
        public int attribute;
        public int hp;
        public int vocal;
        public int dance;
        public int visual;
        public int skill_id;
        public int open_story_id;
        public int solo_live;
        public int voice_flag;
    }

    /// <summary>
    /// The object wrapper <see cref="JsonUtility"/> needs around the top-level
    /// array in <c>cards.json</c>.
    /// </summary>
    [Serializable]
    sealed class CardFile
    {
        public CardRow[] cards;
    }

    /// <summary>
    /// A full-screen IMGUI browser over the game's cached card art.
    ///
    /// The grid requests <c>card_&lt;id&gt;_m.unity3d</c> thumbnails (falling
    /// back to <c>_l</c> when the host cannot decode the RGBA4444 <c>_m</c> art)
    /// only for the rows inside the scroll viewport, and the detail pane asks
    /// for <c>_xl</c> (then <c>_l</c>, then <c>_m</c>) for the selected card.
    /// Textures are decoded by <see cref="BundleHost.Textures"/>, kept in a
    /// small LRU cache, and released with <see cref="BundleHost.Unload"/> --
    /// never <see cref="BundleHost.UnloadAll"/>, because the main viewer shares
    /// the host and owns its own bundles.
    ///
    /// The gallery owns only what it asked the host for. Card ids without a
    /// cached bundle (the 172 NPC cards in this master) show a placeholder.
    ///
    ///     gallery.Tick();   // keyboard, only while Visible
    ///     gallery.Draw();   // IMGUI, from OnGUI
    /// </summary>
    public sealed class CardGallery : IDisposable
    {
        const int TextureBudget = 30;
        const float Margin = 10f;
        const float HeaderHeight = 36f;
        const float FooterHeight = 28f;
        const float GridGap = 6f;
        const float MaxThumb = 200f;

        sealed class CachedArt
        {
            public string Bundle;
            public Texture2D Texture;
            public int Used;
        }

        readonly BundleIndex _index;
        readonly BundleHost _host;
        readonly List<CardRow> _cards = new List<CardRow>();
        readonly Dictionary<string, CachedArt> _art = new Dictionary<string, CachedArt>(StringComparer.Ordinal);
        readonly HashSet<string> _unavailable = new HashSet<string>(StringComparer.Ordinal);

        string _status = "cards: not loaded";
        int _selected;
        Vector2 _gridScroll;
        bool _scrollToSelection;
        bool _disposed;
        bool _thumbFormatChecked;
        bool _thumbUseM;

        bool _styles;
        GUIStyle _titleStyle;
        GUIStyle _headerStyle;
        GUIStyle _nameStyle;
        GUIStyle _bodyStyle;
        GUIStyle _smallStyle;
        GUIStyle _hintStyle;
        GUIStyle _centerStyle;
        GUIStyle _cellNameStyle;
        GUIStyle _cellNameSelected;
        GUIStyle _statLabel;
        GUIStyle _statValue;

        /// <summary>
        /// Loads <paramref name="cardsJsonPath"/> and prepares the browser. A
        /// missing or malformed file leaves <see cref="Count"/> at 0 and puts
        /// the reason in <see cref="Status"/> instead of throwing.
        /// </summary>
        public CardGallery(BundleIndex index, BundleHost host, string cardsJsonPath)
        {
            _index = index ?? throw new ArgumentNullException(nameof(index));
            _host = host ?? throw new ArgumentNullException(nameof(host));
            Load(cardsJsonPath);
        }

        /// <summary>Number of cards in the loaded catalogue.</summary>
        public int Count => _cards.Count;

        /// <summary>Whether <see cref="Draw"/> and <see cref="Tick"/> do anything.</summary>
        public bool Visible { get; set; }

        /// <summary>Load summary or the reason the catalogue is empty.</summary>
        public string Status => _status;

        /// <summary>Shows the gallery, or hides it if it is already showing.</summary>
        public void Toggle()
        {
            Visible = !Visible;
            if (Visible) _scrollToSelection = true;
        }

        /// <summary>Selects a card (wrapping) and shows the gallery.</summary>
        public void Open(int index)
        {
            Visible = true;
            if (_cards.Count == 0) return;
            _selected = ((index % _cards.Count) + _cards.Count) % _cards.Count;
            _scrollToSelection = true;
        }

        /// <summary>Moves the selection by <paramref name="step"/>, wrapping.</summary>
        public void Next(int step)
        {
            if (_cards.Count == 0) return;
            long next = (long)_selected + step;
            _selected = (int)((next % _cards.Count + _cards.Count) % _cards.Count);
            _scrollToSelection = true;
        }

        /// <summary>Reads the gallery's keys; does nothing unless visible.</summary>
        public void Tick()
        {
            if (_disposed || !Visible) return;

            if (Input.GetKeyDown(KeyCode.Escape))
            {
                Visible = false;
                return;
            }
            if (Input.GetKeyDown(KeyCode.C))
            {
                Toggle();
                return;
            }
            if (_cards.Count == 0) return;

            int columns = ColumnsFor(Screen.width);
            if (Input.GetKeyDown(KeyCode.LeftArrow)) Next(-1);
            if (Input.GetKeyDown(KeyCode.RightArrow)) Next(1);
            if (Input.GetKeyDown(KeyCode.UpArrow)) Next(-columns);
            if (Input.GetKeyDown(KeyCode.DownArrow)) Next(columns);
            if (Input.GetKeyDown(KeyCode.PageUp)) Next(-PageSize());
            if (Input.GetKeyDown(KeyCode.PageDown)) Next(PageSize());
            if (Input.GetKeyDown(KeyCode.Home)) Open(0);
            if (Input.GetKeyDown(KeyCode.End)) Open(_cards.Count - 1);
        }

        /// <summary>Draws the full-screen browser. Call from OnGUI.</summary>
        public void Draw()
        {
            if (_disposed || !Visible) return;
            EnsureStyles();

            Fill(new Rect(0, 0, Screen.width, Screen.height),
                 new Color(0.03f, 0.04f, 0.06f, 0.97f));
            Fill(new Rect(0, 0, Screen.width, HeaderHeight),
                 new Color(0.08f, 0.10f, 0.14f, 1f));
            GUI.Label(new Rect(Margin, 0, 220f, HeaderHeight), "Card gallery", _titleStyle);
            GUI.Label(new Rect(230f, 0, Screen.width - 340f - Margin, HeaderHeight),
                      HeaderText(), _headerStyle);
            if (GUI.Button(new Rect(Screen.width - 96f, 6f, 86f, 24f), "← Back (Esc)", UiTheme.Button))
            {
                Visible = false;
                return;
            }

            if (_cards.Count == 0)
            {
                GUI.Label(new Rect(Margin, HeaderHeight + Margin,
                                   Screen.width - Margin * 2f, 48f),
                          _status, _bodyStyle);
                DrawFooter();
                return;
            }

            float top = HeaderHeight + Margin;
            float height = Screen.height - HeaderHeight - FooterHeight - Margin * 2f;
            var gridPanel = new Rect(Margin, top, GridPanelWidth(Screen.width), height);
            var detailPanel = new Rect(Screen.width - DetailWidth(Screen.width) - Margin,
                                       top, DetailWidth(Screen.width), height);

            Fill(gridPanel, new Color(0.07f, 0.08f, 0.11f, 1f));
            Fill(detailPanel, new Color(0.09f, 0.10f, 0.14f, 1f));

            DrawGrid(gridPanel);
            DrawDetail(detailPanel);
            DrawFooter();
        }

        /// <summary>Releases every texture this gallery loaded from the host.</summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Visible = false;
            foreach (string bundle in new List<string>(_art.Keys)) Release(bundle);
            _art.Clear();
            _unavailable.Clear();
        }

        void Load(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                _status = "cards: no cards.json path";
                return;
            }
            if (!File.Exists(path))
            {
                _status = "cards: missing " + path;
                return;
            }

            try
            {
                string json = File.ReadAllText(path);
                if (string.IsNullOrWhiteSpace(json))
                {
                    _status = "cards: " + path + " is empty";
                    return;
                }

                // JsonUtility refuses a top-level array; wrapping the same text
                // in an object is enough to read it.
                var file = JsonUtility.FromJson<CardFile>("{\"cards\":" + json + "}");
                if (file == null || file.cards == null)
                {
                    _status = "cards: " + path + " did not parse";
                    return;
                }

                foreach (var card in file.cards)
                    if (card != null) _cards.Add(card);
                _cards.Sort((a, b) => a.id.CompareTo(b.id));
                _selected = 0;

                int withArt = 0;
                foreach (var card in _cards)
                    if (HasArt(card.id)) withArt++;
                _status = $"{_cards.Count:N0} cards · {withArt:N0} with art";
                Debug.Log($"[cards] {_status} from {path}");
            }
            catch (Exception e)
            {
                _status = "cards: " + e.Message;
                Debug.LogException(e);
            }
        }

        static string BundleName(int cardId, string size) => $"card_{cardId}_{size}.unity3d";

        bool HasBundle(string bundle) => _index.TryGet(bundle, out var info) && info.Present;

        bool HasArt(int cardId) =>
            HasBundle(BundleName(cardId, "xl")) ||
            HasBundle(BundleName(cardId, "l")) ||
            HasBundle(BundleName(cardId, "m"));

        /// <summary>
        /// The grid thumbnail: <c>_m</c> when the host can decode it, otherwise
        /// <c>_l</c>. The card <c>_m</c> and <c>_sm</c> textures are RGBA4444,
        /// which <see cref="TextureDecoder"/> does not decode today, while the
        /// <c>_l</c> art is RGB565 and does. The first thumbnail decides once,
        /// rather than retrying a failing format for every card.
        /// </summary>
        Texture2D Thumb(int cardId)
        {
            if (!_thumbFormatChecked)
            {
                _thumbFormatChecked = true;
                foreach (var card in _cards)
                {
                    if (!HasBundle(BundleName(card.id, "m"))) continue;
                    _thumbUseM = Art(card.id, "m") != null;
                    break;
                }
            }

            Texture2D art = _thumbUseM ? Art(cardId, "m") : null;
            if (art == null) art = Art(cardId, "l");
            return art;
        }

        /// <summary>
        /// The card's texture at <paramref name="size"/>, loading it through the
        /// host on first use. Returns null when the bundle is not cached or
        /// decodes to nothing.
        /// </summary>
        Texture2D Art(int cardId, string size)
        {
            string bundle = BundleName(cardId, size);
            if (!HasBundle(bundle)) return null;
            if (_unavailable.Contains(bundle)) return null;

            if (_art.TryGetValue(bundle, out var cached))
            {
                if (cached.Texture != null)
                {
                    cached.Used = Time.frameCount;
                    return cached.Texture;
                }
                Release(bundle);            // destroyed by an outside UnloadAll
            }

            Texture2D texture = null;
            try
            {
                texture = PickTexture(_host.Textures(bundle), size);
            }
            catch (Exception e)
            {
                Debug.Log($"[cards] {bundle}: {e.Message}");
            }

            // A bundle that decodes to nothing is remembered: the card _m/_sm
            // art is RGBA4444, which TextureDecoder does not handle, and the
            // grid must not pay for that failed decode every frame.
            if (texture == null)
            {
                _unavailable.Add(bundle);
                return null;
            }

            // If every cached texture is on screen this frame, keep one more
            // rather than evicting something that would reload immediately.
            if (_art.Count >= TextureBudget) Evict();
            _art[bundle] = new CachedArt { Bundle = bundle, Texture = texture, Used = Time.frameCount };
            return texture;
        }

        /// <summary>Chooses the framed texture of the requested size.</summary>
        static Texture2D PickTexture(IReadOnlyList<Texture2D> textures, string size)
        {
            if (textures == null || textures.Count == 0) return null;

            string exact = "_" + size;
            Texture2D largest = null;
            foreach (var texture in textures)
            {
                if (texture == null) continue;
                string name = texture.name ?? "";
                if (name.EndsWith("_nf", StringComparison.Ordinal)) continue;
                if (name.EndsWith(exact, StringComparison.Ordinal)) return texture;
                if (largest == null || Area(texture) > Area(largest)) largest = texture;
            }
            if (largest != null) return largest;

            // Only the unframed variants were decodable; show one of those.
            foreach (var texture in textures)
                if (texture != null && (largest == null || Area(texture) > Area(largest)))
                    largest = texture;
            return largest;
        }

        static long Area(Texture2D texture) => (long)texture.width * texture.height;

        /// <summary>Drops the least recently used texture; false if none is idle.</summary>
        bool Evict()
        {
            string oldest = null;
            int oldestUsed = int.MaxValue;
            int frame = Time.frameCount;
            foreach (var pair in _art)
            {
                if (pair.Value.Used == frame) continue;
                if (pair.Value.Used < oldestUsed)
                {
                    oldestUsed = pair.Value.Used;
                    oldest = pair.Key;
                }
            }
            if (oldest == null) return false;
            Release(oldest);
            return true;
        }

        void Release(string bundle)
        {
            if (!_art.Remove(bundle)) return;
            // The host owns the decoded Texture2D objects, so unloading the
            // bundle is what destroys them. UnloadAll would also drop the main
            // viewer's bundles, which this class must never do.
            _host.Unload(bundle);
        }

        static float DetailWidth(int screenWidth) => Mathf.Clamp(screenWidth * 0.34f, 320f, 460f);

        static float GridPanelWidth(int screenWidth) =>
            Mathf.Max(260f, screenWidth - DetailWidth(screenWidth) - Margin * 3f);

        static int ColumnsFor(int screenWidth) =>
            Mathf.Clamp(Mathf.RoundToInt((GridPanelWidth(screenWidth) - 30f) / 190f), 2, 4);

        static float CellWidth(int screenWidth)
        {
            int columns = ColumnsFor(screenWidth);
            return (GridPanelWidth(screenWidth) - 30f - (columns - 1) * GridGap) / columns;
        }

        static float ThumbSize(int screenWidth) => Mathf.Min(CellWidth(screenWidth) - 6f, MaxThumb);

        static float CellHeight(int screenWidth) => ThumbSize(screenWidth) + 32f;

        int PageSize()
        {
            int columns = ColumnsFor(Screen.width);
            float viewHeight = Screen.height - HeaderHeight - FooterHeight - Margin * 2f - 12f;
            int rows = Mathf.Max(1, Mathf.FloorToInt(viewHeight / CellHeight(Screen.width)));
            return Mathf.Max(1, columns * rows);
        }

        string HeaderText()
        {
            if (_cards.Count == 0) return _status;
            string name = _cards[_selected].name ?? "";
            return $"{_status}   [{_selected + 1}/{_cards.Count}] {name}";
        }

        void DrawGrid(Rect panel)
        {
            int columns = ColumnsFor(Screen.width);
            float cellWidth = CellWidth(Screen.width);
            float cellHeight = CellHeight(Screen.width);
            float thumb = ThumbSize(Screen.width);
            int rows = Mathf.Max(1, Mathf.CeilToInt(_cards.Count / (float)columns));

            var view = new Rect(panel.x + 6f, panel.y + 6f,
                                panel.width - 12f, panel.height - 12f);
            float contentWidth = columns * cellWidth + (columns - 1) * GridGap;
            var content = new Rect(0, 0, Mathf.Max(10f, contentWidth), rows * cellHeight);

            if (_scrollToSelection)
            {
                int row = _selected / columns;
                float y = row * cellHeight;
                if (y < _gridScroll.y) _gridScroll.y = y;
                else if (y + cellHeight > _gridScroll.y + view.height)
                    _gridScroll.y = y + cellHeight - view.height;
                _gridScroll.y = Mathf.Max(0f, _gridScroll.y);
                _scrollToSelection = false;
            }

            _gridScroll = GUI.BeginScrollView(view, _gridScroll, content);

            int firstRow = Mathf.Max(0, Mathf.FloorToInt(_gridScroll.y / cellHeight));
            int lastRow = Mathf.Min(rows - 1,
                Mathf.CeilToInt((_gridScroll.y + view.height) / cellHeight));
            for (int row = firstRow; row <= lastRow; row++)
            {
                for (int column = 0; column < columns; column++)
                {
                    int at = row * columns + column;
                    if (at >= _cards.Count) break;
                    var cell = new Rect(column * (cellWidth + GridGap), row * cellHeight,
                                        cellWidth, cellHeight);
                    DrawCell(cell, at, thumb);
                }
            }

            GUI.EndScrollView();
        }

        void DrawCell(Rect cell, int at, float thumb)
        {
            var card = _cards[at];
            bool selected = at == _selected;

            Fill(new Rect(cell.x, cell.y, cell.width, cell.height - 2f),
                 selected ? new Color(0.20f, 0.42f, 0.80f, 0.45f)
                          : new Color(1f, 1f, 1f, 0.025f));

            var artRect = new Rect(cell.x + (cell.width - thumb) * 0.5f,
                                   cell.y + 4f, thumb, thumb);
            Texture2D texture = Thumb(card.id);
            if (texture != null)
            {
                GUI.DrawTexture(artRect, texture, ScaleMode.ScaleToFit, true);
            }
            else
            {
                Fill(artRect, new Color(0.16f, 0.17f, 0.21f, 1f));
                GUI.Label(artRect, "no art", _centerStyle);
            }

            GUI.Label(new Rect(cell.x + 2f, artRect.yMax + 4f, cell.width - 4f, 22f),
                      card.name ?? "", selected ? _cellNameSelected : _cellNameStyle);

            if (GUI.Button(cell, GUIContent.none, GUIStyle.none))
            {
                _selected = at;
                _scrollToSelection = false;
            }
        }

        void DrawDetail(Rect panel)
        {
            var card = _cards[_selected];
            float x = panel.x + 14f;
            float width = panel.width - 28f;
            float y = panel.y + 14f;

            Texture2D art = Art(card.id, "xl");
            if (art == null) art = Art(card.id, "l");
            if (art == null) art = Art(card.id, "m");

            // Leave room for the text block below; the art shrinks first.
            float artHeight = Mathf.Clamp(panel.height - 350f, 140f, panel.height * 0.58f);
            var artRect = new Rect(x, y, width, artHeight);
            Fill(artRect, new Color(0.05f, 0.06f, 0.08f, 1f));
            if (art != null)
            {
                float scale = Mathf.Min(artRect.width / art.width, artRect.height / art.height);
                var draw = new Rect(
                    artRect.x + (artRect.width - art.width * scale) * 0.5f,
                    artRect.y + (artRect.height - art.height * scale) * 0.5f,
                    art.width * scale, art.height * scale);
                GUI.DrawTexture(draw, art, ScaleMode.ScaleToFit, true);
            }
            else
            {
                GUI.Label(artRect, "no cached art for card " + card.id, _centerStyle);
            }

            y = artRect.yMax + 10f;
            GUI.Label(new Rect(x, y, width, 30f), card.name ?? "", _nameStyle);
            y += 32f;
            GUI.Label(new Rect(x, y, width, 20f), card.chara_name ?? "", _bodyStyle);
            y += 24f;
            GUI.Label(new Rect(x, y, width, 20f),
                      "#" + card.id + "   " + Stars(card.rarity), _bodyStyle);
            y += 24f;
            GUI.Label(new Rect(x, y, width, 20f),
                      "attribute  " + AttributeName(card.attribute), _bodyStyle);
            y += 28f;

            DrawStat(x, y, width, "HP", card.hp, 0);
            y += 22f;
            int max = Mathf.Max(1, Mathf.Max(card.vocal, Mathf.Max(card.dance, card.visual)));
            DrawStat(x, y, width, "Vocal", card.vocal, max);
            y += 22f;
            DrawStat(x, y, width, "Dance", card.dance, max);
            y += 22f;
            DrawStat(x, y, width, "Visual", card.visual, max);
            y += 28f;

            GUI.Label(new Rect(x, y, width, 20f),
                      "skill " + card.skill_id + "   story " + card.open_story_id, _smallStyle);
            y += 20f;
            GUI.Label(new Rect(x, y, width, 20f),
                      "solo live " + card.solo_live +
                      "   voice " + (card.voice_flag != 0 ? "yes" : "no"), _smallStyle);
        }

        void DrawStat(float x, float y, float width, string label, int value, int max)
        {
            GUI.Label(new Rect(x, y, 70f, 20f), label, _statLabel);
            GUI.Label(new Rect(x + 74f, y, 70f, 20f), value.ToString(), _statValue);

            if (max <= 0) return;
            var bar = new Rect(x + 150f, y + 5f, Mathf.Max(10f, width - 150f), 10f);
            Fill(bar, new Color(0.16f, 0.18f, 0.23f, 1f));
            float fill = Mathf.Clamp01(value / (float)max);
            Fill(new Rect(bar.x, bar.y, bar.width * fill, bar.height),
                 new Color(0.35f, 0.62f, 0.95f, 0.9f));
        }

        void DrawFooter()
        {
            Fill(new Rect(0, Screen.height - FooterHeight, Screen.width, FooterHeight),
                 new Color(0.06f, 0.07f, 0.10f, 1f));
            GUI.Label(new Rect(Margin, Screen.height - FooterHeight,
                               Screen.width - Margin * 2f, FooterHeight),
                      "click a card · arrows move · PageUp/PageDown jump · C or Esc close",
                      _hintStyle);
        }

        static string Stars(int rarity)
        {
            int count = Mathf.Clamp(rarity, 0, 10);
            return count > 0 ? new string('\u2605', count) + "  " + rarity : rarity.ToString();
        }

        static string AttributeName(int attribute)
        {
            switch (attribute)
            {
                case 1: return "Cute";
                case 2: return "Cool";
                case 3: return "Passion";
                case 4: return "All";
                default: return "?";
            }
        }

        static void Fill(Rect rect, Color color)
        {
            Color previous = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = previous;
        }

        void EnsureStyles()
        {
            if (_styles) return;
            _styles = true;

            _titleStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 17,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleLeft,
            };
            _titleStyle.normal.textColor = new Color(0.92f, 0.94f, 0.98f);

            _headerStyle = new GUIStyle(_titleStyle)
            {
                fontSize = 13,
                fontStyle = FontStyle.Normal,
                alignment = TextAnchor.MiddleRight,
            };
            _headerStyle.normal.textColor = new Color(0.72f, 0.76f, 0.84f);

            _nameStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 22,
                fontStyle = FontStyle.Bold,
                wordWrap = true,
            };
            _nameStyle.normal.textColor = Color.white;

            _bodyStyle = new GUIStyle(GUI.skin.label) { fontSize = 14, wordWrap = true };
            _bodyStyle.normal.textColor = new Color(0.82f, 0.85f, 0.90f);

            _smallStyle = new GUIStyle(GUI.skin.label) { fontSize = 12 };
            _smallStyle.normal.textColor = new Color(0.66f, 0.70f, 0.78f);

            _hintStyle = new GUIStyle(_smallStyle) { alignment = TextAnchor.MiddleLeft };

            _centerStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 12,
                alignment = TextAnchor.MiddleCenter,
            };
            _centerStyle.normal.textColor = new Color(0.55f, 0.58f, 0.66f);

            _cellNameStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 12,
                alignment = TextAnchor.MiddleCenter,
                clipping = TextClipping.Clip,
                wordWrap = false,
            };
            _cellNameStyle.normal.textColor = new Color(0.86f, 0.88f, 0.92f);

            _cellNameSelected = new GUIStyle(_cellNameStyle) { fontStyle = FontStyle.Bold };
            _cellNameSelected.normal.textColor = Color.white;

            _statLabel = new GUIStyle(_smallStyle) { fontSize = 13 };
            _statLabel.normal.textColor = new Color(0.68f, 0.72f, 0.80f);

            _statValue = new GUIStyle(_statLabel) { alignment = TextAnchor.MiddleRight };
            _statValue.normal.textColor = Color.white;
        }
    }
}
