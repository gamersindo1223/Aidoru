using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace CGSSViewer.App
{
    // Keep the native rig as the animation/camera target. Never rebind the song's clip.
    sealed class GuestRig : IDisposable
    {
        readonly Transform driver, model, hip, sourceHip, head;
        readonly Vector3 headForwardLocal;
        readonly Renderer[] hidden;
        readonly Renderer[] guestRenderers;
        readonly Renderer[] umaCheekRenderers;
        readonly Material[] materials;
        readonly float[] baseShadows;
        readonly List<(Transform from, Transform to, Quaternion offset)> joints = new();
        readonly List<ForearmTwistLink> forearmTwists = new();
        readonly GuestFace faceController;
        readonly GuestSprings springRig;

        readonly struct ForearmTwistLink
        {
            public readonly Transform Elbow;
            public readonly Transform Wrist;
            public readonly Transform TwistBone;
            public readonly Quaternion WristRestLocal;
            public readonly Quaternion TwistRestLocal;
            public readonly float Weight;

            public ForearmTwistLink(Transform elbow, Transform wrist, Transform twistBone,
                Quaternion wristRestLocal, Quaternion twistRestLocal, float weight)
            {
                Elbow = elbow;
                Wrist = wrist;
                TwistBone = twistBone;
                WristRestLocal = wristRestLocal;
                TwistRestLocal = twistRestLocal;
                Weight = weight;
            }
        }
        readonly List<(Transform from, Transform to, Vector3 origin, Vector3 rest)> mouthBones = new();
        readonly List<(Transform bone, Vector3 rest, float closedY, int side)> eyelids = new();
        readonly (Transform top, Transform bottom, float gap)[] eyes = new (Transform, Transform, float)[2];
        readonly float faceScale = 1f;
        readonly Vector3 hipOffset;
        readonly float height;
        readonly bool isUma;
        readonly int hiddenGearCount;
        bool visible = true;

        public GameObject ModelRoot => model ? model.gameObject : null;
        public string CurrentColorSetId => model ? model.GetComponent<UmaModelResources>()?.CurrentColorSetId : null;
        public string Summary => $"joints={joints.Count} twists={forearmTwists.Count} springs={springRig.DetailSummary} face={(faceController != null ? $"{faceController.Profile}({faceController.ChannelCount})" : (isUma ? $"Uma({mouthBones.Count}/{eyelids.Count})" : "none"))} parkedHidden={hiddenGearCount} palette={CurrentColorSetId ?? "none"}";

        public bool ApplyColorSet(string colorSetId) => isUma && model && UmaModels.ApplyColorSet(model.gameObject, colorSetId);

        // UmaViewer OfflineLiveVisual.Tint: keep peak brightness while scaling saturated stage cast.
        public static Color BlendStageTint(Color light, float amount)
        {
            if (amount >= 1f) return light;
            float peak = light.maxColorComponent;
            return Color.Lerp(new Color(peak, peak, peak, light.a), light, Mathf.Clamp01(amount));
        }

        static string Key(string name)
        {
            string k = name.Replace(" ", "").Replace("_", "").ToLowerInvariant();
            // Normalize secondary 3ds Max Biped prefixes (e.g. ZZZ Aria Robot's "Bip002*") to "bip001".
            if (k.Length >= 6 && k.StartsWith("bip00", StringComparison.Ordinal) && k[5] >= '2' && k[5] <= '9')
                k = "bip001" + k.Substring(6);
            else if (k.Length >= 5 && k.StartsWith("bip0", StringComparison.Ordinal) && k[4] >= '1' && k[4] <= '9')
                k = "bip001" + k.Substring(5);
            return k;
        }
        static Dictionary<string, Transform> Bones(Transform t) => t.GetComponentsInChildren<Transform>(true)
            .GroupBy(b => Key(b.name)).ToDictionary(g => g.Key, g => g.First());

        static bool IsDedicatedGuestShader(Shader shader)
        {
            if (!shader) return false;
            string n = shader.name;
            return n == "CGSS/GuestGmdl" || n == "CGSS/GuestZzz" || n == "CGSS/GuestGenshin" || n == "CGSS/GuestSekai" || n == "CGSS/GuestToon";
        }

        public GuestRig(CharacterBuilder builder, GameObject guest, bool uma)
        {
            isUma = uma;
            var body = builder.Body;
            driver = body.transform;
            model = guest.transform;
            var src = Bones(driver);
            var dst = Bones(model);
            Transform Find(params string[] names) => names.Select(n => dst.GetValueOrDefault(n)).FirstOrDefault(b => b);

            var links = new List<(string key, Transform a, Transform b)>();
            var srcByKey = new Dictionary<string, Transform>(StringComparer.Ordinal);
            var mappedByKey = new Dictionary<string, Transform>(StringComparer.Ordinal);
            Transform Map(string name, params string[] aliases) => Link(name, Find(aliases));
            Transform Link(string name, Transform target)
            {
                if (target && src.TryGetValue(name, out var source))
                {
                    links.Add((name, source, target));
                    srcByKey[name] = source;
                    mappedByKey[name] = target;
                }
                return target;
            }

            // Detect StarRail-style naming (Root_M + Scapula_L + Shoulder_L) so Shoulder_L maps to Arm_L, not Shoulder_L twice.
            bool starRailStyle = dst.ContainsKey("scapulal") || dst.ContainsKey("scapular");

            hip = Map("hip", "hip", "rootm", "bip001pelvis", "pelvis");
            Map("waist", "waist", "spine1m", "bip001spine", "spine01");
            Map("spine", "spine", "spine2m", "bip001spine1", "spine02");
            Map("chest", "chest", "chestm", "bip001spine2", "spine03");
            Map("neck", "neck", "neckm", "bip001neck", "neck01");
            head = Map("head", "head", "headm", "bip001head");
            string[] fingerDigits = { "thumb", "index", "middle", "ring", "pinky" };
            foreach (string side in new[] { "l", "r" })
            {
                string sekaiPrefix = side == "l" ? "left" : "right";
                void Limb(string name, string rail, string bip, string silver)
                {
                    if (starRailStyle)
                        Map(name + side, rail + side, name + side, sekaiPrefix + name, "bip001" + side + bip, silver + side);
                    else
                        Map(name + side, name + side, sekaiPrefix + name, rail + side, "bip001" + side + bip, silver + side);
                }
                void Bend(string upper, string joint, string bip, string silver, string tip, string end)
                {
                    var distal = Find(tip + side, sekaiPrefix + tip, "bip001" + side + end, end + side);
                    if (!distal || !mappedByKey.TryGetValue(upper + side, out var start) || !distal.IsChildOf(start)) return;

                    // Billy's weighted Elbow_L and knee_L are side branches, not hand/foot ancestors.
                    string[] aliases = { joint + side, sekaiPrefix + joint, "bip001" + side + bip, silver + side };
                    for (var bone = distal.parent; bone && bone != start; bone = bone.parent)
                    {
                        if (!aliases.Contains(Key(bone.name))) continue;
                        Link(joint + side, bone);
                        Link(tip + side, distal);
                        return;
                    }
                }
                Limb("shoulder", "scapula", "clavicle", "clavicle");
                Limb("arm", "shoulder", "upperarm", "upperarm");
                Bend("arm", "elbow", "forearm", "lowerarm", "wrist", "hand");

                // Map all 15 finger joints per hand in strict parent-before-child order,
                // scoped beneath the mapped wrist so duplicate face-helper rigs are never picked up.
                if (mappedByKey.TryGetValue("wrist" + side, out var wristBone))
                {
                    var handBones = Bones(wristBone);
                    Transform FindInHand(params string[] names)
                    {
                        foreach (string n in names)
                            if (!string.IsNullOrEmpty(n) && handBones.TryGetValue(n, out var found) && found != wristBone)
                                return found;
                        return null;
                    }
                    for (int fi = 0; fi < fingerDigits.Length; fi++)
                    {
                        string digit = fingerDigits[fi];
                        for (int seg = 1; seg <= 3; seg++)
                        {
                            string canonicalKey = digit + "0" + seg + side;
                            // CGSS rigs spell Index_01 as "Iindex_01_L/R" (double I).
                            Transform srcFinger = null;
                            if (digit == "index" && seg == 1)
                                src.TryGetValue("iindex01" + side, out srcFinger);
                            if (!srcFinger)
                                src.TryGetValue(canonicalKey, out srcFinger);
                            if (!srcFinger) continue;

                            string bipName = "bip001" + side + "finger" + fi + (seg == 1 ? "" : (seg - 1).ToString());
                            // Genshin Impact tall male rigs name thumb bones "DMZ L 01/02/03" & "DMZ R 01/02/03".
                            string dmzName = digit == "thumb" ? ("dmz" + side + "0" + seg) : null;
                            string sekaiName = sekaiPrefix + digit + "0" + seg;
                            string sekaiShort = sekaiPrefix + digit + seg;
                            string mixamoName = sekaiPrefix + "hand" + digit + seg;
                            string mixamoPad = sekaiPrefix + "hand" + digit + "0" + seg;
                            string railName = digit + "finger" + seg + side;
                            string shortName = digit + seg + side;
                            string littleName = digit == "pinky" ? ("little0" + seg + side) : null;
                            string littleSekai = digit == "pinky" ? (sekaiPrefix + "little0" + seg) : null;
                            string littleShort = digit == "pinky" ? (sekaiPrefix + "little" + seg) : null;
                            string typoName = (digit == "index" && seg == 1) ? ("iindex01" + side) : null;
                            var dstFinger = FindInHand(canonicalKey, typoName, sekaiName, sekaiShort, mixamoName, mixamoPad,
                                railName, bipName, dmzName, shortName, littleName, littleSekai, littleShort);
                            if (!dstFinger) break;

                            links.Add((canonicalKey, srcFinger, dstFinger));
                            srcByKey[canonicalKey] = srcFinger;
                            mappedByKey[canonicalKey] = dstFinger;
                        }
                    }
                }

                Limb("thigh", "hip", "thigh", "thigh");
                Bend("thigh", "knee", "calf", "calf", "ankle", "foot");
                Limb("toe", "toes", "toe0", "ball");
            }
            if (!hip || !head || !src.TryGetValue("hip", out sourceHip) || !src.ContainsKey("head") ||
                !mappedByKey.ContainsKey("anklel") || !mappedByKey.ContainsKey("ankler") || links.Count < 14)
                throw new InvalidDataException($"Unsupported skeleton: {links.Count} mapped bones");

            Transform Target(string key) => mappedByKey[key];
            var left = Target("anklel");
            var right = Target("ankler");
            var axis = Vector3.ProjectOnPlane(right.position - left.position, Vector3.up);
            var nativeAxis = Vector3.ProjectOnPlane(src["ankler"].position - src["anklel"].position, Vector3.up);
            model.rotation = Quaternion.AngleAxis(Vector3.SignedAngle(axis, nativeAxis, Vector3.up), Vector3.up) * model.rotation;
            height = src["head"].position.y - src["anklel"].position.y;
            float scale = height / (head.position.y - left.position.y);
            if (!(scale > .0001f && scale < 1000)) throw new InvalidDataException("Invalid rest height");
            model.localScale *= scale;
            var guestCenter = (left.position + right.position) * 0.5f;
            var srcCenter = (src["anklel"].position + src["ankler"].position) * 0.5f;
            model.position += new Vector3(
                srcCenter.x - guestCenter.x,
                Mathf.Min(src["anklel"].position.y, src["ankler"].position.y) - Mathf.Min(left.position.y, right.position.y),
                srcCenter.z - guestCenter.z);
            hipOffset = driver.InverseTransformVector(hip.position - sourceHip.position);

            // Genshin Impact attaches +PelvisTwist* (and its skirt/zipper/buns children) as siblings
            // of Bip001 Pelvis under Bip001. Reparent them under hip before posing so they translate
            // and rotate with the pelvis instead of staying anchored at the slot origin.
            if (hip.parent && hip.parent != model && string.Equals(hip.parent.name, "Bip001", StringComparison.OrdinalIgnoreCase))
            {
                var hipSiblings = new List<Transform>();
                for (int ci = 0; ci < hip.parent.childCount; ci++)
                {
                    var sib = hip.parent.GetChild(ci);
                    if (sib && sib != hip && sib.name.StartsWith("+", StringComparison.Ordinal))
                        hipSiblings.Add(sib);
                }
                foreach (var sib in hipSiblings) sib.SetParent(hip, true);
            }

            // Capture head forward direction in aligned rest pose for ZZZ / Sekai directional face shadow maps.
            Vector3 restFwd = Vector3.zero;
            if (src.TryGetValue("toel", out var tl) && src.TryGetValue("anklel", out var al)) restFwd += tl.position - al.position;
            if (src.TryGetValue("toer", out var tr) && src.TryGetValue("ankler", out var ar)) restFwd += tr.position - ar.position;
            restFwd.y = 0f;
            restFwd = restFwd.sqrMagnitude > 1e-6f ? restFwd.normalized : driver.forward;
            headForwardLocal = head.InverseTransformDirection(restFwd);

            foreach (var (key, a, b) in links)
            {
                Quaternion rest = b.rotation;
                // Align A-pose arms, forearms, palm frames, and finger rest curl with CGSS's T-pose
                // in strict parent-before-child order so hands curl cleanly without twisting.
                if (key == "arml" || key == "armr" || key == "elbowl" || key == "elbowr")
                {
                    string side = key.EndsWith("l", StringComparison.Ordinal) ? "l" : "r";
                    string end = (key.StartsWith("arm", StringComparison.Ordinal) ? "elbow" : "wrist") + side;
                    if (srcByKey.TryGetValue(end, out var srcEnd) && mappedByKey.TryGetValue(end, out var dstEnd))
                    {
                        Vector3 fromDir = dstEnd.position - b.position;
                        Vector3 toDir = srcEnd.position - a.position;
                        if (fromDir.sqrMagnitude > 1e-6f && toDir.sqrMagnitude > 1e-6f)
                            rest = Quaternion.FromToRotation(fromDir, toDir) * rest;
                    }
                }
                else if (key == "wristl" || key == "wristr")
                {
                    string side = key.EndsWith("l", StringComparison.Ordinal) ? "l" : "r";
                    if (srcByKey.TryGetValue("middle01" + side, out var sMid) && mappedByKey.TryGetValue("middle01" + side, out var dMid))
                    {
                        Vector3 dFwd = dMid.position - b.position;
                        Vector3 sFwd = sMid.position - a.position;
                        if (dFwd.sqrMagnitude > 1e-6f && sFwd.sqrMagnitude > 1e-6f)
                        {
                            Quaternion turn = Quaternion.identity;
                            bool framed = false;
                            if (srcByKey.TryGetValue("index01" + side, out var sIdx) && mappedByKey.TryGetValue("index01" + side, out var dIdx) &&
                                srcByKey.TryGetValue("pinky01" + side, out var sPnk) && mappedByKey.TryGetValue("pinky01" + side, out var dPnk))
                            {
                                Vector3 dUp = Vector3.Cross(dFwd, dIdx.position - dPnk.position);
                                Vector3 sUp = Vector3.Cross(sFwd, sIdx.position - sPnk.position);
                                if (dUp.sqrMagnitude > 1e-6f && sUp.sqrMagnitude > 1e-6f)
                                {
                                    turn = Quaternion.LookRotation(sFwd, sUp) * Quaternion.Inverse(Quaternion.LookRotation(dFwd, dUp));
                                    framed = Quaternion.Angle(Quaternion.identity, turn) < 135f;
                                }
                            }
                            if (!framed)
                            {
                                turn = Quaternion.FromToRotation(dFwd, sFwd);
                                framed = Quaternion.Angle(Quaternion.identity, turn) < 75f;
                            }
                            if (framed) rest = turn * rest;
                        }
                    }
                }
                else if (TryNextFingerSegment(key, out string nextKey) &&
                         srcByKey.TryGetValue(nextKey, out var srcNext) &&
                         mappedByKey.TryGetValue(nextKey, out var dstNext))
                {
                    Vector3 fromDir = dstNext.position - b.position;
                    Vector3 toDir = srcNext.position - a.position;
                    if (fromDir.sqrMagnitude > 1e-6f && toDir.sqrMagnitude > 1e-6f)
                    {
                        Quaternion turn = Quaternion.FromToRotation(fromDir, toDir);
                        if (Quaternion.Angle(Quaternion.identity, turn) < 75f)
                            rest = turn * rest;
                    }
                }
                else if (TryPrevFingerSegment(key, out string prevKey) &&
                         b.childCount == 1 &&
                         srcByKey.TryGetValue(prevKey, out var srcPrev))
                {
                    Vector3 fromDir = b.GetChild(0).position - b.position;
                    Vector3 toDir = a.position - srcPrev.position;
                    if (fromDir.sqrMagnitude > 1e-6f && toDir.sqrMagnitude > 1e-6f)
                    {
                        Quaternion turn = Quaternion.FromToRotation(fromDir, toDir);
                        if (Quaternion.Angle(Quaternion.identity, turn) < 60f)
                            rest = turn * rest;
                    }
                }

                b.rotation = rest;
                joints.Add((a, b, Quaternion.Inverse(a.rotation) * rest));
            }

            // Bind forearm roll twist helper bones (StarRail ElbowPart1, SilverPalace lowerarm_twist_01,
            // WuWa Bip001ForeTwist1, ZZZ Skn_ForeArm_Twist02/03) so wrist rotations don't pinch forearms.
            foreach (string side in new[] { "l", "r" })
            {
                if (!mappedByKey.TryGetValue("elbow" + side, out var elbowBone) ||
                    !mappedByKey.TryGetValue("wrist" + side, out var wristBone) ||
                    wristBone.parent != elbowBone)
                    continue;
                BindForearmTwists(elbowBone, wristBone, side);
            }

            var renderers = guest.GetComponentsInChildren<Renderer>(true);
            var linkedSet = new HashSet<Transform>(links.Select(p => p.b));
            foreach (var tw in forearmTwists) linkedSet.Add(tw.TwistBone);

            // Hide combat weapons parked near the floor under the pelvis (e.g. Star Rail Weapon meshes).
            if (mappedByKey.TryGetValue("kneel", out var kneeL) && mappedByKey.TryGetValue("kneer", out var kneeR))
                hiddenGearCount = HideParkedGear(hip, kneeL, kneeR, linkedSet, renderers);
            umaCheekRenderers = uma
                ? renderers.Where(r => r && r.name.IndexOf("Cheek", StringComparison.OrdinalIgnoreCase) >= 0).ToArray()
                : Array.Empty<Renderer>();
            guestRenderers = renderers.Where(r => r && r.enabled && !r.forceRenderingOff && !umaCheekRenderers.Contains(r)).ToArray();

            materials = renderers.SelectMany(r => r.sharedMaterials).Where(m => m).Distinct().ToArray();
            baseShadows = new float[materials.Length];
            var toonShader = Resources.Load<Shader>("GuestToon") ?? Shader.Find("CGSS/GuestToon");
            if (!toonShader || !toonShader.isSupported) throw new InvalidDataException("Missing GuestToon shader");
            var umaRes = uma ? guest.GetComponent<UmaModelResources>() : null;

            for (int mi = 0; mi < materials.Length; mi++)
            {
                var mat = materials[mi];
                // Preserve dedicated game shaders already bound by GmdlModels (GuestGmdl/GuestZzz) or SekaiModels (GuestSekai).
                if (!uma && IsDedicatedGuestShader(mat.shader))
                {
                    baseShadows[mi] = mat.HasProperty("_Shadows") ? mat.GetFloat("_Shadows") : 1f;
                    continue;
                }

                int queue = mat.renderQueue;
                string mkey = Key(mat.name);
                UmaMaterialOverride ov = null;
                umaRes?.Overrides.TryGetValue(mat, out ov);

                bool isCheek = uma && (ov?.IsCheek == true || mkey.Contains("cheek"));
                bool umaAlpha = uma && !isCheek && mkey.Contains("alpha");
                bool fade = !isCheek && (umaAlpha || queue >= 3000 || mat.GetTag("RenderType", false) == "Transparent");
                bool cut = !isCheek && !fade && (mat.IsKeywordEnabled("_ALPHATEST_ON") || mat.GetTag("RenderType", false) == "TransparentCutout");
                bool face = mkey.Contains("face") || mkey.Contains("eye") || mkey.Contains("mayu") || isCheek;
                bool isEye = mkey.Contains("eye");
                bool isMayu = mkey.Contains("mayu");

                Texture mainTex = ov?.MainTex ?? (mat.HasProperty("_MainTex") ? mat.GetTexture("_MainTex") : null);
                Texture toonMap = ov?.ToonMap ?? (uma && mat.HasProperty("_ToonMap") ? mat.GetTexture("_ToonMap") : null);
                Texture tripleMask = ov?.TripleMaskMap ?? (uma && mat.HasProperty("_TripleMaskMap") ? mat.GetTexture("_TripleMaskMap") : null);
                Texture optionMask = ov?.OptionMaskMap ?? (uma && mat.HasProperty("_OptionMaskMap") ? mat.GetTexture("_OptionMaskMap") : null);
                Texture envMap = ov?.EnvMap ?? (uma && mat.HasProperty("_EnvMap") ? mat.GetTexture("_EnvMap") : null);
                Texture emissiveTex = ov?.EmissiveTex ?? (uma && mat.HasProperty("_EmissiveTex") ? mat.GetTexture("_EmissiveTex") : null);
                Texture maskTex = ov?.MaskColorTex ?? (uma && mat.HasProperty("_MaskColorTex") ? mat.GetTexture("_MaskColorTex") : null);
                Texture eyeHi = ov?.High0Tex ?? (uma && isEye && mat.HasProperty("_High0Tex") ? mat.GetTexture("_High0Tex") : null);
                Texture zekkenTex = ov?.ZekkenNumberTex;

                mat.shader = toonShader;

                if (isCheek)
                {
                    if (mainTex) mat.SetTexture("_MainTex", mainTex);
                    mat.color = Color.white;
                    mat.renderQueue = 2490;
                    mat.SetOverrideTag("RenderType", "Transparent");
                    mat.SetFloat("_Mode", 3f);
                    mat.SetFloat("_CheekRate", mainTex ? 0.65f : 0f);
                    mat.SetFloat("_UseOutline", 0f);
                    mat.SetFloat("_Shadows", 0f);
                    mat.SetInt("_ZWrite", 0);
                    mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.DstColor);
                    mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.Zero);
                    mat.SetInt("_Cull", 0);
                    baseShadows[mi] = 0f;
                    continue;
                }

                // Built-in camera depth skips queues above 2500, even with a ShadowCaster pass.
                bool garment = umaAlpha && !face;
                mat.renderQueue = garment ? 2500 : uma && isMayu ? Mathf.Max(queue, 2000) + 2 : queue;
                if (garment) mat.SetOverrideTag("RenderType", "TransparentCutout");
                else if (fade) mat.SetOverrideTag("RenderType", "Transparent");
                else if (cut) mat.SetOverrideTag("RenderType", "TransparentCutout");

                if (mainTex) mat.SetTexture("_MainTex", mainTex);
                if (toonMap) mat.SetTexture("_ToonMap", toonMap);
                if (tripleMask) mat.SetTexture("_TripleMaskMap", tripleMask);
                if (optionMask) mat.SetTexture("_OptionMaskMap", optionMask);
                if (envMap) mat.SetTexture("_EnvMap", envMap);
                if (emissiveTex) mat.SetTexture("_EmissiveTex", emissiveTex);
                if (eyeHi && isEye) mat.SetTexture("_High0Tex", eyeHi);
                if (zekkenTex) mat.SetTexture("_ZekkenNumberTex", zekkenTex);

                bool useOpt = uma && optionMask != null && (ov == null || ov.UseOptionMaskMap != 0f);
                bool useTripleCut = uma && tripleMask != null && !fade && !face && (cut || (ov != null && ov.Cutoff > 0.01f && ov.Cutoff < 0.99f));
                bool useOutline = uma && !fade && !isEye && !isMayu && !(ov?.IsNoLine ?? false) && (ov == null || ov.OutlineWidth > 0.01f);

                mat.SetFloat("_Shade", toonMap ? 1f : 0f);
                mat.SetFloat("_UseTripleMask", uma && tripleMask ? 1f : 0f);
                mat.SetFloat("_TripleMaskCutout", useTripleCut ? 1f : 0f);
                mat.SetFloat("_UseOptionMaskMap", useOpt ? 1f : 0f);
                mat.SetFloat("_HasEnvMap", uma && envMap ? 1f : 0f);
                mat.SetFloat("_HasEmissive", uma && emissiveTex ? 1f : 0f);
                mat.SetFloat("_UseOutline", useOutline ? 1f : 0f);
                mat.SetFloat("_Face", face ? 1f : 0f);
                mat.SetFloat("_Mode", fade ? 2f : cut ? 1f : 0f);
                mat.SetFloat("_EyeHi", eyeHi && isEye ? 1f : 0f);
                mat.SetFloat("_UseZekken", zekkenTex ? 1f : 0f);
                mat.SetFloat("_Shadows", 1f);
                baseShadows[mi] = 1f;

                if (ov != null)
                {
                    mat.SetFloat("_EnvRate", ov.EnvRate);
                    mat.SetFloat("_EnvBias", ov.EnvBias);
                    mat.SetFloat("_EmissiveIntensity", ov.EmissiveIntensity);
                    mat.SetFloat("_SpecularPower", ov.SpecularPower);
                    mat.SetFloat("_RimStep", ov.RimStep);
                    mat.SetFloat("_RimFeather", Mathf.Max(0.001f, ov.RimFeather));
                    mat.SetFloat("_OutlineWidth", ov.OutlineWidth);
                    if (ov.Cutoff > 0.001f) mat.SetFloat("_Cutoff", ov.Cutoff);
                    mat.SetColor("_SpecularColor", ov.SpecularColor);
                    mat.SetColor("_RimColor", ov.RimColor);
                    mat.SetColor("_EmissiveColor", ov.EmissiveColor);
                    mat.SetColor("_OutlineColor", ov.OutlineColor);
                }

                if (ov?.ColorSet != null && maskTex)
                    UmaModels.ApplyColorSetToMaterial(mat, maskTex, ov.ColorSet);
                else
                    mat.SetFloat("_UseMaskColor", 0f);

                if (uma)
                {
                    mat.color = Color.white;
                    mat.SetInt("_ZWrite", fade ? 0 : 1);
                    mat.SetInt("_SrcBlend", fade ? 5 : 1);
                    mat.SetInt("_DstBlend", fade ? 10 : 0);
                }
            }

            foreach (var skin in renderers.OfType<SkinnedMeshRenderer>())
                skin.updateWhenOffscreen = true;

            faceController = uma ? null : GuestFace.Bind(renderers);

            // Sample the hidden idol's final pose, including fades, winks and follower blinks.
            bool hasFace = builder.Face?.ApplyPreset("normal") == true;
            if (hasFace && uma && src.TryGetValue("eyel", out var leftEye) && src.TryGetValue("eyer", out var rightEye) && Find("eyel") && Find("eyer"))
            {
                float span = Vector3.Distance(leftEye.localPosition, rightEye.localPosition);
                if (span > .001f) faceScale = Vector3.Distance(Find("eyel").localPosition, Find("eyer").localPosition) / span;
            }
            for (int side = 0; side < 2; side++)
            {
                string suffix = side == 0 ? "l" : "r";
                if (hasFace && src.TryGetValue("eyeup01" + suffix, out var top) && src.TryGetValue("eyebottom" + suffix, out var bottom))
                    eyes[side] = (top, bottom, top.localPosition.y - bottom.localPosition.y);
                if (!uma) continue;
                var upper = Find("eyeup02" + suffix);
                var lower = Find("eyebottom02" + suffix);
                if (!upper || !lower || upper.parent != lower.parent) continue;
                float line = Mathf.Lerp(lower.localPosition.y, upper.localPosition.y, .35f);
                foreach (var (key, lid) in dst)
                {
                    if (lid.parent != upper.parent || !key.EndsWith(suffix, StringComparison.Ordinal)) continue;
                    if (key.StartsWith("eyeup") || key.StartsWith("eyebottom") || key.StartsWith("eyemiddle") || key.StartsWith("eyelashes"))
                        eyelids.Add((lid, lid.localPosition, line, side));
                }
            }

            if (uma && hasFace)
            {
                foreach (var b in model.GetComponentsInChildren<Transform>(true))
                {
                    string k = Key(b.name);
                    if (k.Contains("ctrl") || k.Contains("locator") || k.Contains("base")) continue;
                    // CGSS parks teeth behind the head for open vowels. On Uma, move
                    // each dental arch with its lip instead of copying that teleport.
                    if (k == "toothup") k = "mouthup01c";
                    if (k == "toothbottom") k = "mouthbottom01c";
                    if ((k.StartsWith("mouthup") || k.StartsWith("mouthbottom") || k.StartsWith("mouthmiddle")) &&
                        src.TryGetValue(k.Replace("03", "02"), out var lip))
                        mouthBones.Add((lip, b, lip.localPosition, b.localPosition));
                }
            }

            springRig = new GuestSprings(model, linkedSet, mappedByKey, height, uma);

            hidden = body.GetComponentsInChildren<Renderer>(true).Where(r => !r.forceRenderingOff).ToArray();
            foreach (var r in hidden) r.forceRenderingOff = true;
            Pose(0, false, Color.white, new Vector3(0.28f, 0.52f, 0.80f).normalized);
        }

        // Port of UmaViewer OfflineLiveAttachments.HideParkedGear: hide combat weapons parked
        // under the pelvis near the floor while preserving skirts, coats, and tails.
        static int HideParkedGear(Transform hip, Transform kneeL, Transform kneeR, HashSet<Transform> mapped, Renderer[] parts)
        {
            if (parts == null || parts.Length < 2 || !hip || !kneeL || !kneeR) return 0;
            Vector3 left = kneeL.position - hip.position;
            Vector3 right = kneeR.position - hip.position;
            Vector3 down = (left + right).normalized;
            float knee = Mathf.Max(Vector3.Dot(left, down), Vector3.Dot(right, down));
            if (!(knee > 0f)) return 0;

            var parked = new HashSet<Transform>();
            bool HasMappedDescendant(Transform branch)
            {
                foreach (var joint in mapped)
                    if (joint && joint.IsChildOf(branch)) return true;
                return false;
            }
            foreach (Transform branch in hip)
            {
                if (!(Vector3.Dot(branch.position - hip.position, down) > knee)) continue;
                if (!HasMappedDescendant(branch)) parked.Add(branch);
            }
            // Also detect Biped cutscene/combat prop anchors (e.g. ZZZ "Bip001 Prop1/Prop2" under hands)
            // that hold off-body props parked on the floor or away from the character.
            foreach (var node in hip.GetComponentsInChildren<Transform>(true))
            {
                if (!node || node == hip) continue;
                string k = Key(node.name);
                if ((k.StartsWith("bip001prop", StringComparison.Ordinal) || k.StartsWith("weaponprop", StringComparison.Ordinal)) &&
                    !HasMappedDescendant(node))
                    parked.Add(node);
            }
            if (parked.Count == 0) return 0;

            var candidates = new List<(SkinnedMeshRenderer skin, HashSet<Transform> roots)>();
            var shared = new HashSet<Transform>();
            bool body = false;
            foreach (var part in parts)
            {
                if (!(part is SkinnedMeshRenderer skin) || !skin.sharedMesh || !skin.sharedMesh.isReadable) continue;
                var weights = skin.sharedMesh.GetAllBoneWeights();
                if (weights.Length == 0) continue;
                var bones = skin.bones;
                if (bones == null || bones.Length == 0) continue;
                var seen = new bool[bones.Length];
                var roots = new HashSet<Transform>();
                bool mixed = false;
                foreach (var weight in weights)
                {
                    int index = weight.boneIndex;
                    if ((uint)index >= bones.Length) return 0;
                    if (seen[index]) continue;
                    seen[index] = true;
                    var node = bones[index];
                    while (node && !parked.Contains(node) && node != hip && node.parent != hip) node = node.parent;
                    if (node && parked.Contains(node)) roots.Add(node);
                    else mixed = true;
                }
                if (mixed)
                {
                    shared.UnionWith(roots);
                    body |= skin.enabled && !skin.forceRenderingOff && skin.gameObject.activeSelf;
                }
                else if (roots.Count != 0)
                {
                    candidates.Add((skin, roots));
                }
            }
            if (!body) return 0;
            int hiddenCount = 0;
            foreach (var item in candidates)
            {
                if (!item.roots.Overlaps(shared))
                {
                    item.skin.enabled = false;
                    hiddenCount++;
                }
            }
            return hiddenCount;
        }

        public void ResetSprings() => springRig.Reset();

        public void SetVisible(bool show)
        {
            if (visible == show) return;
            visible = show;
            foreach (var r in guestRenderers)
                if (r) r.enabled = show;
            if (!show)
                foreach (var r in umaCheekRenderers)
                    if (r) r.enabled = false;
        }

        public void Pose(float time, bool physics, Color tint, Vector3 keyLightDir,
            float stageTintAmount = 1f, bool syncFace = true, bool shadows = true,
            CuttTimeline.FacialState facialState = default, bool show = true)
        {
            if (!driver || !model) return;
            SetVisible(show);

            hip.position = sourceHip.position + driver.TransformVector(hipOffset);
            foreach (var (from, to, offset) in joints) to.rotation = from.rotation * offset;
            ApplyForearmTwists();

            float Blink(int side)
            {
                var (top, bottom, gap) = eyes[side];
                if (!syncFace || gap <= .001f) return 0f;
                return Mathf.Clamp01(1f - (top.localPosition.y - bottom.localPosition.y) / gap);
            }
            bool hasHeadBlink = eyes[0].gap > .001f && eyes[1].gap > .001f;
            float bL = Blink(0), bR = Blink(1);

            faceController?.Apply(syncFace ? facialState : default, bL, bR, hasHeadBlink);

            foreach (var (from, to, origin, rest) in mouthBones)
                to.localPosition = syncFace ? rest + Vector3.ClampMagnitude((from.localPosition - origin) * faceScale, height * 0.04f) : rest;

            foreach (var (bone, rest, closedY, side) in eyelids)
                bone.localPosition = new Vector3(rest.x, Mathf.Lerp(rest.y, closedY, side == 0 ? bL : bR), rest.z);

            if (umaCheekRenderers.Length > 0)
            {
                bool cheekOn = visible && syncFace &&
                    ((facialState.FaceCheekControl & 1) != 0
                        ? (facialState.FaceCheekControl & 2) != 0
                        : facialState.FaceFlag == 12);
                for (int i = 0; i < umaCheekRenderers.Length; i++)
                    if (umaCheekRenderers[i]) umaCheekRenderers[i].enabled = cheekOn;
            }

            Vector3 ldir = keyLightDir.sqrMagnitude > 1e-6f ? keyLightDir.normalized : new Vector3(0.28f, 0.52f, 0.80f).normalized;
            Vector4 lightVec = new Vector4(ldir.x, ldir.y, ldir.z, 0f);

            // Compute head-frame directional shadow parameters for ZZZ & Project SEKAI faces.
            Vector4 faceLight = new Vector4(1f, 0f, 0f, 0f);
            Vector3 headFwd = Vector3.ProjectOnPlane(head.TransformDirection(headForwardLocal), Vector3.up);
            Vector3 lightHoriz = Vector3.ProjectOnPlane(ldir, Vector3.up);
            if (headFwd.sqrMagnitude > 1e-6f && lightHoriz.sqrMagnitude > 1e-6f)
            {
                float angle = Vector3.SignedAngle(headFwd, lightHoriz, Vector3.up);
                faceLight = new Vector4(-Mathf.Sign(angle), Mathf.Abs(angle) / 180f, 0f, 0f);
            }

            Color finalTint = BlendStageTint(tint, stageTintAmount);
            for (int i = 0; i < materials.Length; i++)
            {
                var mat = materials[i];
                if (!mat) continue;
                mat.SetColor("_CharaColor", finalTint);
                mat.SetVector("_GuestLightDir", lightVec);
                if (mat.HasProperty("_FaceLight")) mat.SetVector("_FaceLight", faceLight);
                if (mat.HasProperty("_Shadows")) mat.SetFloat("_Shadows", shadows ? baseShadows[i] : 0f);
            }

            springRig.Step(time, physics);
        }

        static bool TryNextFingerSegment(string key, out string nextKey)
        {
            nextKey = null;
            if (string.IsNullOrEmpty(key) || key.Length < 4) return false;
            char side = key[key.Length - 1];
            if (side != 'l' && side != 'r') return false;
            string body = key.Substring(0, key.Length - 1);
            if (body.EndsWith("01", StringComparison.Ordinal))
            {
                string digit = body.Substring(0, body.Length - 2);
                if (digit == "thumb" || digit == "index" || digit == "middle" || digit == "ring" || digit == "pinky")
                {
                    nextKey = digit + "02" + side;
                    return true;
                }
            }
            else if (body.EndsWith("02", StringComparison.Ordinal))
            {
                string digit = body.Substring(0, body.Length - 2);
                if (digit == "thumb" || digit == "index" || digit == "middle" || digit == "ring" || digit == "pinky")
                {
                    nextKey = digit + "03" + side;
                    return true;
                }
            }
            return false;
        }

        static bool TryPrevFingerSegment(string key, out string prevKey)
        {
            prevKey = null;
            if (string.IsNullOrEmpty(key) || key.Length < 4) return false;
            char side = key[key.Length - 1];
            if (side != 'l' && side != 'r') return false;
            string body = key.Substring(0, key.Length - 1);
            if (!body.EndsWith("03", StringComparison.Ordinal)) return false;
            string digit = body.Substring(0, body.Length - 2);
            if (digit == "thumb" || digit == "index" || digit == "middle" || digit == "ring" || digit == "pinky")
            {
                prevKey = digit + "02" + side;
                return true;
            }
            return false;
        }

        void BindForearmTwists(Transform elbow, Transform wrist, string side)
        {
            var forearmNodes = Bones(elbow);
            Quaternion wristRestLocal = wrist.localRotation;
            void Add(string key, float weight)
            {
                if (!forearmNodes.TryGetValue(key, out var node) || !node || node == elbow || node == wrist) return;
                if (wrist.IsChildOf(node) || node.IsChildOf(wrist)) return;
                forearmTwists.Add(new ForearmTwistLink(elbow, wrist, node, wristRestLocal, node.localRotation, weight));
            }
            Add("elbowpart1" + side, 0.5f);             // Star Rail
            Add("lowerarmtwist01" + side, 0.5f);        // Silver Palace
            Add("bip001" + side + "foretwist1", 0.5f);  // Wuthering Waves
            Add("skn" + side + "forearmtwist02", 0.33f);// ZZZ
            Add("skn" + side + "forearmtwist03", 0.67f);// ZZZ
        }

        void ApplyForearmTwists()
        {
            for (int i = 0; i < forearmTwists.Count; i++)
            {
                var tw = forearmTwists[i];
                if (!tw.Elbow || !tw.Wrist || !tw.TwistBone || !tw.TwistBone.parent) continue;
                Vector3 axis = tw.Wrist.position - tw.Elbow.position;
                if (axis.sqrMagnitude < 1e-6f) continue;
                axis.Normalize();

                Quaternion restWorld = tw.Elbow.rotation * tw.WristRestLocal;
                Quaternion delta = tw.Wrist.rotation * Quaternion.Inverse(restWorld);
                Vector3 proj = Vector3.Project(new Vector3(delta.x, delta.y, delta.z), axis);
                float sq = proj.sqrMagnitude + delta.w * delta.w;
                if (sq < 1e-8f) continue;
                float inv = 1f / Mathf.Sqrt(sq);
                Quaternion twist = new Quaternion(proj.x * inv, proj.y * inv, proj.z * inv, delta.w * inv);
                if (twist.w < 0f) twist = new Quaternion(-twist.x, -twist.y, -twist.z, -twist.w);
                Quaternion weighted = Quaternion.Slerp(Quaternion.identity, twist, tw.Weight);
                tw.TwistBone.rotation = weighted * (tw.TwistBone.parent.rotation * tw.TwistRestLocal);
            }
        }

        public void Dispose()
        {
            foreach (var r in hidden) if (r) r.forceRenderingOff = false;
            if (model) { model.gameObject.SetActive(false); UnityEngine.Object.Destroy(model.gameObject); }
        }
    }
}
