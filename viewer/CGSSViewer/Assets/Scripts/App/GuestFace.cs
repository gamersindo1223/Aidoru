using System;
using System.Collections.Generic;
using UnityEngine;

namespace CGSSViewer.App
{
    /// <summary>
    /// Per-game guest facial controller ported directly from UmaViewer's
    /// OfflineLiveFace / SilverPalace / WuWa / StarRail / Sekai / ZZZ bindings.
    /// Uses exact blendshape channels (never fuzzy suffix matching), subtracts
    /// shared eye close from left/right winks so eyelids never double-stack,
    /// and scales weights by each blendshape's authored frame weight.
    /// </summary>
    sealed class GuestFace
    {
        readonly SkinnedMeshRenderer skin;
        Mesh mesh;
        readonly SkinnedMeshRenderer eyeSkin;
        readonly Mesh eyeMesh;
        readonly SkinnedMeshRenderer browSkin;
        readonly Mesh browMesh;
        readonly StarRailMouth starRail;
        readonly string profile;

        int close = -1, left = -1, right = -1, leftSmile = -1, rightSmile = -1, half = -1;
        int smile = -1, smileRight = -1, openSmileIdx = -1, sad = -1, mouthSad = -1, browSad = -1, browSadRight = -1, browSmile = -1, browSmileRight = -1;
        int a = -1, largeA = -1, i = -1, u = -1, e = -1, o = -1, genericOpen = -1;
        float smileCap = 1f;

        bool HasVowels => a >= 0 && i >= 0 && u >= 0 && e >= 0 && o >= 0;
        public string Profile => profile;
        public int ChannelCount => starRail != null ? starRail.JointCount : CountBoundShapes();

        int CountBoundShapes()
        {
            int c = 0;
            int[] idx = { close, left, right, leftSmile, rightSmile, half, smile, smileRight, openSmileIdx,
                          sad, mouthSad, browSad, browSadRight, browSmile, browSmileRight,
                          a, largeA, i, u, e, o, genericOpen };
            foreach (int k in idx) if (k >= 0) c++;
            return c;
        }

        public static GuestFace Bind(Renderer[] parts)
        {
            if (parts == null) return null;

            // Pass 1: exact per-game detectors (ZZZ, Genshin, Sekai, WuWa, SilverPalace, StarRail).
            foreach (var part in parts)
            {
                if (!(part is SkinnedMeshRenderer s) || !s.sharedMesh) continue;
                var m = s.sharedMesh;
                if (m.blendShapeCount == 0)
                {
                    var sr = StarRailMouth.TryBind(s);
                    if (sr != null) return new GuestFace(s, "StarRail", sr);
                    continue;
                }
                if (m.GetBlendShapeIndex("Fac_Eye_Close") >= 0) return BindZzz(s);
                if (m.GetBlendShapeIndex("Mouth_A01") >= 0)
                {
                    var genshin = BindGenshin(s, parts);
                    if (genshin != null) return genshin;
                }
                if (SekaiShape(m, "mouth_a") >= 0)
                {
                    var sekai = BindSekai(s);
                    if (sekai != null) return sekai;
                }
                var wuwa = BindWuWa(s);
                if (wuwa != null) return wuwa;
                var silver = BindSilverPalace(s);
                if (silver != null) return silver;
            }

            // Pass 2: strict exact-token fallback for custom VRM / GMDL meshes.
            foreach (var part in parts)
            {
                if (!(part is SkinnedMeshRenderer s) || !s.sharedMesh || s.sharedMesh.blendShapeCount == 0) continue;
                var gen = BindGeneric(s);
                if (gen != null) return gen;
            }
            return null;
        }

        GuestFace(SkinnedMeshRenderer renderer, string profileName, StarRailMouth sr = null,
                  SkinnedMeshRenderer eyeRenderer = null, SkinnedMeshRenderer browRenderer = null)
        {
            skin = renderer;
            mesh = renderer.sharedMesh;
            eyeSkin = eyeRenderer;
            eyeMesh = eyeRenderer ? eyeRenderer.sharedMesh : null;
            browSkin = browRenderer;
            browMesh = browRenderer ? browRenderer.sharedMesh : null;
            profile = profileName;
            starRail = sr;
        }

        static GuestFace BindGenshin(SkinnedMeshRenderer faceSkin, Renderer[] parts)
        {
            SkinnedMeshRenderer eyeRenderer = null, browRenderer = null;
            foreach (var part in parts)
            {
                if (!(part is SkinnedMeshRenderer s) || !s.sharedMesh || s.sharedMesh.blendShapeCount == 0) continue;
                var sm = s.sharedMesh;
                if (eyeRenderer == null && (sm.GetBlendShapeIndex("Eye_WinkA_L") >= 0 || sm.GetBlendShapeIndex("Eye_WinkB_L") >= 0 || sm.GetBlendShapeIndex("Eye_Jito") >= 0))
                    eyeRenderer = s;
                if (browRenderer == null && (sm.GetBlendShapeIndex("Brow_Trouble_L") >= 0 || sm.GetBlendShapeIndex("Brow_Smily_L") >= 0))
                    browRenderer = s;
            }
            var m = faceSkin.sharedMesh;
            var em = eyeRenderer ? eyeRenderer.sharedMesh : null;
            var bm = browRenderer ? browRenderer.sharedMesh : null;
            var f = new GuestFace(faceSkin, "Genshin", null, eyeRenderer, browRenderer)
            {
                a = m.GetBlendShapeIndex("Mouth_A01"),
                largeA = m.GetBlendShapeIndex("Mouth_Smile02"),
                openSmileIdx = m.GetBlendShapeIndex("Mouth_Smile02"),
                u = m.GetBlendShapeIndex("Mouth_Open01"),
                i = m.GetBlendShapeIndex("Mouth_Doya01"),
                e = m.GetBlendShapeIndex("Mouth_Angry02"),
                o = m.GetBlendShapeIndex("Mouth_A01"),
                smile = m.GetBlendShapeIndex("Mouth_Smile01"),
                mouthSad = m.GetBlendShapeIndex("Mouth_Angry01"),
                left = em ? em.GetBlendShapeIndex("Eye_WinkA_L") : -1,
                right = em ? em.GetBlendShapeIndex("Eye_WinkA_R") : -1,
                leftSmile = em ? em.GetBlendShapeIndex("Eye_WinkB_L") : -1,
                rightSmile = em ? em.GetBlendShapeIndex("Eye_WinkB_R") : -1,
                half = em ? em.GetBlendShapeIndex("Eye_Jito") : -1,
                sad = em ? em.GetBlendShapeIndex("Eye_Wail") : -1,
                browSad = bm ? bm.GetBlendShapeIndex("Brow_Trouble_L") : -1,
                browSadRight = bm ? bm.GetBlendShapeIndex("Brow_Trouble_R") : -1,
                browSmile = bm ? bm.GetBlendShapeIndex("Brow_Smily_L") : -1,
                browSmileRight = bm ? bm.GetBlendShapeIndex("Brow_Smily_R") : -1,
            };
            return f.a >= 0 ? f : null;
        }

        static GuestFace BindZzz(SkinnedMeshRenderer s)
        {
            var m = s.sharedMesh;
            var f = new GuestFace(s, "ZZZ")
            {
                close = m.GetBlendShapeIndex("Fac_Eye_Close"),
                left = m.GetBlendShapeIndex("Fac_Eye_L_Wink"),
                right = m.GetBlendShapeIndex("Fac_Eye_R_Wink"),
                half = m.GetBlendShapeIndex("Fac_Eye_HalfClose"),
                sad = m.GetBlendShapeIndex("Fac_Eye_Sad"),
                browSad = m.GetBlendShapeIndex("Fac_Ebr_Sad"),
                smile = m.GetBlendShapeIndex("Fac_Mth_Smile"),
                a = m.GetBlendShapeIndex("Fac_Mth_AaTalk"),
                i = m.GetBlendShapeIndex("Fac_Mth_Ii"),
                u = m.GetBlendShapeIndex("Fac_Mth_Uu"),
                e = m.GetBlendShapeIndex("Fac_Mth_Ee"),
                o = m.GetBlendShapeIndex("Fac_Mth_Oo"),
            };
            // Some ZZZ GMDL faces pair Uu with UuOo instead of a separate Oo.
            if (f.o < 0) f.o = m.GetBlendShapeIndex("Fac_Mth_UuOo");
            // Laugh opens the jaw on Belle. Use corner controls for closed smiles.
            if (f.smile < 0)
            {
                f.smile = m.GetBlendShapeIndex("Fac_Mth_L_Up");
                f.smileRight = m.GetBlendShapeIndex("Fac_Mth_R_Up");
                if (f.smile < 0 || f.smileRight < 0)
                {
                    f.smile = m.GetBlendShapeIndex("Fac_Mth_Up");
                    f.smileRight = -1;
                    f.smileCap = 0.35f;
                }
            }
            return f;
        }

        static GuestFace BindSekai(SkinnedMeshRenderer s)
        {
            var m = s.sharedMesh;
            var f = new GuestFace(s, "Sekai")
            {
                close = SekaiShape(m, "eye_close"),
                left = SekaiShape(m, "eye_wink_L"),
                right = SekaiShape(m, "eye_wink_R"),
                half = SekaiShape(m, "eye_jitome"),
                sad = SekaiShape(m, "eye_sad"),
                browSad = SekaiShape(m, "eyeblow_sad"),
                smile = SekaiShape(m, "mouth_niko"),
                a = SekaiShape(m, "mouth_a"),
                i = SekaiShape(m, "mouth_i"),
                u = SekaiShape(m, "mouth_u"),
                e = SekaiShape(m, "mouth_e"),
                o = SekaiShape(m, "mouth_o"),
            };
            return (f.HasVowels && f.close >= 0) ? f : null;
        }

        static GuestFace BindWuWa(SkinnedMeshRenderer s)
        {
            var m = s.sharedMesh;
            int closeIdx = m.GetBlendShapeIndex("E_Close");
            if (closeIdx < 0) return null;
            var f = new GuestFace(s, "WuWa")
            {
                close = closeIdx,
                left = m.GetBlendShapeIndex("E_Close_L"),
                right = m.GetBlendShapeIndex("E_Close_R"),
                sad = m.GetBlendShapeIndex("E_Sad"),
                browSad = m.GetBlendShapeIndex("B_Sad"),
                smile = m.GetBlendShapeIndex("M_Smile_L"),
                smileRight = m.GetBlendShapeIndex("M_Smile_R"),
                a = m.GetBlendShapeIndex("A"),
                largeA = m.GetBlendShapeIndex("Aa"),
                i = m.GetBlendShapeIndex("I"),
                u = m.GetBlendShapeIndex("U"),
                e = m.GetBlendShapeIndex("E"),
                o = m.GetBlendShapeIndex("O"),
            };
            if (!f.HasVowels) return null;
            if (f.left < 0 && f.right < 0) f.SplitWuWaClose();
            return f;
        }

        void SplitWuWaClose()
        {
            var owner = skin.GetComponentInParent<GmdlAssets>(true);
            if (!owner || !mesh.isReadable || mesh.GetBlendShapeFrameCount(close) != 1) return;
            float weight = mesh.GetBlendShapeFrameWeight(close, 0);
            if (!(weight > 0f)) return;
            var vertices = mesh.vertices;
            var delta = new Vector3[vertices.Length];
            // WuWa GMDL faces look along X. Confirm +Z is left using authored eye shapes.
            float CenterZ(string name)
            {
                int index = mesh.GetBlendShapeIndex(name);
                if (index < 0 || mesh.GetBlendShapeFrameCount(index) != 1) return 0f;
                mesh.GetBlendShapeFrameVertices(index, 0, delta, null, null);
                float sum = 0f, z = 0f;
                for (int j = 0; j < vertices.Length; j++)
                {
                    float w = delta[j].sqrMagnitude;
                    sum += w;
                    z += vertices[j].z * w;
                }
                return sum > 0f ? z / sum : 0f;
            }
            float span = Mathf.Min(CenterZ("E_Smile_L"), -CenterZ("E_Smile_R"));
            if (!(span > 0f)) return;
            mesh.GetBlendShapeFrameVertices(close, 0, delta, null, null);
            float l = 0f, r = 0f;
            for (int j = 0; j < vertices.Length; j++)
            {
                if (vertices[j].z > span * 0.5f) l += delta[j].sqrMagnitude;
                if (vertices[j].z < -span * 0.5f) r += delta[j].sqrMagnitude;
            }
            if (!(Mathf.Min(l, r) > 0.5f * Mathf.Max(l, r))) return;

            var copy = owner.Own(UnityEngine.Object.Instantiate(mesh));
            copy.name = mesh.name;
            var normals = new Vector3[vertices.Length];
            var tangents = new Vector3[vertices.Length];
            void AddSide(string name, float sign)
            {
                mesh.GetBlendShapeFrameVertices(close, 0, delta, normals, tangents);
                for (int j = 0; j < vertices.Length; j++)
                {
                    // Feather centerline vertices so a wink doesn't tear the nose bridge.
                    float w = Mathf.Clamp01(0.5f + sign * vertices[j].z * 10f / span);
                    delta[j] *= w;
                    normals[j] *= w;
                    tangents[j] *= w;
                }
                copy.AddBlendShapeFrame(name, weight, delta, normals, tangents);
            }
            AddSide("E_Close_L", 1f);
            AddSide("E_Close_R", -1f);
            if (copy.blendShapeCount != mesh.blendShapeCount + 2) return;
            left = copy.GetBlendShapeIndex("E_Close_L");
            right = copy.GetBlendShapeIndex("E_Close_R");
            Debug.Assert(left == mesh.blendShapeCount && right == left + 1 && copy.GetBlendShapeIndex("A") == a);
            skin.sharedMesh = mesh = copy;
        }

        static GuestFace BindSilverPalace(SkinnedMeshRenderer s)
        {
            var m = s.sharedMesh;
            int vowelA = m.GetBlendShapeIndex("output_mouth_A");
            if (vowelA < 0) return null;
            var f = new GuestFace(s, "SilverPalace")
            {
                left = m.GetBlendShapeIndex("Eye_Close01_L"),
                right = m.GetBlendShapeIndex("Eye_Close01_R"),
                smile = m.GetBlendShapeIndex("Mouth_Smily01_L"),
                smileRight = m.GetBlendShapeIndex("Mouth_Smily01_R"),
                a = vowelA,
                i = m.GetBlendShapeIndex("output_mouth_I"),
                u = m.GetBlendShapeIndex("output_mouth_U"),
                e = m.GetBlendShapeIndex("output_mouth_E"),
                o = m.GetBlendShapeIndex("output_mouth_O"),
            };
            return f.HasVowels ? f : null;
        }

        static GuestFace BindGeneric(SkinnedMeshRenderer s)
        {
            var m = s.sharedMesh;
            var f = new GuestFace(s, "Generic");
            for (int n = 0; n < m.blendShapeCount; n++)
            {
                string raw = m.GetBlendShapeName(n);
                int dot = raw.LastIndexOf('.');
                string k = (dot >= 0 ? raw.Substring(dot + 1) : raw).Replace(" ", "").Replace("_", "").ToLowerInvariant();
                if (f.a < 0 && (k == "a" || k == "aa" || k == "moutha" || k == "visemeaa" || k == "fclmtha")) f.a = n;
                else if (f.i < 0 && (k == "i" || k == "ii" || k == "mouthi" || k == "visemei" || k == "fclmthi")) f.i = n;
                else if (f.u < 0 && (k == "u" || k == "uu" || k == "mouthu" || k == "visemeu" || k == "fclmthu")) f.u = n;
                else if (f.e < 0 && (k == "e" || k == "ee" || k == "mouthe" || k == "visemee" || k == "fclmthe")) f.e = n;
                else if (f.o < 0 && (k == "o" || k == "oo" || k == "moutho" || k == "visemeo" || k == "fclmtho")) f.o = n;
                else if (f.genericOpen < 0 && (k == "jawopen" || k == "mouthopen" || k == "mopensmall")) f.genericOpen = n;
                else if (f.close < 0 && (k == "blink" || k == "eyeclose" || k == "eyeblink" || k == "fcleyeclose")) f.close = n;
                else if (f.left < 0 && (k == "blinkl" || k == "winkl" || k == "eyewinkl" || k == "eyelclose" || k == "fcleyeclosel")) f.left = n;
                else if (f.right < 0 && (k == "blinkr" || k == "winkr" || k == "eyewinkr" || k == "eyerclose" || k == "fcleyecloser")) f.right = n;
                else if (f.smile < 0 && (k == "smile" || k == "mouthsmile" || k == "fclmthjoy")) f.smile = n;
            }
            return f.CountBoundShapes() > 0 ? f : null;
        }

        static int SekaiShape(Mesh m, string name)
        {
            for (int n = 0; n < m.blendShapeCount; n++)
            {
                string shape = m.GetBlendShapeName(n);
                if (shape == name || shape.EndsWith("." + name, StringComparison.Ordinal)) return n;
            }
            return -1;
        }

        // Each cue contributes once. No second time filter: short consonants must close,
        // and scrubbing to the same frame must give the same pose as playback.
        public void Apply(CuttTimeline.FacialState st, float l, float r, bool hasHeadBlink)
        {
            float aa = 0, bigA = 0, ii = 0, uu = 0, ee = 0, oo = 0, open = 0, grin = 0, openSmile = 0, sorrow = 0;
            void Add(CuttTimeline.FacialMouthKey key, float weight)
            {
                bool small = key.MouthSize == 0;
                switch (key.Mouth)
                {
                    case 1:
                        if (!small && (largeA >= 0 || starRail != null)) bigA += weight * 0.95f;
                        else aa += weight * (small ? 0.58f : 0.92f);
                        open += weight * (small ? 0.58f : 0.95f);
                        break;
                    case 2:
                        ii += weight * (small ? 0.45f : 0.78f);
                        open += weight * (small ? 0.30f : 0.48f);
                        break;
                    case 3:
                        uu += weight * (small ? 0.45f : 0.78f);
                        open += weight * (small ? 0.34f : 0.52f);
                        break;
                    case 4:
                        ee += weight * (small ? 0.52f : 0.85f);
                        open += weight * (small ? 0.46f : 0.72f);
                        break;
                    case 5:
                        oo += weight * (small ? 0.54f : 0.88f);
                        open += weight * (small ? 0.52f : 0.84f);
                        break;
                    case 8: case 10: // Smile
                        if (profile == "Sekai" && smile >= 0) openSmile += weight * 0.75f;
                        else aa += weight * 0.64f;
                        open += weight * 0.65f;
                        grin += weight * 0.7f;
                        break;
                    case 12: // MouthType.SadMouth, not FaceType.Dere (also 12).
                        sorrow += weight;
                        break;
                    case 7: case 13: case 11: // N_SmileClose, SmileClose, Wink
                        grin += weight * 0.65f;
                        break;
                }
            }
            if (st.MouthBlend < 1f) Add(st.FromMouth, 1f - st.MouthBlend);
            Add(st.ToMouth, st.MouthBlend);
            if (!skin || skin.sharedMesh != mesh) return;
            if (!hasHeadBlink)
            {
                if (st.EyeL >= 10 && st.EyeL <= 13) l = 1f;
                if (st.EyeR >= 10 && st.EyeR <= 13) r = 1f;
            }
            if (starRail != null)
            {
                starRail.Apply(aa, bigA, ii, uu, ee, oo, l, r);
                return;
            }
            if (profile == "Genshin")
            {
                // Genshin splits eyes (Face_Eye), brows (Brow), and mouth (Face) across 3 skinned meshes.
                bool smileEyeL = st.EyeL == 11 && leftSmile >= 0;
                bool smileEyeR = st.EyeR == 11 && rightSmile >= 0;
                SetOn(eyeSkin, eyeMesh, left, smileEyeL ? 0f : l);
                SetOn(eyeSkin, eyeMesh, right, smileEyeR ? 0f : r);
                SetOn(eyeSkin, eyeMesh, leftSmile, smileEyeL ? l : 0f);
                SetOn(eyeSkin, eyeMesh, rightSmile, smileEyeR ? r : 0f);

                float halfG = st.EyeL == 21 || st.EyeR == 21 ? 0.75f : st.EyeL == 20 || st.EyeR == 20 ? 0.45f : 0f;
                float availG = 1f - Mathf.Max(l, r);
                float partG = half >= 0 ? Mathf.Min(halfG, availG) : 0f;
                SetOn(eyeSkin, eyeMesh, half, partG);
                SetOn(eyeSkin, eyeMesh, sad, Mathf.Min(sorrow, availG - partG));

                if (st.EyeL == 3 || st.EyeR == 3 || st.EyeL == 11 || st.EyeR == 11) grin = Mathf.Max(grin, 0.55f);
                if (st.FaceFlag == 1 || st.FaceFlag == 2 || st.FaceFlag == 10 || st.FaceFlag == 11) grin = Mathf.Max(grin, 0.5f);
                if (st.FaceFlag == 12) grin = Mathf.Max(grin, 0.35f);

                SetOn(browSkin, browMesh, browSad, sorrow);
                SetOn(browSkin, browMesh, browSadRight, sorrow);
                float happyBrow = Mathf.Clamp01(grin * (1f - sorrow));
                SetOn(browSkin, browMesh, browSmile, happyBrow * 0.65f);
                SetOn(browSkin, browMesh, browSmileRight, happyBrow * 0.65f);

                // Combine Genshin mouth poses cleanly without double-dropping the jaw.
                float openA = Mathf.Clamp01(aa + oo * 0.92f + uu * 0.32f + ee * 0.42f);
                float happyOpen = Mathf.Clamp01(bigA * 0.85f + (openSmile > 0f ? openSmile : (grin > 0.35f ? openA * 0.45f : 0f)));
                float jawSum = openA + happyOpen;
                if (jawSum > 1f) { openA /= jawSum; happyOpen /= jawSum; jawSum = 1f; }
                float narrow = Mathf.Clamp01(ii * 0.55f + ee * 0.35f) * (1f - jawSum * 0.65f);
                float slight = Mathf.Clamp01(uu * 0.85f + ii * 0.35f) * (1f - jawSum * 0.5f);
                float closedSmile = Mathf.Clamp01(grin) * (1f - Mathf.Clamp01(jawSum + sorrow));

                Set(a, openA);
                Set(openSmileIdx, happyOpen);
                Set(u, slight);
                Set(i, narrow);
                Set(e, Mathf.Clamp01(ee * 0.45f) * (1f - happyOpen * 0.5f));
                Set(smile, closedSmile);
                Set(mouthSad, sorrow * (1f - Mathf.Clamp01(jawSum)));
                return;
            }
            float both = close >= 0 ? Mathf.Min(l, r) : 0f;
            Set(close, both);
            Set(left, l - both);
            Set(right, r - both);
            float halfVal = st.EyeL == 21 || st.EyeR == 21 ? 0.8f : st.EyeL == 20 || st.EyeR == 20 ? 0.55f : 0f;
            float available = 1f - Mathf.Max(l, r);
            float partial = half >= 0 ? Mathf.Min(halfVal, available) : 0f;
            Set(half, partial);
            Set(sad, Mathf.Min(sorrow, available - partial));
            Set(browSad, sorrow);

            if (st.EyeL == 3 || st.EyeR == 3 || st.EyeL == 11 || st.EyeR == 11)
                grin = Mathf.Max(grin, 0.55f);
            if (st.FaceFlag == 1 || st.FaceFlag == 2 || st.FaceFlag == 10 || st.FaceFlag == 11)
                grin = Mathf.Max(grin, 0.5f);
            if (st.FaceFlag == 12) grin = Mathf.Max(grin, 0.35f);
            grin = Mathf.Min(1f - (aa + bigA + ii + uu + ee + oo), grin * smileCap);
            Set(a, aa);
            Set(largeA, bigA);
            Set(i, ii);
            Set(u, uu);
            Set(e, ee);
            Set(o, oo);
            if (!HasVowels) Set(genericOpen, open);
            // SEKAI's mouth_niko includes the jaw, not just the corners.
            Set(smile, profile == "Sekai" ? openSmile : grin);
            Set(smileRight, grin);
        }

        void Set(int index, float value) => SetOn(skin, mesh, index, value);

        static void SetOn(SkinnedMeshRenderer targetSkin, Mesh targetMesh, int index, float value)
        {
            if (index >= 0 && targetSkin && targetMesh && targetSkin.sharedMesh == targetMesh &&
                index < targetMesh.blendShapeCount && targetMesh.GetBlendShapeFrameCount(index) > 0)
                targetSkin.SetBlendShapeWeight(index, Mathf.Clamp01(value) * targetMesh.GetBlendShapeFrameWeight(index, 0));
        }

        /// <summary>
        /// UmaViewer's anchored mouth plus optional weighted lids under each eye_All.
        /// </summary>
        sealed class StarRailMouth
        {
            readonly List<(Transform bone, Vector3 rest, float x, float y)> joints = new List<(Transform, Vector3, float, float)>();
            readonly List<(Transform bone, Vector3 rest, float dy, bool left)> lids = new List<(Transform, Vector3, float, bool)>();
            readonly float maxGap, rise, teeth, stretch, purse;

            public int JointCount => joints.Count + lids.Count;

            static readonly string[] BoneNames =
            {
                "lipUpper_M", "lipUpper_00_L", "lipUpper_00_R", "lipUpper_01_L", "lipUpper_01_R",
                "lipLower_M", "lipLower_00_L", "lipLower_00_R", "lipLower_01_L", "lipLower_01_R",
                "lipConner_L", "lipConner_R", "UpTeeth", "DownTeeth", "tongue_01", "JawdnEnd_M", "mouthLower_M"
            };

            public static StarRailMouth TryBind(SkinnedMeshRenderer skin)
            {
                var mesh = skin.sharedMesh;
                if (!mesh || mesh.name.IndexOf("Face", StringComparison.OrdinalIgnoreCase) < 0 || !mesh.isReadable) return null;
                var bones = skin.bones;
                if (bones == null || bones.Length == 0) return null;
                var root = Array.Find(bones, b => b && b.name == "joint_face");
                if (!root) return null;
                var used = new bool[bones.Length];
                foreach (var w in mesh.GetAllBoneWeights())
                {
                    if ((uint)w.boneIndex >= used.Length) return null;
                    if (w.weight > 0f) used[w.boneIndex] = true;
                }
                var weighted = new Dictionary<string, Transform>(StringComparer.Ordinal);
                for (int idx = 0; idx < bones.Length; idx++)
                    if (used[idx] && bones[idx] && bones[idx].parent == root)
                        weighted[bones[idx].name] = bones[idx];
                foreach (var name in BoneNames)
                    if (!weighted.ContainsKey(name)) return null;
                var mouth = new StarRailMouth(weighted);
                if (mouth.joints.Count == 0) return null;
                BindLids("_L", true);
                BindLids("_R", false);
                return mouth;

                void BindLids(string side, bool left)
                {
                    if (!weighted.TryGetValue("eye_All" + side, out var eye)) return;
                    Transform Lid(string name)
                    {
                        int i = Array.FindIndex(bones, b => b && b.parent == eye && b.name == name + side);
                        return i >= 0 && used[i] ? bones[i] : null;
                    }
                    var upper = new[] { Lid("eyeup_inn"), Lid("eyeup_M"), Lid("eyeup_out") };
                    var lower = new[] { Lid("eyedn_inn"), Lid("eyedn_M"), Lid("eyedn_out") };
                    for (int i = 0; i < upper.Length; i++)
                        if (!upper[i] || !lower[i] || !(upper[i].localPosition.y > lower[i].localPosition.y)) return;
                    // Skin weights taper at the corners. Use the central aperture for all
                    // three pairs, with slight overlap so the iris doesn't show through.
                    float gap = upper[1].localPosition.y - lower[1].localPosition.y;
                    foreach (var b in upper) mouth.lids.Add((b, b.localPosition, -0.70f * gap, left));
                    foreach (var b in lower) mouth.lids.Add((b, b.localPosition, 0.35f * gap, left));
                }
            }

            StarRailMouth(Dictionary<string, Transform> bones)
            {
                Vector3 Rest(string name) => bones[name].localPosition;
                float width = (Rest("lipConner_R").x - Rest("lipConner_L").x) * 0.5f;
                maxGap = Rest("lipLower_M").y - Rest("mouthLower_M").y;
                rise = Rest("UpTeeth").y - Rest("lipUpper_M").y;
                teeth = Rest("UpTeeth").y - Rest("DownTeeth").y;
                stretch = width - Rest("lipLower_01_R").x;
                purse = width - Rest("lipLower_00_R").x;
                if (!(width > purse && purse > stretch && stretch > 0f && maxGap > rise && rise > 0f && teeth > 0f)) return;
                foreach (var name in BoneNames)
                {
                    if (name == "UpTeeth") continue;
                    var rest = Rest(name);
                    float x = name.StartsWith("lip", StringComparison.Ordinal) ? Mathf.Clamp(rest.x / width, -1f, 1f) : 0f;
                    float y = name.StartsWith("lipUpper", StringComparison.Ordinal) ? rise / maxGap : rise / maxGap - 1f;
                    joints.Add((bones[name], rest, x, y * (1f - x * x)));
                }
            }

            public void Apply(float a, float bigA, float i, float u, float e, float o, float left, float right)
            {
                foreach (var lid in lids)
                    lid.bone.localPosition = lid.rest + Vector3.up * (lid.dy * (lid.left ? left : right));
                float gap = (bigA + o) * maxGap + (a + e) * (teeth + rise) + (i + u) * teeth;
                gap = Mathf.Clamp(gap, 0f, maxGap);
                float wide = i + e;
                float round = u + o;
                float width = Mathf.Clamp(stretch * wide - purse * round, -purse, stretch);
                for (int idx = 0; idx < joints.Count; idx++)
                {
                    var j = joints[idx];
                    j.bone.localPosition = j.rest + new Vector3(width * j.x, gap * j.y, 0f);
                }
            }
        }
    }
}
