using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;

namespace CGSSViewer.App
{
    /// <summary>
    /// Per-game hierarchical chain spring physics with anatomical body capsule/sphere
    /// colliders, gravity draping, and depth-weighted Verlet integration (ZZZ, StarRail,
    /// WuWa, SilverPalace, Genshin, Sekai, Uma, and custom GMDL rigs).
    /// Structural anchors (PT_SKIRT_*, PT_Majia*, *_Root, *_FIX*, skirt_JNT,
    /// *_main, Bip001*) stay fixed so clothes and sleeves never tear or invert.
    /// </summary>
    sealed class GuestSprings
    {
        const float TailBendDegrees = 70f;
        const float TailResponseSeconds = 0.065f;

        [Flags]
        enum ColliderGroup
        {
            None     = 0,
            LegL     = 1 << 0,
            LegR     = 1 << 1,
            CalfL    = 1 << 2,
            CalfR    = 1 << 3,
            Pelvis   = 1 << 4,
            Torso    = 1 << 5,
            Head     = 1 << 6,
            Neck     = 1 << 7,
            ArmL     = 1 << 8,
            ArmR     = 1 << 9,
            ForearmL = 1 << 10,
            ForearmR = 1 << 11,

            Legs   = LegL | LegR,
            Calves = CalfL | CalfR,
            Arms   = ArmL | ArmR,
        }

        enum ChainKind
        {
            Hair,
            Ear,
            Skirt,
            Sleeve,
            Cloth,
            Tail,
            Bust,
        }

        struct BodyCollider
        {
            public ColliderGroup Group;
            public Transform BoneA;
            public Transform BoneB;
            public Vector3 LocalOffsetA;
            public float ExtendA;
            public float RadiusA;
            public float RadiusB;
        }

        struct ColliderSnap
        {
            public ColliderGroup Group;
            public Vector3 A;
            public Vector3 B;
            public float RadiusA;
            public float RadiusB;
            public bool Valid;
        }

        static Regex Names(string pattern) => new Regex(@"\A(?:" + pattern + @")\z", RegexOptions.CultureInvariant);

        // --- ZZZ (PT_* and *_Root placement nodes are anchors only, never moving particles) ---
        static readonly Regex ZzzHair = Names("((Ctr|Skn)_[A-Za-z]+(_[A-Za-z]+)?_Hair[A-Za-z]*(_[A-Za-z]+)?|Ext_Hair_[A-Za-z]_[A-Za-z]+|Hair|Ctr_Accessories)_([0-9]+|New)");
        static readonly Regex ZzzSkirt = Names("((Ctr|Skn)_[A-Z](_[A-Z])?_(Skirt|Uniform|Belt)[A-Z]?(_[A-Z])?|Skn_Ornaments|Ext_SKIRT_[A-Z])_[0-9]+");
        static readonly Regex ZzzJacket = Names("(Ctr_[LMR]_Jac[A-Z]?|(Ext_Majia|Bn_MaJia)[A-Z]|Ctr_Tie|Skn_Badge|Skn_[LR]_Chest_Tape)_[0-9]+");
        static readonly Regex ZzzSleeve = Names("(Skn|Ctr)_[LR]_Sleeve[A-Z]?(_[A-Z])?_[0-9]+");
        static readonly Regex ZzzBow = Names("(Ctr_[LR]_Bowknot[A-Z]?|Skn_[LR]_(Foot|Leg)_Bow)_[0-9]+");
        static readonly Regex ZzzChain = Names("Tielian[A-Z]_[0-9]+");

        // --- Honkai: Star Rail (group joints like skirt_JNT, headwearM_JNT, ClothL_All_JNT stay fixed) ---
        static readonly Regex RailHair = Names("Hair[A-Z]+[0-9]+_JNT|([Hh]air(Part)?[A-Z]*|earring[A-Z]*|headwear[A-Z]|HatT)(_[a-zA-Z0-9]{1,3})*_[0-9]+_JNT");
        static readonly Regex RailSkirt = Names("([Ss]kirt(Part|Back|Front)?(Left|Right)?|[Rr]ibbon)[A-Z]*(_[A-Z]+)*_[0-9]+_JNT");
        static readonly Regex RailSleeve = Names("Sleeve[A-Z]+[0-9]*_JNT|(Sleeve|Cloth(Sec)?|[Rr]ibbon)[A-Z]+(_[a-z]|_End)?_[0-9]+_JNT");
        static readonly Regex RailOuter = Names("(Belt|Coat)[A-Z]+[0-9]+_JNT");
        static readonly Regex RailTrim = Names("sleeve[LR][0-9]+_JNT|(belt|[Rr]ibbon|FlowerRibbon|Coat)[A-Z]*(_[A-Za-z])*_[0-9]+_JNT");

        // --- Wuthering Waves (weighted-branch filtering avoids moving unused variant strands) ---
        static readonly Regex WuWaHair = Names("Hair(Long|F)_Bone[0-9]+|Bone_(Hair|Piao)[0-9]+(_[LMR])?");
        static readonly Regex WuWaCloth = Names("[LR]_Skirt_Bone[0-9]+|Bone_(Skirt|Piao)[0-9]+(_[LMR])?");
        static readonly Regex WuWaTrim = Names("Bone_Piao[0-9]+(_[LMR])?");

        // --- Silver Palace (*_main pivots stay fixed; *_end markers supply virtual tip direction/length) ---
        const string SilverSegment = "_[0-9]+(_[a-z]|_dn)*(_end)?";
        static readonly Regex SilverHair = Names("dyn_(hair([0-9]+|front2?|frontside|side|top|backside|back)?|pigtail)" + SilverSegment);
        static readonly Regex SilverCord = Names("dyn_(glassescord|eardrop)" + SilverSegment);
        static readonly Regex SilverSleeve = Names("dyn_(in|back|top|front)sleeve" + SilverSegment);
        static readonly Regex SilverStrap = Names("dyn_(shouldergirdle_[a-z]|sleeve)" + SilverSegment);
        static readonly Regex SilverSkirt = Names("dyn_(skirt([0-9]+|front|back|side|frontside|backside)|ribbon|acc|" +
            "(back|front|side|frontside)skirt(up)?|bow(up|dw)|string[a-z]|" +
            "(belt|front|[Il]ron)chain|(back|side|sideback|frontflower)acc)" + SilverSegment);

        // --- Genshin Impact (+Hair*, +Skirt*, +Hem*, +Ribbon*, +Bowknot*, +Sleeve*, +Tail*; structural +Twist/+Breast/+EyeBone/+ToothBone stay fixed) ---
        static readonly Regex GenshinHair = Names(@"\+(?:Hair|Ponytail|Braid|Ahoge|Ear|Ribbon|Hat|Hem|Bowknot|Pendant|Plume|Tassel)[A-Za-z0-9 _-]+");
        static readonly Regex GenshinCloth = Names(@"\+(?:Skirt|Hem|Dress|Coat|Cape|Cloak|Ribbon|Bowknot|Pendant|Sash|Sleeve|Collar|Tie|Scarf|Apron|Belt|Tassel|Ornament|Tail|Fur|Plume|Let|Cloth|Wing)[A-Za-z0-9 _-]+");

        // --- Project SEKAI ---
        static readonly Regex SekaiHair = Names("EX_(Left|Right)_BS_hair_[0-9]+");

        // --- Uma Musume (Sp_*, Ear_*, Hair_*, Tail_*, Skirt_*, Slv_*, Sleeve_*, Sode_*, Ribbon_*, Obi_*, Coat_*, Cape_*, Cloth_*) ---
        // Structural placement anchors (*_Ctrl, *_Root, *_Locator, *_Base) are excluded so children like Tail_Ctrl -> Sp_Hi_Tail0_B_00 bind cleanly.
        static readonly Regex UmaChain = Names("(?!.*(?:_Ctrl|_Root|_Locator|_Base)$)(Sp_|Ear_|Hair_|Tail_|Skirt_|Slv_|Sleeve_|Sode_|Ribbon_|Obi_|Coat_|Cape_|Cloth_).+");

        // --- Generic / Custom GMDL fallback (VRM, MMD, Blender, Unity generic rigs) ---
        static readonly Regex GenericExclude = new Regex(
            @"(?:^|[_\-\s])(?:root|main|fix|base|twist|breast|bust|boob|eye|brow|lash|lid|mouth|lip|jaw|tongue|tooth|teeth|cheek|nose|face|head|neck|spine|pelvis|hip|chest|clavicle|shoulder|arm|elbow|forearm|wrist|hand|finger|thumb|thigh|knee|calf|ankle|foot|toe|weapon|prop|ik|pole|target|shadow)(?:$|[_\-\s\d])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex GenericHair = new Regex(
            @"(?:hair|ponytail|twintail|pigtail|braid|ahoge|bangs?|fringe|kami|sidelock|chignon|ear(?:ring|drop)?|tassel|plume)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex GenericCloth = new Regex(
            @"(?:skirt|dress|hakama|ribbon|bowknot|cape|cloak|coat|jacket|scarf|tie|sash|obi|apron|tail|cloth|sleeve|slv|sode|hem|frill|pendant|ornament|strap|cord|chain|wing)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        readonly List<Chain> chains = new List<Chain>();
        readonly BodyCollider[] colliders;
        readonly ColliderSnap[] colliderSnaps;
        readonly float modelHeight;
        Chain tail;
        Quaternion[] tailTurns;
        float lastTime = float.NegativeInfinity;

        public int Count => chains.Count;

        public string DetailSummary
        {
            get
            {
                int h = 0, sk = 0, sl = 0, c = 0, t = 0, e = 0, b = 0;
                for (int i = 0; i < chains.Count; i++)
                {
                    switch (chains[i].Kind)
                    {
                        case ChainKind.Hair: h++; break;
                        case ChainKind.Skirt: sk++; break;
                        case ChainKind.Sleeve: sl++; break;
                        case ChainKind.Cloth: c++; break;
                        case ChainKind.Tail: t++; break;
                        case ChainKind.Ear: e++; break;
                        case ChainKind.Bust: b++; break;
                    }
                }
                return $"{chains.Count}(h:{h} sk:{sk} sl:{sl} c:{c} t:{t} e:{e} b:{b})";
            }
        }

        static (Regex chain, bool isCloth)? MatchRule(string anchor, string name, bool isUma)
        {
            if (anchor.Length >= 7 && anchor.StartsWith("Bip00", StringComparison.Ordinal) && anchor[5] >= '2' && anchor[5] <= '9')
                anchor = "Bip001" + anchor.Substring(6);

            // WuWa
            var wuwa = anchor switch
            {
                "Bip001Head" => (WuWaHair, false),
                "Bip001Pelvis" or "Bip001Spine" or "Bip001Spine1" or "Bip001Spine2" => (WuWaCloth, true),
                "Bip001Neck" or "Bip001LClavicle" or "Bip001RClavicle" or "Bip001LThigh" or "Bip001RThigh" or
                "Bip001LUpArmTwist" or "Bip001RUpArmTwist" or "Bone_Chest001_L" or "Bone_Chest001_R" or
                "Bip001LUpArmTwist1" or "Bip001RUpArmTwist1" or "Bip001LUpperArm" or "Bip001RUpperArm" or
                "Bip001LHand" or "Bip001RHand" or "Bone_Foot_L" or "Bone_Foot_R" => (WuWaTrim, true),
                _ => ((Regex, bool)?)null
            };
            if (wuwa.HasValue) return wuwa;

            // Silver Palace
            var silver = anchor switch
            {
                "dyn_hair_main" or "hair_main" => (SilverHair, false),
                "head" => (SilverCord, false),
                "lowerarm_l" or "lowerarm_r" => (SilverSleeve, true),
                "spine_01" or "clavicle_l" or "clavicle_r" => (SilverStrap, true),
                "skirt_main" => (SilverSkirt, true),
                _ => ((Regex, bool)?)null
            };
            if (silver.HasValue) return silver;

            // Honkai: Star Rail
            var rail = anchor switch
            {
                "Head_M" or "headwearM_JNT" or "Hat_00_JNT" => (RailHair, false),
                "Root_M" or "Skirt_JNT" or "skirt_JNT" => (RailSkirt, true),
                "ElbowPart1_L" or "ElbowPart1_R" or "Elbow_L" or "Elbow_R" or "ShoulderPart1_L" or "ShoulderPart1_R" or
                "breast_L" or "breast_R" or "ClothL_All_JNT" or "ClothR_All_JNT" => (RailSleeve, true),
                "Chest_M" or "Spine2_M" or "HipPart1_R" or "Scapula_R" => (RailOuter, true),
                "Spine1_M" or "Neck_M" or "Shoulder_L" or "Shoulder_R" or "ChestFower_R_00_JNT" or
                "ChestFower_L_00_JNT" or "ButterflyM_00_JNT" => (RailTrim, true),
                _ => ((Regex, bool)?)null
            };
            if (rail.HasValue) return rail;

            // Genshin Impact (+-prefixed dynamic chains under Bip001 or +anchor bones; check before ZZZ since both use Bip001 names)
            if (name.Length > 1 && name[0] == '+')
            {
                if (anchor == "Bip001 Head" || anchor.StartsWith("+Hat", StringComparison.Ordinal))
                    return (GenshinHair, false);
                if (anchor == "Bip001 Pelvis" || anchor == "Bip001 Spine" || anchor == "Bip001 Spine1" || anchor == "Bip001 Spine2" ||
                    anchor == "Bip001 Neck" || anchor == "Bip001 L Clavicle" || anchor == "Bip001 R Clavicle" ||
                    anchor == "Bip001 L UpperArm" || anchor == "Bip001 R UpperArm" ||
                    anchor == "Bip001 L Forearm" || anchor == "Bip001 R Forearm" ||
                    anchor == "Bip001 L Thigh" || anchor == "Bip001 R Thigh" ||
                    anchor == "Bip001 L Calf" || anchor == "Bip001 R Calf" ||
                    anchor.StartsWith("+PelvisTwist", StringComparison.Ordinal) ||
                    anchor.StartsWith("+VisionPelvis", StringComparison.Ordinal) ||
                    anchor.StartsWith("+Bowknot", StringComparison.Ordinal) ||
                    anchor.StartsWith("+FlycloakRoot", StringComparison.Ordinal))
                    return (GenshinCloth, true);
            }

            // Zenless Zone Zero
            var zzz = anchor switch
            {
                "Bip001 Head" or "Ctr_F_Hair_Root" or "Ctr_L_HairBF_Root" or "Ctr_R_HairBF_Root" => (ZzzHair, false),
                "Bip001 Pelvis" or "Bip001 Spine" or "Bip001 Spine1" => (ZzzSkirt, true),
                "Bip001 Spine2" => (ZzzJacket, true),
                "Bip001 L UpperArm" or "Bip001 R UpperArm" or "Bip001 L Forearm" or "Bip001 R Forearm" or
                "Skn_L_Sleeve_S" or "Skn_R_Sleeve_S" => (ZzzSleeve, true),
                "Bip001 L Foot" or "Bip001 R Foot" or "Skn_L_ForeArm_Twist03" or "Skn_R_ForeArm_Twist03" or
                "Skn_L_Thigh_Twist02" or "Skn_R_Thigh_Twist02" => (ZzzBow, false),
                "YaoDai_02" => (ZzzChain, false),
                _ when anchor.StartsWith("PT_SKIRT_", StringComparison.Ordinal) => (ZzzSkirt, true),
                _ when anchor.StartsWith("PT_Majia", StringComparison.Ordinal) => (ZzzJacket, true),
                _ => ((Regex, bool)?)null
            };
            if (zzz.HasValue) return zzz;

            // Project SEKAI
            if (name is "EX_Left_BS_hair_01" or "EX_Right_BS_hair_01")
                return (SekaiHair, false);

            // Uma Musume
            if (isUma && UmaChain.IsMatch(name) && !UmaChain.IsMatch(anchor))
            {
                string low = name.ToLowerInvariant();
                bool isCloth = low.Contains("skirt") || low.Contains("cloth") || low.Contains("coat") ||
                               low.Contains("cape") || low.Contains("slv") || low.Contains("sleeve") ||
                               low.Contains("sode") || low.Contains("ribbon") || low.Contains("obi");
                return (UmaChain, isCloth);
            }

            // Generic / Custom GMDL fallback (VRM, MMD, Blender, Unity, or non-standard game strands)
            if (!GenericExclude.IsMatch(name))
            {
                if (GenericHair.IsMatch(name) && (GenericExclude.IsMatch(anchor) || !GenericHair.IsMatch(anchor)))
                    return (GenericHair, false);
                if (GenericCloth.IsMatch(name) && (GenericExclude.IsMatch(anchor) || !GenericCloth.IsMatch(anchor)))
                    return (GenericCloth, true);
            }

            return null;
        }

        static string FindAncestorRole(Transform node, Dictionary<Transform, string> roleByTransform)
        {
            if (roleByTransform == null) return null;
            for (var cur = node ? node.parent : null; cur; cur = cur.parent)
            {
                if (roleByTransform.TryGetValue(cur, out string role))
                    return role;
            }
            return null;
        }

        static ChainKind ClassifyChain(string name, string anchor, string ancestorRole, bool defaultCloth)
        {
            string low = (name + "_" + anchor).ToLowerInvariant();
            string nameLow = name.ToLowerInvariant();

            if (nameLow.Contains("bust") || nameLow.Contains("breast") || nameLow.Contains("mune") ||
                nameLow.Contains("_bst") || nameLow.Contains("oppai"))
                return ChainKind.Bust;

            if (nameLow.Contains("ear") && !nameLow.Contains("earring") && !nameLow.Contains("eardrop") &&
                !nameLow.Contains("wear") && !nameLow.Contains("gear") && !nameLow.Contains("heart") &&
                !nameLow.Contains("pearl") && !nameLow.Contains("tear"))
                return ChainKind.Ear;

            if (nameLow.Contains("tail") && !nameLow.Contains("ponytail") && !nameLow.Contains("twintail") &&
                !nameLow.Contains("pigtail"))
                return ChainKind.Tail;

            if (low.Contains("sleeve") || low.Contains("slv") || low.Contains("sode") ||
                low.Contains("furisode") || low.Contains("cuff"))
                return ChainKind.Sleeve;

            if (low.Contains("skirt") || low.Contains("dress") || low.Contains("apron") ||
                low.Contains("hakama") || low.Contains("hem") || low.Contains("yukata") ||
                low.Contains("kimono") || low.Contains("frill") || low.Contains("pleat") ||
                low.Contains("loin") || low.Contains("tasset"))
                return ChainKind.Skirt;

            if (nameLow.Contains("hair") || nameLow.Contains("ponytail") || nameLow.Contains("twintail") ||
                nameLow.Contains("pigtail") || nameLow.Contains("braid") || nameLow.Contains("ahoge") ||
                nameLow.Contains("bang") || nameLow.Contains("fringe") || nameLow.Contains("kami") ||
                nameLow.Contains("sidelock") || nameLow.Contains("chignon"))
                return ChainKind.Hair;

            // Ancestor-based classification handles opaque bone names (e.g. Uma Sp_Ch_*, WuWa Bone_Piao*, HSR Cloth*_JNT).
            if (!string.IsNullOrEmpty(ancestorRole))
            {
                if (ancestorRole == "head")
                    return ChainKind.Hair;
                if (ancestorRole == "arml" || ancestorRole == "armr" ||
                    ancestorRole == "elbowl" || ancestorRole == "elbowr" ||
                    ancestorRole == "wristl" || ancestorRole == "wristr")
                    return ChainKind.Sleeve;
                if (ancestorRole == "hip" || ancestorRole == "waist" ||
                    ancestorRole == "thighl" || ancestorRole == "thighr")
                    return ChainKind.Skirt;
                if (ancestorRole == "spine" || ancestorRole == "chest" ||
                    ancestorRole == "neck" || ancestorRole == "shoulderl" || ancestorRole == "shoulderr")
                    return ChainKind.Cloth;
            }

            return defaultCloth ? ChainKind.Cloth : ChainKind.Hair;
        }

        static BodyCollider[] BuildColliders(Dictionary<string, Transform> mappedByKey, float height)
        {
            if (mappedByKey == null || mappedByKey.Count == 0)
                return Array.Empty<BodyCollider>();

            float h = Mathf.Clamp(height > 0.1f ? height : 1.3f, 0.5f, 2.5f);
            var list = new List<BodyCollider>(12);

            Transform Get(string k) => mappedByKey.TryGetValue(k, out var t) ? t : null;

            var hip = Get("hip");
            var waist = Get("waist");
            var spine = Get("spine");
            var chest = Get("chest");
            var head = Get("head");
            var thighL = Get("thighl");
            var thighR = Get("thighr");
            var kneeL = Get("kneel");
            var kneeR = Get("kneer");
            var ankleL = Get("anklel");
            var ankleR = Get("ankler");
            var armL = Get("arml");
            var armR = Get("armr");
            var elbowL = Get("elbowl");
            var elbowR = Get("elbowr");
            var wristL = Get("wristl");
            var wristR = Get("wristr");

            // Thigh capsules (extended slightly above thigh pivot to cover upper thigh/hip crease)
            if (thighL && kneeL)
                list.Add(new BodyCollider { Group = ColliderGroup.LegL, BoneA = thighL, BoneB = kneeL, ExtendA = 0.20f, RadiusA = 0.104f * h, RadiusB = 0.080f * h });
            if (thighR && kneeR)
                list.Add(new BodyCollider { Group = ColliderGroup.LegR, BoneA = thighR, BoneB = kneeR, ExtendA = 0.20f, RadiusA = 0.104f * h, RadiusB = 0.080f * h });

            // Calf capsules (for long skirts, yukatas, coats, tails)
            if (kneeL && ankleL)
                list.Add(new BodyCollider { Group = ColliderGroup.CalfL, BoneA = kneeL, BoneB = ankleL, ExtendA = 0.10f, RadiusA = 0.068f * h, RadiusB = 0.048f * h });
            if (kneeR && ankleR)
                list.Add(new BodyCollider { Group = ColliderGroup.CalfR, BoneA = kneeR, BoneB = ankleR, ExtendA = 0.10f, RadiusA = 0.068f * h, RadiusB = 0.048f * h });

            // Pelvis core sphere
            if (hip)
                list.Add(new BodyCollider { Group = ColliderGroup.Pelvis, BoneA = hip, BoneB = null, LocalOffsetA = Vector3.zero, RadiusA = 0.086f * h, RadiusB = 0.086f * h });

            // Torso capsule
            var torsoBase = waist ?? spine ?? hip;
            if (torsoBase && chest)
                list.Add(new BodyCollider { Group = ColliderGroup.Torso, BoneA = torsoBase, BoneB = chest, ExtendA = 0.05f, RadiusA = 0.082f * h, RadiusB = 0.090f * h });
            else if (chest)
                list.Add(new BodyCollider { Group = ColliderGroup.Torso, BoneA = chest, BoneB = null, RadiusA = 0.090f * h, RadiusB = 0.090f * h });

            // Head cranium sphere (centered slightly above head pivot toward world up in rest pose)
            if (head)
            {
                Vector3 headUpLocal = head.InverseTransformDirection(Vector3.up);
                list.Add(new BodyCollider
                {
                    Group = ColliderGroup.Head,
                    BoneA = head,
                    BoneB = null,
                    LocalOffsetA = headUpLocal * (0.055f * h),
                    RadiusA = 0.086f * h,
                    RadiusB = 0.086f * h,
                });
            }

            // Neck capsule
            if (chest && head)
                list.Add(new BodyCollider { Group = ColliderGroup.Neck, BoneA = chest, BoneB = head, ExtendA = 0f, RadiusA = 0.054f * h, RadiusB = 0.046f * h });

            // Upper arms & forearms
            if (armL && elbowL)
                list.Add(new BodyCollider { Group = ColliderGroup.ArmL, BoneA = armL, BoneB = elbowL, RadiusA = 0.042f * h, RadiusB = 0.035f * h });
            if (armR && elbowR)
                list.Add(new BodyCollider { Group = ColliderGroup.ArmR, BoneA = armR, BoneB = elbowR, RadiusA = 0.042f * h, RadiusB = 0.035f * h });
            if (elbowL && wristL)
                list.Add(new BodyCollider { Group = ColliderGroup.ForearmL, BoneA = elbowL, BoneB = wristL, RadiusA = 0.034f * h, RadiusB = 0.026f * h });
            if (elbowR && wristR)
                list.Add(new BodyCollider { Group = ColliderGroup.ForearmR, BoneA = elbowR, BoneB = wristR, RadiusA = 0.034f * h, RadiusB = 0.026f * h });

            return list.ToArray();
        }

        void UpdateColliderSnapshots()
        {
            for (int i = 0; i < colliders.Length; i++)
            {
                var c = colliders[i];
                if (!c.BoneA)
                {
                    colliderSnaps[i] = default;
                    continue;
                }
                Vector3 a = c.LocalOffsetA.sqrMagnitude > 1e-8f
                    ? c.BoneA.TransformPoint(c.LocalOffsetA)
                    : c.BoneA.position;
                Vector3 b = c.BoneB ? c.BoneB.position : a;
                if (c.BoneB && c.ExtendA > 0f)
                    a += (a - b) * c.ExtendA;

                colliderSnaps[i] = new ColliderSnap
                {
                    Group = c.Group,
                    A = a,
                    B = b,
                    RadiusA = c.RadiusA,
                    RadiusB = c.RadiusB,
                    Valid = true,
                };
            }
        }

        public GuestSprings(Transform model, HashSet<Transform> mappedBones, bool isUma)
            : this(model, mappedBones, null, 1.3f, isUma)
        {
        }

        public GuestSprings(Transform model, HashSet<Transform> mappedBones,
                            Dictionary<string, Transform> mappedByKey, float height, bool isUma)
        {
            modelHeight = Mathf.Clamp(height > 0.1f ? height : 1.3f, 0.5f, 2.5f);
            colliders = BuildColliders(mappedByKey, modelHeight);
            colliderSnaps = new ColliderSnap[colliders.Length];
            UpdateColliderSnapshots();

            if (!model) return;

            Dictionary<Transform, string> roleByTransform = null;
            if (mappedByKey != null && mappedByKey.Count > 0)
            {
                roleByTransform = new Dictionary<Transform, string>(mappedByKey.Count);
                foreach (var kv in mappedByKey)
                    if (kv.Value && !roleByTransform.ContainsKey(kv.Value))
                        roleByTransform[kv.Value] = kv.Key;
            }

            HashSet<Transform> weighted = null;
            var claimed = new HashSet<Transform>();

            foreach (var node in model.GetComponentsInChildren<Transform>(true))
            {
                if (!node || node == model || !node.parent) continue;
                if (claimed.Contains(node)) continue;
                if (mappedBones != null && mappedBones.Contains(node)) continue;

                string name = node.name;
                string anchor = node.parent.name;
                if (BindZzzTail(node, anchor, name, model, ref weighted)) continue;
                if (node.childCount == 0) continue;

                var rule = MatchRule(anchor, name, isUma);
                if (!rule.HasValue) continue;
                var (regex, isCloth) = rule.Value;
                if (!regex.IsMatch(name)) continue;

                bool isSilver = regex == SilverHair || regex == SilverCord || regex == SilverSleeve ||
                                regex == SilverStrap || regex == SilverSkirt;

                var active = regex == UmaChain || regex == SekaiHair ? null : (weighted ??= WeightedBranches(model));
                if (active != null && !active.Contains(node)) continue;

                string ancestorRole = FindAncestorRole(node, roleByTransform);
                var kind = ClassifyChain(name, anchor, ancestorRole, isCloth);
                float virtualEndScale = (isSilver || kind == ChainKind.Bust || kind == ChainKind.Ear)
                    ? 0f
                    : (kind == ChainKind.Skirt ? 1.25f : 0.80f);

                var particles = new List<Particle>();
                CollectParticles(node, -1, regex, active, mappedBones, isSilver, virtualEndScale, particles);
                if (particles.Count >= 2)
                {
                    chains.Add(new Chain(node, particles, kind, modelHeight, colliderSnaps));
                    for (int pi = 0; pi < particles.Count; pi++)
                        if (particles[pi].Transform) claimed.Add(particles[pi].Transform);
                }
            }
        }

        static bool IsSilverEnd(Transform node, bool isSilver) =>
            isSilver && node.childCount == 0 && node.name.EndsWith("_end", StringComparison.Ordinal);

        static void CollectParticles(Transform node, int parentIndex, Regex chainRegex,
                                     HashSet<Transform> active, HashSet<Transform> mapped,
                                     bool isSilver, float virtualEndScale, List<Particle> outList)
        {
            int idx = outList.Count;
            bool isVirtualEnd = IsSilverEnd(node, isSilver);
            float boneLen = 0f;
            if (parentIndex >= 0)
            {
                var p = outList[parentIndex];
                boneLen = p.BoneLength + Vector3.Distance(p.InitWorldPos, node.position);
            }
            outList.Add(new Particle
            {
                Transform = isVirtualEnd ? null : node,
                ParentIndex = parentIndex,
                RestLocalPos = node.localPosition,
                RestLocalRot = node.localRotation,
                InitWorldPos = node.position,
                Position = node.position,
                PrevPosition = node.position,
                BoneLength = boneLen,
                EndOffset = isVirtualEnd ? node.localPosition : Vector3.zero,
            });

            foreach (Transform child in node)
            {
                if (!child) continue;
                if (mapped != null && mapped.Contains(child)) continue;
                if (chainRegex == GenericHair || chainRegex == GenericCloth)
                {
                    if (GenericExclude.IsMatch(child.name)) continue;
                }
                if (!chainRegex.IsMatch(child.name) || child.localPosition.sqrMagnitude < 1e-8f) continue;
                if (active != null && !active.Contains(child) && !IsSilverEnd(child, isSilver)) continue;
                CollectParticles(child, idx, chainRegex, active, mapped, isSilver, virtualEndScale, outList);
            }

            // Append a virtual tip particle on leaf bones so skirt hems, sleeve corners,
            // and hair/tail tips bend and collide all the way to the mesh edge.
            if (virtualEndScale > 0f && !isVirtualEnd && parentIndex >= 0 && outList.Count == idx + 1)
            {
                Vector3 parentWorld = outList[parentIndex].InitWorldPos;
                Vector3 worldStep = (node.position - parentWorld) * virtualEndScale;
                if (worldStep.sqrMagnitude > 1e-6f)
                {
                    Vector3 localEnd = node.InverseTransformVector(worldStep);
                    Vector3 tipWorld = node.position + worldStep;
                    outList.Add(new Particle
                    {
                        Transform = null,
                        ParentIndex = idx,
                        SubtreeEnd = outList.Count + 1,
                        RestLocalPos = localEnd,
                        RestLocalRot = Quaternion.identity,
                        InitWorldPos = tipWorld,
                        Position = tipWorld,
                        PrevPosition = tipWorld,
                        BoneLength = boneLen + worldStep.magnitude,
                        EndOffset = localEnd,
                    });
                }
            }

            // Preorder: the next sibling starts just past this subtree.
            var particle = outList[idx];
            particle.SubtreeEnd = outList.Count;
            outList[idx] = particle;
        }

        bool BindZzzTail(Transform root, string anchor, string name, Transform model, ref HashSet<Transform> weighted)
        {
            bool flat = anchor == "Bip001 Spine1" && name == "Skn_Tail_00" ||
                        anchor == "Bip001 Spine" && name == "Skn_Tail_01";
            if (!flat && !(anchor == "Bip001 Spine2" && name == "Ctr_Tail_01")) return false;
            weighted ??= WeightedBranches(model);
            if (tail != null || !weighted.Contains(root)) return true;

            // Ellen and Alice have sibling tail joints. Keep their authored world poses.
            var nodes = new List<Transform> { root };
            var tip = root;
            for (int i = name == "Skn_Tail_00" ? 1 : 2; i < 32; i++)
            {
                string segment = (flat ? "Skn_Tail_" : "Ctr_Tail_") + i.ToString("D2");
                var next = tip.Find(segment);
                if (!next && flat) next = root.parent.Find(segment);
                if (!next || !weighted.Contains(next)) break;
                if (next.parent != tip) next.SetParent(tip, true);
                nodes.Add(next);
                tip = next;
            }
            if (nodes.Count < 2) return true;

            var particles = new List<Particle>(nodes.Count);
            float accLen = 0f;
            for (int i = 0; i < nodes.Count; i++)
            {
                var n = nodes[i];
                if (i > 0) accLen += Vector3.Distance(nodes[i - 1].position, n.position);
                particles.Add(new Particle
                {
                    Transform = n,
                    ParentIndex = i - 1,
                    RestLocalPos = n.localPosition,
                    RestLocalRot = n.localRotation,
                    InitWorldPos = n.position,
                    Position = n.position,
                    PrevPosition = n.position,
                    BoneLength = accLen,
                });
            }
            tail = new Chain(root, particles, ChainKind.Tail, modelHeight, colliderSnaps);
            tailTurns = new Quaternion[particles.Count - 1];
            for (int i = 0; i < tailTurns.Length; i++) tailTurns[i] = Quaternion.identity;
            chains.Add(tail);
            return true;
        }

        static HashSet<Transform> WeightedBranches(Transform model)
        {
            var result = new HashSet<Transform>();
            foreach (var skin in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                var mesh = skin ? skin.sharedMesh : null;
                if (!mesh || !mesh.isReadable) continue;
                var bones = skin.bones;
                if (bones == null || bones.Length == 0) continue;
                var used = new bool[bones.Length];
                foreach (var w in mesh.GetAllBoneWeights())
                    if (w.weight > 0f && (uint)w.boneIndex < bones.Length) used[w.boneIndex] = true;
                for (int i = 0; i < bones.Length; i++)
                {
                    if (!used[i]) continue;
                    var b = bones[i];
                    while (b && b != model && result.Add(b)) b = b.parent;
                }
            }
            return result;
        }

        public void Reset()
        {
            foreach (var chain in chains) chain.RestoreRestAndReset();
            if (tailTurns != null)
                for (int i = 0; i < tailTurns.Length; i++) tailTurns[i] = Quaternion.identity;
            lastTime = float.NegativeInfinity;
        }

        public void Step(float time, bool enabled)
        {
            if (chains.Count == 0) return;
            if (!enabled || float.IsNaN(time) || float.IsInfinity(time))
            {
                Reset();
                return;
            }
            if (time == lastTime) return;

            float dt = float.IsNegativeInfinity(lastTime) ? -1f : (time - lastTime);
            lastTime = time;
            bool reset = !(dt >= 0f && dt <= 0.12f);

            UpdateColliderSnapshots();

            for (int i = 0; i < chains.Count; i++)
            {
                var c = chains[i];
                if (c == tail) StepTail(c, dt, reset);
                else c.Step(dt, reset, colliderSnaps);
            }
        }

        void StepTail(Chain c, float dt, bool reset)
        {
            var nodes = c.Particles;
            float totalLen = nodes[nodes.Count - 1].BoneLength;
            if (reset || totalLen <= 1e-4f || Vector3.Distance(c.Root.position, nodes[0].Position) > Mathf.Max(0.35f, totalLen))
            {
                c.RestoreRestAndReset();
                for (int i = 0; i < tailTurns.Length; i++) tailTurns[i] = Quaternion.identity;
                if (colliderSnaps.Length > 0)
                {
                    c.ResolveStaticSettle(colliderSnaps);
                    ApplyTailFromParticles(c, 1f);
                }
                return;
            }

            if (dt > 0f) c.IntegrateOnly(dt, colliderSnaps);
            float blend = dt > 0f ? 1f - Mathf.Exp(-dt / Mathf.Max(0.001f, TailResponseSeconds)) : 0f;
            ApplyTailFromParticles(c, blend);
        }

        void ApplyTailFromParticles(Chain c, float blend)
        {
            var nodes = c.Particles;
            float totalLen = nodes[nodes.Count - 1].BoneLength;
            if (totalLen <= 1e-4f) return;

            for (int i = 0; i < tailTurns.Length; i++)
            {
                var p = nodes[i];
                var ch = nodes[i + 1];
                var parentT = p.Transform;
                if (!parentT || !ch.Transform) continue;

                parentT.localRotation = p.RestLocalRot;
                if (blend > 0f)
                {
                    Vector3 aim = parentT.InverseTransformDirection(ch.Position - parentT.position);
                    if (aim.sqrMagnitude > 1e-8f && ch.RestLocalPos.sqrMagnitude > 1e-8f)
                    {
                        Quaternion swing = Quaternion.FromToRotation(ch.RestLocalPos, aim);
                        float share = (ch.BoneLength - p.BoneLength) / totalLen;
                        float budget = ch.Collided ? TailBendDegrees * 1.35f : TailBendDegrees;
                        Quaternion target = Quaternion.RotateTowards(Quaternion.identity, swing, budget * share);
                        tailTurns[i] = Quaternion.Slerp(tailTurns[i], target, blend);
                    }
                }
                parentT.localRotation = p.RestLocalRot * tailTurns[i];

                Vector3 pos = ch.Transform.position;
                ch.PrevPosition += pos - ch.Position;
                ch.Position = pos;
                nodes[i + 1] = ch;
            }
        }

        struct Particle
        {
            public Transform Transform;
            public int ParentIndex;
            public int SubtreeEnd;
            public Vector3 RestLocalPos;
            public Quaternion RestLocalRot;
            public Vector3 InitWorldPos;
            public Vector3 Position;
            public Vector3 PrevPosition;
            public float BoneLength;
            public float DepthT;
            public Vector3 EndOffset;
            public bool Collided;
        }

        sealed class Chain
        {
            public readonly Transform Root;
            public readonly List<Particle> Particles;
            public readonly ChainKind Kind;
            readonly ColliderGroup colliderMask;
            readonly float modelHeight;
            readonly float damping;
            readonly float elasticity;
            readonly float stiffness;
            readonly float inert;
            readonly float gravity;
            readonly float freeBendDeg;
            readonly float colliderBendDeg;
            readonly bool checkSegmentMidpoint;
            readonly float[] restColliderScales;
            readonly int colliderCount;
            Vector3 lastRootPos;

            public Chain(Transform root, List<Particle> particles, ChainKind kind,
                         float modelHeight, ColliderSnap[] restColliders)
            {
                Root = root;
                Particles = particles;
                Kind = kind;
                this.modelHeight = modelHeight;

                switch (kind)
                {
                    case ChainKind.Skirt:
                        damping = 0.12f;
                        elasticity = 0.065f;
                        stiffness = 0.08f;
                        inert = 0.08f;
                        gravity = 4.2f;
                        freeBendDeg = 55f;
                        colliderBendDeg = 82f;
                        colliderMask = ColliderGroup.Legs | ColliderGroup.Calves | ColliderGroup.Pelvis;
                        checkSegmentMidpoint = true;
                        break;
                    case ChainKind.Sleeve:
                        damping = 0.10f;
                        elasticity = 0.038f;
                        stiffness = 0.04f;
                        inert = 0.06f;
                        gravity = 11.0f;
                        freeBendDeg = 72f;
                        colliderBendDeg = 85f;
                        colliderMask = ColliderGroup.Torso | ColliderGroup.Pelvis;
                        checkSegmentMidpoint = false;
                        break;
                    case ChainKind.Cloth:
                        damping = 0.12f;
                        elasticity = 0.060f;
                        stiffness = 0.08f;
                        inert = 0.08f;
                        gravity = 4.5f;
                        freeBendDeg = 52f;
                        colliderBendDeg = 75f;
                        colliderMask = ColliderGroup.Torso | ColliderGroup.Pelvis | ColliderGroup.Legs | ColliderGroup.Arms;
                        checkSegmentMidpoint = false;
                        break;
                    case ChainKind.Tail:
                        damping = 0.10f;
                        elasticity = 0.055f;
                        stiffness = 0.07f;
                        inert = 0.10f;
                        gravity = 3.5f;
                        freeBendDeg = 58f;
                        colliderBendDeg = 78f;
                        colliderMask = ColliderGroup.Legs | ColliderGroup.Calves | ColliderGroup.Pelvis | ColliderGroup.Torso;
                        checkSegmentMidpoint = true;
                        break;
                    case ChainKind.Ear:
                        damping = 0.14f;
                        elasticity = 0.12f;
                        stiffness = 0.18f;
                        inert = 0.12f;
                        gravity = 0.3f;
                        freeBendDeg = 28f;
                        colliderBendDeg = 35f;
                        colliderMask = ColliderGroup.Head;
                        checkSegmentMidpoint = false;
                        break;
                    case ChainKind.Bust:
                        damping = 0.20f;
                        elasticity = 0.22f;
                        stiffness = 0.35f;
                        inert = 0.25f;
                        gravity = 0.2f;
                        freeBendDeg = 14f;
                        colliderBendDeg = 18f;
                        colliderMask = ColliderGroup.None;
                        checkSegmentMidpoint = false;
                        break;
                    default: // Hair
                        damping = 0.11f;
                        elasticity = 0.055f;
                        stiffness = 0.08f;
                        inert = 0.08f;
                        gravity = 3.2f;
                        freeBendDeg = 52f;
                        colliderBendDeg = 72f;
                        colliderMask = ColliderGroup.Head | ColliderGroup.Neck | ColliderGroup.Torso | ColliderGroup.Arms;
                        checkSegmentMidpoint = false;
                        break;
                }

                // Compute normalized chain depth [0..1] for root-to-tip stiffness/gravity gradient.
                float maxLen = 1e-4f;
                for (int i = 0; i < particles.Count; i++)
                    if (particles[i].BoneLength > maxLen) maxLen = particles[i].BoneLength;
                for (int i = 0; i < particles.Count; i++)
                {
                    var p = particles[i];
                    p.DepthT = Mathf.Clamp01(p.BoneLength / maxLen);
                    particles[i] = p;
                }

                // Calibrate per-particle rest-pose collider clearance so tight skirts/bangs never balloon at rest.
                colliderCount = restColliders != null ? restColliders.Length : 0;
                if (colliderCount > 0 && colliderMask != ColliderGroup.None)
                {
                    restColliderScales = new float[particles.Count * colliderCount];
                    for (int pi = 1; pi < particles.Count; pi++)
                    {
                        Vector3 wp = particles[pi].InitWorldPos;
                        int row = pi * colliderCount;
                        for (int ci = 0; ci < colliderCount; ci++)
                        {
                            var col = restColliders[ci];
                            if (!col.Valid || (col.Group & colliderMask) == 0)
                            {
                                restColliderScales[row + ci] = 0f;
                                continue;
                            }
                            float dist = DistanceToCollider(wp, col, out float baseRadius);
                            bool skirtVsLimb = Kind == ChainKind.Skirt && (col.Group & (ColliderGroup.Legs | ColliderGroup.Calves)) != 0;
                            float skipFrac = skirtVsLimb ? 0.20f : 0.42f;
                            if (baseRadius <= 1e-5f)
                            {
                                restColliderScales[row + ci] = 0f;
                            }
                            else if (dist >= baseRadius)
                            {
                                restColliderScales[row + ci] = 1f;
                            }
                            else if (dist < baseRadius * skipFrac)
                            {
                                // Rest pose is deep inside this body part (e.g. scalp root or inner seam): skip.
                                restColliderScales[row + ci] = 0f;
                            }
                            else if (skirtVsLimb)
                            {
                                // Give skirt panels extra clearance against chord sag between adjacent skirt bones.
                                restColliderScales[row + ci] = Mathf.Clamp((dist * 1.18f) / baseRadius, 0.78f, 1f);
                            }
                            else
                            {
                                // Tight garment/hair hugging the limb: clamp effective radius to rest clearance.
                                restColliderScales[row + ci] = Mathf.Clamp((dist * 1.02f) / baseRadius, 0.50f, 1f);
                            }
                        }
                    }
                }

                lastRootPos = root.position;
            }

            static float DistanceToCollider(Vector3 p, ColliderSnap c, out float radius)
            {
                Vector3 ab = c.B - c.A;
                float abSq = ab.sqrMagnitude;
                float t = abSq > 1e-8f ? Mathf.Clamp01(Vector3.Dot(p - c.A, ab) / abSq) : 0f;
                Vector3 closest = c.A + ab * t;
                radius = Mathf.Lerp(c.RadiusA, c.RadiusB, t);
                return Vector3.Distance(p, closest);
            }

            static bool PushOutOfCollider(ref Vector3 p, ColliderSnap c, float scale, Vector3 fallbackDir)
            {
                Vector3 ab = c.B - c.A;
                float abSq = ab.sqrMagnitude;
                float t = abSq > 1e-8f ? Mathf.Clamp01(Vector3.Dot(p - c.A, ab) / abSq) : 0f;
                Vector3 closest = c.A + ab * t;
                float r = Mathf.Lerp(c.RadiusA, c.RadiusB, t) * scale;
                Vector3 diff = p - closest;
                float distSq = diff.sqrMagnitude;
                if (distSq >= r * r) return false;

                if (distSq > 1e-10f)
                {
                    p = closest + diff * (r / Mathf.Sqrt(distSq));
                }
                else
                {
                    Vector3 dir = fallbackDir.sqrMagnitude > 1e-6f ? fallbackDir.normalized : Vector3.forward;
                    p = closest + dir * r;
                }
                return true;
            }

            public void RestoreRestAndReset()
            {
                for (int i = 0; i < Particles.Count; i++)
                {
                    var p = Particles[i];
                    if (p.Transform) p.Transform.localRotation = p.RestLocalRot;
                }
                for (int i = 0; i < Particles.Count; i++)
                {
                    var p = Particles[i];
                    Vector3 wp = p.Transform
                        ? p.Transform.position
                        : Particles[p.ParentIndex].Transform.TransformPoint(p.EndOffset);
                    p.Position = wp;
                    p.PrevPosition = wp;
                    p.Collided = false;
                    Particles[i] = p;
                }
                lastRootPos = Root.position;
            }

            public void Step(float dt, bool reset, ColliderSnap[] snaps)
            {
                // Always restore bind rotations first so parent rig motion sets the clean reference pose.
                for (int i = 0; i < Particles.Count; i++)
                {
                    var p = Particles[i];
                    if (p.Transform) p.Transform.localRotation = p.RestLocalRot;
                }

                Vector3 rootNow = Root.position;
                if (reset || (rootNow - lastRootPos).sqrMagnitude > 0.25f)
                {
                    RestoreRestAndReset();
                    ResolveStaticSettle(snaps);
                    ApplyToTransforms();
                    return;
                }

                if (dt > 0f)
                    IntegrateParticles(dt, rootNow - lastRootPos, snaps);
                lastRootPos = rootNow;

                ApplyToTransforms();
            }

            public void IntegrateOnly(float dt, ColliderSnap[] snaps)
            {
                for (int i = 0; i < Particles.Count; i++)
                {
                    var p = Particles[i];
                    if (p.Transform) p.Transform.localRotation = p.RestLocalRot;
                }
                Vector3 rootNow = Root.position;
                IntegrateParticles(dt, rootNow - lastRootPos, snaps);
                lastRootPos = rootNow;
            }

            /// <summary>
            /// Static gravity + collider relaxation used after seeks/teleports so even
            /// single-frame captures have zero leg/body clipping and natural sleeve/hair drape.
            /// </summary>
            public void ResolveStaticSettle(ColliderSnap[] snaps)
            {
                const int iters = 16;
                float gravUnit = modelHeight / 3600f;
                for (int it = 0; it < iters; it++)
                {
                    var p0 = Particles[0];
                    p0.Position = Root.position;
                    p0.PrevPosition = p0.Position;
                    Particles[0] = p0;

                    for (int i = 1; i < Particles.Count; i++)
                    {
                        var p = Particles[i];
                        var parent = Particles[p.ParentIndex];
                        Vector3 restWorld = p.Transform
                            ? p.Transform.position
                            : parent.Transform.TransformPoint(p.EndOffset);
                        Vector3 parentPos = parent.Position;
                        Vector3 parentRestPos = parent.Transform.position;
                        Vector3 targetPos = parentPos + (restWorld - parentRestPos);
                        float restLen = (restWorld - parentRestPos).magnitude;

                        float nodeElast = elasticity * Mathf.Lerp(1.30f, 0.55f, p.DepthT);
                        float nodeGrav = gravity * Mathf.Lerp(0.45f, 1.30f, p.DepthT);

                        // Apply static equilibrium drape + elasticity, then colliders + length.
                        p.Position += Vector3.down * (nodeGrav * gravUnit * 2.5f);
                        p.Position += (targetPos - p.Position) * Mathf.Clamp01(nodeElast * 2.5f);

                        bool hit = ResolveParticleColliders(i, ref p.Position, parentPos, targetPos - parentPos, snaps);
                        if (hit) p.Collided = true;

                        if (restLen > 1e-5f)
                        {
                            Vector3 dir = p.Position - parentPos;
                            float len = dir.magnitude;
                            p.Position = len > 1e-6f ? parentPos + dir * (restLen / len) : targetPos;
                        }

                        // Second collider pass ensures length projection never pulls particle back into limb.
                        if (ResolveParticleColliders(i, ref p.Position, parentPos, targetPos - parentPos, snaps))
                        {
                            p.Collided = true;
                            if (restLen > 1e-5f)
                            {
                                Vector3 dir = p.Position - parentPos;
                                float len = dir.magnitude;
                                p.Position = len > 1e-6f ? parentPos + dir * (restLen / len) : targetPos;
                            }
                        }

                        p.PrevPosition = p.Position;
                        Particles[i] = p;
                    }
                }
            }

            bool ResolveParticleColliders(int particleIndex, ref Vector3 pos, Vector3 parentPos,
                                          Vector3 restDir, ColliderSnap[] snaps)
            {
                if (restColliderScales == null || snaps == null || snaps.Length == 0) return false;
                bool collided = false;
                int row = particleIndex * colliderCount;
                int count = Mathf.Min(colliderCount, snaps.Length);

                for (int ci = 0; ci < count; ci++)
                {
                    float scale = restColliderScales[row + ci];
                    if (scale <= 0f) continue;
                    var col = snaps[ci];
                    if (!col.Valid) continue;

                    if (PushOutOfCollider(ref pos, col, scale, restDir))
                        collided = true;

                    // For long skirt/tail segments, also prevent limbs from poking through segment midpoints.
                    if (checkSegmentMidpoint)
                    {
                        Vector3 mid = (parentPos + pos) * 0.5f;
                        Vector3 midPushed = mid;
                        if (PushOutOfCollider(ref midPushed, col, scale * 0.94f, restDir))
                        {
                            pos += (midPushed - mid) * 1.45f;
                            collided = true;
                        }
                    }
                }
                return collided;
            }

            void IntegrateParticles(float dt, Vector3 rootDelta, ColliderSnap[] snaps)
            {
                // Substep at ~60Hz so Verlet damping/elasticity/gravity behave identically across 30..240fps.
                int substeps = Mathf.Clamp(Mathf.CeilToInt(dt * 60f), 1, 4);
                float h = dt / substeps;
                float scale60 = Mathf.Clamp(h * 60f, 0.05f, 1.5f);
                Vector3 stepRootDelta = rootDelta / substeps;
                float dampFactor = Mathf.Clamp01(1f - damping * scale60);
                float gravScale = modelHeight * (scale60 * scale60 / 3600f);
                float maxStepSpeed = modelHeight * 0.18f * scale60;

                for (int s = 0; s < substeps; s++)
                {
                    var p0 = Particles[0];
                    p0.PrevPosition = p0.Position;
                    p0.Position = Root.position;
                    p0.Collided = false;
                    Particles[0] = p0;

                    for (int i = 1; i < Particles.Count; i++)
                    {
                        var p = Particles[i];
                        var parent = Particles[p.ParentIndex];

                        Vector3 vel = (p.Position - p.PrevPosition) * dampFactor;
                        float velMag = vel.magnitude;
                        if (velMag > maxStepSpeed && velMag > 1e-6f)
                            vel *= maxStepSpeed / velMag;

                        Vector3 inertMove = stepRootDelta * inert;
                        float nodeGrav = gravity * Mathf.Lerp(0.45f, 1.30f, p.DepthT);
                        Vector3 gravMove = Vector3.down * (nodeGrav * gravScale);

                        p.PrevPosition = p.Position + inertMove;
                        p.Position += vel + inertMove + gravMove;

                        // Rest target in world space relative to parent's current animated frame.
                        Vector3 restWorld = p.Transform
                            ? p.Transform.position
                            : parent.Transform.TransformPoint(p.EndOffset);
                        Vector3 parentPos = parent.Position;
                        Vector3 parentRestPos = parent.Transform.position;
                        Vector3 targetPos = parentPos + (restWorld - parentRestPos);
                        Vector3 restDir = targetPos - parentPos;
                        float restLen = restDir.magnitude;

                        // Depth-weighted elasticity (firmer near root, more fluid toward tip).
                        float nodeElast = Mathf.Clamp01(elasticity * Mathf.Lerp(1.30f, 0.55f, p.DepthT) * scale60);
                        p.Position += (targetPos - p.Position) * nodeElast;

                        // Soft stiffness limit before collision resolution so colliders always win over stiffness.
                        float nodeStiff = stiffness * Mathf.Lerp(1.35f, 0.30f, p.DepthT);
                        if (restLen > 1e-5f && nodeStiff > 0f)
                        {
                            float maxDisp = restLen * (1f - nodeStiff);
                            Vector3 disp = p.Position - targetPos;
                            float dm = disp.magnitude;
                            if (dm > maxDisp && dm > 1e-6f)
                                p.Position = targetPos + disp * (maxDisp / dm);
                        }

                        // Resolve body colliders + bone length (2 passes for crisp non-clipping).
                        bool hit = false;
                        for (int pass = 0; pass < 2; pass++)
                        {
                            if (ResolveParticleColliders(i, ref p.Position, parentPos, restDir, snaps))
                                hit = true;

                            if (restLen > 1e-5f)
                            {
                                Vector3 dir = p.Position - parentPos;
                                float len = dir.magnitude;
                                p.Position = len > 1e-6f
                                    ? parentPos + dir * (restLen / len)
                                    : targetPos;
                            }
                        }

                        // Keep PrevPosition outside colliders when pushed so velocity doesn't bounce back inside.
                        if (hit)
                        {
                            Vector3 newVel = p.Position - p.PrevPosition;
                            if (newVel.magnitude > maxStepSpeed)
                                p.PrevPosition = p.Position - newVel.normalized * maxStepSpeed;
                        }
                        p.Collided = hit;

                        Particles[i] = p;
                    }
                }
            }

            void ApplyToTransforms()
            {
                for (int i = 0; i < Particles.Count; i++)
                {
                    var parent = Particles[i];
                    if (parent.SubtreeEnd <= i + 1) continue;
                    var bone = parent.Transform;
                    if (!bone) continue;

                    // One bounded swing per joint, shared by all of its branches.
                    Vector4 sum = Vector4.zero;
                    bool anyChildCollided = false;
                    for (int j = i + 1; j < parent.SubtreeEnd; j = Particles[j].SubtreeEnd)
                    {
                        var child = Particles[j];
                        Debug.Assert(child.ParentIndex == i && child.SubtreeEnd > j && child.SubtreeEnd <= parent.SubtreeEnd);
                        if (child.Collided) anyChildCollided = true;
                        Vector3 rest = bone.TransformVector(child.RestLocalPos);
                        Vector3 aim = child.Position - parent.Position;
                        if (rest.sqrMagnitude < 1e-8f || aim.sqrMagnitude < 1e-8f) continue;
                        var turn = Quaternion.FromToRotation(rest, aim);
                        var q = new Vector4(turn.x, turn.y, turn.z, turn.w);
                        sum += turn.w < 0f ? -q : q;
                    }
                    if (sum.sqrMagnitude > 1e-8f)
                    {
                        var swing = new Quaternion(sum.x, sum.y, sum.z, sum.w).normalized;
                        float bendLimit = anyChildCollided ? colliderBendDeg : freeBendDeg;
                        bone.rotation = Quaternion.RotateTowards(Quaternion.identity, swing, bendLimit) * bone.rotation;
                    }

                    // Sync every child before solving its descendants; preserve Verlet velocity.
                    for (int j = i + 1; j < parent.SubtreeEnd; j = Particles[j].SubtreeEnd)
                    {
                        var child = Particles[j];
                        Vector3 pos = child.Transform ? child.Transform.position : bone.TransformPoint(child.EndOffset);
                        child.PrevPosition += pos - child.Position;
                        child.Position = pos;
                        Particles[j] = child;
                    }
                }
            }
        }
    }
}
