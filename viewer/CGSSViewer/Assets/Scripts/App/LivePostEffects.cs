using UnityEngine;

namespace CGSSViewer.App
{
    /// <summary>
    /// Camera post-processing pass for CGSS 3D Live MVs, implementing
    /// <c>PostEffectLive3D</c> soft-knee HDR Bloom and dual <c>Cutt</c>
    /// <c>PostFilm</c> screen-space color grading / intro-outro fades.
    /// </summary>
    [RequireComponent(typeof(Camera))]
    public sealed class LivePostEffects : MonoBehaviour
    {
        public bool Active;
        public float BloomThreshold = 0.75f;
        public float BloomIntensity;
        public float BloomWeight = 0.2f;
        public CuttTimeline.PostFilmKey Film1;
        public CuttTimeline.PostFilmKey Film2;

        Shader _shader;
        Material _mat;

        void EnsureMaterial()
        {
            if (_mat != null) return;
            _shader = Resources.Load<Shader>("CGSSLivePost") ?? Shader.Find("CGSS/LivePost");
            if (_shader != null)
                _mat = new Material(_shader) { hideFlags = HideFlags.HideAndDontSave };
        }

        public void ResetState()
        {
            Active = false;
            BloomThreshold = 0.75f;
            BloomIntensity = 0f;
            BloomWeight = 0.2f;
            Film1 = default;
            Film2 = default;
        }

        void OnDestroy()
        {
            if (_mat != null)
            {
                Destroy(_mat);
                _mat = null;
            }
        }

        void OnRenderImage(RenderTexture src, RenderTexture dst)
        {
            if (!Active)
            {
                Graphics.Blit(src, dst);
                return;
            }

            EnsureMaterial();
            bool hasBloom = BloomIntensity > 0.001f && BloomWeight > 0.0005f;
            bool hasFilm1 = IsFilmActive(Film1);
            bool hasFilm2 = IsFilmActive(Film2);

            if (_mat == null || (!hasBloom && !hasFilm1 && !hasFilm2))
            {
                Graphics.Blit(src, dst);
                return;
            }

            RenderTexture bloomRt = null;
            if (hasBloom)
            {
                int bw = Mathf.Max(16, src.width / 4);
                int bh = Mathf.Max(16, src.height / 4);
                var fmt = src.format;
                bloomRt = RenderTexture.GetTemporary(bw, bh, 0, fmt);
                var blurTmp = RenderTexture.GetTemporary(bw, bh, 0, fmt);
                bloomRt.filterMode = FilterMode.Bilinear;
                blurTmp.filterMode = FilterMode.Bilinear;

                _mat.SetVector("_BloomParams", new Vector4(
                    Mathf.Max(0.05f, BloomThreshold),
                    BloomIntensity,
                    1.5f / bw,
                    1.5f / bh));
                Graphics.Blit(src, bloomRt, _mat, 0);
                Graphics.Blit(bloomRt, blurTmp, _mat, 1);

                _mat.SetVector("_BloomParams", new Vector4(
                    Mathf.Max(0.05f, BloomThreshold),
                    BloomIntensity,
                    3.0f / bw,
                    3.0f / bh));
                Graphics.Blit(blurTmp, bloomRt, _mat, 1);
                RenderTexture.ReleaseTemporary(blurTmp);

                _mat.SetFloat("_BloomWeight", Mathf.Max(0f, BloomWeight));
                _mat.SetTexture("_BloomTex", bloomRt);
            }
            else
            {
                _mat.SetVector("_BloomParams", new Vector4(BloomThreshold, 0f, 0f, 0f));
                _mat.SetTexture("_BloomTex", Texture2D.blackTexture);
            }

            SetFilmUniforms("_Film1", Film1);
            SetFilmUniforms("_Film2", Film2);

            Graphics.Blit(src, dst, _mat, 2);

            if (bloomRt != null)
                RenderTexture.ReleaseTemporary(bloomRt);
        }

        static bool IsFilmActive(CuttTimeline.PostFilmKey k)
        {
            if (k.FilmMode <= 0) return false;
            if (k.FilmMode == 7) return k.Color0.a > 0.0005f;
            return k.FilmPower > 0.0005f;
        }

        void SetFilmUniforms(string prefix, CuttTimeline.PostFilmKey k)
        {
            _mat.SetVector(prefix + "Params", new Vector4(
                k.FilmMode,
                k.ColorType,
                Mathf.Max(0f, k.FilmPower),
                k.InverseVignette ? 1f : 0f));
            _mat.SetVector(prefix + "Offset", new Vector4(k.FilmOffset.x, k.FilmOffset.y, 0f, 0f));
            _mat.SetVector(prefix + "Option", k.FilmOption);
            _mat.SetColor(prefix + "Color0", k.Color0);
            _mat.SetColor(prefix + "Color1", k.Color1);
            _mat.SetColor(prefix + "Color2", k.Color2);
            _mat.SetColor(prefix + "Color3", k.Color3);
        }
    }
}
