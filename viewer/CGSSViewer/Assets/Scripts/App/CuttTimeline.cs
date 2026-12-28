using System;
using System.Collections.Generic;
using CGSSViewer.Assets;
using UnityEngine;

namespace CGSSViewer.App
{
    /// <summary>
    /// Reads CGSS <c>Cutt</c> camera timelines (<c>3d_cutt_*.unity3d</c>) and
    /// serialized stage material bindings (<c>3d_stage_*.unity3d</c>) directly
    /// from the embedded UnityFS TypeTree, with zero external dependencies.
    ///
    /// Follows Cygames's <c>Cutt</c> keyframe evaluation rules:
    ///   - 60 fps timeline frames
    ///   - Segment interpolation mode is stored on the DESTINATION key (<c>to.InterpolateType</c>):
    ///     0 = Step/Cut, 1 = Linear, 2 = AnimationCurve, 3 = Bezier / Ease
    ///   - Character-relative camera positions and look-at targets track the
    ///     5-idol formation bones (Face, Chest, Waist, Foot, Wrists, or ConstHeight*).
    /// </summary>
    public sealed class CuttTimeline
    {
        public const float TargetFps = 60f;
        const int AlignMetaFlag = 0x4000;

        public struct StageMatInfo
        {
            public string Name;
            public string ShaderName;
            public string ShaderKeywords;
            public string MainTexName;
            public Vector2 MainTexScale;
            public Vector2 MainTexOffset;
            public string AlphaTexName;
            public string ControlMapName;
            public string SpecTexName;
            public string OutlineTexName;
            public string FilterTexName;
            public Vector2 FilterTexScale;
            public Vector2 FilterTexOffset;
            public string SubTexName;
            public Vector2 SubTexScale;
            public Vector2 SubTexOffset;
            public string DiscoTexName;
            public string NoiseTexName;
            public Vector2 NoiseTexScale;
            public Vector2 NoiseTexOffset;
            public string BumpMapName;
            public string ColorMapSeaName;
            public string CtrlTexName;
            public Vector2 CtrlTexScale;
            public Vector2 CtrlTexOffset;
            public string TileRName;
            public Vector2 TileRScale;
            public Vector2 TileROffset;
            public string TileGName;
            public Vector2 TileGScale;
            public Vector2 TileGOffset;
            public string TileBName;
            public Vector2 TileBScale;
            public Vector2 TileBOffset;
            public Color Tint;
            public Color MulColor0;
            public Color MulColor1;
            public bool HasMulColor0;
            public bool HasMulColor1;
            public Color BaseColor;
            public bool HasBaseColor;
            public Color BrightColor;
            public bool HasBrightColor;
            public Color PropsColor;
            public bool HasPropsColor;
            public Color UnderSeaColor;
            public bool HasUnderSeaColor;
            public Color ReflColor;
            public bool HasReflColor;
            public Color SpecColor;
            public Color RimColor;
            public Color RimColorMulti;
            public Vector4 UvAdjust;
            public Vector4 DiffuseScroll;
            public Vector4 AlphaScroll;
            public Vector4 WaveSpeed;
            public Vector4 CharaScroll;
            public Vector2 NoiseSpeed;
            public float ColorPower;
            public bool HasColorPower;
            public float ColorPowerMultiply;
            public float MonitorColorPower;
            public bool HasMonitorColorPower;
            public float Cutoff;
            public float DisableSpecular;
            public float SpecPower;
            public float SpecRate;
            public float RimPower;
            public float RimRate;
            public float RimNormalAdjust;
            public float RimShadow;
            public float RimSpecRate;
            public float EnvRate;
            public float EnvBias;
            public float DiscoBias;
            public float CubemapBlendAlpha;
            public bool HasCubemapBlend;
            public float UseUv2;
            public float WaveScale;
            public float ReflectionBias;
            public float CharaIsRich;
            public bool HasCharaIsRich;
            public float OutlineZOffset;
            public Vector4 OutlineParam;
            public float BlendSrc;
            public float BlendDst;
            public bool HasBlendMode;
            public float StdMode;
            public float StdSrcBlend;
            public float StdDstBlend;
            public float StdZWrite;
            public int RenderQueue;
            // CharaTexFlake (SSR glitter/sequin sparkle)
            public bool HasFlake;
            public float FlakeDecrease;
            public float FlakeIntensity;
            public float FlakePower;
            public Color FlakeColor;
            // CharaTexLuminous (SSR animated emissive scanline / glow)
            public bool HasLuminous;
            public float LuminousEnabled;
            public Color LumBaseColor;
            public Color LumChGColor;
            public float LumRange;
            public float LumHighLight;
            public float LumScrollAxis;
            public float LumScrRev;
            public float LumScrSpd;
            public float LumScrPos;
            public int LumCurveCtrlPtCnt;
            public Vector4 LumCurvePt1;
            public Vector4 LumCurvePt2;
            public Vector4 LumCurvePt3;
            public Vector4 LumCurvePt4;
        }

        public struct AccPlacement
        {
            public bool Found;
            public string DefaultNode;
            public bool HasCharaOverride;
            public string AttachMain;
            public Vector3 OffsetMain;
            public Vector3 RotateMain;
            public Vector3 ScaleMain;
            public int IdxSub;
            public string AttachSub;
            public Vector3 OffsetSub;
            public Vector3 RotateSub;
            public Vector3 ScaleSub;
        }

        public struct Color1Key
        {
            public int Frame;
            public int InterpolateType;
            public int EasingType;
            public CurvePoint[] Curve;
            public Color Color;
            public float Power;
            public int Flags;
        }

        public struct Color1TrackEntry
        {
            public string Name;
            public int PrimaryFlags;
            public List<Color1Key> Keys;
        }

        public struct BillboardEntry
        {
            public string ObjectName;
            public int BillboardType; // 0 = LockYAxis, 1 = LockZAxis, 2 = Free
        }

        public struct ObjectKey
        {
            public int Frame;
            public int InterpolateType;
            public int EasingType;
            public CurvePoint[] Curve;
            public Vector3 Position;
            public Vector3 Rotate;
            public Vector3 Scale;
            public bool EnablePosition, EnableRotate, EnableScale;
            public bool RenderEnable;
            public bool ColorEnable;
            public Color Color;
        }

        public struct MotionKey
        {
            public string Name;
            public float Start, Head, Length, Speed, Weight;
            public bool Loop, Interpolate;
            public int HeightTarget, RootEffector;

            public bool TrySampleTime(float time, bool primary, out float local)
            {
                float elapsed = time - Start;
                local = 0f;
                if (elapsed < 0f) return false;
                if (Length > 0f)
                {
                    // Subtracting two float timestamps can put the end frame just inside a cue.
                    if (!primary && elapsed >= Length - 0.00002f) return false;
                    elapsed = Mathf.Min(elapsed, Length);
                }
                local = (elapsed - Head) * Speed;
                return Loop || local >= 0f;
            }
        }

        public struct AnimKey
        {
            public int Frame;
            public int AnimationId;
            public int WrapMode;
            public float Speed;
            public float OffsetTime;
        }

        public struct EnvKey
        {
            public int Frame;
            public bool Mirror;
            public float MirrorReflectionRate;
        }

        public struct GlobalLightKey
        {
            public int Frame;
            public int InterpolateType;
            public int EasingType;
            public CurvePoint[] Curve;
            public Vector3 LightDir;
            public float GlobalRimRate;
            public float GlobalRimShadowRate;
            public float GlobalRimSpecularRate;
            public bool CameraFollow;
        }

        public struct GlobalFogKey
        {
            public int Frame;
            public int InterpolateType;
            public int EasingType;
            public CurvePoint[] Curve;
            public bool IsDistance;
            public int FogMode; // 0 = Exp/Exp2, 1 = Linear
            public Color Color;
            public float ExpDensity;
            public float Start;
            public float End;
        }

        public struct PostEffectKey
        {
            public int Frame;
            public int InterpolateType;
            public int EasingType;
            public CurvePoint[] Curve;
            public float Threshold;
            public float Intensity;
            public float BloomWeight;
            public float FocalSize;
            public float BlurSpread;
            public int CharacterMask;
            public int DofQuality;
            public float DofForegroundSize;
            public float DofFocalPoint;
            public bool UseLookAt;
            public bool UseFocalPoint;
            public bool DisableDofBlur;
        }

        public struct PostFilmKey
        {
            public int Frame;
            public int InterpolateType;
            public int EasingType;
            public CurvePoint[] Curve;
            public int FilmMode;
            public int LayerMode, MovieResId, MovieFrameOffset, MovieAspectRatioMode, ColorBlend;
            public float MovieSpeed, ColorBlendFactor, DepthRange;
            public bool MovieReverse, UseDepth, IsScreenCircle;
            public Vector2 ScreenCircleDir;
            public Vector2 MovieTargetAspectRatio;
            public int ColorType;
            public float FilmPower;
            public Vector2 FilmOffset;
            public Vector4 FilmOption;
            public Color Color0;
            public Color Color1;
            public Color Color2;
            public Color Color3;
            public bool InverseVignette;
        }

        public struct MonitorCamPosKey
        {
            public PosKey Pos;
            public bool Enable;
            public float Fov;
            public float Roll;
        }

        struct GazeKey
        {
            public int Frame, Target;
            public float Speed, Pitch;
            public Vector3 Position;
        }

        public struct FacialEyeKey
        {
            public int Frame;
            public int EyeL;
            public int EyeR;
            public bool IsNop;
            public bool IsBlink;
            public int Speed;
        }

        public struct FacialMouthKey
        {
            public int Frame;
            public int Mouth;
            public int MouthSize;
            public int Speed;
            public bool IsNop;
        }

        public struct FacialFaceKey
        {
            public int Frame;
            public int FaceFlag;
            public int FaceSlotIdx;
            public bool IsEyeNop;
            public int CheekControl;
        }

        public struct LipSyncKey
        {
            public int Frame;
            public int CharacterMask;
            public int Vowel;    // same value domain as the head Animator's MouthFlag (1..8, 0/10..13)
            public bool IsSmall; // LiveTimelineKeyRipSyncData.IsSmallMouth
            public int Speed;
        }

        /// <summary>
        /// One frame of Cutt facial state, already resolved with the same priority
        /// rules as the game's LipSyncController: the latest non-Nop mouth key wins,
        /// a Nop mouth key (or none) hands the mouth back to rip-sync.
        /// </summary>
        public struct FacialState
        {
            public int EyeL;
            public int EyeR;
            public bool HasEyeKey;
            public int EyeKeyFrame;
            public bool EyeKeyBlink;
            public FacialMouthKey FromMouth, ToMouth;
            public float MouthBlend;
            public int FaceFlag;
            public int FaceSlotIdx;
            public int FaceKeyFrame;
            public bool FaceEyeNop;
            public int FaceCheekControl;
            public int EyeSpeed;   // EyeL/RSpeedFlag: 0 / 1 / 2 -> 1.25 / 6 / 12 frame fades
        }

        public struct Color2Key
        {
            public int Frame;
            public int InterpolateType;
            public int EasingType;
            public CurvePoint[] Curve;
            public Color Color1;
            public Color Color2;
            public float Power;
        }

        public struct StageSceneInfo
        {
            public Vector3 CyalumeOffset;
            public bool IsRoundCyalume;
            public bool HasCyalumeController;
            public List<string> StageObjectNames;
            public List<string> AnimationObjectNames;
            public List<BillboardEntry> Billboards;
            public Dictionary<string, int> MovieMaterialTypes, MovieMaterialIndices;
        }

        public struct MonitorKey
        {
            public int Frame;
            public int InputSource;
            public int DispId;
            public float Speed;
            public int PlayStartOffsetFrame;
            public float ColorPower;
            public Vector2 Position;
            public Vector2 Size;
        }

        public struct CurvePoint
        {
            public float Time;
            public float Value;
            public float InSlope;
            public float OutSlope;
        }

        public struct PosKey
        {
            public bool Disabled;
            public int Frame;
            public int Attribute;
            public int InterpolateType;
            public CurvePoint[] Curve;
            public int EasingType;
            public int SetType; // 0 = Locator, 1 = Direct, 2 = Character
            public Vector3 PosDirect;
            public string TransformName;
            public Vector3 Offset;
            public Vector3[] BezierPoints;
            public int CharaFlag;
            public int CharaParts;
            public float TraceSpeed;
            public float NearClip;
            public float FarClip;
            public bool NewBezierCalcMethod;
            public bool IsDelay => (Attribute & 2) != 0;
            public bool IsDelayContinuous => (Attribute & 4) != 0;
        }

        public struct LookAtKey
        {
            public int Frame;
            public int Attribute;
            public int InterpolateType;
            public CurvePoint[] Curve;
            public int EasingType;
            public int LookAtType; // 0 = Character, 1 = Locator, 2 = Rotation
            public int CharaFlag;
            public int CharaParts;
            public string TransformName;
            public Vector3 Rotation;
            public float EyeLength;
            public Vector3 Offset;
            public Vector3[] BezierPoints;
            public float TraceSpeed;
            public bool NewBezierCalcMethod;
            public bool IsDelay => (Attribute & 2) != 0;
            public bool IsDelayContinuous => (Attribute & 4) != 0;
        }

        public struct FovKey
        {
            public int Frame;
            public int InterpolateType;
            public CurvePoint[] Curve;
            public int EasingType;
            public float Fov;
        }

        public struct RollKey
        {
            public int Frame;
            public int InterpolateType;
            public CurvePoint[] Curve;
            public int EasingType;
            public float Degree;
        }

        public struct CameraLayerKey
        {
            public int Frame;
            public int InterpolateType;
            public CurvePoint[] Curve;
            public int EasingType;
            public Vector3 LayerOffset;
            public bool ExtraCamera;
            public Vector3 ExtraCameraLayerOffset;
        }

        public struct ShakeCoefficient
        {
            public Vector3 Frequency;
            public Vector3 Magnitude;
            public Vector3 Phase;
            public Vector3 Rotation;
            public bool UseMagnitudeCurve;
            public CurvePoint[] MagnitudeCurve;
        }

        public struct CameraShakeKey
        {
            public int Frame;
            public ShakeCoefficient SineRot;
            public ShakeCoefficient PerlinRot;
            public ShakeCoefficient SineDisp;
            public ShakeCoefficient PerlinDisp;
        }

        public struct CameraSwitcherKey
        {
            public int Frame;
            public int CameraIndex;
        }

        public sealed class CameraSheet
        {
            public int TargetCameraIndex;
            public readonly List<PosKey> PosKeys = new List<PosKey>();
            public readonly List<LookAtKey> LookAtKeys = new List<LookAtKey>();
            public readonly List<FovKey> FovKeys = new List<FovKey>();
            public readonly List<RollKey> RollKeys = new List<RollKey>();
            public readonly List<CameraLayerKey> CameraLayerKeys = new List<CameraLayerKey>();
            public readonly List<CameraShakeKey> CameraShakeKeys = new List<CameraShakeKey>();
            public bool HasCamera => PosKeys.Count > 0 && LookAtKeys.Count > 0;
        }

        public struct FormationOffsetKey
        {
            public int Frame;
            public int InterpolateType;
            public CurvePoint[] Curve;
            public int EasingType;
            public Vector2 PosXZ;
            public float PosY;
            public float RotY;
            public Vector3 CharaAxisRotate;
            public Vector3 Scale;
            public bool Visible;
            public bool UseLateRotate;
            public Vector3 LateCharaRotate;
            public bool IsWorldSpace;
            public Vector3 WorldSpaceOrigin;
            public float WorldRotationY;
        }

        /// <summary>
        /// Per-dancer static height metrics captured in T-pose (matching CharacterObject.BindResource)
        /// plus LiveTimelineControl's height ratio <c>(heightCm - 127) / 55</c> for cameraLayerKeys
        /// and base stand anchor position (<c>_liveCharaInitialPosition</c>).
        /// </summary>
        public struct DancerMetrics
        {
            public float InitialHeadHeight;
            public float InitialChestHeight;
            public float InitialWaistHeight;
            public float HeightRatio;
            public int CharacterNo;
            public bool LeftHanded;
            public bool HasStandPos;
            public Vector3 StandPos;
        }

        public readonly List<PosKey> PosKeys = new List<PosKey>();
        public readonly List<LookAtKey> LookAtKeys = new List<LookAtKey>();
        public readonly List<FovKey> FovKeys = new List<FovKey>();
        public readonly List<RollKey> RollKeys = new List<RollKey>();
        public readonly List<CameraLayerKey> CameraLayerKeys = new List<CameraLayerKey>();
        public readonly List<CameraShakeKey> CameraShakeKeys = new List<CameraShakeKey>();
        public readonly List<CameraSwitcherKey> CameraSwitcherKeys = new List<CameraSwitcherKey>();
        public readonly List<CameraSheet> CameraSheets = new List<CameraSheet>();
        public readonly List<FormationOffsetKey>[] FormationOffsetKeys =
        {
            new List<FormationOffsetKey>(),
            new List<FormationOffsetKey>(),
            new List<FormationOffsetKey>(),
            new List<FormationOffsetKey>(),
            new List<FormationOffsetKey>(),
        };
        public readonly Dictionary<string, List<Color1Key>> Color1Tracks =
            new Dictionary<string, List<Color1Key>>(StringComparer.OrdinalIgnoreCase);
        public readonly List<Color1TrackEntry> AllColor1Tracks = new List<Color1TrackEntry>();
        public readonly Dictionary<string, List<Color2Key>> Color2Tracks =
            new Dictionary<string, List<Color2Key>>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, List<MonitorKey>> MonitorTracks =
            new Dictionary<string, List<MonitorKey>>(StringComparer.OrdinalIgnoreCase);
        readonly List<List<MonitorCamPosKey>> _monitorPositions = new();
        readonly List<List<LookAtKey>> _monitorTargets = new();
        public readonly Dictionary<string, List<ObjectKey>> ObjectTracks =
            new Dictionary<string, List<ObjectKey>>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, List<AnimKey>> AnimTracks =
            new Dictionary<string, List<AnimKey>>(StringComparer.OrdinalIgnoreCase);
        public readonly List<EnvKey> EnvironmentKeys = new List<EnvKey>();
        public readonly List<GlobalLightKey> GlobalLightKeys = new List<GlobalLightKey>();
        public readonly List<GlobalFogKey> GlobalFogKeys = new List<GlobalFogKey>();
        public readonly List<PostEffectKey> PostEffectKeys = new List<PostEffectKey>();
        readonly List<PostFilmKey>[] FilmTracks = { new(), new(), new(), new() };
        readonly List<Color1Key> ScreenFadeKeys = new();
        readonly List<Color1Key> _crossAlpha = new();
        CuttTimeline _crossCamera;
        public readonly List<CuttTimeline> MultiCameras = new();
        public readonly List<CameraMask> CameraMasks = new();

        public struct CameraMask
        {
            public string Name;
            public Vector3 Position, Scale, Projection;
            public Quaternion Rotation;
            public bool ScaleProjection;
        }
        readonly List<GazeKey>[] SlotGazeKeys = { new(), new(), new(), new(), new() };
        public readonly List<FacialEyeKey>[] SlotEyeKeys =
        {
            new List<FacialEyeKey>(), new List<FacialEyeKey>(), new List<FacialEyeKey>(),
            new List<FacialEyeKey>(), new List<FacialEyeKey>(),
        };
        public readonly List<FacialMouthKey>[] SlotMouthKeys =
        {
            new List<FacialMouthKey>(), new List<FacialMouthKey>(), new List<FacialMouthKey>(),
            new List<FacialMouthKey>(), new List<FacialMouthKey>(),
        };
        public readonly List<FacialFaceKey>[] SlotFaceKeys =
        {
            new List<FacialFaceKey>(), new List<FacialFaceKey>(), new List<FacialFaceKey>(),
            new List<FacialFaceKey>(), new List<FacialFaceKey>(),
        };
        public List<FacialEyeKey> CenterEyeKeys => SlotEyeKeys[0];
        public List<FacialMouthKey> CenterMouthKeys => SlotMouthKeys[0];
        public List<FacialFaceKey> CenterFaceKeys => SlotFaceKeys[0];
        public readonly List<LipSyncKey> LipSyncKeys = new List<LipSyncKey>();
        public readonly HashSet<string> EmbeddedMotions = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<MotionKey>[] Motions = new List<MotionKey>[5];
        public readonly List<MotionKey>[] Overwrites = new List<MotionKey>[5];
        public readonly List<MotionKey>[] HeightMotions = new List<MotionKey>[5];

        public bool HasCamera => (PosKeys.Count > 0 && LookAtKeys.Count > 0) || CameraSheets.Exists(s => s.HasCamera);
        public bool HasMonitorCamera => _monitorPositions.Count > 0 && _monitorTargets.Count > 0;
        public bool HasLighting =>
            Color1Tracks.Count > 0 || Color2Tracks.Count > 0 || AllColor1Tracks.Count > 0 ||
            ObjectTracks.Count > 0 || AnimTracks.Count > 0 || EnvironmentKeys.Count > 0 ||
            GlobalLightKeys.Count > 0 || GlobalFogKeys.Count > 0 ||
            PostEffectKeys.Count > 0 || ScreenFadeKeys.Count > 0 || Array.Exists(FilmTracks, t => t.Count > 0);
        public bool HasMonitors => MonitorTracks.Count > 0 || HasMonitorCamera;
        public bool HasFacial => LipSyncKeys.Count > 0 || Array.Exists(SlotEyeKeys, k => k.Count > 0) ||
            Array.Exists(SlotMouthKeys, k => k.Count > 0) || Array.Exists(SlotFaceKeys, k => k.Count > 0);
        readonly List<FacialMouthKey>[] _mouthTracks = new List<FacialMouthKey>[5];

        // Cached bone lookup per dancer root so 60fps evaluation allocates nothing.
        readonly Dictionary<Transform, DancerBones> _boneCache = new Dictionary<Transform, DancerBones>();
        // Cached stage CharacterStandPos for missing-slot camera target fallback (e.g. Solo mode on multi-idol shots).
        Transform _cachedRigRoot;
        readonly Vector3[] _rigStandPos = new Vector3[5];
        readonly bool[] _hasRigStandPos = new bool[5];
        // Runtime CameraDelay (traceSpeed / Slerp) state, reset on seek/teleport.
        bool _hasPrevCam;
        Vector3 _lastCamPos;
        Quaternion _lastCamRot;
        float _lastCamFov, _lastNear, _lastFar;
        float _prevCamTime;
        int _prevCamFrame = -1;
        Vector3 _prevCamPos;
        Vector3 _prevCamFwd = Vector3.back;

        struct DancerBones
        {
            public Transform Root;
            public Transform Waist;
            public Transform Chest;
            public Transform Head;
            public Transform WristL;
            public Transform WristR;
            public Transform HandAttachL;
            public Transform HandAttachR;
            public float ConstFaceHeight;
            public float ConstChestHeight;
            public float ConstWaistHeight;
            public Vector3 StandPos;
        }

        public void ClearBoneCache()
        {
            _boneCache.Clear();
            _cachedRigRoot = null;
            ResetCameraDelay();
        }

        public void ResetCameraDelay()
        {
            _hasPrevCam = false;
            _prevCamFrame = -1;
            _crossCamera?.ResetCameraDelay();
            foreach (var camera in MultiCameras) camera.ResetCameraDelay();
            foreach (var sheet in _alternates.Values) sheet.ResetCameraDelay();
        }

        public Vector3 LastLookAt { get; private set; }

        public bool Evaluate(float timeSeconds, IReadOnlyList<Transform> dancers, Transform rigRoot,
                             out Vector3 position, out Quaternion rotation, out float fov)
            => Evaluate(timeSeconds, dancers, null, rigRoot, out position, out rotation, out fov, out _, out _);

        public bool Evaluate(float timeSeconds, IReadOnlyList<Transform> dancers,
                             IReadOnlyList<DancerMetrics> dancerMetrics, Transform rigRoot,
                             out Vector3 position, out Quaternion rotation, out float fov)
            => Evaluate(timeSeconds, dancers, dancerMetrics, rigRoot, out position, out rotation, out fov, out _, out _);

        public bool Evaluate(float timeSeconds, IReadOnlyList<Transform> dancers,
                             IReadOnlyList<DancerMetrics> dancerMetrics, Transform rigRoot,
                             out Vector3 position, out Quaternion rotation, out float fov,
                             out float nearClip, out float farClip)
        {
            position = Vector3.zero;
            rotation = Quaternion.identity;
            fov = 26f;
            nearClip = 0.03f;
            farClip = 250f;
            if (!HasCamera) return false;
            var alternate = Alternate(timeSeconds, 0);
            if (alternate != null && alternate.HasCamera)
            {
                _hasPrevCam = false;
                bool ok = alternate.Evaluate(timeSeconds, dancers, dancerMetrics, rigRoot, out position, out rotation,
                    out fov, out nearClip, out farClip);
                LastLookAt = alternate.LastLookAt;
                return ok;
            }
            // Update, LateUpdate and capture can request the same delayed pose.
            if (_hasPrevCam && timeSeconds == _prevCamTime)
            {
                position = _lastCamPos;
                rotation = _lastCamRot;
                fov = _lastCamFov;
                nearClip = _lastNear;
                farClip = _lastFar;
                return true;
            }

            float frame = Mathf.Max(0f, timeSeconds * TargetFps);
            int intFrame = Mathf.RoundToInt(frame);
            CameraSheet sheet = SelectCameraSheet(frame);
            var posKeys = sheet != null ? sheet.PosKeys : PosKeys;
            var lookKeys = sheet != null ? sheet.LookAtKeys : LookAtKeys;
            var fovKeys = sheet != null ? sheet.FovKeys : FovKeys;
            var rollKeys = sheet != null ? sheet.RollKeys : RollKeys;
            var layerKeys = (sheet != null && sheet.CameraLayerKeys.Count > 0) ? sheet.CameraLayerKeys : CameraLayerKeys;
            var shakeKeys = (sheet != null && sheet.CameraShakeKeys.Count > 0) ? sheet.CameraShakeKeys : CameraShakeKeys;

            if (posKeys.Count == 0 || lookKeys.Count == 0) return false;

            Vector3 layerOffset = EvalCameraLayerOffset(layerKeys, frame);
            position = EvalPos(posKeys, frame, dancers, dancerMetrics, layerOffset, rigRoot, out PosKey curPosKey);
            nearClip = curPosKey.NearClip > 0.001f ? curPosKey.NearClip : 0.03f;
            farClip = curPosKey.FarClip > 1f ? curPosKey.FarClip : 250f;

            float dt = _hasPrevCam ? (timeSeconds - _prevCamTime) : -1f;
            bool continuous = _hasPrevCam && dt > 1e-5f && dt < 0.15f;
            if (continuous && curPosKey.IsDelay &&
                (curPosKey.Frame != _prevCamFrame || curPosKey.Frame != intFrame || curPosKey.IsDelayContinuous))
            {
                float blend = Mathf.Clamp01(curPosKey.TraceSpeed * (dt * TargetFps));
                position = Vector3.Slerp(_prevCamPos, position, blend);
            }

            Vector3 look = EvalLookAt(lookKeys, frame, position, dancers, dancerMetrics, layerOffset, rigRoot, out LookAtKey curLookKey);
            if (continuous && curLookKey.IsDelay &&
                (curLookKey.Frame != _prevCamFrame || curLookKey.Frame != intFrame || curLookKey.IsDelayContinuous))
            {
                Vector3 toLook = look - position;
                float dist = toLook.magnitude;
                if (dist > 1e-4f)
                {
                    float blend = Mathf.Clamp01(curLookKey.TraceSpeed * (dt * TargetFps));
                    Vector3 slerpedDir = Vector3.Slerp(_prevCamFwd, toLook / dist, blend);
                    if (slerpedDir.sqrMagnitude > 1e-6f)
                        look = position + slerpedDir.normalized * dist;
                }
            }

            fov = EvalFov(fovKeys, frame);
            float roll = EvalRoll(rollKeys, frame);

            Vector3 forward = look - position;
            if (forward.sqrMagnitude < 1e-6f) forward = Vector3.back;
            Vector3 fwdNorm = forward.normalized;
            rotation = Quaternion.LookRotation(fwdNorm, Vector3.up);
            if (Mathf.Abs(roll) > 0.001f)
                rotation = rotation * Quaternion.Euler(0f, 0f, roll);

            // Record pre-shake camera state for next frame's CameraDelay Slerp.
            _hasPrevCam = true;
            _prevCamTime = timeSeconds;
            _prevCamFrame = intFrame;
            _prevCamPos = position;
            _prevCamFwd = fwdNorm;
            LastLookAt = look;

            // Apply Cutt CameraShake (sine + Perlin displacement and rotation in camera local space).
            if (shakeKeys.Count > 0 && EvalCameraShake(shakeKeys, timeSeconds, frame, out Vector3 shakeDisp, out Vector3 shakeRot))
            {
                if (shakeDisp.sqrMagnitude > 1e-10f)
                    position += rotation * shakeDisp;
                if (shakeRot.sqrMagnitude > 1e-10f)
                    rotation = rotation * Quaternion.Euler(shakeRot);
            }

            _lastCamPos = position;
            _lastCamRot = rotation;
            _lastCamFov = fov;
            _lastNear = nearClip;
            _lastFar = farClip;
            return true;
        }

        CameraSheet SelectCameraSheet(float frame)
        {
            if (CameraSheets.Count == 0) return null;
            if (CameraSheets.Count == 1) return CameraSheets[0];

            int wantedCam = CameraSheets[0].TargetCameraIndex;
            if (CameraSwitcherKeys.Count > 0)
            {
                wantedCam = CameraSwitcherKeys[0].CameraIndex;
                for (int i = 0; i < CameraSwitcherKeys.Count; i++)
                {
                    if (CameraSwitcherKeys[i].Frame <= frame) wantedCam = CameraSwitcherKeys[i].CameraIndex;
                    else break;
                }
            }
            for (int i = 0; i < CameraSheets.Count; i++)
                if (CameraSheets[i].TargetCameraIndex == wantedCam && CameraSheets[i].HasCamera)
                    return CameraSheets[i];
            for (int i = 0; i < CameraSheets.Count; i++)
                if (CameraSheets[i].HasCamera) return CameraSheets[i];
            return CameraSheets[0];
        }

        public bool EvaluateColor1(string trackName, float timeSeconds, out Color color, out float power)
        {
            color = Color.white;
            power = 1f;
            if (!Color1Tracks.TryGetValue(trackName, out var keys) || keys == null || keys.Count == 0)
                return false;

            float frame = Mathf.Max(0f, timeSeconds * TargetFps);
            EvalColor1Keys(keys, frame, out color, out power);
            return true;
        }

        static void EvalColor1Keys(List<Color1Key> keys, float frame, out Color color, out float power)
        {
            if (keys.Count == 1 || frame <= keys[0].Frame)
            {
                color = keys[0].Color;
                power = keys[0].Power;
                return;
            }
            int last = keys.Count - 1;
            if (frame >= keys[last].Frame)
            {
                color = keys[last].Color;
                power = keys[last].Power;
                return;
            }

            int idx = FindSegment(keys, frame, k => k.Frame);
            var a = keys[idx];
            var b = keys[idx + 1];
            if (b.InterpolateType == 0 || b.Frame - a.Frame <= 1)
            {
                color = a.Color;
                power = a.Power;
                return;
            }
            float t = EvalRatio(frame, a.Frame, b.Frame, b.InterpolateType, b.EasingType, b.Curve);
            color = Color.LerpUnclamped(a.Color, b.Color, t);
            power = Mathf.LerpUnclamped(a.Power, b.Power, t);
        }

        public bool EvaluateCharaLighting(int slotIndex, float timeSeconds, out Color charaTint)
        {
            charaTint = Color.white;
            if (AllColor1Tracks.Count == 0 && Color1Tracks.Count == 0) return false;

            int clampedSlot = Mathf.Clamp(slotIndex, 0, 4);
            int slotBit = 1 << clampedSlot;
            float frame = Mathf.Max(0f, timeSeconds * TargetFps);

            // Note: FollowSpotColor drives FollowSpotLightController (floor spotlight circle decal),
            // whereas _CharaColor on character materials comes strictly from CharaColor / CharaCenter / CharaOther!
            List<Color1Key> baseKeys = FindCharaTrackKeys(clampedSlot, slotBit, isSpot: false);
            if (baseKeys == null) return false;

            EvalColor1Keys(baseKeys, frame, out Color bc, out float bp);
            float p = Mathf.Max(0f, bp);
            charaTint = new Color(
                Mathf.Clamp(bc.r * p, 0f, 1.15f),
                Mathf.Clamp(bc.g * p, 0f, 1.15f),
                Mathf.Clamp(bc.b * p, 0f, 1.15f),
                1f);
            return true;
        }

        public bool EvaluateFollowSpot(int slotIndex, float timeSeconds, out Color spotColor, out float spotPower)
        {
            spotColor = Color.white;
            spotPower = 0f;
            if (AllColor1Tracks.Count == 0 && Color1Tracks.Count == 0) return false;

            int clampedSlot = Mathf.Clamp(slotIndex, 0, 4);
            int slotBit = 1 << clampedSlot;
            float frame = Mathf.Max(0f, timeSeconds * TargetFps);

            List<Color1Key> spotKeys = FindCharaTrackKeys(clampedSlot, slotBit, isSpot: true);
            if (spotKeys == null) return false;

            EvalColor1Keys(spotKeys, frame, out spotColor, out float rawPower);
            spotPower = Mathf.Max(0f, rawPower);
            return true;
        }

        List<Color1Key> FindCharaTrackKeys(int slotIndex, int slotBit, bool isSpot)
        {
            List<Color1Key> outerFallback = null;
            for (int i = 0; i < AllColor1Tracks.Count; i++)
            {
                var tr = AllColor1Tracks[i];
                if (tr.Keys == null || tr.Keys.Count == 0 || string.IsNullOrEmpty(tr.Name)) continue;

                bool nameMatch;
                if (!isSpot)
                {
                    nameMatch =
                        tr.Name.Equals("CharaColor", StringComparison.OrdinalIgnoreCase) ||
                        tr.Name.Equals("CharaColorRich", StringComparison.OrdinalIgnoreCase) ||
                        (slotIndex == 0 && tr.Name.Equals("CharaCenter", StringComparison.OrdinalIgnoreCase)) ||
                        (slotIndex > 0 && tr.Name.Equals("CharaOther", StringComparison.OrdinalIgnoreCase));
                }
                else
                {
                    nameMatch =
                        tr.Name.Equals("FollowSpotColor", StringComparison.OrdinalIgnoreCase) ||
                        (slotIndex == 0 && tr.Name.Equals("FollowSpotCenter", StringComparison.OrdinalIgnoreCase)) ||
                        (slotIndex > 0 && tr.Name.Equals("FollowSpotOther", StringComparison.OrdinalIgnoreCase));
                }

                if (!nameMatch) continue;
                if (tr.PrimaryFlags == 0 || (tr.PrimaryFlags & slotBit) != 0)
                    return tr.Keys;
                if (slotIndex > 0 && (tr.PrimaryFlags & 0x1E) != 0 && outerFallback == null)
                    outerFallback = tr.Keys;
            }
            return outerFallback;
        }

        public bool EvaluateColor2(string trackName, float timeSeconds, out Color color1, out Color color2, out float power)
        {
            color1 = Color.white;
            color2 = Color.white;
            power = 1f;
            if (!Color2Tracks.TryGetValue(trackName, out var keys) || keys == null || keys.Count == 0)
                return false;

            float frame = Mathf.Max(0f, timeSeconds * TargetFps);
            if (keys.Count == 1 || frame <= keys[0].Frame)
            {
                color1 = keys[0].Color1;
                color2 = keys[0].Color2;
                power = keys[0].Power;
                return true;
            }
            int last = keys.Count - 1;
            if (frame >= keys[last].Frame)
            {
                color1 = keys[last].Color1;
                color2 = keys[last].Color2;
                power = keys[last].Power;
                return true;
            }

            int idx = FindSegment(keys, frame, k => k.Frame);
            var a = keys[idx];
            var b = keys[idx + 1];
            if (b.InterpolateType == 0 || b.Frame - a.Frame <= 1)
            {
                color1 = a.Color1;
                color2 = a.Color2;
                power = a.Power;
                return true;
            }
            float t = EvalRatio(frame, a.Frame, b.Frame, b.InterpolateType, b.EasingType, b.Curve);
            color1 = Color.LerpUnclamped(a.Color1, b.Color1, t);
            color2 = Color.LerpUnclamped(a.Color2, b.Color2, t);
            power = Mathf.LerpUnclamped(a.Power, b.Power, t);
            return true;
        }

        public bool EvaluateMonitor(string trackName, float timeSeconds, out MonitorKey activeKey, out float clipTimeSeconds)
            => EvaluateMonitor(trackName, timeSeconds, 30f, out activeKey, out clipTimeSeconds);

        public bool EvaluateMonitor(string trackName, float timeSeconds, float clipFps, out MonitorKey activeKey, out float clipTimeSeconds)
        {
            activeKey = default;
            clipTimeSeconds = timeSeconds;
            if (!MonitorTracks.TryGetValue(trackName, out var keys) || keys == null || keys.Count == 0)
                return false;

            float frame = Mathf.Max(0f, timeSeconds * TargetFps);
            MonitorKey chosen = keys[0];
            for (int i = 0; i < keys.Count; i++)
            {
                if (keys[i].Frame <= frame) chosen = keys[i];
                else break;
            }
            activeKey = chosen;
            float speed = Mathf.Max(0f, chosen.Speed);
            float elapsedSec = Mathf.Max(0f, (frame - chosen.Frame) / TargetFps) * speed;
            float offsetSec = clipFps > 0.01f ? Mathf.Max(0f, chosen.PlayStartOffsetFrame / clipFps) : 0f;
            clipTimeSeconds = elapsedSec + offsetSec;
            return true;
        }

        public bool EvaluateMonitorCamera(float timeSeconds, IReadOnlyList<Transform> dancers, Transform rigRoot,
                                          out bool enabled, out Vector3 position, out Quaternion rotation, out float fov, int cameraIndex = 0)
        {
            enabled = false;
            position = Vector3.zero;
            rotation = Quaternion.identity;
            fov = 20f;
            if (cameraIndex < 0 || cameraIndex >= _monitorPositions.Count || cameraIndex >= _monitorTargets.Count) return false;
            var positions = _monitorPositions[cameraIndex];
            var targets = _monitorTargets[cameraIndex];
            if (positions.Count == 0 || targets.Count == 0) return false;

            float frame = Mathf.Max(0f, timeSeconds * TargetFps);
            float roll;
            if (positions.Count == 1 || frame <= positions[0].Pos.Frame)
            {
                var k0 = positions[0];
                enabled = k0.Enable;
                if (!enabled) return true;
                position = ResolvePosKey(k0.Pos, dancers, rigRoot);
                fov = Mathf.Clamp(k0.Fov, 4f, 90f);
                roll = k0.Roll;
            }
            else
            {
                int last = positions.Count - 1;
                if (frame >= positions[last].Pos.Frame)
                {
                    var kl = positions[last];
                    enabled = kl.Enable;
                    if (!enabled) return true;
                    position = ResolvePosKey(kl.Pos, dancers, rigRoot);
                    fov = Mathf.Clamp(kl.Fov, 4f, 90f);
                    roll = kl.Roll;
                }
                else
                {
                    int idx = FindSegment(positions, frame, k => k.Pos.Frame);
                    var a = positions[idx];
                    var b = positions[idx + 1];
                    enabled = a.Enable;
                    if (!enabled) return true;
                    if (b.Pos.InterpolateType == 0 || b.Pos.Frame - a.Pos.Frame <= 1)
                    {
                        position = ResolvePosKey(a.Pos, dancers, rigRoot);
                        fov = Mathf.Clamp(a.Fov, 4f, 90f);
                        roll = a.Roll;
                    }
                    else
                    {
                        float t = EvalRatio(frame, a.Pos.Frame, b.Pos.Frame, b.Pos.InterpolateType, b.Pos.EasingType, b.Pos.Curve);
                        Vector3 pa = ResolvePosKey(a.Pos, dancers, rigRoot);
                        Vector3 pb = ResolvePosKey(b.Pos, dancers, rigRoot);
                        position = (b.Pos.BezierPoints != null && b.Pos.BezierPoints.Length > 0)
                            ? EvalBezierSegment(pa, pb, b.Pos.BezierPoints, t, b.Pos.NewBezierCalcMethod)
                            : Vector3.LerpUnclamped(pa, pb, t);
                        fov = Mathf.Clamp(Mathf.LerpUnclamped(a.Fov, b.Fov, t), 4f, 90f);
                        roll = Mathf.LerpUnclamped(a.Roll, b.Roll, t);
                    }
                }
            }

            Vector3 look;
            if (targets.Count == 1 || frame <= targets[0].Frame)
            {
                look = ResolveLookAtKey(targets[0], position, dancers, rigRoot);
            }
            else
            {
                int lastL = targets.Count - 1;
                if (frame >= targets[lastL].Frame)
                {
                    look = ResolveLookAtKey(targets[lastL], position, dancers, rigRoot);
                }
                else
                {
                    int idxL = FindSegment(targets, frame, k => k.Frame);
                    var la = targets[idxL];
                    var lb = targets[idxL + 1];
                    if (lb.InterpolateType == 0 || lb.Frame - la.Frame <= 1)
                    {
                        look = ResolveLookAtKey(la, position, dancers, rigRoot);
                    }
                    else
                    {
                        float tL = EvalRatio(frame, la.Frame, lb.Frame, lb.InterpolateType, lb.EasingType, lb.Curve);
                        Vector3 pLa = ResolveLookAtKey(la, position, dancers, rigRoot);
                        Vector3 pLb = ResolveLookAtKey(lb, position, dancers, rigRoot);
                        look = (lb.BezierPoints != null && lb.BezierPoints.Length > 0)
                            ? EvalBezierSegment(pLa, pLb, lb.BezierPoints, tL, lb.NewBezierCalcMethod)
                            : Vector3.LerpUnclamped(pLa, pLb, tL);
                    }
                }
            }

            Vector3 forward = look - position;
            if (forward.sqrMagnitude < 1e-6f) forward = Vector3.back;
            rotation = Quaternion.LookRotation(forward.normalized, Vector3.up);
            if (Mathf.Abs(roll) > 0.001f)
                rotation = rotation * Quaternion.Euler(0f, 0f, roll);
            return true;
        }

        public bool EvaluateObject(string trackName, float timeSeconds, out ObjectKey result)
        {
            result = default;
            if (!ObjectTracks.TryGetValue(trackName, out var keys) || keys == null || keys.Count == 0)
                return false;

            float frame = Mathf.Max(0f, timeSeconds * TargetFps);
            if (keys.Count == 1 || frame <= keys[0].Frame) { result = keys[0]; return true; }
            int last = keys.Count - 1;
            if (frame >= keys[last].Frame) { result = keys[last]; return true; }

            int idx = FindSegment(keys, frame, k => k.Frame);
            var a = keys[idx];
            var b = keys[idx + 1];
            if (b.InterpolateType == 0 || b.Frame - a.Frame <= 1) { result = a; return true; }

            float t = EvalRatio(frame, a.Frame, b.Frame, b.InterpolateType, b.EasingType, b.Curve);
            result = a;
            result.Position = Vector3.LerpUnclamped(a.Position, b.Position, t);
            result.Rotate = Vector3.LerpUnclamped(a.Rotate, b.Rotate, t);
            result.Scale = Vector3.LerpUnclamped(a.Scale, b.Scale, t);
            result.Color = Color.LerpUnclamped(a.Color, b.Color, t);
            return true;
        }

        public bool EvaluateAnim(string trackName, float timeSeconds, out AnimKey activeKey, out float localTimeSeconds)
        {
            activeKey = default;
            localTimeSeconds = timeSeconds;
            if (!AnimTracks.TryGetValue(trackName, out var keys) || keys == null || keys.Count == 0)
                return false;

            float frame = Mathf.Max(0f, timeSeconds * TargetFps);
            AnimKey chosen = keys[0];
            for (int i = 0; i < keys.Count; i++)
            {
                if (keys[i].Frame <= frame) chosen = keys[i];
                else break;
            }
            activeKey = chosen;
            localTimeSeconds = Mathf.Max(0f, (frame - chosen.Frame) / TargetFps) * Mathf.Max(0f, chosen.Speed) + chosen.OffsetTime;
            return true;
        }

        public bool EvaluateEnvironment(float timeSeconds, out bool mirrorOn, out float mirrorRate)
        {
            mirrorOn = false;
            mirrorRate = 0f;
            if (EnvironmentKeys.Count == 0) return false;

            float frame = Mathf.Max(0f, timeSeconds * TargetFps);
            EnvKey chosen = EnvironmentKeys[0];
            for (int i = 0; i < EnvironmentKeys.Count; i++)
            {
                if (EnvironmentKeys[i].Frame <= frame) chosen = EnvironmentKeys[i];
                else break;
            }
            mirrorOn = chosen.Mirror;
            mirrorRate = Mathf.Clamp01(chosen.MirrorReflectionRate);
            return true;
        }

        public bool EvaluateGlobalLight(float timeSeconds, Quaternion cameraRot, out Vector3 worldLightDir, out Vector4 rimRates)
        {
            worldLightDir = new Vector3(0f, 0.9659f, 0.2588f);
            rimRates = new Vector4(1f, 0f, 1f, 0f);
            if (GlobalLightKeys.Count == 0) return false;

            float frame = Mathf.Max(0f, timeSeconds * TargetFps);
            GlobalLightKey cur;
            if (GlobalLightKeys.Count == 1 || frame <= GlobalLightKeys[0].Frame)
            {
                cur = GlobalLightKeys[0];
            }
            else
            {
                int last = GlobalLightKeys.Count - 1;
                if (frame >= GlobalLightKeys[last].Frame)
                {
                    cur = GlobalLightKeys[last];
                }
                else
                {
                    int idx = FindSegment(GlobalLightKeys, frame, k => k.Frame);
                    var a = GlobalLightKeys[idx];
                    var b = GlobalLightKeys[idx + 1];
                    if (b.InterpolateType == 0 || b.Frame - a.Frame <= 1)
                    {
                        cur = a;
                    }
                    else
                    {
                        float t = EvalRatio(frame, a.Frame, b.Frame, b.InterpolateType, b.EasingType, b.Curve);
                        cur = a;
                        cur.LightDir = Vector3.LerpUnclamped(a.LightDir, b.LightDir, t);
                        cur.GlobalRimRate = Mathf.LerpUnclamped(a.GlobalRimRate, b.GlobalRimRate, t);
                        cur.GlobalRimShadowRate = Mathf.LerpUnclamped(a.GlobalRimShadowRate, b.GlobalRimShadowRate, t);
                        cur.GlobalRimSpecularRate = Mathf.LerpUnclamped(a.GlobalRimSpecularRate, b.GlobalRimSpecularRate, t);
                    }
                }
            }

            // Cutt lightDir (-75, 0, 0) means downward light pitch -75 deg -> vector TO light is +(0, sin 75, cos 75).
            Vector3 toLight = -(Quaternion.Euler(cur.LightDir) * Vector3.back);
            if (cur.LightDir.x < 0f)
                toLight = Quaternion.Euler(-cur.LightDir.x, cur.LightDir.y, cur.LightDir.z) * Vector3.forward;
            if (cur.CameraFollow)
            {
                float camYaw = cameraRot.eulerAngles.y;
                toLight = Quaternion.Euler(0f, camYaw + 180f, 0f) * toLight;
            }
            worldLightDir = toLight.sqrMagnitude > 1e-6f ? toLight.normalized : new Vector3(0f, 0.9659f, 0.2588f);
            rimRates = new Vector4(
                Mathf.Max(0f, cur.GlobalRimRate),
                Mathf.Clamp01(cur.GlobalRimShadowRate),
                Mathf.Max(0f, cur.GlobalRimSpecularRate),
                1f);
            return true;
        }

        public bool EvaluateGlobalFog(float timeSeconds, out GlobalFogKey result)
        {
            result = default;
            if (GlobalFogKeys.Count == 0) return false;

            float frame = Mathf.Max(0f, timeSeconds * TargetFps);
            if (GlobalFogKeys.Count == 1 || frame <= GlobalFogKeys[0].Frame) { result = GlobalFogKeys[0]; return true; }
            int last = GlobalFogKeys.Count - 1;
            if (frame >= GlobalFogKeys[last].Frame) { result = GlobalFogKeys[last]; return true; }

            int idx = FindSegment(GlobalFogKeys, frame, k => k.Frame);
            var a = GlobalFogKeys[idx];
            var b = GlobalFogKeys[idx + 1];
            if (b.InterpolateType == 0 || b.Frame - a.Frame <= 1) { result = a; return true; }

            float t = EvalRatio(frame, a.Frame, b.Frame, b.InterpolateType, b.EasingType, b.Curve);
            result = a;
            result.Color = Color.LerpUnclamped(a.Color, b.Color, t);
            result.ExpDensity = Mathf.LerpUnclamped(a.ExpDensity, b.ExpDensity, t);
            result.Start = Mathf.LerpUnclamped(a.Start, b.Start, t);
            result.End = Mathf.LerpUnclamped(a.End, b.End, t);
            return true;
        }

        public bool EvaluatePostEffect(float timeSeconds, out float threshold, out float intensity)
            => EvaluatePostEffect(timeSeconds, out threshold, out intensity, out _);

        public bool EvaluatePostEffect(float timeSeconds, out float threshold, out float intensity, out float bloomWeight)
        {
            if (EvaluatePostEffect(timeSeconds, out PostEffectKey k))
            {
                threshold = k.Threshold;
                intensity = k.Intensity;
                bloomWeight = k.BloomWeight;
                return true;
            }
            threshold = 0.75f;
            intensity = 0f;
            bloomWeight = 0.2f;
            return false;
        }

        public bool EvaluatePostEffect(float timeSeconds, out PostEffectKey result)
        {
            var alternate = Alternate(timeSeconds, 1);
            if (alternate != null && alternate.PostEffectKeys.Count > 0) return alternate.EvaluatePostEffect(timeSeconds, out result);
            result = new PostEffectKey
            {
                Threshold = 0.75f,
                Intensity = 0f,
                BloomWeight = 0.2f,
                FocalSize = 30f,
                BlurSpread = 1.75f,
                CharacterMask = 1,
                DofQuality = 1,
                DofForegroundSize = 0.1f,
                DofFocalPoint = 1f,
            };
            if (PostEffectKeys.Count == 0) return false;

            float frame = Mathf.Max(0f, timeSeconds * TargetFps);
            if (PostEffectKeys.Count == 1 || frame <= PostEffectKeys[0].Frame)
            {
                result = PostEffectKeys[0];
                return true;
            }
            int last = PostEffectKeys.Count - 1;
            if (frame >= PostEffectKeys[last].Frame)
            {
                result = PostEffectKeys[last];
                return true;
            }

            int idx = FindSegment(PostEffectKeys, frame, k => k.Frame);
            var a = PostEffectKeys[idx];
            var b = PostEffectKeys[idx + 1];
            if (b.InterpolateType == 0 || b.Frame - a.Frame <= 1)
            {
                result = a;
                return true;
            }
            float t = EvalRatio(frame, a.Frame, b.Frame, b.InterpolateType, b.EasingType, b.Curve);
            result = a;
            result.Threshold = Mathf.LerpUnclamped(a.Threshold, b.Threshold, t);
            result.Intensity = Mathf.LerpUnclamped(a.Intensity, b.Intensity, t);
            result.BloomWeight = Mathf.LerpUnclamped(a.BloomWeight, b.BloomWeight, t);
            result.FocalSize = Mathf.LerpUnclamped(a.FocalSize, b.FocalSize, t);
            result.BlurSpread = Mathf.LerpUnclamped(a.BlurSpread, b.BlurSpread, t);
            result.DofForegroundSize = Mathf.LerpUnclamped(a.DofForegroundSize, b.DofForegroundSize, t);
            result.DofFocalPoint = Mathf.LerpUnclamped(a.DofFocalPoint, b.DofFocalPoint, t);
            return true;
        }

        public bool TryCameraMask(float time, out CameraMask mask)
        {
            mask = default;
            float frame = time * TargetFps;
            if (CameraMasks.Count == 0 || frame < PosKeys[0].Frame) return false;
            int i = frame >= PosKeys[^1].Frame ? PosKeys.Count - 1 : FindSegment(PosKeys, frame, k => k.Frame);
            var key = PosKeys[i];
            if (key.Disabled || string.IsNullOrEmpty(CameraMasks[i].Name)) return false;
            mask = CameraMasks[i];
            if (i + 1 < PosKeys.Count)
            {
                var next = PosKeys[i + 1];
                var b = CameraMasks[i + 1];
                float t = next.Frame - key.Frame <= 1 ? 0f : EvalRatio(frame, key.Frame, next.Frame,
                    next.InterpolateType, next.EasingType, next.Curve);
                mask.Position = Vector3.LerpUnclamped(mask.Position, b.Position, t);
                mask.Scale = Vector3.LerpUnclamped(mask.Scale, b.Scale, t);
                mask.Rotation = Quaternion.Lerp(mask.Rotation, b.Rotation, t);
                mask.Projection = Vector3.LerpUnclamped(mask.Projection, b.Projection, t);
            }
            if (!mask.ScaleProjection) mask.Projection = Vector3.one;
            return true;
        }

        public float CrossFade(float time, out CuttTimeline camera)
        {
            camera = _crossCamera;
            float frame = time * TargetFps;
            if (camera == null || _crossAlpha.Count == 0 || frame < _crossAlpha[0].Frame || frame < camera.PosKeys[0].Frame) return 0f;
            int j = frame >= camera.PosKeys[^1].Frame ? camera.PosKeys.Count - 1 : FindSegment(camera.PosKeys, frame, k => k.Frame);
            if (camera.PosKeys[j].Disabled) return 0f;
            EvalColor1Keys(_crossAlpha, frame, out _, out float alpha);
            return Mathf.Clamp01(alpha);
        }

        public Color EvaluateScreenFade(float timeSeconds)
        {
            float frame = timeSeconds * TargetFps;
            if (ScreenFadeKeys.Count == 0 || frame < ScreenFadeKeys[0].Frame) return Color.clear;
            EvalColor1Keys(ScreenFadeKeys, frame, out var color, out _);
            return color;
        }

        public bool EvaluatePostFilm(int layer, float timeSeconds, out PostFilmKey result)
        {
            result = default;
            var keys = FilmTracks[layer];
            if (keys == null || keys.Count == 0) return false;

            float frame = Mathf.Max(0f, timeSeconds * TargetFps);
            if (keys.Count == 1 || frame <= keys[0].Frame) { result = keys[0]; return true; }
            int last = keys.Count - 1;
            if (frame >= keys[last].Frame) { result = keys[last].Frame >= 0 ? keys[last] : default; return true; }

            int idx = FindSegment(keys, frame, k => k.Frame);
            var a = keys[idx];
            var b = keys[idx + 1];
            if (b.InterpolateType == 0 || b.Frame - a.Frame <= 1) { result = a; return true; }

            float t = EvalRatio(frame, a.Frame, b.Frame, b.InterpolateType, b.EasingType, b.Curve);
            result = a;
            result.FilmPower = Mathf.LerpUnclamped(a.FilmPower, b.FilmPower, t);
            result.DepthRange = Mathf.LerpUnclamped(a.DepthRange, b.DepthRange, t);
            result.ScreenCircleDir = Vector2.LerpUnclamped(a.ScreenCircleDir, b.ScreenCircleDir, t);
            result.ColorBlendFactor = Mathf.LerpUnclamped(a.ColorBlendFactor, b.ColorBlendFactor, t);
            result.FilmOffset = Vector2.LerpUnclamped(a.FilmOffset, b.FilmOffset, t);
            result.FilmOption = Vector4.LerpUnclamped(a.FilmOption, b.FilmOption, t);
            result.Color0 = Color.LerpUnclamped(a.Color0, b.Color0, t);
            result.Color1 = Color.LerpUnclamped(a.Color1, b.Color1, t);
            result.Color2 = Color.LerpUnclamped(a.Color2, b.Color2, t);
            result.Color3 = Color.LerpUnclamped(a.Color3, b.Color3, t);
            return true;
        }

        // Merge once, after all worksheets have contributed their tracks. Keep consuming
        // masked vowels during a manual pose so Nop returns to the current syllable.
        List<FacialMouthKey> BuildMouthTrack(int slot)
        {
            var poses = SlotMouthKeys[slot];
            var track = new List<FacialMouthKey>();
            var lip = new FacialMouthKey { Mouth = 6, MouthSize = 1 };
            var pose = new FacialMouthKey { IsNop = true };
            if ((poses.Count > 0 || LipSyncKeys.Count > 0) &&
                (poses.Count == 0 || poses[0].Frame > 0) && (LipSyncKeys.Count == 0 || LipSyncKeys[0].Frame > 0))
                track.Add(lip);
            // Some backing slots have only a frame-zero neutral seed, not a solo override.
            bool seed = slot > 0 && poses.Count == 1 && poses[0].Frame == 0 &&
                        (poses[0].Mouth == 0 || poses[0].Mouth == 7);
            int p = 0, v = 0;
            while (p < poses.Count || v < LipSyncKeys.Count)
            {
                int frame = Math.Min(p < poses.Count ? poses[p].Frame : int.MaxValue,
                                     v < LipSyncKeys.Count ? LipSyncKeys[v].Frame : int.MaxValue);
                while (p < poses.Count && poses[p].Frame == frame) pose = poses[p++];
                // A new singer group releases the old vowel. Combine simultaneous
                // masks first, and never cancel an explicit facial pose.
                bool singing = false, handoff = false;
                while (v < LipSyncKeys.Count && LipSyncKeys[v].Frame == frame)
                {
                    var key = LipSyncKeys[v++];
                    if ((key.CharacterMask & (1 << slot)) == 0)
                    {
                        handoff |= key.CharacterMask != 0 && key.Vowel >= 1 && key.Vowel <= 5;
                        continue;
                    }
                    singing = true;
                    if (seed) pose.IsNop = true;
                    lip.Mouth = key.Vowel;
                    lip.MouthSize = key.IsSmall ? 0 : 1;
                    lip.Speed = key.Speed;
                }
                if (!singing && handoff && lip.Mouth >= 1 && lip.Mouth <= 5)
                    lip = new FacialMouthKey { Mouth = 6, MouthSize = 1, Speed = lip.Speed };
                var next = pose.IsNop ? lip : pose;
                next.Frame = frame;
                if (track.Count > 0 && track[^1].Mouth == next.Mouth && track[^1].MouthSize == next.MouthSize) continue;
                track.Add(next);
            }
            return track;
        }

        public bool EvaluateSlotFacial(int slot, float timeSeconds, out FacialState state)
        {
            state = new FacialState { FaceKeyFrame = -1, MouthBlend = 1f };
            if (slot < 0 || slot >= SlotEyeKeys.Length) return false;
            var alternate = Alternate(timeSeconds, 4);
            if (alternate != null && alternate.EvaluateSlotFacial(slot, timeSeconds, out state)) return true;
            var faceKeys = SlotFaceKeys[slot];
            var eyeKeys = SlotEyeKeys[slot];
            var mouthKeys = _mouthTracks[slot] ??= BuildMouthTrack(slot);
            if (faceKeys.Count == 0 && eyeKeys.Count == 0 && mouthKeys.Count == 0) return false;

            float frame = Mathf.Max(0f, timeSeconds * TargetFps);

            for (int i = 0; i < faceKeys.Count; i++)
            {
                if (faceKeys[i].Frame > frame) break;
                state.FaceFlag = faceKeys[i].FaceFlag;
                state.FaceSlotIdx = faceKeys[i].FaceSlotIdx;
                state.FaceKeyFrame = faceKeys[i].Frame;
                state.FaceEyeNop = faceKeys[i].IsEyeNop;
                state.FaceCheekControl = faceKeys[i].CheekControl;
            }

            for (int i = 0; i < eyeKeys.Count; i++)
            {
                var k = eyeKeys[i];
                if (k.Frame > frame) break;
                state.EyeL = k.IsNop ? 0 : k.EyeL;
                state.EyeR = k.IsNop ? 0 : k.EyeR;
                state.HasEyeKey = !k.IsNop;
                state.EyeKeyFrame = k.Frame;
                state.EyeKeyBlink = k.IsBlink;
                state.EyeSpeed = k.Speed;
            }

            if (mouthKeys.Count == 0 || frame < mouthKeys[0].Frame) return true;
            int j = mouthKeys.Count == 1 ? 0 : FindSegment(mouthKeys, frame, k => k.Frame);
            if (j + 1 < mouthKeys.Count && frame - mouthKeys[j].Frame > mouthKeys[j + 1].Frame - frame) j++;
            state.ToMouth = mouthKeys[j];
            if (j == 0) return true;

            // Center each crossfade on its cue. Leave a hold even for two-frame consonants.
            state.FromMouth = mouthKeys[j - 1];
            int gap = state.ToMouth.Frame - state.FromMouth.Frame;
            if (j + 1 < mouthKeys.Count) gap = Math.Min(gap, mouthKeys[j + 1].Frame - state.ToMouth.Frame);
            int speed = state.ToMouth.Speed;
            float radius = Mathf.Min(gap * 0.4f, speed >= 11 ? 10f : speed == 10 ? 5f : speed == 1 ? 0.5f : 1f);
            state.MouthBlend = Mathf.SmoothStep(0f, 1f, 0.5f + (frame - state.ToMouth.Frame) / (2f * radius));
            if (state.MouthBlend == 0f)
            {
                state.ToMouth = state.FromMouth;
                state.MouthBlend = 1f;
            }
            return true;
        }

        public bool EvaluateFormationOffset(int slot, float timeSeconds, out FormationOffsetKey result)
        {
            result = new FormationOffsetKey { Visible = true, Scale = Vector3.one };
            if (slot < 0 || slot >= FormationOffsetKeys.Length) return false;
            var keys = Alternate(timeSeconds, 2)?.FormationOffsetKeys[slot];
            if (keys == null || keys.Count == 0) keys = FormationOffsetKeys[slot];
            if (keys == null || keys.Count == 0) return false;

            float frame = Mathf.Max(0f, timeSeconds * TargetFps);
            if (frame < keys[0].Frame) return false;
            if (keys.Count == 1) { result = keys[0]; return true; }
            int last = keys.Count - 1;
            if (frame >= keys[last].Frame) { result = keys[last]; return true; }

            int idx = FindSegment(keys, frame, k => k.Frame);
            var a = keys[idx];
            var b = keys[idx + 1];
            if (b.InterpolateType == 0 || b.Frame - a.Frame <= 1) { result = a; return true; }

            float t = EvalRatio(frame, a.Frame, b.Frame, b.InterpolateType, b.EasingType, b.Curve);
            result = a;
            result.PosXZ = Vector2.LerpUnclamped(a.PosXZ, b.PosXZ, t);
            result.PosY = Mathf.LerpUnclamped(a.PosY, b.PosY, t);
            result.RotY = Mathf.LerpUnclamped(a.RotY, b.RotY, t);
            result.CharaAxisRotate = Vector3.LerpUnclamped(a.CharaAxisRotate, b.CharaAxisRotate, t);
            result.Scale = Vector3.LerpUnclamped(a.Scale, b.Scale, t);
            result.LateCharaRotate = Vector3.LerpUnclamped(a.LateCharaRotate, b.LateCharaRotate, t);
            result.WorldSpaceOrigin = Vector3.LerpUnclamped(a.WorldSpaceOrigin, b.WorldSpaceOrigin, t);
            result.WorldRotationY = Mathf.LerpUnclamped(a.WorldRotationY, b.WorldRotationY, t);
            return true;
        }

        static Vector3 EvalCameraLayerOffset(List<CameraLayerKey> layerKeys, float frame)
        {
            if (layerKeys == null || layerKeys.Count == 0 || frame < layerKeys[0].Frame)
                return Vector3.zero;
            if (layerKeys.Count == 1)
                return layerKeys[0].LayerOffset;

            int last = layerKeys.Count - 1;
            if (frame >= layerKeys[last].Frame)
                return layerKeys[last].LayerOffset;

            int idx = FindSegment(layerKeys, frame, k => k.Frame);
            var a = layerKeys[idx];
            var b = layerKeys[idx + 1];
            if (b.InterpolateType == 0 || b.Frame - a.Frame <= 1)
                return a.LayerOffset;

            float t = EvalRatio(frame, a.Frame, b.Frame, b.InterpolateType, b.EasingType, b.Curve);
            return Vector3.LerpUnclamped(a.LayerOffset, b.LayerOffset, t);
        }

        Vector3 EvalPos(List<PosKey> posKeys, float frame, IReadOnlyList<Transform> dancers, IReadOnlyList<DancerMetrics> metrics,
                        Vector3 layerOffset, Transform rigRoot, out PosKey activeKey)
        {
            if (posKeys.Count == 1 || frame <= posKeys[0].Frame)
            {
                activeKey = posKeys[0];
                return ResolvePosKey(posKeys[0], dancers, metrics, layerOffset, rigRoot);
            }

            int last = posKeys.Count - 1;
            if (frame >= posKeys[last].Frame)
            {
                activeKey = posKeys[last];
                return ResolvePosKey(posKeys[last], dancers, metrics, layerOffset, rigRoot);
            }

            int idx = FindSegment(posKeys, frame, k => k.Frame);
            var a = posKeys[idx];
            var b = posKeys[idx + 1];
            activeKey = a;

            // Destination key owns the segment interpolation mode in Cutt; 1-frame gaps are cuts.
            if (b.InterpolateType == 0 || b.Frame - a.Frame <= 1)
                return ResolvePosKey(a, dancers, metrics, layerOffset, rigRoot);

            float t = EvalRatio(frame, a.Frame, b.Frame, b.InterpolateType, b.EasingType, b.Curve);
            Vector3 pa = ResolvePosKey(a, dancers, metrics, layerOffset, rigRoot);
            Vector3 pb = ResolvePosKey(b, dancers, metrics, layerOffset, rigRoot);

            if (b.BezierPoints != null && b.BezierPoints.Length > 0)
                return EvalBezierSegment(pa, pb, b.BezierPoints, t, b.NewBezierCalcMethod);

            return Vector3.LerpUnclamped(pa, pb, t);
        }

        Vector3 EvalLookAt(List<LookAtKey> lookKeys, float frame, Vector3 camPos, IReadOnlyList<Transform> dancers,
                           IReadOnlyList<DancerMetrics> metrics, Vector3 layerOffset, Transform rigRoot, out LookAtKey activeKey)
        {
            if (lookKeys.Count == 1 || frame <= lookKeys[0].Frame)
            {
                activeKey = lookKeys[0];
                return ResolveLookAtKey(lookKeys[0], camPos, dancers, metrics, layerOffset, rigRoot);
            }

            int last = lookKeys.Count - 1;
            if (frame >= lookKeys[last].Frame)
            {
                activeKey = lookKeys[last];
                return ResolveLookAtKey(lookKeys[last], camPos, dancers, metrics, layerOffset, rigRoot);
            }

            int idx = FindSegment(lookKeys, frame, k => k.Frame);
            var a = lookKeys[idx];
            var b = lookKeys[idx + 1];
            activeKey = a;

            if (b.InterpolateType == 0 || b.Frame - a.Frame <= 1)
                return ResolveLookAtKey(a, camPos, dancers, metrics, layerOffset, rigRoot);

            float t = EvalRatio(frame, a.Frame, b.Frame, b.InterpolateType, b.EasingType, b.Curve);
            Vector3 la = ResolveLookAtKey(a, camPos, dancers, metrics, layerOffset, rigRoot);
            Vector3 lb = ResolveLookAtKey(b, camPos, dancers, metrics, layerOffset, rigRoot);

            if (b.BezierPoints != null && b.BezierPoints.Length > 0)
                return EvalBezierSegment(la, lb, b.BezierPoints, t, b.NewBezierCalcMethod);

            return Vector3.LerpUnclamped(la, lb, t);
        }

        static float EvalFov(List<FovKey> fovKeys, float frame)
        {
            if (fovKeys == null || fovKeys.Count == 0) return 24f;
            if (fovKeys.Count == 1 || frame <= fovKeys[0].Frame) return Mathf.Clamp(fovKeys[0].Fov, 0.1f, 179f);
            int last = fovKeys.Count - 1;
            if (frame >= fovKeys[last].Frame) return Mathf.Clamp(fovKeys[last].Fov, 0.1f, 179f);

            int idx = FindSegment(fovKeys, frame, k => k.Frame);
            var a = fovKeys[idx];
            var b = fovKeys[idx + 1];
            if (b.InterpolateType == 0 || b.Frame - a.Frame <= 1) return Mathf.Clamp(a.Fov, 0.1f, 179f);

            float t = EvalRatio(frame, a.Frame, b.Frame, b.InterpolateType, b.EasingType, b.Curve);
            return Mathf.Clamp(Mathf.LerpUnclamped(a.Fov, b.Fov, t), 0.1f, 179f);
        }

        static float EvalRoll(List<RollKey> rollKeys, float frame)
        {
            if (rollKeys == null || rollKeys.Count == 0) return 0f;
            if (rollKeys.Count == 1 || frame <= rollKeys[0].Frame) return rollKeys[0].Degree;
            int last = rollKeys.Count - 1;
            if (frame >= rollKeys[last].Frame) return rollKeys[last].Degree;

            int idx = FindSegment(rollKeys, frame, k => k.Frame);
            var a = rollKeys[idx];
            var b = rollKeys[idx + 1];
            if (b.InterpolateType == 0 || b.Frame - a.Frame <= 1) return a.Degree;

            float t = EvalRatio(frame, a.Frame, b.Frame, b.InterpolateType, b.EasingType, b.Curve);
            return Mathf.LerpUnclamped(a.Degree, b.Degree, t);
        }

        static bool EvalCameraShake(List<CameraShakeKey> shakeKeys, float currentTime, float frame,
                                    out Vector3 disp, out Vector3 rotEuler)
        {
            disp = Vector3.zero;
            rotEuler = Vector3.zero;
            if (shakeKeys == null || shakeKeys.Count == 0 || frame < shakeKeys[0].Frame) return false;

            int idx = 0;
            for (int i = 0; i < shakeKeys.Count; i++)
            {
                if (shakeKeys[i].Frame <= frame) idx = i;
                else break;
            }
            var cur = shakeKeys[idx];
            float startTime = cur.Frame / TargetFps;
            float duration = (idx + 1 < shakeKeys.Count)
                ? Mathf.Max(1f / TargetFps, (shakeKeys[idx + 1].Frame - cur.Frame) / TargetFps)
                : 1f;

            disp = CalcShakeSineWave(currentTime, cur.SineDisp, startTime, duration)
                 + CalcShakePerlin(currentTime, cur.PerlinDisp, startTime, duration);
            rotEuler = CalcShakeSineWave(currentTime, cur.SineRot, startTime, duration)
                     + CalcShakePerlin(currentTime, cur.PerlinRot, startTime, duration);
            return true;
        }

        static Vector3 CalcShakeSineWave(float time, ShakeCoefficient c, float startTime, float duration)
        {
            if (c.Magnitude.sqrMagnitude < 1e-12f) return Vector3.zero;
            var v = new Vector3(
                Mathf.Sin(c.Frequency.x * time + c.Phase.x) * c.Magnitude.x,
                Mathf.Sin(c.Frequency.y * time + c.Phase.y) * c.Magnitude.y,
                Mathf.Sin(c.Frequency.z * time + c.Phase.z) * c.Magnitude.z);
            if (c.Rotation.sqrMagnitude > 1e-8f)
                v = Quaternion.Euler(c.Rotation) * v;
            if (c.UseMagnitudeCurve && c.MagnitudeCurve != null && c.MagnitudeCurve.Length >= 2)
                v *= EvalHermite(c.MagnitudeCurve, Mathf.Clamp01((time - startTime) / Mathf.Max(1e-4f, duration)));
            return v;
        }

        static Vector3 CalcShakePerlin(float time, ShakeCoefficient c, float startTime, float duration)
        {
            if (c.Magnitude.sqrMagnitude < 1e-12f) return Vector3.zero;
            float nx = (Mathf.PerlinNoise(time * c.Frequency.x + c.Phase.x, 0.37f) * 2f - 1f) * c.Magnitude.x;
            float ny = (Mathf.PerlinNoise(time * c.Frequency.y + c.Phase.y, 17.13f) * 2f - 1f) * c.Magnitude.y;
            float nz = (Mathf.PerlinNoise(time * c.Frequency.z + c.Phase.z, 31.79f) * 2f - 1f) * c.Magnitude.z;
            var v = new Vector3(nx, ny, nz);
            if (c.Rotation.sqrMagnitude > 1e-8f)
                v = Quaternion.Euler(c.Rotation) * v;
            if (c.UseMagnitudeCurve && c.MagnitudeCurve != null && c.MagnitudeCurve.Length >= 2)
                v *= EvalHermite(c.MagnitudeCurve, Mathf.Clamp01((time - startTime) / Mathf.Max(1e-4f, duration)));
            return v;
        }

        static int FindSegment<T>(List<T> keys, float frame, Func<T, int> frameOf)
        {
            int lo = 0, hi = keys.Count - 2;
            while (lo <= hi)
            {
                int mid = (lo + hi) >> 1;
                if (frameOf(keys[mid + 1]) <= frame) lo = mid + 1;
                else if (frameOf(keys[mid]) > frame) hi = mid - 1;
                else return mid;
            }
            return Mathf.Clamp(lo, 0, keys.Count - 2);
        }

        static float EvalRatio(float frame, int startFrame, int endFrame, int interpType, int easingType, CurvePoint[] curve)
        {
            float raw = Mathf.Clamp01((frame - startFrame) / Mathf.Max(1f, endFrame - startFrame));
            switch (interpType)
            {
                case 0: return 0f;
                case 1: return raw;
                case 2: return (curve != null && curve.Length >= 2) ? EvalHermite(curve, raw) : raw;
                case 3: return EvalEasing(easingType, raw);
                default: return raw;
            }
        }

        // Exact Cutt.LiveTimelineEasing (41 Robert Penner curves, enum values 0..40).
        static float EvalEasing(int type, float t)
        {
            if (t <= 0f) return 0f;
            if (t >= 1f) return 1f;
            if (type <= 0 || type > 40) return t;
            int family = (type - 1) >> 2;
            int mode = (type - 1) & 3; // 0=Out, 1=In, 2=InOut, 3=OutIn
            switch (mode)
            {
                case 0: return EaseOut(family, t);
                case 1: return EaseIn(family, t);
                case 2: return t < 0.5f ? 0.5f * EaseIn(family, t * 2f) : 0.5f + 0.5f * EaseOut(family, t * 2f - 1f);
                default: return t < 0.5f ? 0.5f * EaseOut(family, t * 2f) : 0.5f + 0.5f * EaseIn(family, t * 2f - 1f);
            }
        }

        static float EaseIn(int family, float t)
        {
            switch (family)
            {
                case 0: return t <= 0f ? 0f : Mathf.Pow(2f, 10f * (t - 1f)); // Expo
                case 1: return -(Mathf.Sqrt(Mathf.Max(0f, 1f - t * t)) - 1f); // Circ
                case 2: return t * t; // Quad
                case 3: return 1f - Mathf.Cos(t * (Mathf.PI * 0.5f)); // Sine
                case 4: return t * t * t; // Cubic
                case 5: return t * t * t * t; // Quart
                case 6: return t * t * t * t * t; // Quint
                case 7: // Elastic
                {
                    float p = 0.3f;
                    float s = p * 0.25f;
                    float u = t - 1f;
                    return -(Mathf.Pow(2f, 10f * u) * Mathf.Sin((u - s) * (2f * Mathf.PI) / p));
                }
                case 8: return 1f - BounceOut(1f - t); // Bounce
                case 9: // Back
                {
                    const float s = 1.70158f;
                    return t * t * ((s + 1f) * t - s);
                }
                default: return t;
            }
        }

        static float EaseOut(int family, float t)
        {
            switch (family)
            {
                case 0: return t >= 1f ? 1f : 1f - Mathf.Pow(2f, -10f * t); // Expo
                case 1: { float u = t - 1f; return Mathf.Sqrt(Mathf.Max(0f, 1f - u * u)); } // Circ
                case 2: return -t * (t - 2f); // Quad
                case 3: return Mathf.Sin(t * (Mathf.PI * 0.5f)); // Sine
                case 4: { float u = t - 1f; return u * u * u + 1f; } // Cubic
                case 5: { float u = t - 1f; return 1f - u * u * u * u; } // Quart
                case 6: { float u = t - 1f; return u * u * u * u * u + 1f; } // Quint
                case 7: // Elastic
                {
                    float p = 0.3f;
                    float s = p * 0.25f;
                    return Mathf.Pow(2f, -10f * t) * Mathf.Sin((t - s) * (2f * Mathf.PI) / p) + 1f;
                }
                case 8: return BounceOut(t); // Bounce
                case 9: // Back
                {
                    const float s = 1.70158f;
                    float u = t - 1f;
                    return u * u * ((s + 1f) * u + s) + 1f;
                }
                default: return t;
            }
        }

        static float BounceOut(float t)
        {
            if (t < 1f / 2.75f) return 7.5625f * t * t;
            if (t < 2f / 2.75f) { t -= 1.5f / 2.75f; return 7.5625f * t * t + 0.75f; }
            if (t < 2.5f / 2.75f) { t -= 2.25f / 2.75f; return 7.5625f * t * t + 0.9375f; }
            t -= 2.625f / 2.75f;
            return 7.5625f * t * t + 0.984375f;
        }

        static float EvalHermite(CurvePoint[] pts, float t)
        {
            if (t <= pts[0].Time) return pts[0].Value;
            int last = pts.Length - 1;
            if (t >= pts[last].Time) return pts[last].Value;

            for (int i = 0; i < last; i++)
            {
                var p0 = pts[i];
                var p1 = pts[i + 1];
                if (t > p1.Time) continue;
                float dt = p1.Time - p0.Time;
                if (dt <= 1e-5f) return p0.Value;
                float u = (t - p0.Time) / dt;
                float u2 = u * u, u3 = u2 * u;
                float h00 = 2f * u3 - 3f * u2 + 1f;
                float h10 = u3 - 2f * u2 + u;
                float h01 = -2f * u3 + 3f * u2;
                float h11 = u3 - u2;
                return h00 * p0.Value + h10 * (p0.OutSlope * dt) + h01 * p1.Value + h11 * (p1.InSlope * dt);
            }
            return t;
        }

        static Vector3 EvalBezierSegment(Vector3 p0, Vector3 pEnd, Vector3[] ctrlOffsets, float t, bool newBezierCalcMethod = false)
        {
            int k = ctrlOffsets != null ? ctrlOffsets.Length : 0;
            if (k == 0) return Vector3.LerpUnclamped(p0, pEnd, t);
            if (k == 1)
            {
                Vector3 c = pEnd + ctrlOffsets[0];
                float u = 1f - t;
                return u * u * p0 + 2f * u * t * c + t * t * pEnd;
            }
            if (k == 2)
            {
                Vector3 c1 = pEnd + ctrlOffsets[0];
                Vector3 c2 = pEnd + ctrlOffsets[1];
                float u = 1f - t;
                return u * u * u * p0 + 3f * u * u * t * c1 + 3f * u * t * t * c2 + t * t * t * pEnd;
            }
            if (!newBezierCalcMethod && k == 3)
            {
                // Legacy Cutt.BezierUtil.Calc (3 control points: weights u^4, 4*u^3*t, 4*u^2*t^2, 4*u*t^3, t^4).
                Vector3 c1 = pEnd + ctrlOffsets[0];
                Vector3 c2 = pEnd + ctrlOffsets[1];
                Vector3 c3 = pEnd + ctrlOffsets[2];
                float u = 1f - t;
                float u2 = u * u, t2 = t * t;
                return (u2 * u2) * p0 + (4f * u2 * u * t) * c1 + (4f * u2 * t2) * c2 + (4f * u * t2 * t) * c3 + (t2 * t2) * pEnd;
            }

            int n = k + 2;
            var pts = new Vector3[n];
            pts[0] = p0;
            for (int i = 0; i < k; i++) pts[i + 1] = pEnd + ctrlOffsets[i];
            pts[n - 1] = pEnd;
            for (int r = 1; r < n; r++)
            {
                for (int i = 0; i < n - r; i++)
                    pts[i] = Vector3.LerpUnclamped(pts[i], pts[i + 1], t);
            }
            return pts[0];
        }

        Vector3 ResolvePosKey(PosKey key, IReadOnlyList<Transform> dancers, Transform rigRoot)
            => ResolvePosKey(key, dancers, null, Vector3.zero, rigRoot);

        Vector3 ResolvePosKey(PosKey key, IReadOnlyList<Transform> dancers, IReadOnlyList<DancerMetrics> metrics,
                              Vector3 layerOffset, Transform rigRoot)
        {
            switch (key.SetType)
            {
                case 0: // Locator
                    return FindLocator(rigRoot, key.TransformName) + key.Offset;
                case 1: // Direct
                    return key.PosDirect + key.Offset;
                case 2: // Character
                default:
                    return ResolveCharacterPoint(key.CharaFlag, key.CharaParts, dancers, metrics, layerOffset, rigRoot) + key.Offset;
            }
        }

        Vector3 ResolveLookAtKey(LookAtKey key, Vector3 camPos, IReadOnlyList<Transform> dancers, Transform rigRoot)
            => ResolveLookAtKey(key, camPos, dancers, null, Vector3.zero, rigRoot);

        Vector3 ResolveLookAtKey(LookAtKey key, Vector3 camPos, IReadOnlyList<Transform> dancers,
                                 IReadOnlyList<DancerMetrics> metrics, Vector3 layerOffset, Transform rigRoot)
        {
            switch (key.LookAtType)
            {
                case 1: // Locator
                    return FindLocator(rigRoot, key.TransformName) + key.Offset;
                case 2: // Rotation
                    float dist = key.EyeLength > 0.01f ? key.EyeLength : 5f;
                    return camPos + Quaternion.Euler(key.Rotation) * (Vector3.forward * dist) + key.Offset;
                case 0: // Character
                default:
                    return ResolveCharacterPoint(key.CharaFlag, key.CharaParts, dancers, metrics, layerOffset, rigRoot) + key.Offset;
            }
        }

        static Vector3 FindLocator(Transform rigRoot, string locatorName)
        {
            if (rigRoot == null || string.IsNullOrEmpty(locatorName)) return Vector3.zero;
            foreach (var t in rigRoot.GetComponentsInChildren<Transform>(true))
                if (t.name == locatorName) return t.position;
            return Vector3.zero;
        }

        void EnsureRigStandPos(Transform rigRoot)
        {
            if (rigRoot == null || _cachedRigRoot == rigRoot) return;
            _cachedRigRoot = rigRoot;
            for (int i = 0; i < 5; i++) { _hasRigStandPos[i] = false; _rigStandPos[i] = Vector3.zero; }
            Transform stand = null;
            foreach (var t in rigRoot.GetComponentsInChildren<Transform>(true))
                if (t.name == "CharacterStandPos") { stand = t; break; }
            if (stand == null) return;
            string[] names = { "Center", "Left1", "Right1", "Left2", "Right2" };
            for (int i = 0; i < names.Length; i++)
            {
                var ch = stand.Find(names[i]);
                if (ch != null) { _rigStandPos[i] = ch.position; _hasRigStandPos[i] = true; }
            }
        }

        Vector3 ResolveCharacterPoint(int charaFlag, int parts, IReadOnlyList<Transform> dancers,
                                      IReadOnlyList<DancerMetrics> metrics, Vector3 layerOffset, Transform rigRoot)
        {
            if (dancers == null || dancers.Count == 0)
                return new Vector3(0f, DefaultPartHeight(parts), 0f) + layerOffset * 0.6181818f;

            if (charaFlag == 0) return Vector3.zero;
            EnsureRigStandPos(rigRoot);
            float centerRatio = (metrics != null && metrics.Count > 0) ? metrics[0].HeightRatio : 0.6181818f;
            float centerFaceH = (metrics != null && metrics.Count > 0 && metrics[0].InitialHeadHeight > 0.1f)
                ? metrics[0].InitialHeadHeight : DefaultPartHeight(parts);

            Vector3 sum = Vector3.zero;
            int matched = 0;
            for (int slot = 0; slot < 5; slot++)
            {
                if ((charaFlag & (1 << slot)) == 0) continue;
                var d = slot < dancers.Count ? dancers[slot] : null;
                if (d != null)
                {
                    DancerMetrics? m = (metrics != null && slot < metrics.Count) ? metrics[slot] : (DancerMetrics?)null;
                    float heightRatio = m.HasValue ? m.Value.HeightRatio : 0.6181818f;
                    sum += PartWorldPos(d, parts, m) + layerOffset * heightRatio;
                    matched++;
                }
                else if (_hasRigStandPos[slot])
                {
                    // Solo mode on a multi-idol shot (e.g. Center|Left1): preserve stage framing using stand locator.
                    Vector3 sp = _rigStandPos[slot];
                    float h = (parts == 0 || parts == 6 || parts == 11) ? centerFaceH : DefaultPartHeight(parts);
                    sum += new Vector3(sp.x, sp.y + h, sp.z) + layerOffset * centerRatio;
                    matched++;
                }
            }

            if (matched == 0 && dancers[0] != null)
            {
                DancerMetrics? m0 = (metrics != null && metrics.Count > 0) ? metrics[0] : (DancerMetrics?)null;
                float r0 = m0.HasValue ? m0.Value.HeightRatio : 0.6181818f;
                return PartWorldPos(dancers[0], parts, m0) + layerOffset * r0;
            }

            return matched > 0 ? sum / matched : new Vector3(0f, DefaultPartHeight(parts), 0f);
        }

        Vector3 PartWorldPos(Transform dancerRoot, int parts, DancerMetrics? metrics)
        {
            if (!_boneCache.TryGetValue(dancerRoot, out var b))
            {
                b = new DancerBones { Root = dancerRoot };
                foreach (var t in dancerRoot.GetComponentsInChildren<Transform>(true))
                {
                    switch (t.name)
                    {
                        case "Position": if (b.Root == dancerRoot) b.Root = t; break;
                        case "Waist": b.Waist ??= t; break;
                        case "Chest": b.Chest ??= t; break;
                        case "Head": b.Head ??= t; break;
                        case "Wrist_L": b.WristL ??= t; break;
                        case "Wrist_R": b.WristR ??= t; break;
                        case "Hand_Attach_L": b.HandAttachL ??= t; break;
                        case "Hand_Attach_R": b.HandAttachR ??= t; break;
                    }
                }
                b.ConstFaceHeight = b.Head != null
                    ? Mathf.Clamp(b.Head.position.y - dancerRoot.position.y + 0.10f, 1.05f, 1.85f)
                    : 1.46f;
                b.ConstChestHeight = b.Chest != null
                    ? Mathf.Clamp(b.Chest.position.y - dancerRoot.position.y, 0.85f, 1.55f)
                    : 1.24f;
                b.ConstWaistHeight = b.Waist != null
                    ? Mathf.Clamp(b.Waist.position.y - dancerRoot.position.y, 0.65f, 1.30f)
                    : 0.98f;
                // Static stand point (CharacterObject._liveCharaInitialPosition).
                b.StandPos = dancerRoot.position;
                _boneCache[dancerRoot] = b;
            }

            float faceH = (metrics.HasValue && metrics.Value.InitialHeadHeight > 0.1f)
                ? metrics.Value.InitialHeadHeight : b.ConstFaceHeight;
            float chestH = (metrics.HasValue && metrics.Value.InitialChestHeight > 0.1f)
                ? metrics.Value.InitialChestHeight : b.ConstChestHeight;
            float waistH = (metrics.HasValue && metrics.Value.InitialWaistHeight > 0.1f)
                ? metrics.Value.InitialWaistHeight : b.ConstWaistHeight;

            Vector3 baseXz = b.Waist != null ? b.Waist.position : dancerRoot.position;
            float floorY = (metrics.HasValue && metrics.Value.HasStandPos) ? metrics.Value.StandPos.y : dancerRoot.position.y;
            // CharacterObject.get_liveCharaConstHeight*Position returns the static
            // _liveCharaInitialPosition (the base stand point), NOT formationOffset or dancing body.
            Vector3 standXz = (metrics.HasValue && metrics.Value.HasStandPos) ? metrics.Value.StandPos : b.StandPos;

            switch (parts)
            {
                case 0: // Face (kLiveCharaHeadPositionOffset = (0, 0.10, 0))
                    return b.Head != null ? b.Head.position + new Vector3(0f, 0.10f, 0f) : new Vector3(baseXz.x, floorY + faceH, baseXz.z);
                case 11: // AxisLockedFace: follows the head on XZ, height locked
                    return b.Head != null
                        ? new Vector3(b.Head.position.x, floorY + faceH, b.Head.position.z)
                        : new Vector3(baseXz.x, floorY + faceH, baseXz.z);
                case 1: // Waist
                    return b.Waist != null ? b.Waist.position : new Vector3(baseXz.x, floorY + waistH, baseXz.z);
                case 13: // AxisLockedWaist
                    return new Vector3(baseXz.x, floorY + waistH, baseXz.z);
                case 2: // LeftHandWrist
                    return b.WristL != null ? b.WristL.position : new Vector3(baseXz.x, floorY + 1.10f, baseXz.z);
                case 3: // RightHandAttach
                    return b.HandAttachR != null ? b.HandAttachR.position : new Vector3(baseXz.x, floorY + 1.10f, baseXz.z);
                case 4: // Chest
                    return b.Chest != null ? b.Chest.position : new Vector3(baseXz.x, floorY + chestH, baseXz.z);
                case 12: // AxisLockedChest
                    return b.Chest != null
                        ? new Vector3(b.Chest.position.x, floorY + chestH, b.Chest.position.z)
                        : new Vector3(baseXz.x, floorY + chestH, baseXz.z);
                case 5: // Foot: CharacterObject.get_liveCharaFootPosition = (Chest.x, floorY, Chest.z)
                    Vector3 footXz = b.Chest != null ? b.Chest.position : baseXz;
                    return new Vector3(footXz.x, floorY, footXz.z);
                case 6: // ConstHeightFace
                    return new Vector3(standXz.x, floorY + faceH, standXz.z);
                case 7: // ConstHeightWaist
                    return new Vector3(standXz.x, floorY + waistH, standXz.z);
                case 8: // ConstHeightChest
                    return new Vector3(standXz.x, floorY + chestH, standXz.z);
                case 9: // RightHandWrist
                    return b.WristR != null ? b.WristR.position : new Vector3(baseXz.x, floorY + 1.10f, baseXz.z);
                case 10: // LeftHandAttach
                    return b.HandAttachL != null ? b.HandAttachL.position : new Vector3(baseXz.x, floorY + 1.10f, baseXz.z);
                default:
                    return new Vector3(baseXz.x, floorY + 1.20f, baseXz.z);
            }
        }

        static float DefaultPartHeight(int parts)
        {
            switch (parts)
            {
                case 0: case 6: case 11: return 1.46f;
                case 1: case 7: case 13: return 0.98f;
                case 5: return 0f;
                default: return 1.20f;
            }
        }

        // ====================================================================
        // TypeTree readers for Cutt MonoBehaviour (114) & Stage Material (21)
        // ====================================================================

        static IEnumerable<SerializedFile.Object> OrderedWorksheets(SerializedFile sf, byte[] bytes, out Dictionary<string, object> settings)
        {
            var sheets = new Dictionary<long, SerializedFile.Object>();
            var order = new List<long>();
            settings = null;
            foreach (var obj in sf.Objects)
            {
                if (sf.ClassIdOf(obj.TypeId) != 114) continue;
                var tree = sf.TypeTreeOf(obj.TypeId);
                if (tree == null || tree.Length < 4) continue;
                if (HasField(tree, "cameraPosKeys")) sheets[obj.PathId] = obj;
                else if (HasField(tree, "worksheetList"))
                {
                    var data = ReadDynamicObject(bytes, obj.Offset, obj.Offset + obj.Size, tree);
                    if (data == null) continue;
                    settings = data;
                    foreach (var ptr in GetObjectArray(data, "worksheetList"))
                        if (GetInt(ptr, "m_FileID") == 0) order.Add(GetLong(ptr, "m_PathID"));
                }
            }
            if (order.Count == 0) return sheets.Values;
            var ordered = new List<SerializedFile.Object>();
            foreach (long id in order)
                if (sheets.TryGetValue(id, out var sheet)) ordered.Add(sheet);
            return ordered;
        }

        static void MergeTrack<T>(List<T> target, List<T> source)
        {
            // Older sheets can have only a frame-zero seed for an animated track.
            if (target.Count > 1 || source.Count <= target.Count) return;
            target.Clear();
            target.AddRange(source);
        }

        [Serializable]
        sealed class SheetEvent
        {
            public int sheetIndex, alterSheetMode;
            public bool isSheetAlt;
            public HandTargets leftHanded;
        }

        [Serializable]
        sealed class HandTargets { public int[] targetCharaList; }

        readonly List<(int Frame, int Index)> _handSwitches = new();
        readonly Dictionary<int, CuttTimeline> _alternates = new();
        int _switchTargets;

        CuttTimeline Alternate(float time, int target)
        {
            if ((_switchTargets & (1 << target)) == 0) return null;
            float frame = time * TargetFps;
            for (int i = _handSwitches.Count - 1; i >= 0; i--)
                if (frame >= _handSwitches[i].Frame)
                    return _alternates.TryGetValue(_handSwitches[i].Index, out var alt) ? alt : null;
            return null;
        }

        static bool CastMatches(Dictionary<string, object> director, IReadOnlyList<DancerMetrics> cast)
        {
            if (cast == null || director == null || !director.TryGetValue("switchSheetSettings", out var value) ||
                value is not Dictionary<string, object> settings || !settings.TryGetValue("characterNo", out var ids) ||
                ids is not List<object> numbers) return false;
            bool matched = false;
            for (int i = 0; i < numbers.Count; i++)
            {
                if (numbers[i] is not int id || id == 0) continue;
                if (i >= cast.Count || cast[i].CharacterNo != id) return false;
                matched = true;
            }
            return matched;
        }

        static IEnumerable<(int Frame, SheetEvent Param)> SheetEvents(Dictionary<string, object> root, int id)
        {
            foreach (var key in GetThisList(root, "eventKeys"))
            {
                if (IsDisabledKey(key)) continue;
                foreach (var entry in GetObjectArray(key, "eventList"))
                {
                    if (GetInt(entry, "eventId") != id) continue;
                    SheetEvent param;
                    try { param = JsonUtility.FromJson<SheetEvent>(GetString(entry, "serializedParamter")); }
                    catch (ArgumentException) { continue; }
                    if (param != null) yield return (GetInt(key, "frame"), param);
                }
            }
        }

        void ReadHandSwitches(Dictionary<string, object> root, Dictionary<string, object> director, IReadOnlyList<DancerMetrics> cast)
        {
            if (cast == null || director == null || !director.TryGetValue("switchSheetTargetTimelineSettings", out var value) ||
                value is not Dictionary<string, object> settings || !settings.TryGetValue("isTargetTimelineList", out var flags) ||
                flags is not List<object> targets) return;
            for (int i = 0; i < Math.Min(7, targets.Count); i++)
                if (targets[i] is int flag && flag != 0) _switchTargets |= 1 << i;
            if (_switchTargets == 0) return;
            foreach (var (frame, p) in SheetEvents(root, 105))
            {
                int index = 0;
                if (p.isSheetAlt)
                {
                    var slots = p.leftHanded?.targetCharaList;
                    if (p.alterSheetMode == 0 && director.TryGetValue("switchSheetAltSettings", out var alt) &&
                        alt is Dictionary<string, object> fallback && fallback.TryGetValue("leftHanded", out var hand) &&
                        hand is Dictionary<string, object> left && left.TryGetValue("targetCharaList", out var list) && list is List<object> items)
                        slots = items.ConvertAll(x => x is int slot ? slot : -1).ToArray();
                    if (slots == null || slots.Length > 5) continue;
                    for (int bit = 0; bit < slots.Length; bit++)
                        if (slots[bit] >= 0 && slots[bit] < cast.Count && cast[slots[bit]].LeftHanded) index |= 1 << bit;
                }
                _handSwitches.Add((frame, index));
            }
        }

        public static CuttTimeline TryParse(byte[] plainUnityFs, IReadOnlyList<DancerMetrics> cast = null)
        {
            if (plainUnityFs == null) return null;
            var archive = BundleArchive.TryRead(plainUnityFs);
            if (archive == null) return null;

            CuttTimeline merged = null;
            int bestCamIndex = int.MaxValue;

            foreach (var node in archive.Nodes)
            {
                if (node.Path.EndsWith(".resS", StringComparison.OrdinalIgnoreCase) ||
                    node.Path.EndsWith(".resource", StringComparison.OrdinalIgnoreCase))
                    continue;

                var bytes = new byte[node.Size];
                Buffer.BlockCopy(archive.Data, node.Offset, bytes, 0, node.Size);
                var sf = SerializedFile.TryRead(bytes);
                if (sf == null) continue;

                // Serialized object order is unrelated to playback order. Only the
                // director's worksheet references belong to this timeline.
                var objects = OrderedWorksheets(sf, bytes, out var director);
                Dictionary<string, object> ReadSheet(SerializedFile.Object obj)
                {
                    var data = ReadDynamicObject(bytes, obj.Offset, obj.Offset + obj.Size, sf.TypeTreeOf(obj.TypeId));
                    return data != null && GetInt(data, "enableAtRuntime", 1) != 0 ? data : null;
                }
                // Frame-zero cast switches precede merging. Some events only exist on the alternate.
                var ordered = new List<SerializedFile.Object>(objects);
                if (ordered.Count > 1 && CastMatches(director, cast))
                {
                    int selected = 0;
                    foreach (var obj in ordered)
                    {
                        var data = ReadSheet(obj);
                        if (data == null) continue;
                        foreach (var (frame, p) in SheetEvents(data, 104))
                            if (frame == 0 && p.sheetIndex > 0 && p.sheetIndex < ordered.Count) selected = p.sheetIndex;
                        if (selected != 0) break;
                    }
                    if (selected != 0) (ordered[0], ordered[selected]) = (ordered[selected], ordered[0]);
                }
                for (int ordinal = 0; ordinal < ordered.Count; ordinal++)
                {
                    var root = ReadSheet(ordered[ordinal]);
                    if (root == null) continue;

                    var sheet = BuildTimelineFromDict(root);
                    if (sheet == null) continue;
                    if (!sheet.HasCamera && !sheet.HasLighting && !sheet.HasMonitors && !sheet.HasFacial && sheet.CameraSwitcherKeys.Count == 0) continue;

                    merged ??= new CuttTimeline();
                    if (ordinal == 0) merged.ReadHandSwitches(root, director, cast);
                    else if (merged._handSwitches.Count > 0)
                    {
                        if (merged._handSwitches.Exists(k => k.Index == ordinal)) merged._alternates[ordinal] = sheet;
                        continue;
                    }
                    if (sheet.HasCamera && merged.Motions[0] == null)
                    {
                        var settings = director != null && director.TryGetValue("characterSettings", out var chars)
                            ? chars as Dictionary<string, object> : null;
                        merged.ReadMotionTracks(root, settings, "charaMotSeqList", "motionSequenceIndices", merged.Motions);
                        merged.ReadMotionTracks(root, settings, "charaMotOverwriteList", "motionOverwriteIndices", merged.Overwrites);
                        merged.ReadMotionTracks(root, settings, "charaHeightMotList", null, merged.HeightMotions);
                    }
                    if (merged.MultiCameras.Count == 0 && director != null)
                        merged.ReadMultiCameras(root, director);
                    int camIdx = GetInt(root, "targetCameraIndex", 0);
                    if (sheet.HasCamera)
                    {
                        bool alreadyHasIdx = merged.CameraSheets.Exists(cs => cs.TargetCameraIndex == camIdx);
                        if (!alreadyHasIdx)
                        {
                            var camSheet = new CameraSheet { TargetCameraIndex = camIdx };
                            camSheet.PosKeys.AddRange(sheet.PosKeys);
                            camSheet.LookAtKeys.AddRange(sheet.LookAtKeys);
                            camSheet.FovKeys.AddRange(sheet.FovKeys);
                            camSheet.RollKeys.AddRange(sheet.RollKeys);
                            camSheet.CameraLayerKeys.AddRange(sheet.CameraLayerKeys);
                            camSheet.CameraShakeKeys.AddRange(sheet.CameraShakeKeys);
                            merged.CameraSheets.Add(camSheet);
                        }
                        if (!merged.HasCamera || camIdx < bestCamIndex)
                        {
                            bestCamIndex = camIdx;
                            merged.PosKeys.Clear();
                            merged.PosKeys.AddRange(sheet.PosKeys);
                            merged.LookAtKeys.Clear();
                            merged.LookAtKeys.AddRange(sheet.LookAtKeys);
                            merged.FovKeys.Clear();
                            merged.FovKeys.AddRange(sheet.FovKeys);
                            merged.RollKeys.Clear();
                            merged.RollKeys.AddRange(sheet.RollKeys);
                            merged.CameraLayerKeys.Clear();
                            merged.CameraLayerKeys.AddRange(sheet.CameraLayerKeys);
                            merged.CameraShakeKeys.Clear();
                            merged.CameraShakeKeys.AddRange(sheet.CameraShakeKeys);
                        }
                    }
                    else
                    {
                        if (merged.CameraLayerKeys.Count == 0 && sheet.CameraLayerKeys.Count > 0)
                            merged.CameraLayerKeys.AddRange(sheet.CameraLayerKeys);
                        if (merged.CameraShakeKeys.Count == 0 && sheet.CameraShakeKeys.Count > 0)
                            merged.CameraShakeKeys.AddRange(sheet.CameraShakeKeys);
                    }
                    if (merged.CameraSwitcherKeys.Count == 0 && sheet.CameraSwitcherKeys.Count > 0)
                        merged.CameraSwitcherKeys.AddRange(sheet.CameraSwitcherKeys);

                    for (int s = 0; s < 5; s++)
                    {
                        if (merged.FormationOffsetKeys[s].Count == 0 && sheet.FormationOffsetKeys[s].Count > 0)
                            merged.FormationOffsetKeys[s].AddRange(sheet.FormationOffsetKeys[s]);
                    }

                    foreach (var kv in sheet.Color1Tracks)
                        if (!merged.Color1Tracks.ContainsKey(kv.Key))
                            merged.Color1Tracks[kv.Key] = kv.Value;
                    if (sheet.AllColor1Tracks.Count > 0)
                        merged.AllColor1Tracks.AddRange(sheet.AllColor1Tracks);
                    foreach (var kv in sheet.Color2Tracks)
                        if (!merged.Color2Tracks.ContainsKey(kv.Key))
                            merged.Color2Tracks[kv.Key] = kv.Value;
                    foreach (var kv in sheet.MonitorTracks)
                        if (!merged.MonitorTracks.ContainsKey(kv.Key))
                            merged.MonitorTracks[kv.Key] = kv.Value;
                    if (!merged.HasMonitorCamera && sheet.HasMonitorCamera)
                    {
                        merged._monitorPositions.AddRange(sheet._monitorPositions);
                        merged._monitorTargets.AddRange(sheet._monitorTargets);
                    }
                    foreach (var kv in sheet.ObjectTracks)
                        if (!merged.ObjectTracks.ContainsKey(kv.Key))
                            merged.ObjectTracks[kv.Key] = kv.Value;
                    foreach (var kv in sheet.AnimTracks)
                        if (!merged.AnimTracks.ContainsKey(kv.Key))
                            merged.AnimTracks[kv.Key] = kv.Value;
                    if (merged.EnvironmentKeys.Count == 0 && sheet.EnvironmentKeys.Count > 0)
                        merged.EnvironmentKeys.AddRange(sheet.EnvironmentKeys);
                    if (merged.GlobalLightKeys.Count == 0 && sheet.GlobalLightKeys.Count > 0)
                        merged.GlobalLightKeys.AddRange(sheet.GlobalLightKeys);
                    if (merged.GlobalFogKeys.Count == 0 && sheet.GlobalFogKeys.Count > 0)
                        merged.GlobalFogKeys.AddRange(sheet.GlobalFogKeys);
                    MergeTrack(merged.PostEffectKeys, sheet.PostEffectKeys);
                    for (int i = 0; i < merged.FilmTracks.Length; i++)
                        MergeTrack(merged.FilmTracks[i], sheet.FilmTracks[i]);
                    MergeTrack(merged.ScreenFadeKeys, sheet.ScreenFadeKeys);
                    if (merged._crossCamera == null && sheet._crossCamera != null)
                    {
                        merged._crossCamera = sheet._crossCamera;
                        merged._crossAlpha.AddRange(sheet._crossAlpha);
                    }
                    for (int s = 0; s < 5; s++)
                    {
                        MergeTrack(merged.SlotEyeKeys[s], sheet.SlotEyeKeys[s]);
                        MergeTrack(merged.SlotGazeKeys[s], sheet.SlotGazeKeys[s]);
                        MergeTrack(merged.SlotMouthKeys[s], sheet.SlotMouthKeys[s]);
                        MergeTrack(merged.SlotFaceKeys[s], sheet.SlotFaceKeys[s]);
                    }
                    MergeTrack(merged.LipSyncKeys, sheet.LipSyncKeys);
                }
            }
            return merged;
        }

        public static Dictionary<string, StageMatInfo> ReadStageMaterials(byte[] plainUnityFs)
            => ReadStageMaterials(plainUnityFs, out _);

        public static Dictionary<string, StageMatInfo> ReadStageMaterials(byte[] plainUnityFs, out StageSceneInfo sceneInfo)
        {
            sceneInfo = default;
            var map = new Dictionary<string, StageMatInfo>(StringComparer.OrdinalIgnoreCase);
            if (plainUnityFs == null) return map;
            var archive = BundleArchive.TryRead(plainUnityFs);
            if (archive == null) return map;

            foreach (var node in archive.Nodes)
            {
                if (node.Path.EndsWith(".resS", StringComparison.OrdinalIgnoreCase) ||
                    node.Path.EndsWith(".resource", StringComparison.OrdinalIgnoreCase))
                    continue;

                var bytes = new byte[node.Size];
                Buffer.BlockCopy(archive.Data, node.Offset, bytes, 0, node.Size);
                var sf = SerializedFile.TryRead(bytes);
                if (sf == null) continue;

                var texNames = new Dictionary<long, string>();
                var shaderNames = new Dictionary<long, string>();
                var goNames = new Dictionary<long, string>();
                var matNamesByPid = new Dictionary<long, string>();
                var stageObjPids = new List<long>();
                var animObjPids = new List<long>();
                var billboardRaw = new List<(long goPid, int type)>();
                var movieMatRaw = new List<(long matPid, int movieType, int index)>();

                foreach (var obj in sf.Objects)
                {
                    int cid = sf.ClassIdOf(obj.TypeId);
                    if (cid == 1)
                    {
                        var tree = sf.TypeTreeOf(obj.TypeId);
                        if (tree != null)
                        {
                            var d = ReadDynamicObject(bytes, obj.Offset, obj.Offset + obj.Size, tree);
                            if (d == null) continue;
                            string gName = GetString(d, "m_Name");
                            if (!string.IsNullOrEmpty(gName)) goNames[obj.PathId] = gName;
                        }
                    }
                    else if (cid == SerializedFile.ClassTexture2D && sf.TryReadTexture(bytes, obj, out var ti) && !string.IsNullOrEmpty(ti.Name))
                    {
                        texNames[obj.PathId] = ti.Name;
                    }
                    else if (cid == 48)
                    {
                        var tree = sf.TypeTreeOf(obj.TypeId);
                        if (tree != null)
                        {
                            var d = ReadDynamicObject(bytes, obj.Offset, obj.Offset + obj.Size, tree);
                            if (d != null && d.TryGetValue("m_ParsedForm", out object pf) && pf is Dictionary<string, object> pfd
                                && pfd.TryGetValue("m_Name", out object sn) && sn is string sName && !string.IsNullOrEmpty(sName))
                            {
                                shaderNames[obj.PathId] = sName;
                            }
                        }
                    }
                    else if (cid == 114)
                    {
                        var tree = sf.TypeTreeOf(obj.TypeId);
                        if (tree != null && HasField(tree, "_cyalumeOffsetPosition"))
                        {
                            var d = ReadDynamicObject(bytes, obj.Offset, obj.Offset + obj.Size, tree);
                            if (d != null)
                            {
                                sceneInfo.CyalumeOffset = GetVec3(d, "_cyalumeOffsetPosition");
                                foreach (var ptr in GetObjectArray(d, "_stageObjects"))
                                {
                                    int fid = GetInt(ptr, "m_FileID");
                                    long pid = GetLong(ptr, "m_PathID");
                                    if (fid == 0 && pid != 0)
                                    {
                                        stageObjPids.Add(pid);
                                    }
                                    else if (fid != 0 && pid != 0)
                                    {
                                        // Round stage cyalume prefabs in 3d_stage_common(_hq)
                                        if (pid == -9082111803995568090L || pid == -7624714859584669747L)
                                        {
                                            sceneInfo.IsRoundCyalume = true;
                                            sceneInfo.HasCyalumeController = true;
                                        }
                                        else if (pid == -1071259935860038828L || pid == -75560858876982913L)
                                        {
                                            sceneInfo.HasCyalumeController = true;
                                        }
                                    }
                                }

                                foreach (var ptr in GetObjectArray(d, "_animationObjects"))
                                {
                                    int fid = GetInt(ptr, "m_FileID");
                                    long pid = GetLong(ptr, "m_PathID");
                                    animObjPids.Add(fid == 0 ? pid : 0);
                                }

                                var movieMaterials = GetObjectArray(d, "_movieMaterialInfos");
                                for (int i = 0; i < movieMaterials.Count; i++)
                                {
                                    var mi = movieMaterials[i];
                                    if (mi.TryGetValue("_movieMaterial", out object mpObj) && mpObj is Dictionary<string, object> mpDict)
                                    {
                                        int fid = GetInt(mpDict, "m_FileID");
                                        long pid = GetLong(mpDict, "m_PathID");
                                        int mType = GetInt(mi, "_movieType", -1);
                                        if (fid == 0 && pid != 0 && mType >= 0)
                                            movieMatRaw.Add((pid, mType, i));
                                    }
                                }
                            }
                        }
                        else if (tree != null && HasField(tree, "_type") && HasField(tree, "_targetCamera"))
                        {
                            var d = ReadDynamicObject(bytes, obj.Offset, obj.Offset + obj.Size, tree);
                            if (d != null && d.TryGetValue("m_GameObject", out object goObj) && goObj is Dictionary<string, object> goDict)
                            {
                                int fid = GetInt(goDict, "m_FileID");
                                long pid = GetLong(goDict, "m_PathID");
                                int bType = GetInt(d, "_type", 0);
                                if (fid == 0 && pid != 0)
                                    billboardRaw.Add((pid, bType));
                            }
                        }
                    }
                }

                if (stageObjPids.Count > 0)
                {
                    sceneInfo.StageObjectNames ??= new List<string>();
                    foreach (long pid in stageObjPids)
                    {
                        if (!goNames.TryGetValue(pid, out string gName)) continue;
                        string low = gName.ToLowerInvariant();
                        if (low.Contains("cyalume"))
                        {
                            sceneInfo.HasCyalumeController = true;
                            if (low.Contains("_r_") || low.EndsWith("_r", StringComparison.Ordinal))
                                sceneInfo.IsRoundCyalume = true;
                            continue;
                        }
                        if (!sceneInfo.StageObjectNames.Contains(gName))
                            sceneInfo.StageObjectNames.Add(gName);
                    }
                }

                if (animObjPids.Count > 0)
                {
                    sceneInfo.AnimationObjectNames ??= new List<string>();
                    foreach (long pid in animObjPids)
                    {
                        // AnimeObjA/B/... refer to array ordinals, including unresolved entries.
                        sceneInfo.AnimationObjectNames.Add(goNames.TryGetValue(pid, out string gName) ? gName : null);
                    }
                }

                if (billboardRaw.Count > 0)
                {
                    sceneInfo.Billboards ??= new List<BillboardEntry>();
                    foreach (var bb in billboardRaw)
                    {
                        if (goNames.TryGetValue(bb.goPid, out string gName) && !string.IsNullOrEmpty(gName))
                            sceneInfo.Billboards.Add(new BillboardEntry { ObjectName = gName, BillboardType = bb.type });
                    }
                }

                foreach (var obj in sf.Objects)
                {
                    if (sf.ClassIdOf(obj.TypeId) != 21) continue;
                    var tree = sf.TypeTreeOf(obj.TypeId);
                    if (tree == null) continue;
                    var d = ReadDynamicObject(bytes, obj.Offset, obj.Offset + obj.Size, tree);
                    if (d == null) continue;

                    string matName = GetString(d, "m_Name");
                    if (string.IsNullOrEmpty(matName)) continue;

                    var info = new StageMatInfo
                    {
                        Name = matName,
                        ShaderKeywords = ReadShaderKeywords(d),
                        RenderQueue = GetInt(d, "m_CustomRenderQueue", -1),
                        MainTexScale = Vector2.one,
                        MainTexOffset = Vector2.zero,
                        FilterTexScale = Vector2.one,
                        FilterTexOffset = Vector2.zero,
                        SubTexScale = Vector2.one,
                        SubTexOffset = Vector2.zero,
                        NoiseTexScale = Vector2.one,
                        NoiseTexOffset = Vector2.zero,
                        CtrlTexScale = Vector2.one,
                        CtrlTexOffset = Vector2.zero,
                        TileRScale = Vector2.one,
                        TileROffset = Vector2.zero,
                        TileGScale = Vector2.one,
                        TileGOffset = Vector2.zero,
                        TileBScale = Vector2.one,
                        TileBOffset = Vector2.zero,
                        Tint = Color.white,
                        MulColor0 = Color.white,
                        MulColor1 = Color.white,
                        BaseColor = Color.white,
                        BrightColor = Color.white,
                        PropsColor = Color.white,
                        UnderSeaColor = new Color(0.08f, 0.34f, 0.56f, 1f),
                        ReflColor = new Color(0.58f, 0.82f, 0.98f, 1f),
                        SpecColor = Color.white,
                        RimColor = Color.white,
                        RimColorMulti = Color.white,
                        UvAdjust = new Vector4(1f, 1f, 0f, 0f),
                        WaveSpeed = new Vector4(1.2f, 0.8f, -0.9f, -1.1f),
                        ColorPower = 1f,
                        ColorPowerMultiply = 1f,
                        MonitorColorPower = 1f,
                        Cutoff = -1f,
                        SpecPower = 32f,
                        SpecRate = 1f,
                        RimPower = 3f,
                        RimRate = 1f,
                        RimNormalAdjust = 0f,
                        RimShadow = 0f,
                        RimSpecRate = 0f,
                        EnvRate = 0.5f,
                        EnvBias = 1.5f,
                        DiscoBias = 1f,
                        WaveScale = 0.06f,
                        ReflectionBias = 0.35f,
                        OutlineZOffset = 0.0015f,
                        OutlineParam = new Vector4(0.7f, 0.65f, 0f, 0f),
                        BlendSrc = 1f,
                        BlendDst = 0f,
                        StdSrcBlend = 1f,
                        StdDstBlend = 0f,
                        StdZWrite = 1f,
                        FlakeIntensity = 1f,
                        FlakePower = 2f,
                        FlakeColor = Color.white,
                        LumBaseColor = Color.black,
                        LumChGColor = Color.white,
                        LumRange = 0.5f,
                        LumScrSpd = 1f,
                    };

                    if (d.TryGetValue("m_Shader", out object shObj) && shObj is Dictionary<string, object> shDict)
                    {
                        long shPid = GetLong(shDict, "m_PathID");
                        if (shaderNames.TryGetValue(shPid, out string shName))
                            info.ShaderName = shName;
                    }

                    if (d.TryGetValue("m_SavedProperties", out object spObj) && spObj is Dictionary<string, object> sp)
                    {
                        if (sp.TryGetValue("m_TexEnvs", out object teObj) && teObj is List<object> texList)
                        {
                            foreach (var entry in texList)
                            {
                                if (!(entry is Dictionary<string, object> pair)) continue;
                                string prop = GetString(pair, "first");
                                if (!(pair.TryGetValue("second", out object sec) && sec is Dictionary<string, object> env))
                                    continue;

                                Vector2 scale = GetVec2(env, "m_Scale", Vector2.one);
                                Vector2 offset = GetVec2(env, "m_Offset", Vector2.zero);
                                switch (prop)
                                {
                                    case "_MainTex":
                                    case "_BaseMap":
                                    case "_diffuseTex":
                                    case "_Diffuse":
                                    case "_SurfTex":
                                        info.MainTexScale = scale;
                                        info.MainTexOffset = offset;
                                        break;
                                    case "_FilterTex":
                                        info.FilterTexScale = scale;
                                        info.FilterTexOffset = offset;
                                        break;
                                    case "_SubTexture":
                                    case "_SubTex":
                                        info.SubTexScale = scale;
                                        info.SubTexOffset = offset;
                                        break;
                                    case "_NoiseTex":
                                        info.NoiseTexScale = scale;
                                        info.NoiseTexOffset = offset;
                                        break;
                                    case "_CtrlTex":
                                    case "_SplatMap":
                                        info.CtrlTexScale = scale;
                                        info.CtrlTexOffset = offset;
                                        break;
                                    case "_TileTexR":
                                    case "_ChannelR":
                                        info.TileRScale = scale;
                                        info.TileROffset = offset;
                                        break;
                                    case "_TileTexG":
                                    case "_ChannelG":
                                        info.TileGScale = scale;
                                        info.TileGOffset = offset;
                                        break;
                                    case "_TileTexB":
                                    case "_ChannelB":
                                        info.TileBScale = scale;
                                        info.TileBOffset = offset;
                                        break;
                                }

                                if (env.TryGetValue("m_Texture", out object tPtr) && tPtr is Dictionary<string, object> ptrDict)
                                {
                                    long pid = GetLong(ptrDict, "m_PathID");
                                    if (pid != 0 && texNames.TryGetValue(pid, out string tName))
                                    {
                                        switch (prop)
                                        {
                                            case "_MainTex":
                                            case "_BaseMap":
                                            case "_diffuseTex":
                                            case "_Diffuse":
                                            case "_SurfTex":
                                                if (string.IsNullOrEmpty(info.MainTexName) || prop == "_MainTex")
                                                    info.MainTexName = tName;
                                                break;
                                            case "_MainTexAlpha":
                                            case "_AlphaTex":
                                            case "_alphaTex":
                                            case "_Alpha":
                                            case "_MaskTex":
                                                if (string.IsNullOrEmpty(info.AlphaTexName) || prop == "_MainTexAlpha")
                                                    info.AlphaTexName = tName;
                                                break;
                                            case "_ControlMap":
                                                info.ControlMapName = tName;
                                                break;
                                            case "_SpecTex":
                                                info.SpecTexName = tName;
                                                break;
                                            case "_OutlineTex":
                                                info.OutlineTexName = tName;
                                                break;
                                            case "_FilterTex":
                                                info.FilterTexName = tName;
                                                break;
                                            case "_SubTexture":
                                            case "_SubTex":
                                                info.SubTexName = tName;
                                                break;
                                            case "_DiscoTex":
                                                info.DiscoTexName = tName;
                                                break;
                                            case "_NoiseTex":
                                                info.NoiseTexName = tName;
                                                break;
                                            case "_BumpMap":
                                                info.BumpMapName = tName;
                                                break;
                                            case "_ColorMapSea":
                                            case "_ColorMap":
                                                info.ColorMapSeaName = tName;
                                                break;
                                            case "_CtrlTex":
                                            case "_SplatMap":
                                                info.CtrlTexName = tName;
                                                break;
                                            case "_TileTexR":
                                            case "_ChannelR":
                                                info.TileRName = tName;
                                                break;
                                            case "_TileTexG":
                                            case "_ChannelG":
                                                info.TileGName = tName;
                                                break;
                                            case "_TileTexB":
                                            case "_ChannelB":
                                                info.TileBName = tName;
                                                break;
                                        }
                                    }
                                }
                            }
                        }

                        if (sp.TryGetValue("m_Floats", out object flObj) && flObj is List<object> flList)
                        {
                            foreach (var entry in flList)
                            {
                                if (!(entry is Dictionary<string, object> pair)) continue;
                                string prop = GetString(pair, "first");
                                float val = GetFloat(pair, "second", 0f);
                                switch (prop)
                                {
                                    case "_ColorPower":
                                        info.ColorPower = val;
                                        info.HasColorPower = true;
                                        break;
                                    case "_MonitorColorPower":
                                        info.MonitorColorPower = val;
                                        info.HasMonitorColorPower = true;
                                        break;
                                    case "_Cutoff":
                                    case "_AlphaCutoff":
                                        info.Cutoff = val;
                                        break;
                                    case "_bSpecular":
                                        info.DisableSpecular = val;
                                        break;
                                    case "_SpecPower":
                                        info.SpecPower = val;
                                        break;
                                    case "_SpecRate":
                                        info.SpecRate = val;
                                        break;
                                    case "_RimPower":
                                        info.RimPower = val;
                                        break;
                                    case "_RimRate":
                                        info.RimRate = val;
                                        break;
                                    case "_RimNormalAdjust":
                                        info.RimNormalAdjust = val;
                                        break;
                                    case "_RimShadow":
                                        info.RimShadow = val;
                                        break;
                                    case "_RimSpecRate":
                                        info.RimSpecRate = val;
                                        break;
                                    case "_EnvRate":
                                        info.EnvRate = val;
                                        break;
                                    case "_EnvBias":
                                        info.EnvBias = val;
                                        break;
                                    case "_outlineZOffset":
                                        info.OutlineZOffset = val;
                                        break;
                                    case "_blendModeSrc":
                                        info.BlendSrc = val;
                                        info.HasBlendMode = true;
                                        break;
                                    case "_blendModeDst":
                                        info.BlendDst = val;
                                        info.HasBlendMode = true;
                                        break;
                                    case "_ColorPowerMultiply":
                                        info.ColorPowerMultiply = val;
                                        break;
                                    case "_NoiseSpeedU":
                                        info.NoiseSpeed.x = val;
                                        break;
                                    case "_NoiseSpeedV":
                                        info.NoiseSpeed.y = val;
                                        break;
                                    case "_Bias":
                                        info.DiscoBias = val;
                                        break;
                                    case "_CubemapBlendAlpha":
                                        info.CubemapBlendAlpha = val;
                                        info.HasCubemapBlend = true;
                                        break;
                                    case "_UseUV2":
                                        info.UseUv2 = val;
                                        break;
                                    case "_WaveScale":
                                        info.WaveScale = val;
                                        break;
                                    case "_ReflectionBias":
                                        info.ReflectionBias = val;
                                        break;
                                    case "_bRich":
                                    case "_isRich":
                                        info.CharaIsRich = val;
                                        info.HasCharaIsRich = true;
                                        break;
                                    case "_Mode":
                                        info.StdMode = val;
                                        break;
                                    case "_SrcBlend":
                                        info.StdSrcBlend = val;
                                        break;
                                    case "_DstBlend":
                                        info.StdDstBlend = val;
                                        break;
                                    case "_ZWrite":
                                        info.StdZWrite = val;
                                        break;
                                    case "_flakeDecrease":
                                        info.FlakeDecrease = val;
                                        info.HasFlake = true;
                                        break;
                                    case "_flakeIntensity":
                                        info.FlakeIntensity = val;
                                        info.HasFlake = true;
                                        break;
                                    case "_flakePower":
                                        info.FlakePower = val;
                                        info.HasFlake = true;
                                        break;
                                    case "_bLuminous":
                                        info.LuminousEnabled = val;
                                        break;
                                    case "_lumRange":
                                        info.LumRange = val;
                                        info.HasLuminous = true;
                                        break;
                                    case "_lumHighLight":
                                        info.LumHighLight = val;
                                        info.HasLuminous = true;
                                        break;
                                    case "_lumScroll":
                                        info.LumScrollAxis = val;
                                        break;
                                    case "_lumScrRev":
                                        info.LumScrRev = val;
                                        break;
                                    case "_lumScrSpd":
                                        info.LumScrSpd = val;
                                        break;
                                    case "_lumScrPos":
                                        info.LumScrPos = val;
                                        break;
                                    case "_lumCurveCtrlPtCnt":
                                        info.LumCurveCtrlPtCnt = Mathf.RoundToInt(val);
                                        break;
                                }
                            }
                        }

                        bool hasExplicitColor = false;
                        if (sp.TryGetValue("m_Colors", out object colObj) && colObj is List<object> colList)
                        {
                            foreach (var entry in colList)
                            {
                                if (!(entry is Dictionary<string, object> pair)) continue;
                                string prop = GetString(pair, "first");
                                if (!(pair.TryGetValue("second", out object sec) && sec is Dictionary<string, object> cd))
                                    continue;

                                Color c = ReadColorDict(cd);
                                switch (prop)
                                {
                                    case "_Color":
                                        info.Tint = c;
                                        hasExplicitColor = true;
                                        break;
                                    case "_MulColor0":
                                        info.MulColor0 = c;
                                        info.HasMulColor0 = true;
                                        if (!hasExplicitColor) info.Tint = c;
                                        break;
                                    case "_MulColor1":
                                        info.MulColor1 = c;
                                        info.HasMulColor1 = true;
                                        break;
                                    case "_SpecColor":
                                        info.SpecColor = c;
                                        break;
                                    case "_RimColor":
                                        info.RimColor = c;
                                        break;
                                    case "_RimColorMulti":
                                        info.RimColorMulti = c;
                                        break;
                                    case "_flakeColor":
                                        info.FlakeColor = c;
                                        info.HasFlake = true;
                                        break;
                                    case "_lumBaseColor":
                                        info.LumBaseColor = c;
                                        info.HasLuminous = true;
                                        break;
                                    case "_lumChGColor":
                                        info.LumChGColor = c;
                                        info.HasLuminous = true;
                                        break;
                                    case "_lumCurveCtrlPt1":
                                        info.LumCurvePt1 = new Vector4(c.r, c.g, c.b, c.a);
                                        break;
                                    case "_lumCurveCtrlPt2":
                                        info.LumCurvePt2 = new Vector4(c.r, c.g, c.b, c.a);
                                        break;
                                    case "_lumCurveCtrlPt3":
                                        info.LumCurvePt3 = new Vector4(c.r, c.g, c.b, c.a);
                                        break;
                                    case "_lumCurveCtrlPt4":
                                        info.LumCurvePt4 = new Vector4(c.r, c.g, c.b, c.a);
                                        break;
                                    case "_UVAdjust":
                                        info.UvAdjust = new Vector4(c.r, c.g, c.b, c.a);
                                        break;
                                    case "_diffuseScroll":
                                        info.DiffuseScroll = new Vector4(c.r, c.g, c.b, c.a);
                                        break;
                                    case "_alphaScroll":
                                        info.AlphaScroll = new Vector4(c.r, c.g, c.b, c.a);
                                        break;
                                    case "_outlineParam":
                                        info.OutlineParam = new Vector4(c.r, c.g, c.b, c.a);
                                        break;
                                    case "_BaseColor":
                                        info.BaseColor = c;
                                        info.HasBaseColor = true;
                                        break;
                                    case "_BrightColor":
                                        info.BrightColor = c;
                                        info.HasBrightColor = true;
                                        break;
                                    case "_PropsColor":
                                        info.PropsColor = c;
                                        info.HasPropsColor = true;
                                        break;
                                    case "_UnderSeaColor":
                                        info.UnderSeaColor = c;
                                        info.HasUnderSeaColor = true;
                                        break;
                                    case "_ReflColor":
                                        info.ReflColor = c;
                                        info.HasReflColor = true;
                                        break;
                                    case "WaveSpeed":
                                        info.WaveSpeed = new Vector4(c.r, c.g, c.b, c.a);
                                        break;
                                    case "scrollSpeed":
                                    case "_scroll":
                                        if (info.CharaScroll.sqrMagnitude < 1e-6f || prop == "scrollSpeed")
                                            info.CharaScroll = new Vector4(c.r, c.g, c.b, c.a);
                                        break;
                                }
                            }
                        }
                    }

                    map[matName] = info;
                    matNamesByPid[obj.PathId] = matName;
                }

                if (movieMatRaw.Count > 0)
                {
                    sceneInfo.MovieMaterialTypes ??= new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    sceneInfo.MovieMaterialIndices ??= new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    foreach (var mm in movieMatRaw)
                    {
                        if (matNamesByPid.TryGetValue(mm.matPid, out string mName) && !string.IsNullOrEmpty(mName)
                            && !sceneInfo.MovieMaterialTypes.ContainsKey(mName))
                        {
                            sceneInfo.MovieMaterialTypes[mName] = mm.movieType;
                            sceneInfo.MovieMaterialIndices[mName] = mm.index;
                        }
                    }
                }
            }
            return map;
        }

        public static AccPlacement ReadAccParam(byte[] plainUnityFs, int charaId)
        {
            var res = new AccPlacement { ScaleMain = Vector3.one, ScaleSub = Vector3.one };
            if (plainUnityFs == null) return res;
            var archive = BundleArchive.TryRead(plainUnityFs);
            if (archive == null) return res;

            foreach (var node in archive.Nodes)
            {
                if (node.Path.EndsWith(".resS", StringComparison.OrdinalIgnoreCase) ||
                    node.Path.EndsWith(".resource", StringComparison.OrdinalIgnoreCase))
                    continue;

                var bytes = new byte[node.Size];
                Buffer.BlockCopy(archive.Data, node.Offset, bytes, 0, node.Size);
                var sf = SerializedFile.TryRead(bytes);
                if (sf == null) continue;

                foreach (var obj in sf.Objects)
                {
                    if (sf.ClassIdOf(obj.TypeId) != 114) continue;
                    var tree = sf.TypeTreeOf(obj.TypeId);
                    if (tree == null || !HasField(tree, "_attachmentNode")) continue;

                    var d = ReadDynamicObject(bytes, obj.Offset, obj.Offset + obj.Size, tree);
                    if (d == null) continue;

                    res.Found = true;
                    res.DefaultNode = GetString(d, "_attachmentNode");
                    if (charaId > 0)
                    {
                        foreach (var elem in GetObjectArray(d, "_arrInfo"))
                        {
                            if (GetInt(elem, "charaId", -1) != charaId) continue;
                            res.HasCharaOverride = true;
                            res.AttachMain = GetString(elem, "attachMain");
                            res.OffsetMain = GetVec3(elem, "offsetMain");
                            res.RotateMain = GetVec3(elem, "rotateMain");
                            Vector3 sm = GetVec3(elem, "scaleMain");
                            res.ScaleMain = sm.sqrMagnitude > 1e-5f ? sm : Vector3.one;

                            res.IdxSub = GetInt(elem, "idxSub", 0);
                            res.AttachSub = GetString(elem, "attachSub");
                            res.OffsetSub = GetVec3(elem, "offsetSub");
                            res.RotateSub = GetVec3(elem, "rotateSub");
                            Vector3 ss = GetVec3(elem, "scaleSub");
                            res.ScaleSub = ss.sqrMagnitude > 1e-5f ? ss : Vector3.one;
                            break;
                        }
                    }
                    return res;
                }
            }
            return res;
        }

        static string ReadShaderKeywords(Dictionary<string, object> matDict)
        {
            if (matDict == null) return "";
            if (matDict.TryGetValue("m_ShaderKeywords", out object kwObj))
            {
                if (kwObj is string s) return s;
                if (kwObj is List<object> list)
                    return string.Join(" ", list);
            }
            if (matDict.TryGetValue("m_ValidKeywords", out object vkObj) && vkObj is List<object> vlist)
                return string.Join(" ", vlist);
            return "";
        }

        static bool HasField(SerializedFile.TypeNode[] tree, string name)
        {
            for (int i = 0; i < tree.Length; i++)
                if (tree[i].Name == name) return true;
            return false;
        }

        static bool IsDisabledKey(Dictionary<string, object> d) => (GetInt(d, "attribute", 0) & 1) != 0;

        static ShakeCoefficient ReadShakeCoeff(Dictionary<string, object> d, string field)
        {
            if (d == null || !d.TryGetValue(field, out object obj) || !(obj is Dictionary<string, object> cd))
                return default;
            CurvePoint[] curve = null;
            if (cd.TryGetValue("magnitudeCurve", out object co) && co is Dictionary<string, object> cdict &&
                cdict.TryGetValue("m_Curve", out object mo) && mo is List<object> raw && raw.Count > 0)
            {
                var pts = new CurvePoint[raw.Count];
                int n = 0;
                foreach (var item in raw)
                {
                    if (!(item is Dictionary<string, object> pd)) continue;
                    pts[n++] = new CurvePoint
                    {
                        Time = GetFloat(pd, "time"),
                        Value = GetFloat(pd, "value"),
                        InSlope = GetFloat(pd, "inSlope"),
                        OutSlope = GetFloat(pd, "outSlope"),
                    };
                }
                if (n != pts.Length) Array.Resize(ref pts, n);
                curve = pts;
            }
            return new ShakeCoefficient
            {
                Frequency = GetVec3(cd, "frequency"),
                Magnitude = GetVec3(cd, "magnitude"),
                Phase = GetVec3(cd, "phase"),
                Rotation = GetVec3(cd, "rotation"),
                UseMagnitudeCurve = GetInt(cd, "useMagnitudeCurve", 0) != 0,
                MagnitudeCurve = curve,
            };
        }

        void ReadMotionTracks(Dictionary<string, object> root, Dictionary<string, object> settings,
            string group, string mapping, List<MotionKey>[] output)
        {
            var tracks = GetObjectArray(root, group);
            var indices = mapping != null && settings != null && settings.TryGetValue(mapping, out var ids) ? ids as List<object> : null;
            for (int slot = 0; slot < output.Length; slot++)
            {
                int index = mapping == null ? tracks.FindIndex(x => GetInt(x, "charaPosition", -1) == slot)
                    : indices != null && slot < indices.Count && indices[slot] is int id ? id : slot;
                if (index < 0 || index >= tracks.Count) continue;
                var keys = output[slot] = new List<MotionKey>();
                foreach (var k in GetThisList(tracks[index], "keys"))
                {
                    if (IsDisabledKey(k)) continue;
                    int blend = GetInt(k, "blendType");
                    // ponytail: TargetParts needs per-limb clips; never apply it to the whole body.
                    string name = blend == 3 ? "" : GetString(k, "motionName");
                    if (name.Length > 0 && k.TryGetValue("clip", out var ptr) && ptr is Dictionary<string, object> clip &&
                        GetInt(clip, "m_FileID", -1) == 0 && GetLong(clip, "m_PathID") != 0)
                        EmbeddedMotions.Add(name);
                    keys.Add(new MotionKey
                    {
                        Name = name.ToLowerInvariant(), Start = GetInt(k, "frame") / TargetFps,
                        Head = GetFloat(k, "motionHeadTime"), Length = GetFloat(k, "playLength"),
                        Speed = GetFloat(k, "playSpeed", 1f), Loop = GetInt(k, "loop") != 0,
                        Weight = GetFloat(k, "blendRate", 1f), Interpolate = GetInt(k, "interpolate") != 0,
                        HeightTarget = blend == 1 ? GetInt(k, "targetPosition") : -1,
                        RootEffector = blend == 2 ? GetInt(k, "positionOffset", -1) : -1,
                    });
                }
            }
        }

        static void ReadGaze(Dictionary<string, object> root, string field, List<GazeKey> dest)
        {
            foreach (var k in GetThisList(root, field))
            {
                if (IsDisabledKey(k)) continue;
                int attr = GetInt(k, "attribute");
                dest.Add(new GazeKey
                {
                    Frame = GetInt(k, "frame"), Target = (attr & 262144) != 0 ? -1 : GetInt(k, "target"),
                    Position = GetVec3(k, "position"), Speed = GetFloat(k, "speed", 1f),
                    Pitch = (attr & 65536) != 0 ? GetFloat(k, "upOffset") : (attr & 131072) != 0 ? -GetFloat(k, "downOffset") : 0f,
                });
            }
        }

        public Vector3 EvaluateGaze(int slot, float time, IReadOnlyList<Transform> dancers, Vector3 camera,
            Transform head, Vector3 origin, Vector3 eyeRightLocal, Vector3 eyeUpLocal, Vector3 eyeFwdLocal)
        {
            var keys = Alternate(time, 4)?.SlotGazeKeys[slot];
            if (keys == null || keys.Count == 0) keys = SlotGazeKeys[slot];
            float frame = time * TargetFps;
            if (keys.Count == 0 || frame < keys[0].Frame) return Vector3.zero;
            int j = frame >= keys[^1].Frame ? keys.Count - 1 : FindSegment(keys, frame, k => k.Frame);
            Vector3 Aim(GazeKey key)
            {
                if (key.Target < 0) return Vector3.zero;
                var point = head.TransformPoint(origin);
                Vector3 direction;
                if (key.Target == 0) direction = Vector3.forward;
                else if (key.Target == 1) direction = camera - point;
                else if (key.Target == 2 || key.Target == 3) direction = new Vector3(key.Target == 2 ? 1f : -1f, 0f, 1f);
                else if (key.Target == 4) direction = head.TransformDirection(eyeFwdLocal);
                else if (key.Target == 51) direction = key.Position - point;
                else
                {
                    int index = (key.Target - 5) / 3, part = (key.Target - 5) % 3;
                    if (index >= dancers.Count || !dancers[index]) return Vector3.zero;
                    direction = PartWorldPos(dancers[index], part == 0 ? 0 : part + 1, null) - point;
                }
                if (direction.sqrMagnitude < 1e-8f) return Vector3.zero;
                var local = head.InverseTransformDirection(direction.normalized);
                float fwd = Vector3.Dot(local, eyeFwdLocal);
                if (fwd <= 0.05f) return Vector3.zero;
                float weight = Mathf.Clamp01((fwd - 0.05f) / 0.35f);
                float gx = Vector3.Dot(local, eyeRightLocal);
                float gy = Vector3.Dot(local, eyeUpLocal) + Mathf.Sin(key.Pitch * Mathf.Deg2Rad);
                // Keep iris travel strictly inside the head's eye tangent plane (never pushing into/out of the skull).
                Vector2 plane = Vector2.ClampMagnitude(new Vector2(gx, gy) * 0.010f, 0.0035f) * weight;
                return eyeRightLocal * plane.x + eyeUpLocal * plane.y;
            }
            var active = keys[j];
            float u = Mathf.Clamp01((frame - active.Frame) * active.Speed);
            return j == 0 || u >= 1f ? Aim(active) : Vector3.Lerp(Aim(keys[j - 1]), Aim(active), u);
        }

        static void ReadFacialSet(Dictionary<string, object> fSet,
                                  List<FacialEyeKey> eyeOut, List<FacialMouthKey> mouthOut, List<FacialFaceKey> faceOut)
        {
            if (fSet == null) return;
            foreach (var kd in GetThisList(fSet, "eyeKeys"))
            {
                if (IsDisabledKey(kd)) continue;
                int attr = GetInt(kd, "attribute", 0);
                eyeOut.Add(new FacialEyeKey
                {
                    Frame = GetInt(kd, "frame"),
                    EyeL = GetInt(kd, "eyeLFlag", 0),
                    EyeR = GetInt(kd, "eyeRFlag", 0),
                    IsNop = (attr & 65536) != 0,
                    IsBlink = (attr & 131072) != 0,
                    Speed = GetInt(kd, "eyeSpeed", 1),
                });
            }
            foreach (var kd in GetThisList(fSet, "mouthKeys"))
            {
                if (IsDisabledKey(kd)) continue;
                int attr = GetInt(kd, "attribute", 0);
                mouthOut.Add(new FacialMouthKey
                {
                    Frame = GetInt(kd, "frame"),
                    Mouth = GetInt(kd, "mouthFlag", 0),
                    MouthSize = GetInt(kd, "mouthSizeFlag", 1),
                    Speed = GetInt(kd, "mouthSpeed", 0),
                    IsNop = (attr & 65536) != 0,
                });
            }
            foreach (var kd in GetThisList(fSet, "faceKeys"))
            {
                if (IsDisabledKey(kd)) continue;
                int attr = GetInt(kd, "attribute", 0);
                faceOut.Add(new FacialFaceKey
                {
                    Frame = GetInt(kd, "frame"),
                    FaceFlag = GetInt(kd, "faceFlag", 0),
                    FaceSlotIdx = GetInt(kd, "faceSlotIdx", 0),
                    IsEyeNop = (attr & 131072) != 0,
                    CheekControl = GetInt(kd, "_cheekControl", 0),
                });
            }
        }

        void ReadMultiCameras(Dictionary<string, object> root, Dictionary<string, object> director)
        {
            if (!director.TryGetValue("multiCameraSettings", out var info) || info is not Dictionary<string, object> cameras ||
                !director.TryGetValue("multiCameraMaskSettings", out var data) || data is not Dictionary<string, object> masks) return;
            var names = GetObjectArray(masks, "maskData");
            if (names.Count == 0) return;
            var positions = GetObjectArray(root, "multiCameraPositionKeys");
            var targets = GetObjectArray(root, "multiCameraLookAtKeys");
            int count = Math.Min(GetInt(cameras, "cameraNum"), Math.Min(positions.Count, targets.Count));
            for (int i = 0; i < count; i++)
            {
                var pos = GetThisList(positions[i], "keys");
                if (!pos.Exists(k => !IsDisabledKey(k) && GetInt(k, "enableMultiCamera") != 0)) continue;
                var camera = new CuttTimeline();
                ReadCameraPose(pos, GetThisList(targets[i], "keys"), camera, names);
                if (camera.HasCamera) MultiCameras.Add(camera);
            }
        }

        static void ReadCameraPose(List<Dictionary<string, object>> positions, List<Dictionary<string, object>> targets,
            CuttTimeline tl, List<Dictionary<string, object>> masks = null)
        {
            foreach (var d in positions)
            {
                if (IsDisabledKey(d)) continue;
                tl.PosKeys.Add(new PosKey
                {
                    Frame = GetInt(d, "frame"),
                    Attribute = GetInt(d, "attribute", 0),
                    InterpolateType = GetInt(d, "interpolateType"),
                    Curve = GetCurve(d),
                    EasingType = GetInt(d, "easingType"),
                    SetType = GetInt(d, "setType"),
                    Disabled = GetInt(d, masks == null ? "isEnable" : "enableMultiCamera", 1) == 0,
                    PosDirect = GetVec3(d, "posDirect"),
                    TransformName = GetString(d, "posTransformName"),
                    Offset = GetVec3(d, "offset"),
                    BezierPoints = GetVec3Array(d, "bezierPoints"),
                    CharaFlag = GetInt(d, "charaRelativeBase", 1),
                    CharaParts = GetInt(d, "charaRelativeParts"),
                    TraceSpeed = GetFloat(d, "traceSpeed", 0.1f),
                    NearClip = GetFloat(d, "nearClip", 0.03f),
                    FarClip = GetFloat(d, "farClip", 250f),
                    NewBezierCalcMethod = GetInt(d, "newBezierCalcMethod", 0) != 0,
                });
                if (masks == null) continue;
                var pos = tl.PosKeys[^1];
                tl.FovKeys.Add(new FovKey { Frame = pos.Frame, Fov = GetFloat(d, "fov", 24f),
                    InterpolateType = pos.InterpolateType, EasingType = pos.EasingType, Curve = pos.Curve });
                int index = GetInt(d, "maskIndex", -1);
                tl.CameraMasks.Add(new CameraMask
                {
                    Name = index >= 0 && index < masks.Count ? GetString(masks[index], "objectName").ToLowerInvariant() : null,
                    Position = GetVec3(d, "maskPosition"), Rotation = Quaternion.Euler(GetVec3(d, "maskAngle")),
                    Scale = d.ContainsKey("maskScale") ? GetVec3(d, "maskScale") : Vector3.one,
                    ScaleProjection = GetInt(d, "enableProjectionScale") != 0,
                    Projection = d.ContainsKey("projectionScale") ? GetVec3(d, "projectionScale") : Vector3.one,
                });
            }

            foreach (var d in targets)
            {
                if (IsDisabledKey(d)) continue;
                tl.LookAtKeys.Add(new LookAtKey
                {
                    Frame = GetInt(d, "frame"),
                    Attribute = GetInt(d, "attribute", 0),
                    InterpolateType = GetInt(d, "interpolateType"),
                    Curve = GetCurve(d),
                    EasingType = GetInt(d, "easingType"),
                    LookAtType = GetInt(d, "lookAtType"),
                    CharaFlag = GetInt(d, "lookAtCharaPos", 1),
                    CharaParts = GetInt(d, "lookAtCharaParts"),
                    TransformName = GetString(d, "lookAtTransformName"),
                    Rotation = GetVec3(d, "rotation"),
                    EyeLength = GetFloat(d, "eyeLength", 10f),
                    Offset = GetVec3(d, "offset"),
                    BezierPoints = GetVec3Array(d, "bezierPoints"),
                    TraceSpeed = GetFloat(d, "traceSpeed", 0.1f),
                    NewBezierCalcMethod = GetInt(d, "newBezierCalcMethod", 0) != 0,
                });
                if (masks == null) continue;
                var look = tl.LookAtKeys[^1];
                tl.RollKeys.Add(new RollKey { Frame = look.Frame, Degree = GetFloat(d, "roll"),
                    InterpolateType = look.InterpolateType, EasingType = look.EasingType, Curve = look.Curve });
            }
        }

        static void ReadCamera(Dictionary<string, object> root, string prefix, CuttTimeline tl)
        {
            ReadCameraPose(GetThisList(root, prefix + "PosKeys"), GetThisList(root, prefix + "LookAtKeys"), tl);
            foreach (var d in GetThisList(root, prefix + "FovKeys"))
            {
                if (IsDisabledKey(d)) continue;
                tl.FovKeys.Add(new FovKey
                {
                    Frame = GetInt(d, "frame"),
                    InterpolateType = GetInt(d, "interpolateType"),
                    Curve = GetCurve(d),
                    EasingType = GetInt(d, "easingType"),
                    Fov = GetFloat(d, "fov", 24f),
                });
            }

            foreach (var d in GetThisList(root, prefix + "RollKeys"))
            {
                if (IsDisabledKey(d)) continue;
                tl.RollKeys.Add(new RollKey
                {
                    Frame = GetInt(d, "frame"),
                    InterpolateType = GetInt(d, "interpolateType"),
                    Curve = GetCurve(d),
                    EasingType = GetInt(d, "easingType"),
                    Degree = GetFloat(d, "degree", 0f),
                });
            }
        }

        static CuttTimeline BuildTimelineFromDict(Dictionary<string, object> root)
        {
            var tl = new CuttTimeline();

            ReadCamera(root, "camera", tl);
            foreach (var d in GetThisList(root, "crossFadeCameraAlphaKeys"))
            {
                if (IsDisabledKey(d)) continue;
                tl._crossAlpha.Add(new Color1Key
                {
                    Frame = GetInt(d, "frame"), Power = GetFloat(d, "alpha"),
                    Curve = GetCurve(d), InterpolateType = GetInt(d, "interpolateType"), EasingType = GetInt(d, "easingType"),
                });
            }
            if (tl._crossAlpha.Exists(k => k.Power > 0f))
            {
                var camera = new CuttTimeline();
                ReadCamera(root, "crossFadeCamera", camera);
                if (camera.HasCamera) tl._crossCamera = camera;
            }

            foreach (var d in GetThisList(root, "cameraLayerKeys"))
            {
                if (IsDisabledKey(d)) continue;
                tl.CameraLayerKeys.Add(new CameraLayerKey
                {
                    Frame = GetInt(d, "frame"),
                    InterpolateType = GetInt(d, "interpolateType"),
                    Curve = GetCurve(d),
                    EasingType = GetInt(d, "easingType"),
                    LayerOffset = GetVec3(d, "layerOffset"),
                    ExtraCamera = GetInt(d, "extraCamera", 0) != 0,
                    ExtraCameraLayerOffset = GetVec3(d, "extraCameraLayerOffset"),
                });
                if (tl._crossCamera != null)
                {
                    var extra = tl.CameraLayerKeys[^1];
                    extra.LayerOffset = extra.ExtraCamera ? extra.ExtraCameraLayerOffset : Vector3.zero;
                    tl._crossCamera.CameraLayerKeys.Add(extra);
                }
            }

            foreach (var d in GetThisList(root, "cameraShakeKeys"))
            {
                if (IsDisabledKey(d)) continue;
                tl.CameraShakeKeys.Add(new CameraShakeKey
                {
                    Frame = GetInt(d, "frame"),
                    SineRot = ReadShakeCoeff(d, "sineWaveRotationData"),
                    PerlinRot = ReadShakeCoeff(d, "perlinNoiseRotationData"),
                    SineDisp = ReadShakeCoeff(d, "sineWaveDisplacementData"),
                    PerlinDisp = ReadShakeCoeff(d, "perlinNoiseDisplacementData"),
                });
            }

            foreach (var d in GetThisList(root, "cameraSwitcherKeys"))
            {
                if (IsDisabledKey(d)) continue;
                tl.CameraSwitcherKeys.Add(new CameraSwitcherKey
                {
                    Frame = GetInt(d, "frame"),
                    CameraIndex = GetInt(d, "cameraIndex", 0),
                });
            }

            if (root.TryGetValue("formationOffsetSet", out object foObj) && foObj is Dictionary<string, object> foSet)
            {
                string[] slotKeyNames = { "centerKeys", "left1Keys", "right1Keys", "left2Keys", "right2Keys" };
                for (int s = 0; s < slotKeyNames.Length; s++)
                {
                    foreach (var kd in GetThisList(foSet, slotKeyNames[s]))
                    {
                        if (IsDisabledKey(kd)) continue;
                        Vector3 sc = GetVec3(kd, "scale");
                        tl.FormationOffsetKeys[s].Add(new FormationOffsetKey
                        {
                            Frame = GetInt(kd, "frame"),
                            InterpolateType = GetInt(kd, "interpolateType"),
                            Curve = GetCurve(kd),
                            EasingType = GetInt(kd, "easingType"),
                            PosXZ = GetVec2(kd, "posXZ", Vector2.zero),
                            PosY = GetFloat(kd, "posY", 0f),
                            RotY = GetFloat(kd, "rotY", 0f),
                            CharaAxisRotate = GetVec3(kd, "charaAxisRotate"),
                            Scale = kd.ContainsKey("scale") ? sc : Vector3.one,
                            Visible = GetInt(kd, "visible", 1) != 0,
                            UseLateRotate = GetInt(kd, "useLateRotate", 0) != 0,
                            LateCharaRotate = GetVec3(kd, "lateCharaRotate"),
                            IsWorldSpace = GetInt(kd, "isWorldSpace", 0) != 0,
                            WorldSpaceOrigin = GetVec3(kd, "worldSpaceOrigin"),
                            WorldRotationY = GetFloat(kd, "worldRotationY", 0f),
                        });
                    }
                }
            }

            foreach (var elem in GetObjectArray(root, "bgColor1List"))
            {
                string trackName = GetString(elem, "name");
                if (string.IsNullOrEmpty(trackName)) continue;
                var keys = new List<Color1Key>();
                int primaryFlags = 0;
                foreach (var kd in GetThisList(elem, "keys"))
                {
                    int kFlags = GetInt(kd, "flags", 0);
                    if (primaryFlags == 0 && kFlags != 0) primaryFlags = kFlags;
                    keys.Add(new Color1Key
                    {
                        Frame = GetInt(kd, "frame"),
                        InterpolateType = GetInt(kd, "interpolateType"),
                        EasingType = GetInt(kd, "easingType"),
                        Curve = GetCurve(kd),
                        Color = GetColorField(kd, "color", Color.white),
                        Power = GetFloat(kd, "f32", 1f),
                        Flags = kFlags,
                    });
                }
                if (keys.Count > 0)
                {
                    if (!tl.Color1Tracks.ContainsKey(trackName))
                        tl.Color1Tracks[trackName] = keys;
                    tl.AllColor1Tracks.Add(new Color1TrackEntry
                    {
                        Name = trackName,
                        PrimaryFlags = primaryFlags,
                        Keys = keys,
                    });
                }
            }

            foreach (var elem in GetObjectArray(root, "bgColor2List"))
            {
                string trackName = GetString(elem, "name");
                if (string.IsNullOrEmpty(trackName)) continue;
                var keys = new List<Color2Key>();
                foreach (var kd in GetThisList(elem, "keys"))
                {
                    keys.Add(new Color2Key
                    {
                        Frame = GetInt(kd, "frame"),
                        InterpolateType = GetInt(kd, "interpolateType"),
                        EasingType = GetInt(kd, "easingType"),
                        Curve = GetCurve(kd),
                        Color1 = GetColorField(kd, "color1", Color.white),
                        Color2 = GetColorField(kd, "color2", Color.white),
                        Power = GetFloat(kd, "f32", 1f),
                    });
                }
                if (keys.Count > 0) tl.Color2Tracks[trackName] = keys;
            }

            foreach (var elem in GetObjectArray(root, "monitorControlList"))
            {
                string trackName = GetString(elem, "name");
                if (string.IsNullOrEmpty(trackName)) continue;
                var keys = new List<MonitorKey>();
                foreach (var kd in GetThisList(elem, "keys"))
                {
                    keys.Add(new MonitorKey
                    {
                        Frame = GetInt(kd, "frame"),
                        InputSource = GetInt(kd, "inputSource"),
                        DispId = GetInt(kd, "dispID", 0),
                        Speed = GetFloat(kd, "speed", 1f),
                        PlayStartOffsetFrame = GetInt(kd, "playStartOffsetFrame", 0),
                        ColorPower = GetFloat(kd, "colorPower", 1f),
                        Position = GetVec2(kd, "position", Vector2.zero),
                        Size = GetVec2(kd, "size", Vector2.one),
                    });
                }
                if (keys.Count > 0) tl.MonitorTracks[trackName] = keys;
            }

            // Monitor camera (live Jumbotron feed when dispID == 0)
            foreach (var elem in GetObjectArray(root, "monitorCameraPosKeys"))
            {
                var keys = new List<MonitorCamPosKey>();
                tl._monitorPositions.Add(keys);
                foreach (var d in GetThisList(elem, "keys"))
                {
                    if (IsDisabledKey(d)) continue;
                    keys.Add(new MonitorCamPosKey
                    {
                        Pos = new PosKey
                        {
                            Frame = GetInt(d, "frame"),
                            InterpolateType = GetInt(d, "interpolateType"),
                            Curve = GetCurve(d),
                            EasingType = GetInt(d, "easingType"),
                            SetType = GetInt(d, "setType"),
                            PosDirect = GetVec3(d, "posDirect"),
                            TransformName = GetString(d, "posTransformName"),
                            Offset = GetVec3(d, "offset"),
                            BezierPoints = GetVec3Array(d, "bezierPoints"),
                            CharaFlag = GetInt(d, "charaRelativeBase", 1),
                            CharaParts = GetInt(d, "charaRelativeParts"),
                        },
                        Enable = GetInt(d, "enable", 0) != 0,
                        Fov = GetFloat(d, "fov", 20f),
                        Roll = GetFloat(d, "roll", 0f),
                    });
                }
            }
            foreach (var elem in GetObjectArray(root, "monitorLookAtPosKeys"))
            {
                var keys = new List<LookAtKey>();
                tl._monitorTargets.Add(keys);
                foreach (var d in GetThisList(elem, "keys"))
                {
                    if (IsDisabledKey(d)) continue;
                    keys.Add(new LookAtKey
                    {
                        Frame = GetInt(d, "frame"),
                        InterpolateType = GetInt(d, "interpolateType"),
                        Curve = GetCurve(d),
                        EasingType = GetInt(d, "easingType"),
                        LookAtType = GetInt(d, "lookAtType"),
                        CharaFlag = GetInt(d, "lookAtCharaPos", 1),
                        CharaParts = GetInt(d, "lookAtCharaParts"),
                        TransformName = GetString(d, "lookAtTransformName"),
                        Rotation = GetVec3(d, "rotation"),
                        EyeLength = GetFloat(d, "eyeLength", 10f),
                        Offset = GetVec3(d, "offset"),
                        BezierPoints = GetVec3Array(d, "bezierPoints"),
                    });
                }
            }

            foreach (var elem in GetObjectArray(root, "objectList"))
            {
                string trackName = GetString(elem, "name");
                if (string.IsNullOrEmpty(trackName)) continue;
                var keys = new List<ObjectKey>();
                foreach (var kd in GetThisList(elem, "keys"))
                {
                    if (IsDisabledKey(kd)) continue;
                    keys.Add(new ObjectKey
                    {
                        Frame = GetInt(kd, "frame"),
                        InterpolateType = GetInt(kd, "interpolateType"),
                        EasingType = GetInt(kd, "easingType"),
                        Curve = GetCurve(kd),
                        Position = GetVec3(kd, "position"),
                        Rotate = GetVec3(kd, "rotate"),
                        Scale = kd.ContainsKey("scale") ? GetVec3(kd, "scale") : Vector3.one,
                        EnablePosition = GetInt(elem, "enablePosition", 1) != 0,
                        EnableRotate = GetInt(elem, "enableRotate", 1) != 0,
                        EnableScale = GetInt(elem, "enableScale", 1) != 0,
                        RenderEnable = GetInt(kd, "renderEnable", 1) != 0,
                        ColorEnable = GetInt(kd, "colorEnable", 0) != 0,
                        Color = GetColorField(kd, "color", Color.white),
                    });
                }
                if (keys.Count > 0) tl.ObjectTracks[trackName] = keys;
            }

            foreach (var elem in GetObjectArray(root, "animationList"))
            {
                string trackName = GetString(elem, "name");
                if (string.IsNullOrEmpty(trackName)) continue;
                var keys = new List<AnimKey>();
                foreach (var kd in GetThisList(elem, "keys"))
                {
                    if (IsDisabledKey(kd)) continue;
                    keys.Add(new AnimKey
                    {
                        Frame = GetInt(kd, "frame"),
                        AnimationId = GetInt(kd, "animationID", 0),
                        WrapMode = GetInt(kd, "wrapMode", 4),
                        Speed = GetFloat(kd, "speed", 1f),
                        OffsetTime = GetFloat(kd, "offsetTime", 0f),
                    });
                }
                if (keys.Count > 0) tl.AnimTracks[trackName] = keys;
            }

            foreach (var elem in GetObjectArray(root, "environmentDataLists"))
            {
                foreach (var kd in GetThisList(elem, "keys"))
                {
                    tl.EnvironmentKeys.Add(new EnvKey
                    {
                        Frame = GetInt(kd, "frame"),
                        Mirror = GetInt(kd, "mirror", 0) != 0,
                        MirrorReflectionRate = GetFloat(kd, "mirrorReflectionRate", 0.2f),
                    });
                }
            }

            foreach (var elem in GetObjectArray(root, "globalLightDataLists"))
            {
                foreach (var kd in GetThisList(elem, "keys"))
                {
                    tl.GlobalLightKeys.Add(new GlobalLightKey
                    {
                        Frame = GetInt(kd, "frame"),
                        InterpolateType = GetInt(kd, "interpolateType"),
                        EasingType = GetInt(kd, "easingType"),
                        Curve = GetCurve(kd),
                        LightDir = GetVec3(kd, "lightDir"),
                        GlobalRimRate = GetFloat(kd, "globalRimRate", 1f),
                        GlobalRimShadowRate = GetFloat(kd, "globalRimShadowRate", 0f),
                        GlobalRimSpecularRate = GetFloat(kd, "globalRimSpecularRate", 1f),
                        CameraFollow = GetInt(kd, "cameraFollow", 0) != 0,
                    });
                }
            }

            foreach (var elem in GetObjectArray(root, "globalFogDataLists"))
            {
                foreach (var kd in GetThisList(elem, "keys"))
                {
                    tl.GlobalFogKeys.Add(new GlobalFogKey
                    {
                        Frame = GetInt(kd, "frame"),
                        InterpolateType = GetInt(kd, "interpolateType"),
                        EasingType = GetInt(kd, "easingType"),
                        Curve = GetCurve(kd),
                        IsDistance = GetInt(kd, "isDistance", 0) != 0,
                        FogMode = GetInt(kd, "fogMode", 1),
                        Color = GetColorField(kd, "color", Color.black),
                        ExpDensity = GetFloat(kd, "expDensity", 0.01f),
                        Start = GetFloat(kd, "start", 0f),
                        End = GetFloat(kd, "end", 200f),
                    });
                }
            }

            foreach (var kd in GetThisList(root, "postEffectKeys"))
            {
                if (IsDisabledKey(kd)) continue;
                int peAttr = GetInt(kd, "attribute", 0);
                tl.PostEffectKeys.Add(new PostEffectKey
                {
                    Frame = GetInt(kd, "frame"),
                    InterpolateType = GetInt(kd, "interpolateType"),
                    EasingType = GetInt(kd, "easingType"),
                    Curve = GetCurve(kd),
                    Threshold = GetFloat(kd, "threshold", 0.75f),
                    Intensity = GetFloat(kd, "intensity", 0f),
                    BloomWeight = GetFloat(kd, "bloomDofWeight", 0.2f),
                    FocalSize = GetFloat(kd, "forcalSize", 30f),
                    BlurSpread = GetFloat(kd, "blurSpread", 1.75f),
                    CharacterMask = GetInt(kd, "charactor", 1),
                    DofQuality = GetInt(kd, "dofQuality", 1),
                    DofForegroundSize = GetFloat(kd, "dofForegroundSize", 0.1f),
                    DofFocalPoint = GetFloat(kd, "dofFocalPoint", 1f),
                    UseLookAt = (peAttr & 65536) != 0,
                    UseFocalPoint = (peAttr & 131072) != 0,
                    DisableDofBlur = (peAttr & 262144) != 0,
                });
            }

            for (int i = 0; i < tl.FilmTracks.Length; i++)
                ReadPostFilmList(root, i == 0 ? "postFilmKeys" : $"postFilm{i + 1}Keys", tl.FilmTracks[i]);
            foreach (var kd in GetThisList(root, "screenFadeKeys"))
            {
                if (IsDisabledKey(kd) || GetInt(kd, "onlyQuality3DLight") != 0) continue;
                tl.ScreenFadeKeys.Add(new Color1Key
                {
                    Frame = GetInt(kd, "frame"), InterpolateType = GetInt(kd, "interpolateType"),
                    Curve = GetCurve(kd), EasingType = GetInt(kd, "easingType"),
                    Color = GetColorField(kd, "color", Color.clear),
                });
            }

            if (root.TryGetValue("facial1Set", out object fObj) && fObj is Dictionary<string, object> fSet)
            {
                ReadFacialSet(fSet, tl.SlotEyeKeys[0], tl.SlotMouthKeys[0], tl.SlotFaceKeys[0]);
                ReadGaze(fSet, "eyeTrackKeys", tl.SlotGazeKeys[0]);
            }

            var other4 = GetObjectArray(root, "other4FacialArray");
            for (int oi = 0; oi < other4.Count && oi < 4; oi++)
            {
                ReadFacialSet(other4[oi], tl.SlotEyeKeys[oi + 1], tl.SlotMouthKeys[oi + 1], tl.SlotFaceKeys[oi + 1]);
                ReadGaze(other4[oi], "eyeTrackKeys", tl.SlotGazeKeys[oi + 1]);
            }
            for (int i = 1; i < tl.SlotGazeKeys.Length; i++)
                if (tl.SlotGazeKeys[i].Count == 0) ReadGaze(root, "other4EyeTrackKeys", tl.SlotGazeKeys[i]);

            foreach (var kd in GetThisList(root, "ripSyncKeys"))
            {
                if (IsDisabledKey(kd)) continue;
                tl.LipSyncKeys.Add(new LipSyncKey
                {
                    Frame = GetInt(kd, "frame"),
                    CharacterMask = GetInt(kd, "character", 31),
                    Vowel = GetInt(kd, "vowel", 6),
                    IsSmall = (GetInt(kd, "attribute", 0) & 65536) != 0,
                    Speed = GetInt(kd, "mouthSpeed", 0),
                });
            }

            return tl;
        }

        static void ReadPostFilmList(Dictionary<string, object> root, string keyName, List<PostFilmKey> dest)
        {
            foreach (var kd in GetThisList(root, keyName))
            {
                int attr = GetInt(kd, "attribute", 0);
                if (IsDisabledKey(kd)) continue;
                dest.Add(new PostFilmKey
                {
                    Frame = GetInt(kd, "frame"),
                    InterpolateType = GetInt(kd, "interpolateType"),
                    EasingType = GetInt(kd, "easingType"),
                    Curve = GetCurve(kd),
                    FilmMode = GetInt(kd, "filmMode", 0),
                    LayerMode = GetInt(kd, "layerMode"),
                    MovieResId = GetInt(kd, "movieResId", -1),
                    MovieSpeed = GetFloat(kd, "movieSpeed", 1f),
                    MovieReverse = (attr & 524288) != 0,
                    MovieFrameOffset = GetInt(kd, "movieFrameOffset"),
                    MovieAspectRatioMode = GetInt(kd, "movieAspectRatioMode"),
                    MovieTargetAspectRatio = GetVec2(kd, "movieTargetAspectRatio", new Vector2(16f, 9f)),
                    ColorBlend = GetInt(kd, "colorBlend"), ColorBlendFactor = GetFloat(kd, "colorBlendFactor"),
                    UseDepth = GetInt(kd, "useDepth") != 0, DepthRange = GetFloat(kd, "depthRange"),
                    IsScreenCircle = GetInt(kd, "isScreenCircle") != 0,
                    ScreenCircleDir = GetVec2(kd, "screenCircleDir", Vector2.one),
                    ColorType = GetInt(kd, "colorType", 0),
                    FilmPower = GetFloat(kd, "filmPower", 0f),
                    FilmOffset = GetVec2(kd, "filmOffsetParam", Vector2.zero),
                    FilmOption = GetVec4(kd, "filmOptionParam", Vector4.zero),
                    Color0 = GetColorField(kd, "color0", Color.black),
                    Color1 = GetColorField(kd, "color1", Color.black),
                    Color2 = GetColorField(kd, "color2", Color.black),
                    Color3 = GetColorField(kd, "color3", Color.black),
                    InverseVignette = (attr & 1048576) != 0,
                });
            }
        }

        static List<Dictionary<string, object>> GetObjectArray(Dictionary<string, object> root, string fieldName)
        {
            var res = new List<Dictionary<string, object>>();
            if (!root.TryGetValue(fieldName, out object val) || val == null) return res;
            if (val is Dictionary<string, object> wrap && wrap.TryGetValue("Array", out object inner))
                val = inner;
            if (!(val is List<object> raw)) return res;
            foreach (var item in raw)
                if (item is Dictionary<string, object> d) res.Add(d);
            return res;
        }

        static Color ReadColorDict(Dictionary<string, object> cd)
        {
            return new Color(
                GetFloat(cd, "r", 1f),
                GetFloat(cd, "g", 1f),
                GetFloat(cd, "b", 1f),
                GetFloat(cd, "a", 1f));
        }

        static Color GetColorField(Dictionary<string, object> d, string name, Color def)
        {
            if (d.TryGetValue(name, out object co) && co is Dictionary<string, object> cd)
                return ReadColorDict(cd);
            return def;
        }

        static Vector2 GetVec2(Dictionary<string, object> d, string name, Vector2 def)
        {
            if (!d.TryGetValue(name, out object vo) || !(vo is Dictionary<string, object> vd))
                return def;
            return new Vector2(GetFloat(vd, "x", def.x), GetFloat(vd, "y", def.y));
        }

        static Vector4 GetVec4(Dictionary<string, object> d, string name, Vector4 def)
        {
            if (!d.TryGetValue(name, out object vo) || !(vo is Dictionary<string, object> vd))
                return def;
            return new Vector4(
                GetFloat(vd, "x", def.x),
                GetFloat(vd, "y", def.y),
                GetFloat(vd, "z", def.z),
                GetFloat(vd, "w", def.w));
        }

        static List<Dictionary<string, object>> GetThisList(Dictionary<string, object> root, string keyName)
        {
            var res = new List<Dictionary<string, object>>();
            if (!root.TryGetValue(keyName, out object container) || !(container is Dictionary<string, object> cd))
                return res;
            if (!cd.TryGetValue("thisList", out object listObj))
                return res;
            if (listObj is Dictionary<string, object> wrap && wrap.TryGetValue("Array", out object inner))
                listObj = inner;
            if (!(listObj is List<object> raw))
                return res;
            foreach (var item in raw)
                if (item is Dictionary<string, object> d) res.Add(d);
            return res;
        }

        static CurvePoint[] GetCurve(Dictionary<string, object> keyDict)
        {
            if (!keyDict.TryGetValue("curve", out object co) || !(co is Dictionary<string, object> cd))
                return null;
            if (!cd.TryGetValue("m_Curve", out object mo) || !(mo is List<object> raw) || raw.Count == 0)
                return null;
            var pts = new CurvePoint[raw.Count];
            int n = 0;
            foreach (var item in raw)
            {
                if (!(item is Dictionary<string, object> pd)) continue;
                pts[n++] = new CurvePoint
                {
                    Time = GetFloat(pd, "time"),
                    Value = GetFloat(pd, "value"),
                    InSlope = GetFloat(pd, "inSlope"),
                    OutSlope = GetFloat(pd, "outSlope"),
                };
            }
            if (n != pts.Length) Array.Resize(ref pts, n);
            return pts;
        }

        static Vector3 GetVec3(Dictionary<string, object> d, string name)
        {
            if (!d.TryGetValue(name, out object vo) || !(vo is Dictionary<string, object> vd))
                return Vector3.zero;
            return new Vector3(GetFloat(vd, "x"), GetFloat(vd, "y"), GetFloat(vd, "z"));
        }

        static Vector3[] GetVec3Array(Dictionary<string, object> d, string name)
        {
            if (!d.TryGetValue(name, out object lo) || !(lo is List<object> raw) || raw.Count == 0)
                return null;
            var arr = new Vector3[raw.Count];
            int n = 0;
            foreach (var item in raw)
            {
                if (!(item is Dictionary<string, object> vd)) continue;
                arr[n++] = new Vector3(GetFloat(vd, "x"), GetFloat(vd, "y"), GetFloat(vd, "z"));
            }
            if (n != arr.Length) Array.Resize(ref arr, n);
            return arr;
        }

        static string GetString(Dictionary<string, object> d, string k)
            => d.TryGetValue(k, out object v) && v is string s ? s : "";

        static int GetInt(Dictionary<string, object> d, string k, int def = 0)
        {
            if (!d.TryGetValue(k, out object v) || v == null) return def;
            if (v is int i) return i;
            if (v is long l) return (int)l;
            if (v is uint u) return (int)u;
            return def;
        }

        static long GetLong(Dictionary<string, object> d, string k, long def = 0)
        {
            if (!d.TryGetValue(k, out object v) || v == null) return def;
            if (v is long l) return l;
            if (v is int i) return i;
            if (v is ulong ul) return (long)ul;
            return def;
        }

        static float GetFloat(Dictionary<string, object> d, string k, float def = 0f)
        {
            if (!d.TryGetValue(k, out object v) || v == null) return def;
            if (v is float f) return f;
            if (v is double db) return (float)db;
            if (v is int i) return i;
            return def;
        }

        // Generic TypeTree binary walker
        static Dictionary<string, object> ReadDynamicObject(byte[] data, int offset, int end, SerializedFile.TypeNode[] tree)
        {
            try
            {
                int p = offset;
                int idx = 0;
                if (ReadNodeValue(data, ref p, end, tree, ref idx, 0, out object val) && val is Dictionary<string, object> dict)
                    return dict;
            }
            catch (Exception) { }
            return null;
        }

        static bool ReadNodeValue(byte[] d, ref int p, int end, SerializedFile.TypeNode[] tree, ref int idx, int depth, out object result)
        {
            result = null;
            if (idx >= tree.Length || depth > 24 || p > end) return false;

            var node = tree[idx];
            int myLevel = node.Level;
            bool align = (node.MetaFlag & AlignMetaFlag) != 0;

            if (node.Type == "string")
            {
                if (p + 4 > end) return false;
                int len = ReadI32(d, ref p);
                if (len < 0 || p + len > end) return false;
                string s = len == 0 ? "" : System.Text.Encoding.UTF8.GetString(d, p, len);
                p = (p + len + 3) & ~3;
                SkipSubtree(tree, ref idx);
                result = s;
                return true;
            }

            if (node.Type == "TypelessData")
            {
                if (p + 4 > end) return false;
                int len = ReadI32(d, ref p);
                if (len < 0 || p + len > end) return false;
                p += len;
                if (SubtreeNeedsAlign(tree, idx)) p = (p + 3) & ~3;
                SkipSubtree(tree, ref idx);
                return true;
            }

            // Container wrapper (e.g. vector/map whose single child is Array)
            if ((node.Type == "vector" || node.Type == "map" || node.Type == "set" || node.Type == "staticvector") &&
                idx + 1 < tree.Length && tree[idx + 1].Level == myLevel + 1 &&
                (tree[idx + 1].TypeFlags == 1 || tree[idx + 1].Type == "Array"))
            {
                int arrIdx = idx + 1;
                if (!ReadArrayNode(d, ref p, end, tree, ref arrIdx, depth + 1, out result))
                    return false;
                if (align) p = (p + 3) & ~3;
                idx = arrIdx;
                return true;
            }

            if (node.TypeFlags == 1 || node.Type == "Array")
                return ReadArrayNode(d, ref p, end, tree, ref idx, depth + 1, out result);

            bool hasChildren = idx + 1 < tree.Length && tree[idx + 1].Level > myLevel;
            if (!hasChildren)
            {
                if (!ReadPrimitive(d, ref p, end, node.Type, node.ByteSize, out result))
                    return false;
                if (align) p = (p + 3) & ~3;
                idx++;
                return true;
            }

            var dict = new Dictionary<string, object>(StringComparer.Ordinal);
            idx++;
            while (idx < tree.Length && tree[idx].Level > myLevel)
            {
                string childName = tree[idx].Name;
                if (!ReadNodeValue(d, ref p, end, tree, ref idx, depth + 1, out object childVal))
                    return false;
                dict[childName] = childVal;
            }
            if (align) p = (p + 3) & ~3;
            result = dict;
            return true;
        }

        static bool ReadArrayNode(byte[] d, ref int p, int end, SerializedFile.TypeNode[] tree, ref int idx, int depth, out object result)
        {
            result = null;
            if (p + 4 > end) return false;
            int count = ReadI32(d, ref p);
            if (count < 0 || count > 200000) return false;

            int elemIdx = idx + 2;
            if (elemIdx >= tree.Length) return false;
            var elem = tree[elemIdx];
            bool elemLeaf = elemIdx + 1 >= tree.Length || tree[elemIdx + 1].Level <= elem.Level;

            // Unity stores worksheet target flags as UInt8, just like opaque byte blobs.
            if (elemLeaf && elem.ByteSize == 1 && (idx == 0 || tree[idx - 1].Name != "isTargetTimelineList"))
            {
                if (p + count > end) return false;
                p += count;
                if (SubtreeNeedsAlign(tree, idx)) p = (p + 3) & ~3;
                SkipSubtree(tree, ref idx);
                return true;
            }

            var list = new List<object>(Math.Min(count, 256));
            for (int i = 0; i < count; i++)
            {
                int walk = elemIdx;
                if (!ReadNodeValue(d, ref p, end, tree, ref walk, depth + 1, out object item))
                    return false;
                list.Add(item);
            }
            if (SubtreeNeedsAlign(tree, idx)) p = (p + 3) & ~3;
            SkipSubtree(tree, ref idx);
            result = list;
            return true;
        }

        static bool ReadPrimitive(byte[] d, ref int p, int end, string type, int byteSize, out object val)
        {
            val = null;
            switch (type)
            {
                case "bool":
                case "UInt8":
                case "SInt8":
                case "char":
                    if (p + 1 > end) return false;
                    val = (int)d[p++];
                    return true;
                case "SInt16":
                case "short":
                case "UInt16":
                case "unsigned short":
                    if (p + 2 > end) return false;
                    val = (int)(short)(d[p] | d[p + 1] << 8);
                    p += 2;
                    return true;
                case "float":
                    if (p + 4 > end) return false;
                    val = BitConverter.ToSingle(d, p);
                    p += 4;
                    return true;
                case "double":
                    if (p + 8 > end) return false;
                    val = BitConverter.ToDouble(d, p);
                    p += 8;
                    return true;
                case "SInt64":
                case "long long":
                case "UInt64":
                case "unsigned long long":
                case "FileSize":
                    if (p + 8 > end) return false;
                    uint lo = (uint)ReadI32(d, ref p);
                    uint hi = (uint)ReadI32(d, ref p);
                    val = (long)(((ulong)hi << 32) | lo);
                    return true;
                default:
                    if (byteSize == 4)
                    {
                        if (p + 4 > end) return false;
                        val = ReadI32(d, ref p);
                        return true;
                    }
                    if (byteSize >= 0)
                    {
                        if (p + byteSize > end) return false;
                        p += byteSize;
                        return true;
                    }
                    return false;
            }
        }

        static bool SubtreeNeedsAlign(SerializedFile.TypeNode[] tree, int idx)
        {
            int level = tree[idx].Level;
            if ((tree[idx].MetaFlag & AlignMetaFlag) != 0) return true;
            for (int i = idx + 1; i < tree.Length && tree[i].Level > level; i++)
                if ((tree[i].MetaFlag & AlignMetaFlag) != 0) return true;
            return false;
        }

        static void SkipSubtree(SerializedFile.TypeNode[] tree, ref int idx)
        {
            int level = tree[idx].Level;
            idx++;
            while (idx < tree.Length && tree[idx].Level > level) idx++;
        }

        static int ReadI32(byte[] d, ref int p)
        {
            int v = d[p] | d[p + 1] << 8 | d[p + 2] << 16 | d[p + 3] << 24;
            p += 4;
            return v;
        }
    }
}
