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
        }

        public struct MonitorKey
        {
            public int Frame;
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
            public int Frame;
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
        }

        public struct LookAtKey
        {
            public int Frame;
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

        public readonly List<PosKey> PosKeys = new List<PosKey>();
        public readonly List<LookAtKey> LookAtKeys = new List<LookAtKey>();
        public readonly List<FovKey> FovKeys = new List<FovKey>();
        public readonly List<RollKey> RollKeys = new List<RollKey>();
        public readonly Dictionary<string, List<Color1Key>> Color1Tracks =
            new Dictionary<string, List<Color1Key>>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, List<Color2Key>> Color2Tracks =
            new Dictionary<string, List<Color2Key>>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, List<MonitorKey>> MonitorTracks =
            new Dictionary<string, List<MonitorKey>>(StringComparer.OrdinalIgnoreCase);

        public bool HasCamera => PosKeys.Count > 0 && LookAtKeys.Count > 0;
        public bool HasLighting => Color1Tracks.Count > 0 || Color2Tracks.Count > 0;
        public bool HasMonitors => MonitorTracks.Count > 0;

        // Cached bone lookup per dancer root so 60fps evaluation allocates nothing.
        readonly Dictionary<Transform, DancerBones> _boneCache = new Dictionary<Transform, DancerBones>();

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
        }

        public void ClearBoneCache() => _boneCache.Clear();

        public bool Evaluate(float timeSeconds, IReadOnlyList<Transform> dancers, Transform rigRoot,
                             out Vector3 position, out Quaternion rotation, out float fov)
        {
            position = Vector3.zero;
            rotation = Quaternion.identity;
            fov = 26f;
            if (!HasCamera) return false;

            float frame = Mathf.Max(0f, timeSeconds * TargetFps);

            position = EvalPos(frame, dancers, rigRoot);
            Vector3 look = EvalLookAt(frame, position, dancers, rigRoot);
            fov = EvalFov(frame);
            float roll = EvalRoll(frame);

            Vector3 forward = look - position;
            if (forward.sqrMagnitude < 1e-6f) forward = Vector3.back;
            rotation = Quaternion.LookRotation(forward.normalized, Vector3.up);
            if (Mathf.Abs(roll) > 0.001f)
                rotation = rotation * Quaternion.Euler(0f, 0f, roll);

            return true;
        }

        public bool EvaluateColor1(string trackName, float timeSeconds, out Color color, out float power)
        {
            color = Color.white;
            power = 1f;
            if (!Color1Tracks.TryGetValue(trackName, out var keys) || keys == null || keys.Count == 0)
                return false;

            float frame = Mathf.Max(0f, timeSeconds * TargetFps);
            if (keys.Count == 1 || frame <= keys[0].Frame)
            {
                color = keys[0].Color;
                power = keys[0].Power;
                return true;
            }
            int last = keys.Count - 1;
            if (frame >= keys[last].Frame)
            {
                color = keys[last].Color;
                power = keys[last].Power;
                return true;
            }

            int idx = FindSegment(keys, frame, k => k.Frame);
            var a = keys[idx];
            var b = keys[idx + 1];
            if (b.InterpolateType == 0 || b.Frame <= a.Frame)
            {
                color = a.Color;
                power = a.Power;
                return true;
            }
            float t = EvalRatio(frame, a.Frame, b.Frame, b.InterpolateType, b.EasingType, b.Curve);
            color = Color.LerpUnclamped(a.Color, b.Color, t);
            power = Mathf.LerpUnclamped(a.Power, b.Power, t);
            return true;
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
            if (b.InterpolateType == 0 || b.Frame <= a.Frame)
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
            float localFrames = Mathf.Max(0f, (frame - chosen.Frame) * speed + chosen.PlayStartOffsetFrame);
            clipTimeSeconds = localFrames / TargetFps;
            return true;
        }

        Vector3 EvalPos(float frame, IReadOnlyList<Transform> dancers, Transform rigRoot)
        {
            if (PosKeys.Count == 1 || frame <= PosKeys[0].Frame)
                return ResolvePosKey(PosKeys[0], dancers, rigRoot);

            int last = PosKeys.Count - 1;
            if (frame >= PosKeys[last].Frame)
                return ResolvePosKey(PosKeys[last], dancers, rigRoot);

            int idx = FindSegment(PosKeys, frame, k => k.Frame);
            var a = PosKeys[idx];
            var b = PosKeys[idx + 1];

            // Destination key owns the segment interpolation mode in Cutt.
            if (b.InterpolateType == 0 || b.Frame <= a.Frame)
                return ResolvePosKey(a, dancers, rigRoot);

            float t = EvalRatio(frame, a.Frame, b.Frame, b.InterpolateType, b.EasingType, b.Curve);
            Vector3 pa = ResolvePosKey(a, dancers, rigRoot);
            Vector3 pb = ResolvePosKey(b, dancers, rigRoot);

            if (b.InterpolateType == 3 && b.BezierPoints != null && b.BezierPoints.Length >= 2)
                return EvalBezierSegment(pa, pb, b.BezierPoints, t);

            return Vector3.LerpUnclamped(pa, pb, t);
        }

        Vector3 EvalLookAt(float frame, Vector3 camPos, IReadOnlyList<Transform> dancers, Transform rigRoot)
        {
            if (LookAtKeys.Count == 1 || frame <= LookAtKeys[0].Frame)
                return ResolveLookAtKey(LookAtKeys[0], camPos, dancers, rigRoot);

            int last = LookAtKeys.Count - 1;
            if (frame >= LookAtKeys[last].Frame)
                return ResolveLookAtKey(LookAtKeys[last], camPos, dancers, rigRoot);

            int idx = FindSegment(LookAtKeys, frame, k => k.Frame);
            var a = LookAtKeys[idx];
            var b = LookAtKeys[idx + 1];

            if (b.InterpolateType == 0 || b.Frame <= a.Frame)
                return ResolveLookAtKey(a, camPos, dancers, rigRoot);

            float t = EvalRatio(frame, a.Frame, b.Frame, b.InterpolateType, b.EasingType, b.Curve);
            Vector3 la = ResolveLookAtKey(a, camPos, dancers, rigRoot);
            Vector3 lb = ResolveLookAtKey(b, camPos, dancers, rigRoot);

            if (b.InterpolateType == 3 && b.BezierPoints != null && b.BezierPoints.Length >= 2)
                return EvalBezierSegment(la, lb, b.BezierPoints, t);

            return Vector3.LerpUnclamped(la, lb, t);
        }

        float EvalFov(float frame)
        {
            if (FovKeys.Count == 0) return 24f;
            if (FovKeys.Count == 1 || frame <= FovKeys[0].Frame) return Mathf.Clamp(FovKeys[0].Fov, 5f, 90f);
            int last = FovKeys.Count - 1;
            if (frame >= FovKeys[last].Frame) return Mathf.Clamp(FovKeys[last].Fov, 5f, 90f);

            int idx = FindSegment(FovKeys, frame, k => k.Frame);
            var a = FovKeys[idx];
            var b = FovKeys[idx + 1];
            if (b.InterpolateType == 0 || b.Frame <= a.Frame) return Mathf.Clamp(a.Fov, 5f, 90f);

            float t = EvalRatio(frame, a.Frame, b.Frame, b.InterpolateType, b.EasingType, b.Curve);
            return Mathf.Clamp(Mathf.LerpUnclamped(a.Fov, b.Fov, t), 5f, 90f);
        }

        float EvalRoll(float frame)
        {
            if (RollKeys.Count == 0) return 0f;
            if (RollKeys.Count == 1 || frame <= RollKeys[0].Frame) return RollKeys[0].Degree;
            int last = RollKeys.Count - 1;
            if (frame >= RollKeys[last].Frame) return RollKeys[last].Degree;

            int idx = FindSegment(RollKeys, frame, k => k.Frame);
            var a = RollKeys[idx];
            var b = RollKeys[idx + 1];
            if (b.InterpolateType == 0 || b.Frame <= a.Frame) return a.Degree;

            float t = EvalRatio(frame, a.Frame, b.Frame, b.InterpolateType, b.EasingType, b.Curve);
            return Mathf.LerpUnclamped(a.Degree, b.Degree, t);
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
            if (interpType == 2 && curve != null && curve.Length >= 2)
                return EvalHermite(curve, raw);
            if (easingType > 0)
                return raw * raw * (3f - 2f * raw); // smoothstep ease
            return raw;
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

        static Vector3 EvalBezierSegment(Vector3 p0, Vector3 p3, Vector3[] ctrl, float t)
        {
            Vector3 c1 = ctrl[0];
            Vector3 c2 = ctrl.Length >= 2 ? ctrl[1] : ctrl[0];
            float u = 1f - t;
            return u * u * u * p0 + 3f * u * u * t * c1 + 3f * u * t * t * c2 + t * t * t * p3;
        }

        Vector3 ResolvePosKey(PosKey key, IReadOnlyList<Transform> dancers, Transform rigRoot)
        {
            switch (key.SetType)
            {
                case 0: // Locator
                    return FindLocator(rigRoot, key.TransformName) + key.Offset;
                case 1: // Direct
                    return key.PosDirect + key.Offset;
                case 2: // Character
                default:
                    return ResolveCharacterPoint(key.CharaFlag, key.CharaParts, dancers) + key.Offset;
            }
        }

        Vector3 ResolveLookAtKey(LookAtKey key, Vector3 camPos, IReadOnlyList<Transform> dancers, Transform rigRoot)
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
                    return ResolveCharacterPoint(key.CharaFlag, key.CharaParts, dancers) + key.Offset;
            }
        }

        static Vector3 FindLocator(Transform rigRoot, string locatorName)
        {
            if (rigRoot == null || string.IsNullOrEmpty(locatorName)) return Vector3.zero;
            foreach (var t in rigRoot.GetComponentsInChildren<Transform>(true))
                if (t.name == locatorName) return t.position;
            return Vector3.zero;
        }

        Vector3 ResolveCharacterPoint(int charaFlag, int parts, IReadOnlyList<Transform> dancers)
        {
            if (dancers == null || dancers.Count == 0)
                return new Vector3(0f, DefaultPartHeight(parts), 0f);

            Vector3 sum = Vector3.zero;
            int matched = 0;
            int maxSlots = Mathf.Min(dancers.Count, 5);
            for (int slot = 0; slot < maxSlots; slot++)
            {
                if ((charaFlag & (1 << slot)) == 0) continue;
                var d = dancers[slot];
                if (d == null) continue;
                sum += PartWorldPos(d, parts);
                matched++;
            }

            if (matched == 0 && dancers[0] != null)
                return PartWorldPos(dancers[0], parts);

            return matched > 0 ? sum / matched : new Vector3(0f, DefaultPartHeight(parts), 0f);
        }

        Vector3 PartWorldPos(Transform dancerRoot, int parts)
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
                _boneCache[dancerRoot] = b;
            }

            Vector3 baseXz = b.Waist != null ? b.Waist.position : dancerRoot.position;
            float floorY = dancerRoot.position.y;

            switch (parts)
            {
                case 0: // Face
                case 11: // AxisLockedFace
                    return b.Head != null ? b.Head.position + new Vector3(0f, 0.08f, 0f) : new Vector3(baseXz.x, floorY + 1.38f, baseXz.z);
                case 1: // Waist
                case 13: // AxisLockedWaist
                    return b.Waist != null ? b.Waist.position : new Vector3(baseXz.x, floorY + 0.96f, baseXz.z);
                case 2: // LeftHandWrist
                    return b.WristL != null ? b.WristL.position : new Vector3(baseXz.x, floorY + 1.10f, baseXz.z);
                case 3: // RightHandAttach
                    return b.HandAttachR != null ? b.HandAttachR.position : new Vector3(baseXz.x, floorY + 1.10f, baseXz.z);
                case 4: // Chest
                case 12: // AxisLockedChest
                    return b.Chest != null ? b.Chest.position : new Vector3(baseXz.x, floorY + 1.20f, baseXz.z);
                case 5: // Foot
                    return new Vector3(baseXz.x, floorY + 0.08f, baseXz.z);
                case 6: // ConstHeightFace
                    return new Vector3(baseXz.x, floorY + 1.38f, baseXz.z);
                case 7: // ConstHeightWaist
                    return new Vector3(baseXz.x, floorY + 0.96f, baseXz.z);
                case 8: // ConstHeightChest
                    return new Vector3(baseXz.x, floorY + 1.20f, baseXz.z);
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
                case 0: case 6: case 11: return 1.38f;
                case 1: case 7: case 13: return 0.96f;
                case 5: return 0.08f;
                default: return 1.20f;
            }
        }

        // ====================================================================
        // TypeTree readers for Cutt MonoBehaviour (114) & Stage Material (21)
        // ====================================================================

        public static CuttTimeline TryParse(byte[] plainUnityFs)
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

                foreach (var obj in sf.Objects)
                {
                    if (sf.ClassIdOf(obj.TypeId) != 114) continue;
                    var tree = sf.TypeTreeOf(obj.TypeId);
                    if (tree == null || tree.Length < 4) continue;
                    if (!HasField(tree, "cameraPosKeys")) continue;

                    var root = ReadDynamicObject(bytes, obj.Offset, obj.Offset + obj.Size, tree);
                    if (root == null) continue;

                    var sheet = BuildTimelineFromDict(root);
                    if (sheet == null) continue;
                    if (!sheet.HasCamera && !sheet.HasLighting && !sheet.HasMonitors) continue;

                    merged ??= new CuttTimeline();
                    int camIdx = GetInt(root, "targetCameraIndex", 0);
                    if (sheet.HasCamera && (!merged.HasCamera || camIdx < bestCamIndex))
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
                    }

                    foreach (var kv in sheet.Color1Tracks)
                        if (!merged.Color1Tracks.ContainsKey(kv.Key))
                            merged.Color1Tracks[kv.Key] = kv.Value;
                    foreach (var kv in sheet.Color2Tracks)
                        if (!merged.Color2Tracks.ContainsKey(kv.Key))
                            merged.Color2Tracks[kv.Key] = kv.Value;
                    foreach (var kv in sheet.MonitorTracks)
                        if (!merged.MonitorTracks.ContainsKey(kv.Key))
                            merged.MonitorTracks[kv.Key] = kv.Value;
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
                var stageObjPids = new List<long>();

                foreach (var obj in sf.Objects)
                {
                    int cid = sf.ClassIdOf(obj.TypeId);
                    if (cid == 1)
                    {
                        var tree = sf.TypeTreeOf(obj.TypeId);
                        if (tree != null)
                        {
                            var d = ReadDynamicObject(bytes, obj.Offset, obj.Offset + obj.Size, tree);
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

        static CuttTimeline BuildTimelineFromDict(Dictionary<string, object> root)
        {
            var tl = new CuttTimeline();

            foreach (var d in GetThisList(root, "cameraPosKeys"))
            {
                tl.PosKeys.Add(new PosKey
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
                });
            }

            foreach (var d in GetThisList(root, "cameraLookAtKeys"))
            {
                tl.LookAtKeys.Add(new LookAtKey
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

            foreach (var d in GetThisList(root, "cameraFovKeys"))
            {
                tl.FovKeys.Add(new FovKey
                {
                    Frame = GetInt(d, "frame"),
                    InterpolateType = GetInt(d, "interpolateType"),
                    Curve = GetCurve(d),
                    EasingType = GetInt(d, "easingType"),
                    Fov = GetFloat(d, "fov", 24f),
                });
            }

            foreach (var d in GetThisList(root, "cameraRollKeys"))
            {
                tl.RollKeys.Add(new RollKey
                {
                    Frame = GetInt(d, "frame"),
                    InterpolateType = GetInt(d, "interpolateType"),
                    Curve = GetCurve(d),
                    EasingType = GetInt(d, "easingType"),
                    Degree = GetFloat(d, "degree", 0f),
                });
            }

            foreach (var elem in GetObjectArray(root, "bgColor1List"))
            {
                string trackName = GetString(elem, "name");
                if (string.IsNullOrEmpty(trackName)) continue;
                var keys = new List<Color1Key>();
                foreach (var kd in GetThisList(elem, "keys"))
                {
                    keys.Add(new Color1Key
                    {
                        Frame = GetInt(kd, "frame"),
                        InterpolateType = GetInt(kd, "interpolateType"),
                        EasingType = GetInt(kd, "easingType"),
                        Curve = GetCurve(kd),
                        Color = GetColorField(kd, "color", Color.white),
                        Power = GetFloat(kd, "f32", 1f),
                    });
                }
                if (keys.Count > 0) tl.Color1Tracks[trackName] = keys;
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

            return tl;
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

                // Early exit once camera, bgColor, and monitorControl tracks of LiveTimelineWorkSheet are parsed!
                if (depth == 0 && childName == "monitorControlList" && dict.ContainsKey("cameraPosKeys"))
                {
                    while (idx < tree.Length && tree[idx].Level > myLevel) idx++;
                    result = dict;
                    return true;
                }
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

            // Fast skip for byte/char blobs that are not keyframe structs
            if (elemLeaf && elem.ByteSize == 1)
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
