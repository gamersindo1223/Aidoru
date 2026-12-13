using System.Collections.Generic;
using UnityEngine;

namespace CGSSViewer.App
{
    /// <summary>
    /// Shared high-contrast dark studio theme and hit-tested panel helpers for
    /// CGSSViewer's IMGUI interface. Ensures readable white/slate typography,
    /// distinct active states, and prevents 3D camera drags through UI scrollviews.
    /// </summary>
    public static class UiTheme
    {
        static bool _ready;
        static Texture2D _texPanel;
        static Texture2D _texHeader;
        static Texture2D _texBorder;
        static Texture2D _texBtn;
        static Texture2D _texBtnHover;
        static Texture2D _texAccent;
        static Texture2D _texAccentPink;
        static Texture2D _texAccentRed;
        static Texture2D _texInput;
        static Texture2D _texRowHover;
        static Texture2D _texRowAlt;
        static Texture2D _texStoryPanel;
        static Texture2D _texStoryName;
        static Texture2D _texStoryChoice;
        static Texture2D _texStoryChoiceHover;

        public static GUIStyle Title { get; private set; }
        public static GUIStyle Subtitle { get; private set; }
        public static GUIStyle Section { get; private set; }
        public static GUIStyle Body { get; private set; }
        public static GUIStyle Hint { get; private set; }
        public static GUIStyle Button { get; private set; }
        public static GUIStyle ButtonActive { get; private set; }
        public static GUIStyle ButtonPink { get; private set; }
        public static GUIStyle ButtonRecord { get; private set; }
        public static GUIStyle Tab { get; private set; }
        public static GUIStyle TabActive { get; private set; }
        public static GUIStyle ListRow { get; private set; }
        public static GUIStyle ListRowSelected { get; private set; }
        public static GUIStyle SearchField { get; private set; }
        public static GUIStyle Badge { get; private set; }
        public static GUIStyle StorySpeaker { get; private set; }
        public static GUIStyle StoryBody { get; private set; }
        public static GUIStyle StoryChoice { get; private set; }
        public static GUIStyle StoryMeta { get; private set; }
        public static GUIStyle StoryListSub { get; private set; }

        static readonly List<Rect> _frameRects = new List<Rect>(16);

        public static void BeginFrame()
        {
            Ensure();
            _frameRects.Clear();
        }

        public static void RegisterRect(Rect r)
        {
            _frameRects.Add(r);
        }

        /// <summary>True when the current mouse cursor sits inside any registered UI panel.</summary>
        public static bool IsPointerOverUi()
        {
            Vector2 guiPos = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
            for (int i = 0; i < _frameRects.Count; i++)
                if (_frameRects[i].Contains(guiPos)) return true;
            return false;
        }

        public static void Ensure()
        {
            if (_ready && _texPanel != null) return;

            _texPanel = Solid(new Color(0.06f, 0.08f, 0.12f, 0.92f));
            _texHeader = Solid(new Color(0.09f, 0.12f, 0.18f, 0.97f));
            _texBorder = Solid(new Color(0.24f, 0.31f, 0.44f, 0.70f));
            _texBtn = Solid(new Color(0.14f, 0.18f, 0.26f, 0.95f));
            _texBtnHover = Solid(new Color(0.21f, 0.27f, 0.39f, 0.98f));
            _texAccent = Solid(new Color(0.22f, 0.49f, 0.92f, 0.96f));
            _texAccentPink = Solid(new Color(0.86f, 0.27f, 0.55f, 0.96f));
            _texAccentRed = Solid(new Color(0.86f, 0.16f, 0.22f, 0.97f));
            _texInput = Solid(new Color(0.04f, 0.05f, 0.08f, 0.96f));
            _texRowHover = Solid(new Color(0.18f, 0.24f, 0.35f, 0.80f));
            _texRowAlt = Solid(new Color(1f, 1f, 1f, 0.025f));
            _texStoryPanel = Solid(new Color(0.05f, 0.07f, 0.12f, 0.90f));
            _texStoryName = Solid(new Color(0.16f, 0.32f, 0.62f, 0.96f));
            _texStoryChoice = Solid(new Color(0.10f, 0.15f, 0.26f, 0.94f));
            _texStoryChoiceHover = Solid(new Color(0.22f, 0.46f, 0.86f, 0.98f));

            Title = new GUIStyle(GUI.skin.label)
            {
                fontSize = 13,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleLeft,
                wordWrap = false,
                clipping = TextClipping.Clip,
            };
            Title.normal.textColor = new Color(0.96f, 0.98f, 1.0f);

            Subtitle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                alignment = TextAnchor.MiddleLeft,
                wordWrap = false,
                clipping = TextClipping.Clip,
            };
            Subtitle.normal.textColor = new Color(0.68f, 0.75f, 0.86f);

            Section = new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleLeft,
            };
            Section.normal.textColor = new Color(0.56f, 0.76f, 1.0f);

            Body = new GUIStyle(GUI.skin.label)
            {
                fontSize = 12,
                wordWrap = true,
                alignment = TextAnchor.UpperLeft,
            };
            Body.normal.textColor = new Color(0.92f, 0.95f, 0.99f);

            Hint = new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                alignment = TextAnchor.MiddleLeft,
                clipping = TextClipping.Clip,
            };
            Hint.normal.textColor = new Color(0.62f, 0.69f, 0.80f);

            Button = MakeBtnStyle(_texBtn, _texBtnHover, new Color(0.92f, 0.95f, 1f), 11, FontStyle.Normal);
            ButtonActive = MakeBtnStyle(_texAccent, _texAccent, Color.white, 11, FontStyle.Bold);
            ButtonPink = MakeBtnStyle(_texAccentPink, _texAccentPink, Color.white, 11, FontStyle.Bold);
            ButtonRecord = MakeBtnStyle(_texAccentRed, _texAccentRed, Color.white, 11, FontStyle.Bold);

            Tab = MakeBtnStyle(_texBtn, _texBtnHover, new Color(0.84f, 0.89f, 0.97f), 12, FontStyle.Normal);
            TabActive = MakeBtnStyle(_texAccent, _texAccent, Color.white, 12, FontStyle.Bold);

            ListRow = new GUIStyle(GUI.skin.button)
            {
                fontSize = 12,
                alignment = TextAnchor.MiddleLeft,
                clipping = TextClipping.Clip,
                border = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 1, 1),
                padding = new RectOffset(8, 6, 2, 2),
            };
            ListRow.normal.background = null;
            ListRow.normal.textColor = new Color(0.88f, 0.92f, 0.97f);
            ListRow.hover.background = _texRowHover;
            ListRow.hover.textColor = Color.white;
            ListRow.active.background = _texAccent;
            ListRow.active.textColor = Color.white;

            ListRowSelected = new GUIStyle(ListRow)
            {
                fontStyle = FontStyle.Bold,
            };
            ListRowSelected.normal.background = _texAccent;
            ListRowSelected.normal.textColor = Color.white;
            ListRowSelected.hover.background = _texAccent;
            ListRowSelected.hover.textColor = Color.white;

            SearchField = new GUIStyle(GUI.skin.textField)
            {
                fontSize = 12,
                alignment = TextAnchor.MiddleLeft,
                padding = new RectOffset(7, 7, 3, 3),
                border = new RectOffset(1, 1, 1, 1),
            };
            SearchField.normal.background = _texInput;
            SearchField.focused.background = _texInput;
            SearchField.hover.background = _texInput;
            SearchField.normal.textColor = Color.white;
            SearchField.focused.textColor = Color.white;
            SearchField.hover.textColor = Color.white;

            Badge = new GUIStyle(GUI.skin.label)
            {
                fontSize = 10,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
            };
            Badge.normal.background = _texBtn;
            Badge.normal.textColor = new Color(0.76f, 0.86f, 1.0f);

            StorySpeaker = new GUIStyle(GUI.skin.label)
            {
                fontSize = 15,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleLeft,
                padding = new RectOffset(14, 14, 3, 3),
                wordWrap = false,
                clipping = TextClipping.Clip,
            };
            StorySpeaker.normal.background = _texStoryName;
            StorySpeaker.normal.textColor = Color.white;

            StoryBody = new GUIStyle(GUI.skin.label)
            {
                fontSize = 17,
                wordWrap = true,
                alignment = TextAnchor.UpperLeft,
                richText = false,
            };
            StoryBody.normal.textColor = new Color(0.97f, 0.98f, 1.0f);

            StoryChoice = MakeBtnStyle(_texStoryChoice, _texStoryChoiceHover, Color.white, 14, FontStyle.Bold);
            StoryChoice.padding = new RectOffset(16, 16, 6, 6);

            StoryMeta = new GUIStyle(GUI.skin.label)
            {
                fontSize = 12,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleLeft,
                clipping = TextClipping.Clip,
            };
            StoryMeta.normal.textColor = new Color(0.92f, 0.96f, 1.0f);

            StoryListSub = new GUIStyle(GUI.skin.label)
            {
                fontSize = 10,
                alignment = TextAnchor.MiddleLeft,
                clipping = TextClipping.Clip,
                padding = new RectOffset(8, 6, 0, 0),
            };
            StoryListSub.normal.textColor = new Color(0.64f, 0.72f, 0.84f);

            _ready = true;
        }

        static GUIStyle MakeBtnStyle(Texture2D bg, Texture2D hover, Color textCol, int size, FontStyle fs)
        {
            var s = new GUIStyle(GUI.skin.button)
            {
                fontSize = size,
                fontStyle = fs,
                alignment = TextAnchor.MiddleCenter,
                border = new RectOffset(1, 1, 1, 1),
                margin = new RectOffset(2, 2, 2, 2),
                padding = new RectOffset(8, 8, 3, 3),
                clipping = TextClipping.Clip,
            };
            s.normal.background = bg;
            s.normal.textColor = textCol;
            s.hover.background = hover;
            s.hover.textColor = Color.white;
            s.active.background = _texAccent;
            s.active.textColor = Color.white;
            return s;
        }

        static Texture2D Solid(Color c)
        {
            var t = new Texture2D(1, 1, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Point,
            };
            t.SetPixel(0, 0, c);
            t.Apply();
            return t;
        }

        public static void DrawBox(Rect r, bool header = false)
        {
            Ensure();
            RegisterRect(r);
            GUI.DrawTexture(r, header ? _texHeader : _texPanel);
            DrawBorder(r);
        }

        public static void DrawStoryBox(Rect r)
        {
            Ensure();
            RegisterRect(r);
            GUI.DrawTexture(r, _texStoryPanel);
            DrawBorder(r);
        }

        public static void DrawRowStripe(Rect r)
        {
            Ensure();
            GUI.DrawTexture(r, _texRowAlt);
        }

        public static void DrawBorder(Rect r)
        {
            GUI.DrawTexture(new Rect(r.x, r.y, r.width, 1f), _texBorder);
            GUI.DrawTexture(new Rect(r.x, r.yMax - 1f, r.width, 1f), _texBorder);
            GUI.DrawTexture(new Rect(r.x, r.y, 1f, r.height), _texBorder);
            GUI.DrawTexture(new Rect(r.xMax - 1f, r.y, 1f, r.height), _texBorder);
        }
    }
}
