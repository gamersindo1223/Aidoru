using UnityEngine;
using UnityEngine.Rendering;

namespace CGSSViewer.App
{
    /// <summary>
    /// Camera post-processing pass for CGSS 3D Live MVs, implementing
    /// <c>PostEffectLive3D</c> depth-of-field (<c>PostDofBloom_Rich</c> +
    /// CoC-weighted separable blur), <c>FastBloom</c>, and four <c>Cutt</c>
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
        public CuttTimeline.PostFilmKey Film3;
        public CuttTimeline.PostFilmKey Film4;
        public Color ScreenFade;

        LiveEffects _movies;
        float _time;

        public void SetMovieSource(LiveEffects movies, float time)
        {
            _movies = movies;
            _time = time;
        }

        Camera _cam, _crossCamera;
        RenderTexture _crossTexture;
        float _crossAlpha;

        LiveStage _multiStage;
        Camera _multiCamera;
        CommandBuffer _mask;

        public void UpdateCameras(LiveStage stage, float time)
        {
            _multiStage = time >= 0f && stage.Timeline.MultiCameras.Count > 0 ? stage : null;
            _crossAlpha = stage.Timeline.CrossFade(time, out var track);
            if (_crossAlpha <= 0f || !track.Evaluate(time, stage.DancerRoots, stage.DancerMetrics,
                    stage.StageRoot ? stage.StageRoot.transform : null, out var position, out var rotation,
                    out float fov, out float near, out float far))
            {
                ReleaseCrossFade();
                return;
            }
            if (!_crossCamera)
            {
                var go = new GameObject("Cutt Crossfade") { hideFlags = HideFlags.HideAndDontSave };
                _crossCamera = go.AddComponent<Camera>();
                _crossCamera.enabled = false;
            }
            int w = Mathf.Max(1, _cam.pixelWidth), h = Mathf.Max(1, _cam.pixelHeight);
            if (!_crossTexture || _crossTexture.width != w || _crossTexture.height != h)
            {
                if (_crossTexture) Destroy(_crossTexture);
                _crossTexture = new RenderTexture(w, h, 24) { hideFlags = HideFlags.HideAndDontSave };
            }
            _crossCamera.CopyFrom(_cam);
            _crossCamera.enabled = false;
            _crossCamera.transform.SetPositionAndRotation(position, rotation);
            _crossCamera.targetTexture = _crossTexture;
            _crossCamera.fieldOfView = Mathf.Clamp(fov * Mathf.Max(1f, 16f * h / (9f * w)), 0.1f, 179f);
            _crossCamera.nearClipPlane = near;
            _crossCamera.farClipPlane = Mathf.Max(near + 0.01f, far);
            _crossCamera.depthTextureMode = DepthTextureMode.None;
            _crossCamera.Render();
        }

        void ReleaseCrossFade()
        {
            _crossAlpha = 0f;
            if (_crossCamera) _crossCamera.targetTexture = null;
            if (_crossTexture) Destroy(_crossTexture);
            _crossTexture = null;
        }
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
            Film3 = default;
            Film4 = default;
            ScreenFade = Color.clear;
            _movies = null;
            _multiStage = null;
            ReleaseCrossFade();
            SyncDepthTextureMode();
        }

        public void SyncDepthTextureMode()
        {
            if (_cam == null) _cam = GetComponent<Camera>();
            if (_cam == null) return;
            bool needDepth = Active && ((DofEnabled && DofBlurSpread > 0.01f) ||
                Film1.UseDepth || Film2.UseDepth || Film3.UseDepth || Film4.UseDepth);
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
            ReleaseCrossFade();
            if (_crossCamera) Destroy(_crossCamera.gameObject);
            if (_multiCamera)
            {
                _multiCamera.RemoveAllCommandBuffers();
                Destroy(_multiCamera.gameObject);
            }
            _mask?.Release();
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
            RenderTexture composite = null;
            try
            {
                if (_mat && _multiStage?.Timeline != null) RenderMultiCameras(src, ref composite);
                ApplyEffects(composite ? composite : src, dst, composite != null);
            }
            finally
            {
                if (composite) RenderTexture.ReleaseTemporary(composite);
            }
        }

        void RenderMultiCameras(RenderTexture src, ref RenderTexture composite)
        {
            var stage = _multiStage;
            foreach (var track in stage.Timeline.MultiCameras)
            {
                if (!track.TryCameraMask(_time, out var mask) || Mathf.Abs(mask.Projection.x * mask.Projection.y * mask.Projection.z) < 1e-6f) continue;
                var filters = stage.CameraMask(mask.Name);
                if (filters == null || !track.Evaluate(_time, stage.DancerRoots, stage.DancerMetrics,
                    stage.StageRoot ? stage.StageRoot.transform : null, out var pos, out var rot,
                    out float fov, out float near, out float far)) continue;

                if (!_multiCamera)
                {
                    var go = new GameObject("Cutt MultiCamera") { hideFlags = HideFlags.HideAndDontSave };
                    _multiCamera = go.AddComponent<Camera>();
                    _multiCamera.enabled = false;
                    _mask = new CommandBuffer { name = "Cutt camera mask" };
                    _multiCamera.AddCommandBuffer(CameraEvent.BeforeForwardOpaque, _mask);
                }
                if (!composite)
                {
                    composite = RenderTexture.GetTemporary(src.width, src.height, 24, src.format);
                    Graphics.Blit(src, composite);
                }
                var camera = _multiCamera;
                camera.CopyFrom(_cam);
                camera.enabled = false;
                camera.renderingPath = RenderingPath.Forward;
                camera.depthTextureMode = DepthTextureMode.None;
                camera.clearFlags = CameraClearFlags.Depth;
                camera.targetTexture = composite;
                camera.transform.SetPositionAndRotation(pos, rot);
                camera.fieldOfView = Mathf.Clamp(fov * Mathf.Max(1f, 16f * src.height / (9f * src.width)), 0.1f, 179f);
                camera.nearClipPlane = near;
                camera.farClipPlane = Mathf.Max(near + 0.01f, far);
                camera.ResetProjectionMatrix();
                camera.projectionMatrix *= Matrix4x4.Scale(mask.Projection);

                // Depth-only geometry preserves the preceding shot behind each mask.
                var forward = rot * Vector3.forward;
                var matrix = Matrix4x4.TRS(pos + rot * mask.Position + forward * (near + 0.01f),
                    Quaternion.LookRotation(forward) * mask.Rotation, mask.Scale);
                bool invert = GL.invertCulling;
                try
                {
                    foreach (var filter in filters)
                    {
                        var child = filter.transform;
                        var local = child.root.worldToLocalMatrix * child.localToWorldMatrix;
                        for (int i = 0; i < filter.sharedMesh.subMeshCount; i++)
                            _mask.DrawMesh(filter.sharedMesh, matrix * local, _mat, i, 5);
                    }
                    GL.invertCulling = invert ^ (mask.Projection.x * mask.Projection.y < 0f);
                    camera.Render();
                }
                finally
                {
                    GL.invertCulling = invert;
                    _mask.Clear();
                    camera.targetTexture = null;
                }
            }
        }

        void ApplyEffects(RenderTexture src, RenderTexture dst, bool multiCamera)
        {
            // ponytail: split shots need per-view depth; the main depth silhouettes do not match.
            bool hasDof = !multiCamera && DofEnabled && DofBlurSpread > 0.01f;
            bool hasBloom = BloomIntensity > 0.001f && (BloomWeight > 0.0005f || hasDof);
            float aspect = (float)src.width / src.height;
            // Evaluate all four, including inactive layers, to clear stale material state.
            bool hasFilm = _mat != null && (SetFilmUniforms("_Film1", Film1, aspect) |
                SetFilmUniforms("_Film2", Film2, aspect) | SetFilmUniforms("_Film3", Film3, aspect) |
                SetFilmUniforms("_Film4", Film4, aspect));

            if (_mat == null || (!hasBloom && !hasDof && !hasFilm && ScreenFade.a <= 0f && _crossAlpha <= 0f))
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

            _mat.SetTexture("_CrossTex", _crossTexture);
            _mat.SetFloat("_CrossAlpha", _crossAlpha);
            _mat.SetColor("_ScreenFade", ScreenFade);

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

        bool SetFilmUniforms(string prefix, CuttTimeline.PostFilmKey k, float aspect)
        {
            bool active = IsFilmActive(k);
            if (active && k.LayerMode != 0)
            {
                // A missing or unsupported movie must never fall through to a full-screen color.
                if (k.LayerMode == 1 && k.FilmMode <= 3 && k.ColorBlend >= 0 && k.ColorBlend <= 3 &&
                    _movies != null && _movies.TryFilmFrame(k, _time, aspect, out var sheet, out var mask, out var st))
                {
                    _mat.SetTexture(prefix + "Movie", sheet);
                    _mat.SetTexture(prefix + "Mask", mask);
                    _mat.SetVector(prefix + "MovieST", st);
                }
                else active = false;
            }
            if (!active)
            {
                _mat.SetVector(prefix + "Params", Vector4.zero);
                _mat.SetVector(prefix + "Control", Vector4.zero);
                return false;
            }

            var circle = k.IsScreenCircle ? new Vector2(k.ScreenCircleDir.x, k.ScreenCircleDir.y / aspect) : Vector2.one;
            _mat.SetVector(prefix + "Control", new Vector4(circle.x, circle.y,
                k.LayerMode == 1 ? k.ColorBlend + 1 : 0, k.UseDepth ? Mathf.Max(0f, k.DepthRange * 0.01f) : 0f));
            _mat.SetVector(prefix + "Params", new Vector4(
                k.FilmMode,
                k.ColorType,
                Mathf.Max(0f, k.FilmPower),
                k.InverseVignette ? 1f : 0f));
            _mat.SetVector(prefix + "Offset", new Vector4(k.FilmOffset.x, k.FilmOffset.y, k.ColorBlendFactor, 0f));
            _mat.SetVector(prefix + "Option", k.FilmOption);
            _mat.SetColor(prefix + "Color0", k.Color0);
            _mat.SetColor(prefix + "Color1", k.Color1);
            _mat.SetColor(prefix + "Color2", k.Color2);
            _mat.SetColor(prefix + "Color3", k.Color3);
            return true;
        }
    }
}
