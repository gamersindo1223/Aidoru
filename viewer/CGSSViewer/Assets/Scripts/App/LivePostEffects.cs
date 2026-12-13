using UnityEngine;

namespace CGSSViewer.App
{
    /// <summary>
    /// Camera post-processing pass for CGSS 3D Live MVs, implementing
    /// <c>PostEffectLive3D</c> depth-of-field (<c>PostDofBloom_Rich</c> +
    /// CoC-weighted separable blur), <c>FastBloom</c>, and dual <c>Cutt</c>
    /// <c>PostFilm</c> screen-space overlays (<c>PostBlit_Rich</c>).
    /// </summary>
    [RequireComponent(typeof(Camera))]
    public sealed class LivePostEffects : MonoBehaviour
    {
        public bool Active;
        public float BloomThreshold = 0.75f;
        public float BloomIntensity;
        public float BloomWeight = 0.2f;

        // PostDofBloom_Rich parameters (Cutt postEffectKeys)
        public bool DofEnabled;
        public float DofFocalSize = 30f;
        public float DofBlurSpread = 1.75f;
        public float DofForegroundSize = 0.1f;
        public int DofQuality = 1;
        public bool DofUseFocalPoint;
        public float DofFocalPoint = 1f;
        public Vector3 DofFocusWorldPos;

        public CuttTimeline.PostFilmKey Film1;
        public CuttTimeline.PostFilmKey Film2;

        Camera _cam;
        Shader _shader;
        Material _mat;

        void Awake()
        {
            _cam = GetComponent<Camera>();
        }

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
            DofEnabled = false;
            DofFocalSize = 30f;
            DofBlurSpread = 1.75f;
            DofForegroundSize = 0.1f;
            DofQuality = 1;
            DofUseFocalPoint = false;
            DofFocalPoint = 1f;
            DofFocusWorldPos = Vector3.zero;
            Film1 = default;
            Film2 = default;
            SyncDepthTextureMode();
        }

        public void SyncDepthTextureMode()
        {
            if (_cam == null) _cam = GetComponent<Camera>();
            if (_cam == null) return;
            bool needDepth = Active && DofEnabled && DofBlurSpread > 0.01f;
            if (needDepth)
                _cam.depthTextureMode |= DepthTextureMode.Depth;
            else
                _cam.depthTextureMode &= ~DepthTextureMode.Depth;
        }

        void OnPreCull()
        {
            SyncDepthTextureMode();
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
            bool hasDof = DofEnabled && DofBlurSpread > 0.01f;
            bool hasBloom = BloomIntensity > 0.001f && (BloomWeight > 0.0005f || hasDof);
            bool hasFilm1 = IsFilmActive(Film1);
            bool hasFilm2 = IsFilmActive(Film2);

            if (_mat == null || (!hasBloom && !hasDof && !hasFilm1 && !hasFilm2))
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
                _mat.SetFloat("_BloomWeight", 0f);
                _mat.SetTexture("_BloomTex", Texture2D.blackTexture);
            }

            RenderTexture dofRt = null;
            if (hasDof && _cam != null)
            {
                // Exact Cygames PostEffectLive3D.PrepareDofParam math
                float near = _cam.nearClipPlane;
                float far = _cam.farClipPlane;
                float range = Mathf.Max(0.01f, far - near);
                float focalDist01;
                if (DofUseFocalPoint)
                {
                    Vector3 pt = _cam.transform.position + _cam.transform.forward * (DofFocalPoint - near);
                    focalDist01 = _cam.WorldToViewportPoint(pt).z / range;
                }
                else
                {
                    focalDist01 = _cam.WorldToViewportPoint(DofFocusWorldPos).z / range;
                }
                focalDist01 = Mathf.Max(0f, focalDist01);

                // Cygames _dofSmoothness default = 0.5f, min 0.1f
                float focalCurve = Mathf.Max(1e-4f, focalDist01 * 0.5f);
                float curveInv = 1f / focalCurve;
                float curveZ = focalDist01 + 0.5f * (DofFocalSize / range);
                float fgSize = (DofQuality == 5 && DofForegroundSize > 0.001f) ? DofForegroundSize : 0f;

                _mat.SetVector("_DofCurveParams", new Vector4(curveInv, curveInv, curveZ, fgSize));
                _mat.SetFloat("_DofEnable", 1f);

                // Half-res ARGBHalf/ARGB32 CoC-weighted separable 7-tap blur (Cygames WeightedBlur)
                int dw = Mathf.Max(32, src.width / 2);
                int dh = Mathf.Max(32, src.height / 2);
                var dofFmt = RenderTextureFormat.ARGB32;
                dofRt = RenderTexture.GetTemporary(dw, dh, 0, dofFmt);
                var dofTmp = RenderTexture.GetTemporary(dw, dh, 0, dofFmt);
                dofRt.filterMode = FilterMode.Bilinear;
                dofTmp.filterMode = FilterMode.Bilinear;
                dofRt.wrapMode = TextureWrapMode.Clamp;
                dofTmp.wrapMode = TextureWrapMode.Clamp;

                // Pass 2: Downsample scene RGB + pack exact per-pixel CoC into alpha
                Graphics.Blit(src, dofRt, _mat, 2);

                // Pass 3: Separable CoC-weighted blur (horizontal then vertical, 2 passes for smooth bokeh)
                float spread = Mathf.Clamp(DofBlurSpread, 0.25f, 4.0f);
                float stepBase = spread * (dh / 512f);
                _mat.SetVector("_DofBlurOffset", new Vector4(stepBase / dw, 0f, 0f, 0f));
                Graphics.Blit(dofRt, dofTmp, _mat, 3);
                _mat.SetVector("_DofBlurOffset", new Vector4(0f, stepBase / dh, 0f, 0f));
                Graphics.Blit(dofTmp, dofRt, _mat, 3);

                _mat.SetVector("_DofBlurOffset", new Vector4(stepBase * 1.5f / dw, 0f, 0f, 0f));
                Graphics.Blit(dofRt, dofTmp, _mat, 3);
                _mat.SetVector("_DofBlurOffset", new Vector4(0f, stepBase * 1.5f / dh, 0f, 0f));
                Graphics.Blit(dofTmp, dofRt, _mat, 3);

                RenderTexture.ReleaseTemporary(dofTmp);
                _mat.SetTexture("_DofTex", dofRt);
            }
            else
            {
                _mat.SetFloat("_DofEnable", 0f);
                _mat.SetVector("_DofCurveParams", Vector4.zero);
                _mat.SetTexture("_DofTex", Texture2D.blackTexture);
            }

            SetFilmUniforms("_Film1", Film1);
            SetFilmUniforms("_Film2", Film2);

            Graphics.Blit(src, dst, _mat, 4);

            if (dofRt != null)
                RenderTexture.ReleaseTemporary(dofRt);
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
