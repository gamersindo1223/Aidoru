using System;
using System.Linq;
using CGSSViewer.Assets;
using UnityEngine;

namespace CGSSViewer.App
{
    /// <summary>
    /// First real app: open the game's cache, load a bundle by name, and put the
    /// largest texture in it on screen. Everything it does is the same path the
    /// finished viewer needs -- manifest lookup, container unwrap, AssetBundle
    /// load -- so a picture here proves the asset pipeline end to end.
    ///
    /// Left/right arrows walk through <see cref="candidates"/>.
    /// </summary>
    public sealed class Boot : MonoBehaviour
    {
        public string[] candidates =
        {
            "comic_002_01_m.unity3d",
            "stamp_010501.unity3d",
            "card_100001_sm.unity3d",
        };

        BundleIndex _index;
        BundleHost _host;
        Texture2D _texture;
        string _loaded;
        string _status = "starting";
        int _at;
        int _drawn;

        void Start()
        {
            try
            {
                _index = BundleIndex.Load(ViewerPaths.Index, ViewerPaths.Cache);
                _host = new BundleHost(_index);
                Debug.Log($"[boot] index {_index.Count:N0} bundles from {ViewerPaths.Index}");
                Show(candidates[0]);
            }
            catch (Exception e)
            {
                _status = "index failed: " + e.Message;
                Debug.LogException(e);
            }
        }

        void Show(string name)
        {
            _status = name + ": loading";
            try
            {
                var bundle = _host.Load(name);
                var tex = bundle.LoadAllAssets<Texture2D>()
                    .OrderByDescending(t => (long)t.width * t.height)
                    .FirstOrDefault();

                if (tex == null)
                {
                    var all = bundle.LoadAllAssets();
                    _status = $"{name}: no Texture2D (has {all.Length} assets: " +
                              string.Join(", ", all.Select(a => a.GetType().Name).Distinct()) + ")";
                    return;
                }

                if (_texture != null && _texture != tex) Destroy(_texture);
                _texture = tex;
                _loaded = name;
                _status = $"{name}: {tex.width}x{tex.height} {tex.format}";
                Debug.Log($"[boot] {_status}");
            }
            catch (Exception e)
            {
                _status = $"{name}: {e.GetType().Name}: {e.Message}";
                Debug.LogException(e);
            }
        }

        void Update()
        {
            if (_index == null) return;
            if (Input.GetKeyDown(KeyCode.RightArrow)) { _at = (_at + 1) % candidates.Length; Show(candidates[_at]); }
            if (Input.GetKeyDown(KeyCode.LeftArrow)) { _at = (_at + candidates.Length - 1) % candidates.Length; Show(candidates[_at]); }
            if (Input.GetKeyDown(KeyCode.Escape)) Application.Quit();
        }

        void OnGUI()
        {
            var box = new Rect(8, 8, Screen.width - 16, 26);
            GUI.color = new Color(0, 0, 0, 0.65f);
            GUI.DrawTexture(box, Texture2D.whiteTexture);
            GUI.color = Color.white;
            GUI.Label(new Rect(16, 13, Screen.width - 32, 24),
                $"{_status}    [{_at + 1}/{candidates.Length}]  <- ->  switch   Esc quit");

            if (_texture == null) return;

            // Fit the texture inside the window, keeping its aspect.
            float w = _texture.width, h = _texture.height;
            float scale = Mathf.Min((Screen.width - 24f) / w, (Screen.height - 56f) / h);
            var r = new Rect((Screen.width - w * scale) * 0.5f,
                             40f + (Screen.height - 48f - h * scale) * 0.5f,
                             w * scale, h * scale);
            GUI.DrawTexture(r, _texture, ScaleMode.ScaleToFit, true);

            if (_drawn++ % 120 == 0) Debug.Log($"[boot] drawing {_loaded} at {r.width:F0}x{r.height:F0}");
        }

        void OnDestroy()
        {
            _host?.Dispose();
        }
    }
}
