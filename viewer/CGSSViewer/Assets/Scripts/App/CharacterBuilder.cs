using System;
using System.Collections.Generic;
using System.Linq;
using CGSSViewer.Assets;
using CGSSViewer.Generated;
using UnityEngine;

namespace CGSSViewer.App
{
    /// <summary>
    /// Assembles one playable idol from the game's own bundles: Rich (_hq) or SD
    /// head prefab, matched head textures, body mesh, body textures (_MainTex +
    /// _ControlMap + _SpecTex), Cygames CharaDefaultRich / Transparent2Tex
    /// materials with cel outlines, and head hung on the body's neck.
    /// </summary>
    public sealed class CharacterBuilder : IDisposable
    {
        static Shader _opaque;
        static Shader _cheek;
        static Shader _transparent;
        static Shader _additive;
        static Shader _stageSplitAlpha;

        struct LocatorPose
        {
            public Vector3 Pos;
            public Quaternion Rot;
            public Vector3 Scale;
        }

        static readonly Dictionary<string, Dictionary<string, LocatorPose>> _baseHeadLocators
            = new Dictionary<string, Dictionary<string, LocatorPose>>(StringComparer.Ordinal);

        readonly BundleIndex _index;
        readonly BundleHost _host;
        readonly Dictionary<string, string> _bodies;
        readonly BodyCatalog _catalog;
        readonly List<UnityEngine.Object> _created = new List<UnityEngine.Object>();
        readonly List<UnityEngine.Object> _accessory = new List<UnityEngine.Object>();
        readonly List<Renderer> _cheekRenderers = new List<Renderer>();
        Texture2D _globalEnvTex;
        bool _envTexResolved;

        public GameObject Root { get; private set; }
        public GameObject Body { get; private set; }
        public GameObject Head { get; private set; }
        public string Error { get; private set; }
        public string CharaId { get; private set; }
        public string DressId { get; private set; }
        public string BodyName { get; private set; }
        public string LastAttachBone { get; private set; }
        public bool LastUsedAccParam { get; private set; }
        public FaceSet Face { get; private set; }
        public CuttTimeline.DancerMetrics DancerMetrics { get; private set; }

        public CharacterBuilder(BundleIndex index, BundleHost host, Dictionary<string, string> bodies)
        {
            _index = index;
            _host = host;
            _bodies = bodies;
            LoadShaders();
        }

        public CharacterBuilder(BundleIndex index, BundleHost host, BodyCatalog catalog)
        {
            _index = index;
            _host = host;
            _catalog = catalog;
            LoadShaders();
        }

        static void LoadShaders()
        {
            _opaque ??= Resources.Load<Shader>("CGSSOpaque");
            _cheek ??= Resources.Load<Shader>("CGSSCheek");
            _transparent ??= Resources.Load<Shader>("CGSSTransparent");
            _additive ??= Resources.Load<Shader>("CGSSAdditive");
            _stageSplitAlpha ??= Resources.Load<Shader>("CGSSStageSplitAlpha");
            if (_opaque == null) _opaque = Shader.Find("CGSS/Opaque") ?? Shader.Find(CgssShaders.UnlitOpaque);
            if (_cheek == null) _cheek = Shader.Find("CGSS/Cheek") ?? _transparent;
            if (_transparent == null) _transparent = Shader.Find("CGSS/Transparent") ?? Shader.Find(CgssShaders.UnlitTransparent);
            if (_additive == null) _additive = Shader.Find("CGSS/Additive") ?? _transparent;
            if (_stageSplitAlpha == null) _stageSplitAlpha = Shader.Find("CGSS/StageSplitAlpha") ?? _transparent;
        }

        public static Material NewMaterial(Texture texture, bool transparent = false)
        {
            LoadShaders();
            var mat = new Material(transparent ? _transparent : _opaque) { mainTexture = texture };
            if (!transparent && mat.HasProperty("_OutlineWidth")) mat.SetFloat("_OutlineWidth", 0f);
            return mat;
        }

        public static Material NewTintedMaterial(Texture texture, Color tint, bool transparent = false)
        {
            LoadShaders();
            var mat = new Material(transparent ? _transparent : _opaque) { mainTexture = texture };
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", tint);
            if (!transparent && mat.HasProperty("_OutlineWidth")) mat.SetFloat("_OutlineWidth", 0f);
            return mat;
        }

        public static Material NewAdditiveMaterial(Texture texture, Color tint)
        {
            LoadShaders();
            var mat = new Material(_additive) { mainTexture = texture };
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", tint);
            return mat;
        }

        public void SetCheekEnabled(bool enabled)
        {
            for (int i = 0; i < _cheekRenderers.Count; i++)
                if (_cheekRenderers[i] != null) _cheekRenderers[i].enabled = enabled;
        }

        public void SetCharaColor(Color tint)
        {
            for (int i = 0; i < _created.Count; i++)
            {
                if (_created[i] is Material m && m != null && m.HasProperty("_CharaColor"))
                    m.SetColor("_CharaColor", tint);
            }
            for (int i = 0; i < _accessory.Count; i++)
            {
                if (_accessory[i] is Material m && m != null && m.HasProperty("_CharaColor"))
                    m.SetColor("_CharaColor", tint);
            }
        }

        public static string CharaIdOf(string headName)
        {
            BodyCatalog.ParseHeadName(headName, out string charaId, out _);
            return charaId;
        }

        public static string DressIdOf(string headName)
        {
            BodyCatalog.ParseHeadName(headName, out _, out string dressId);
            return dressId;
        }

        public bool Build(string headName)
        {
            Error = null;
            try
            {
                if (ModelVariant.IsChibi(headName)) { Error = "Chibi models are not supported."; return false; }
                var candidates = HeadBundleCandidates(headName, out string twinSd);
                string activeHeadName = null;
                UnityEngine.Object[] headAssets = null;
                GameObject prefab = null;

                foreach (string candidate in candidates)
                {
                    var bundle = _host.Load(candidate);
                    if (bundle == null) continue;
                    var assets = bundle.LoadAllAssets();
                    var foundPrefab = PickModelPrefab(assets);
                    if (foundPrefab != null)
                    {
                        activeHeadName = candidate;
                        headAssets = assets;
                        prefab = foundPrefab;
                        break;
                    }
                }

                if (prefab == null || activeHeadName == null)
                {
                    Error = headName + ": no GameObject inside";
                    return false;
                }

                // Always load head textures from the EXACT bundle whose mesh we instantiated
                // so SD and HQ head UV layouts never mix!
                var textures = TexturesOf(activeHeadName, headAssets);
                var headMatInfos = ReadBundleMaterials(activeHeadName);

                var head = UnityEngine.Object.Instantiate(prefab);
                head.name = prefab.name;
                Head = head;
                Remap(head, textures, null, headMatInfos, isHead: true);

                var controller = headAssets.OfType<RuntimeAnimatorController>().FirstOrDefault();
                if (controller == null && !string.IsNullOrEmpty(twinSd) &&
                    !string.Equals(twinSd, activeHeadName, StringComparison.OrdinalIgnoreCase) &&
                    (_index == null || (_index.TryGet(twinSd, out var sdEntry) && sdEntry.Present)))
                {
                    controller = _host.Load(twinSd)?.LoadAllAssets().OfType<RuntimeAnimatorController>().FirstOrDefault();
                }

                Face = FaceSet.From(head.transform, controller);
                Root = head;
                BodyCatalog.ParseHeadName(activeHeadName, out string charaId, out string dressId);
                CharaId = charaId;
                DressId = dressId;
                EnsureHeadAttachLocators(head, charaId);

                string bodyName = ResolveBodyBundle(charaId, dressId);
                if (!string.IsNullOrEmpty(bodyName))
                {
                    var body = AttachBody(head, bodyName, charaId, dressId);
                    if (body != null) Root = body;
                }

                ApplyCharaHeightScale(charaId);
                CaptureInitialMetrics(charaId);
                return true;
            }
            catch (Exception e)
            {
                Error = e.Message;
                Debug.LogException(e);
                return false;
            }
        }

        List<string> HeadBundleCandidates(string headName, out string sdName)
        {
            sdName = headName;
            var list = new List<string>(2);
            if (string.IsNullOrEmpty(headName)) return list;

            string ext = CgssBundles.Unity3dExt;
            string stem = headName.EndsWith(ext, StringComparison.Ordinal)
                ? headName.Substring(0, headName.Length - ext.Length)
                : headName;
            if (stem.EndsWith("_hq", StringComparison.Ordinal))
                stem = stem.Substring(0, stem.Length - 3);

            sdName = stem + ext;
            string hqName = stem + "_hq" + ext;

            // Prefer Rich (_hq) head mesh + textures whenever cached; fall back to SD twin.
            if (_index == null || (_index.TryGet(hqName, out var hqInfo) && hqInfo.Present))
                list.Add(hqName);
            if (_index == null || (_index.TryGet(sdName, out var sdInfo) && sdInfo.Present))
                list.Add(sdName);
            if (!list.Contains(headName))
                list.Add(headName);
            return list;
        }

        static GameObject PickModelPrefab(UnityEngine.Object[] assets)
        {
            if (assets == null) return null;
            var gos = assets.OfType<GameObject>().ToList();
            if (gos.Count == 0) return null;

            // Prefer actual character mesh prefabs (md_chr* / md_body*) with SkinnedMeshRenderers,
            // skipping auxiliary prefabs like pf_chr*_sweatlocator_hq!
            return gos.FirstOrDefault(go => go != null &&
                                            go.name.StartsWith("md_", StringComparison.OrdinalIgnoreCase) &&
                                            go.GetComponentInChildren<SkinnedMeshRenderer>(true) != null)
                ?? gos.FirstOrDefault(go => go != null &&
                                            go.GetComponentInChildren<SkinnedMeshRenderer>(true) != null)
                ?? gos.FirstOrDefault(go => go != null &&
                                            !go.name.Contains("sweatlocator") &&
                                            go.GetComponentInChildren<Renderer>(true) != null);
        }

        Dictionary<string, CuttTimeline.StageMatInfo> ReadBundleMaterials(string bundleName)
        {
            try
            {
                return CuttTimeline.ReadStageMaterials(_host.ReadPlainUnityFs(bundleName));
            }
            catch (Exception)
            {
                return new Dictionary<string, CuttTimeline.StageMatInfo>(StringComparer.OrdinalIgnoreCase);
            }
        }

        string ResolveBodyBundle(string charaId, string dressId)
        {
            if (_catalog != null)
                return _catalog.ResolveBodyMesh(charaId, dressId);

            if (_bodies != null)
            {
                if (dressId != null && _bodies.TryGetValue(dressId, out string byDress)) return byDress;
                if (charaId != null && _bodies.TryGetValue(charaId, out string byChara)) return byChara;
                if (_bodies.TryGetValue("0001", out string common)) return common;
            }
            return null;
        }

        GameObject AttachBody(GameObject head, string bodyName, string charaId, string dressId)
        {
            var bodyBundle = _host.Load(bodyName);
            if (bodyBundle == null) return null;

            var bodyAssets = bodyBundle.LoadAllAssets();
            var bodyPrefab = PickModelPrefab(bodyAssets);
            if (bodyPrefab == null)
            {
                Debug.Log($"[chara] {bodyName}: no GameObject");
                return null;
            }

            var body = UnityEngine.Object.Instantiate(bodyPrefab);
            body.name = bodyPrefab.name;
            Body = body;

            var bodyTextures = TexturesOf(bodyName, bodyAssets).ToList();
            Texture bodyTexture = LoadBodyTexture(bodyName, charaId, dressId, bodyTextures);
            var bodyMatInfos = ReadBundleMaterials(bodyName);
            Remap(body, bodyTextures, bodyTexture, bodyMatInfos, isHead: false);
            BodyName = bodyName;

            Transform bodyHead = FindBone(body, CgssSkeleton.HeadBone);
            Transform bodyNeck = FindBone(body, CgssSkeleton.NeckBone) ?? bodyHead;
            Transform headHead = FindBone(head, CgssSkeleton.HeadBone);

            if (bodyNeck != null && headHead != null && bodyHead != null)
            {
                head.transform.SetParent(bodyNeck, true);

                var from = Matrix4x4.TRS(headHead.position, headHead.rotation, Vector3.one);
                var to = Matrix4x4.TRS(bodyHead.position, bodyHead.rotation, Vector3.one);
                var moved = to * from.inverse * head.transform.localToWorldMatrix;

                head.transform.position = moved.GetColumn(3);
                head.transform.rotation = moved.rotation;
            }
            else
            {
                head.transform.SetParent(body.transform, true);
            }

            return body;
        }

        /// <summary>
        /// Matches Character3DBase.SetScale(): scales the assembled character from
        /// its T-pose Neck + Head_Height stature to (heightCm + HEEL_HEIGHT) cm.
        /// </summary>
        void ApplyCharaHeightScale(string charaId)
        {
            if (Body == null) return;

            int heightCm = 158;
            if (_catalog != null && _catalog.TryGetCharaSpec(charaId, out var spec) && spec.HeightCm > 80)
                heightCm = spec.HeightCm;

            float rootY = Body.transform.position.y;
            Transform bodyNeck = FindBone(Body, CgssSkeleton.NeckBone);
            Transform headHeight = Head != null ? FindBone(Head, "Head_Height") : null;
            float charaHeight = 0f;
            if (headHeight != null)
            {
                charaHeight = headHeight.position.y - rootY;
            }
            else if (bodyNeck != null)
            {
                charaHeight = (bodyNeck.position.y - rootY) + 0.31f;
            }

            if (charaHeight > 0.8f && charaHeight < 2.2f)
            {
                const float heelHeightCm = 8f; // Character3DBase.HEEL_HEIGHT
                float subScale = Mathf.Clamp(((heightCm + heelHeightCm) / charaHeight) / 100f, 0.78f, 1.25f);
                // Character3DBase scales Root, not its parent. Travel on Position/Root is in stage units.
                var root = Body.transform.Find("Position/Root");
                if (!root) root = Body.transform;
                var rest = root.localPosition;
                rest.y *= subScale;
                root.localPosition = rest;
                root.localScale = Vector3.one * subScale;
            }
        }

        void CaptureInitialMetrics(string charaId)
        {
            BodyCatalog.CharaModelSpec spec = default;
            _catalog?.TryGetCharaSpec(charaId, out spec);
            int heightCm = spec.HeightCm > 80 ? spec.HeightCm : 158;

            float ratio = (heightCm - 127f) / 55f;
            if (Mathf.Abs(ratio) < 0.001f) ratio = 0f;

            float headH = 1.46f, chestH = 1.24f, waistH = 0.98f;
            GameObject rig = Body != null ? Body : Root;
            if (rig != null)
            {
                float rootY = rig.transform.position.y;
                var headBone = FindBone(rig, CgssSkeleton.HeadBone);
                var chestBone = FindBone(rig, "Chest");
                var waistBone = FindBone(rig, "Waist");
                if (headBone != null) headH = Mathf.Clamp(headBone.position.y - rootY + 0.10f, 1.05f, 1.85f);
                if (chestBone != null) chestH = Mathf.Clamp(chestBone.position.y - rootY, 0.85f, 1.55f);
                if (waistBone != null) waistH = Mathf.Clamp(waistBone.position.y - rootY, 0.65f, 1.30f);
            }

            DancerMetrics = new CuttTimeline.DancerMetrics
            {
                InitialHeadHeight = headH,
                InitialChestHeight = chestH,
                InitialWaistHeight = waistH,
                HeightRatio = ratio,
                CharacterNo = int.TryParse(charaId, out int id) ? id : 0,
                LeftHanded = spec.LeftHanded,
            };
        }

        static Transform FindBone(GameObject root, string name)
        {
            foreach (var transform in root.GetComponentsInChildren<Transform>(true))
                if (transform.name == name) return transform;
            return null;
        }

        Texture2D[] TexturesOf(string bundleName, UnityEngine.Object[] assets)
        {
            var decoded = _host.Textures(bundleName);
            return decoded.Count > 0
                ? decoded.ToArray()
                : assets.OfType<Texture2D>().ToArray();
        }

        Texture2D ResolveGlobalEnvTex()
        {
            if (_envTexResolved) return _globalEnvTex;
            _envTexResolved = true;
            if (_host == null) return null;

            foreach (string commonBundle in new[]
            {
                CgssBundles.StagePrefix + "common_hq" + CgssBundles.Unity3dExt,
                CgssBundles.StagePrefix + "common" + CgssBundles.Unity3dExt,
            })
            {
                if (_index != null && (!_index.TryGet(commonBundle, out var info) || !info.Present))
                    continue;
                try
                {
                    var texs = _host.Textures(commonBundle);
                    _globalEnvTex = texs.FirstOrDefault(t => t != null &&
                        t.name.IndexOf("env_common", StringComparison.OrdinalIgnoreCase) >= 0);
                    if (_globalEnvTex != null) return _globalEnvTex;
                }
                catch (Exception) { }
            }
            return null;
        }

        void EnsureHeadAttachLocators(GameObject head, string charaId)
        {
            Transform headBone = FindBone(head, CgssSkeleton.HeadBone);
            if (headBone == null) return;

            string[] required = { CgssSkeleton.DefaultAttachBone, "Head_Attach_L01", "Head_Attach_R01" };
            bool missingAny = false;
            for (int i = 0; i < required.Length; i++)
            {
                if (FindBone(head, required[i]) == null) { missingAny = true; break; }
            }
            if (!missingAny) return;

            var poses = GetBaseHeadLocators(charaId);
            foreach (string locName in required)
            {
                if (FindBone(head, locName) != null) continue;
                var locGo = new GameObject(locName);
                locGo.transform.SetParent(headBone, false);
                if (poses.TryGetValue(locName, out var pose))
                {
                    locGo.transform.localPosition = pose.Pos;
                    locGo.transform.localRotation = pose.Rot;
                    locGo.transform.localScale = pose.Scale;
                }
            }
        }

        Dictionary<string, LocatorPose> GetBaseHeadLocators(string charaId)
        {
            string key = charaId ?? "";
            if (_baseHeadLocators.TryGetValue(key, out var cached)) return cached;

            var result = new Dictionary<string, LocatorPose>(StringComparer.Ordinal)
            {
                [CgssSkeleton.DefaultAttachBone] = new LocatorPose
                {
                    Pos = new Vector3(0f, 0.2387f, 0.0758f),
                    Rot = Quaternion.identity,
                    Scale = Vector3.one,
                },
                ["Head_Attach_L01"] = new LocatorPose
                {
                    Pos = new Vector3(-0.0900f, 0.1645f, 0.0250f),
                    Rot = new Quaternion(0.1314f, 0.1410f, -0.0957f, 0.9766f),
                    Scale = Vector3.one,
                },
                ["Head_Attach_R01"] = new LocatorPose
                {
                    Pos = new Vector3(0.0862f, 0.1652f, 0.0149f),
                    Rot = new Quaternion(0.1426f, -0.1604f, 0.0345f, 0.9761f),
                    Scale = Vector3.one,
                },
            };

            if (!string.IsNullOrEmpty(charaId) && _host != null)
            {
                string[] baseCandidates =
                {
                    $"{CgssBundles.CharaHeadPrefix}{charaId}_hq{CgssBundles.Unity3dExt}",
                    $"{CgssBundles.CharaHeadPrefix}{charaId}_0003_hq{CgssBundles.Unity3dExt}",
                    $"{CgssBundles.CharaHeadPrefix}{charaId}_0001_hq{CgssBundles.Unity3dExt}",
                    $"{CgssBundles.CharaHeadPrefix}{charaId}{CgssBundles.Unity3dExt}",
                    $"{CgssBundles.CharaHeadPrefix}{charaId}_0003{CgssBundles.Unity3dExt}",
                };

                foreach (string cand in baseCandidates)
                {
                    if (_index != null && (!_index.TryGet(cand, out var info) || !info.Present))
                        continue;
                    var b = _host.Load(cand);
                    var prefab = PickModelPrefab(b?.LoadAllAssets());
                    if (prefab == null) continue;

                    bool foundBothSides = false;
                    foreach (var t in prefab.GetComponentsInChildren<Transform>(true))
                    {
                        if (t.name == CgssSkeleton.DefaultAttachBone ||
                            t.name == "Head_Attach_L01" ||
                            t.name == "Head_Attach_R01")
                        {
                            result[t.name] = new LocatorPose
                            {
                                Pos = t.localPosition,
                                Rot = t.localRotation,
                                Scale = t.localScale,
                            };
                        }
                    }
                    foundBothSides = prefab.GetComponentsInChildren<Transform>(true)
                        .Count(t => t.name == "Head_Attach_L01" || t.name == "Head_Attach_R01") >= 2;
                    if (foundBothSides) break;
                }
            }

            _baseHeadLocators[key] = result;
            return result;
        }

        Texture LoadBodyTexture(string bodyName, string charaId, string dressId, List<Texture2D> textures)
        {
            var candidates = new List<string>(3);
            if (_catalog != null)
            {
                string resolved = _catalog.ResolveBodyTexture(charaId, dressId, bodyName);
                if (!string.IsNullOrEmpty(resolved)) candidates.Add(resolved);
            }

            string stem = bodyName.Replace(CgssBundles.BodyMeshPrefix, CgssBundles.BodyTexPrefix)
                                  .Replace(CgssBundles.Unity3dExt, "");
            if (!stem.EndsWith("_hq", StringComparison.Ordinal))
                candidates.Add(stem + "_hq" + CgssBundles.Unity3dExt);
            candidates.Add(stem + CgssBundles.Unity3dExt);
            if (stem.EndsWith("_hq", StringComparison.Ordinal))
                candidates.Add(stem.Substring(0, stem.Length - 3) + CgssBundles.Unity3dExt);

            Texture chosenAlbedo = null;
            string chosenBundle = null;
            foreach (string texBundle in candidates)
            {
                if (_index == null || !_index.TryGet(texBundle, out var info) || !info.Present) continue;
                try
                {
                    var allDecoded = _host.Textures(texBundle).Where(t => t != null).ToList();
                    var albedos = allDecoded.Where(t => !IsMaskTexture(t.name)).ToList();
                    if (albedos.Count > 0)
                    {
                        textures.AddRange(allDecoded);
                        chosenAlbedo = albedos.OrderByDescending(t => (long)t.width * t.height).First();
                        chosenBundle = texBundle;
                        break;
                    }

                    var allLoaded = _host.Load(texBundle)?.LoadAllAssets().OfType<Texture2D>().Where(t => t != null).ToList();
                    if (allLoaded != null && allLoaded.Count > 0)
                    {
                        textures.AddRange(allLoaded);
                        var main = allLoaded.FirstOrDefault(t => !IsMaskTexture(t.name));
                        if (main != null)
                        {
                            chosenAlbedo = main;
                            chosenBundle = texBundle;
                            break;
                        }
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[chara] {texBundle}: texture load failed, {e.Message}");
                }
            }

            // Load companion Rich mask bundles (_multi/_cthq for _ControlMap, _spec/_sphq for _SpecTex)
            if (!string.IsNullOrEmpty(chosenBundle))
                LoadBodyCompanionMasks(chosenBundle, textures);

            return chosenAlbedo ?? textures
                .Where(t => t != null && !IsMaskTexture(t.name))
                .OrderByDescending(t => (long)t.width * t.height)
                .FirstOrDefault();
        }

        void LoadBodyCompanionMasks(string chosenTexBundle, List<Texture2D> textures)
        {
            if (_index == null || _host == null) return;
            string baseStem = chosenTexBundle.EndsWith(CgssBundles.Unity3dExt, StringComparison.Ordinal)
                ? chosenTexBundle.Substring(0, chosenTexBundle.Length - CgssBundles.Unity3dExt.Length)
                : chosenTexBundle;
            if (baseStem.EndsWith("_hq", StringComparison.Ordinal))
                baseStem = baseStem.Substring(0, baseStem.Length - 3);

            // Shared parameterized dresses (3d_tx_body0013_h_b_skin) store skin-agnostic _multi under skin=0
            string skinZeroStem = null;
            int lastUnderscore = baseStem.LastIndexOf('_');
            if (lastUnderscore > 0 && baseStem.Length - lastUnderscore == 2 && char.IsDigit(baseStem[lastUnderscore + 1]))
                skinZeroStem = baseStem.Substring(0, lastUnderscore + 1) + "0";

            TryLoadFirstCompanion(textures,
                baseStem + "_cthq" + CgssBundles.Unity3dExt,
                baseStem + "_multi" + CgssBundles.Unity3dExt,
                skinZeroStem != null ? skinZeroStem + "_cthq" + CgssBundles.Unity3dExt : null,
                skinZeroStem != null ? skinZeroStem + "_multi" + CgssBundles.Unity3dExt : null);

            TryLoadFirstCompanion(textures,
                baseStem + "_sphq" + CgssBundles.Unity3dExt,
                baseStem + "_spec" + CgssBundles.Unity3dExt,
                skinZeroStem != null ? skinZeroStem + "_sphq" + CgssBundles.Unity3dExt : null,
                skinZeroStem != null ? skinZeroStem + "_spec" + CgssBundles.Unity3dExt : null);
        }

        void TryLoadFirstCompanion(List<Texture2D> dest, params string[] bundleCandidates)
        {
            foreach (string b in bundleCandidates)
            {
                if (string.IsNullOrEmpty(b)) continue;
                if (_index != null && (!_index.TryGet(b, out var info) || !info.Present)) continue;
                try
                {
                    var loaded = _host.Textures(b).Where(t => t != null).ToList();
                    if (loaded.Count > 0)
                    {
                        dest.AddRange(loaded);
                        return;
                    }
                }
                catch (Exception) { }
            }
        }

        static bool IsMaskTexture(string texName)
        {
            if (string.IsNullOrEmpty(texName)) return false;
            string low = texName.ToLowerInvariant();
            return low.EndsWith("_multi", StringComparison.Ordinal)
                || low.EndsWith("_multi_hq", StringComparison.Ordinal)
                || low.EndsWith("_cthq", StringComparison.Ordinal)
                || low.Contains("_multi_")
                || low.EndsWith("_spec", StringComparison.Ordinal)
                || low.EndsWith("_spec_hq", StringComparison.Ordinal)
                || low.EndsWith("_sphq", StringComparison.Ordinal)
                || low.Contains("_spec_")
                || low.EndsWith("_mask", StringComparison.Ordinal)
                || low.EndsWith("_acif", StringComparison.Ordinal)
                || low.Contains("_ctrl");
        }

        void Remap(GameObject go, IList<Texture2D> textures, Texture preferred,
                   Dictionary<string, CuttTimeline.StageMatInfo> matInfos, bool isHead,
                   List<UnityEngine.Object> ownerList = null)
        {
            var bucket = ownerList ?? _created;
            foreach (var renderer in go.GetComponentsInChildren<Renderer>(true))
            {
                var mesh = MeshOf(renderer);
                var origMats = renderer.sharedMaterials;
                int slots = origMats != null ? origMats.Length : 0;
                if (slots == 0) slots = mesh != null ? Mathf.Max(1, mesh.subMeshCount) : 1;

                var rebuilt = new Material[slots];
                for (int i = 0; i < slots; i++)
                {
                    Material orig = origMats != null && i < origMats.Length ? origMats[i] : null;
                    rebuilt[i] = BuildMaterial(renderer, orig, textures, preferred, matInfos, isHead, bucket);
                }
                renderer.sharedMaterials = rebuilt;

                if (renderer is SkinnedMeshRenderer skinned) skinned.updateWhenOffscreen = true;
                if (isHead && renderer.name.IndexOf("cheek", StringComparison.OrdinalIgnoreCase) >= 0)
                    _cheekRenderers.Add(renderer);
            }
        }

        static Mesh MeshOf(Renderer renderer)
        {
            if (renderer is SkinnedMeshRenderer skinned) return skinned.sharedMesh;
            var filter = renderer.GetComponent<MeshFilter>();
            return filter != null ? filter.sharedMesh : null;
        }

        Material BuildMaterial(Renderer renderer, Material origMat, IList<Texture2D> textures, Texture preferred,
                               Dictionary<string, CuttTimeline.StageMatInfo> matInfos, bool isHead,
                               List<UnityEngine.Object> ownerList = null)
        {
            var bucket = ownerList ?? _created;
            string rawMatName = origMat != null ? CleanMatName(origMat.name) : "";
            CuttTimeline.StageMatInfo info = default;
            if (matInfos != null && !string.IsNullOrEmpty(rawMatName))
                matInfos.TryGetValue(rawMatName, out info);

            string combinedLow = NameOf(renderer, origMat).ToLowerInvariant();
            string shaderLow = (info.ShaderName ?? "").ToLowerInvariant();
            string kwLow = (info.ShaderKeywords ?? "").ToLowerInvariant();

            // 1. Cygames Transparent2Tex / Transparent2TexRich split-alpha cheek blush (cheek_C + cheek_A)
            if (combinedLow.Contains("cheek") || shaderLow.Contains("transparent2tex"))
            {
                var cheekRgb = FindExact(textures, info.MainTexName)
                    ?? textures?.FirstOrDefault(t => t != null && t.name.IndexOf("cheek", StringComparison.OrdinalIgnoreCase) >= 0 &&
                                                     t.name.EndsWith("_C", StringComparison.OrdinalIgnoreCase))
                    ?? textures?.FirstOrDefault(t => t != null && t.name.IndexOf("cheek", StringComparison.OrdinalIgnoreCase) >= 0 &&
                                                     !t.name.EndsWith("_A", StringComparison.OrdinalIgnoreCase));
                var cheekAlpha = FindExact(textures, info.AlphaTexName)
                    ?? textures?.FirstOrDefault(t => t != null && t.name.IndexOf("cheek", StringComparison.OrdinalIgnoreCase) >= 0 &&
                                                     t.name.EndsWith("_A", StringComparison.OrdinalIgnoreCase));

                Material cheekMat;
                if (cheekAlpha != null && _cheek != null)
                {
                    cheekMat = new Material(_cheek) { mainTexture = cheekRgb };
                    cheekMat.SetTexture("_MainTexAlpha", cheekAlpha);
                    if (info.Name != null && cheekMat.HasProperty("_Color"))
                        cheekMat.SetColor("_Color", info.Tint);
                }
                else
                {
                    cheekMat = new Material(_transparent) { mainTexture = cheekRgb };
                    if (cheekRgb == null && cheekMat.HasProperty("_Color"))
                        cheekMat.SetColor("_Color", new Color(1, 1, 1, 0));
                }
                bucket.Add(cheekMat);
                return cheekMat;
            }

            // 2. Additive CharaTexDistortion aura/wave overlays (_BLENDMODE_ADDITIVE / _BLENDMODE_SOFT_ADDITIVE)
            if (shaderLow.Contains("charatexdistortion") &&
                (kwLow.Contains("blendmode_additive") || kwLow.Contains("blendmode_soft_additive")))
            {
                Texture auraTex = FindExact(textures, info.MainTexName) ?? PickTexture(renderer, origMat, textures);
                var addMat = new Material(_additive) { mainTexture = auraTex };
                if (info.Name != null && addMat.HasProperty("_Color"))
                    addMat.SetColor("_Color", info.Tint);
                if (kwLow.Contains("soft_additive"))
                {
                    addMat.SetFloat("_SrcBlend", 4f);
                    addMat.SetFloat("_DstBlend", 1f);
                }
                bucket.Add(addMat);
                return addMat;
            }

            // 3. Alpha-blended CharaTexScroll ribbons (_ALPHABLEND_ON)
            if (shaderLow.Contains("charatexscroll") && (kwLow.Contains("alphablend_on") || info.StdDstBlend > 5f))
            {
                Texture scrTex = FindExact(textures, info.MainTexName) ?? PickTexture(renderer, origMat, textures);
                var scrMat = new Material(_stageSplitAlpha ?? _transparent) { mainTexture = scrTex };
                if (info.Name != null)
                {
                    if (scrMat.HasProperty("_Color")) scrMat.SetColor("_Color", info.Tint);
                    if (scrMat.HasProperty("_ScrollSpeed"))
                        scrMat.SetVector("_ScrollSpeed", new Vector4(info.CharaScroll.x, info.CharaScroll.y, 0f, 0f));
                    if (scrMat.HasProperty("_UseAmbient")) scrMat.SetFloat("_UseAmbient", 0f);
                }
                bucket.Add(scrMat);
                return scrMat;
            }

            // 4. Explicit glass / translucent parts
            if (combinedLow.Contains("glass") || combinedLow.Contains("_alpha"))
            {
                Texture glassTex = FindExact(textures, info.MainTexName) ?? PickTexture(renderer, origMat, textures);
                var glassMat = new Material(_transparent) { mainTexture = glassTex };
                if (info.Name != null && glassMat.HasProperty("_Color"))
                    glassMat.SetColor("_Color", info.Tint);
                bucket.Add(glassMat);
                return glassMat;
            }

            // 3. Cygames CharaDefaultRich / CharaDefault / CharaMayuRich + Hidden/CharaOutline
            Texture mainTex = FindExact(textures, info.MainTexName);
            if (mainTex == null && rawMatName.IndexOf("_obj", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                mainTex = textures?.FirstOrDefault(t => t != null &&
                    t.name.IndexOf("_obj", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    !IsMaskTexture(t.name));
            }
            mainTex ??= preferred ?? PickTexture(renderer, origMat, textures);

            bool allowSingleMaskFallback = !isHead;
            var ctrlTex = FindExact(textures, info.ControlMapName)
                       ?? FindCompanionMask(textures, mainTex?.name, "_multi", allowSingleMaskFallback);
            var specTex = FindExact(textures, info.SpecTexName)
                       ?? FindCompanionMask(textures, mainTex?.name, "_spec", allowSingleMaskFallback);
            var outlineTex = FindExact(textures, info.OutlineTexName);
            var envTex = ResolveGlobalEnvTex();

            var material = new Material(_opaque) { mainTexture = mainTex };
            if (ctrlTex != null && material.HasProperty("_ControlMap"))
            {
                material.SetTexture("_ControlMap", ctrlTex);
                material.SetFloat("_HasControlMap", 1f);
            }
            if (specTex != null && material.HasProperty("_SpecTex"))
            {
                material.SetTexture("_SpecTex", specTex);
                material.SetFloat("_HasSpecTex", 1f);
            }
            if (outlineTex != null && material.HasProperty("_OutlineTex"))
            {
                material.SetTexture("_OutlineTex", outlineTex);
                material.SetFloat("_HasOutlineTex", 1f);
            }
            if (envTex != null && material.HasProperty("_GlobalEnvTex"))
            {
                material.SetTexture("_GlobalEnvTex", envTex);
                material.SetFloat("_HasEnvTex", 1f);
            }

            if (info.Name != null)
            {
                if (material.HasProperty("_Color")) material.SetColor("_Color", info.Tint);
                if (material.HasProperty("_bSpecular")) material.SetFloat("_bSpecular", info.DisableSpecular);
                if (material.HasProperty("_SpecColor")) material.SetColor("_SpecColor", info.SpecColor);
                if (material.HasProperty("_SpecPower")) material.SetFloat("_SpecPower", Mathf.Max(1f, info.SpecPower));
                if (material.HasProperty("_SpecRate")) material.SetFloat("_SpecRate", info.SpecRate);
                if (material.HasProperty("_RimNormalAdjust")) material.SetFloat("_RimNormalAdjust", info.RimNormalAdjust);
                if (material.HasProperty("_RimColor")) material.SetColor("_RimColor", info.RimColor);
                if (material.HasProperty("_RimColorMulti")) material.SetColor("_RimColorMulti", info.RimColorMulti);
                if (material.HasProperty("_RimPower")) material.SetFloat("_RimPower", Mathf.Max(0.5f, info.RimPower));
                if (material.HasProperty("_RimRate")) material.SetFloat("_RimRate", info.RimRate);
                if (material.HasProperty("_RimShadow")) material.SetFloat("_RimShadow", info.RimShadow);
                if (material.HasProperty("_RimSpecRate")) material.SetFloat("_RimSpecRate", info.RimSpecRate);
                if (material.HasProperty("_EnvRate")) material.SetFloat("_EnvRate", info.EnvRate);
                if (material.HasProperty("_EnvBias")) material.SetFloat("_EnvBias", info.EnvBias);
                if (material.HasProperty("_outlineZOffset")) material.SetFloat("_outlineZOffset", info.OutlineZOffset);
                if (info.OutlineParam.y > 0.01f && material.HasProperty("_OutlineDarkness"))
                    material.SetFloat("_OutlineDarkness", info.OutlineParam.y);
            }

            bool isMayu = combinedLow.Contains("mayu") || shaderLow.Contains("mayu");
            bool isFlake = shaderLow.Contains("charatexflake");
            bool isLuminous = shaderLow.Contains("charatexluminous") &&
                (info.LuminousEnabled > 0.5f || kwLow.Contains("enable_luminous") || info.HasLuminous);
            // CharaTexAnim, CharaTexColorBlend, CharaTexDistortion, CharaTexFlake, CharaTexLuminous, CharaTexScroll have NO Outline pass in Cygames GLSL!
            bool isCharaTexSpecial = shaderLow.Contains("charatex");
            bool isExplicitSdOrUnlit = isMayu
                || shaderLow.Contains("unlit")
                || (!string.IsNullOrEmpty(shaderLow) && !shaderLow.Contains("rich") && shaderLow.Contains("charadefault"))
                || (isCharaTexSpecial && !isFlake && !kwLow.Contains("enable_rich") && (!info.HasCharaIsRich || info.CharaIsRich < 0.5f) && !shaderLow.Contains("charatexdistortion"));

            if (isFlake && material.HasProperty("_IsFlake"))
            {
                material.SetFloat("_IsFlake", 1f);
                material.SetFloat("_FlakeDecrease", info.FlakeDecrease);
                material.SetFloat("_FlakePower", Mathf.Max(0.01f, info.FlakePower));
                Color calced = new Color(
                    info.FlakeColor.r * info.FlakeIntensity,
                    info.FlakeColor.g * info.FlakeIntensity,
                    info.FlakeColor.b * info.FlakeIntensity,
                    1f);
                material.SetColor("_FlakeCalcedColor", calced);
            }

            if (isLuminous && material.HasProperty("_IsLuminous"))
            {
                material.SetFloat("_IsLuminous", 1f);
                material.SetColor("_LumBaseColor", info.LumBaseColor);
                material.SetColor("_LumChGColor", info.LumChGColor);
                material.SetFloat("_LumRange", Mathf.Max(0f, info.LumRange));
                material.SetFloat("_LumHighLight", info.LumHighLight);
                bool scrollX = info.LumScrollAxis > 0.5f || kwLow.Contains("scroll_x");
                material.SetFloat("_LumScrollAxis", scrollX ? 1f : 0f);
                material.SetFloat("_LumScrPos", info.LumScrPos);

                var hostGo = renderer != null ? renderer.gameObject : Root;
                if (hostGo != null)
                {
                    var anim = hostGo.GetComponent<CharaLuminousAnimator>() ?? hostGo.AddComponent<CharaLuminousAnimator>();
                    anim.AddMaterial(material, info);
                }
            }

            var mesh = MeshOf(renderer);
            bool hasBakedColors = mesh == null || !mesh.isReadable || mesh.colors32.Length > 0;

            if (material.HasProperty("_IsRich"))
                material.SetFloat("_IsRich", isExplicitSdOrUnlit ? 0f : 1f);

            if (isMayu || isCharaTexSpecial || shaderLow.Contains("nooutline") || shaderLow.Contains("unlit") || !hasBakedColors)
            {
                if (material.HasProperty("_OutlineWidth")) material.SetFloat("_OutlineWidth", 0f);
                if (material.HasProperty("_DefaultRimMask")) material.SetFloat("_DefaultRimMask", 0f);
            }
            else if (info.Name != null && info.OutlineParam.x > 0.01f && material.HasProperty("_OutlineWidth"))
            {
                material.SetFloat("_OutlineWidth", info.OutlineParam.x / 0.7f);
            }

            if (!isMayu && isHead && ctrlTex == null && !rawMatName.Contains("_obj"))
            {
                if (material.HasProperty("_DefaultRimMask")) material.SetFloat("_DefaultRimMask", 0.05f);
            }

            // CharaDefaultRich / CharaDefault / CharaMayuRich do NOT alpha-clip _MainTex.a
            // (serialized _Cutoff=0.5 in Unity m_SavedProperties is leftover from Standard shader!)
            if (material.HasProperty("_Cutoff"))
            {
                bool usesCutout = shaderLow.Contains("alphatest") || shaderLow.Contains("cutout");
                material.SetFloat("_Cutoff", usesCutout ? Mathf.Max(0.1f, info.Cutoff) : 0f);
            }

            bucket.Add(material);
            return material;
        }

        static string CleanMatName(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            const string inst = " (Instance)";
            return raw.EndsWith(inst, StringComparison.Ordinal)
                ? raw.Substring(0, raw.Length - inst.Length)
                : raw;
        }

        static Texture2D FindExact(IList<Texture2D> textures, string wanted)
        {
            if (textures == null || string.IsNullOrEmpty(wanted)) return null;
            return textures.FirstOrDefault(t => t != null &&
                string.Equals(t.name, wanted, StringComparison.OrdinalIgnoreCase));
        }

        static Texture2D FindCompanionMask(IList<Texture2D> textures, string mainTexName, string roleSuffix,
                                           bool allowSingleFallback = false)
        {
            if (textures == null || textures.Count == 0) return null;
            if (!string.IsNullOrEmpty(mainTexName))
            {
                string stem = mainTexName;
                foreach (string sfx in new[] { "_dfhq", "_dfnm", "_hq" })
                {
                    if (stem.EndsWith(sfx, StringComparison.OrdinalIgnoreCase))
                    {
                        stem = stem.Substring(0, stem.Length - sfx.Length);
                        break;
                    }
                }

                string[] exactCandidates = roleSuffix == "_multi"
                    ? new[] { stem + "_cthq", stem + "_multi_hq", stem + "_multi" }
                    : new[] { stem + "_sphq", stem + "_spec_hq", stem + "_spec" };

                foreach (string want in exactCandidates)
                {
                    var match = textures.FirstOrDefault(t => t != null &&
                        string.Equals(t.name, want, StringComparison.OrdinalIgnoreCase));
                    if (match != null) return match;
                }
            }

            if (!allowSingleFallback) return null;

            return textures.FirstOrDefault(t =>
            {
                if (t == null) return false;
                string low = t.name.ToLowerInvariant();
                return roleSuffix == "_multi"
                    ? (low.EndsWith("_cthq", StringComparison.Ordinal) ||
                       low.EndsWith("_multi_hq", StringComparison.Ordinal) ||
                       low.EndsWith("_multi", StringComparison.Ordinal))
                    : (low.EndsWith("_sphq", StringComparison.Ordinal) ||
                       low.EndsWith("_spec_hq", StringComparison.Ordinal) ||
                       low.EndsWith("_spec", StringComparison.Ordinal));
            });
        }

        static string NameOf(Renderer renderer, Material origMat)
        {
            var mesh = MeshOf(renderer);
            return renderer.name + " "
                 + (mesh != null ? mesh.name : "") + " "
                 + (origMat != null ? origMat.name : "");
        }

        static Texture PickTexture(Renderer renderer, Material origMat, IList<Texture2D> textures)
        {
            if (textures == null || textures.Count == 0) return null;

            if (origMat != null && origMat.mainTexture != null)
            {
                string want = origMat.mainTexture.name;
                var exact = textures.FirstOrDefault(t => t != null &&
                    string.Equals(t.name, want, StringComparison.OrdinalIgnoreCase));
                if (exact != null) return exact;
            }

            return textures
                       .Where(t => t != null &&
                                   t.name.IndexOf("cheek", StringComparison.OrdinalIgnoreCase) < 0 &&
                                   !IsMaskTexture(t.name))
                       .OrderByDescending(t => (long)t.width * t.height)
                       .FirstOrDefault()
                   ?? textures[0];
        }

        public static Bounds WorldBounds(GameObject root)
        {
            bool any = false;
            var bounds = new Bounds();
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                if (!renderer.enabled) continue;
                var mesh = MeshOf(renderer);
                var box = mesh != null
                    ? TransformBox(renderer.transform.localToWorldMatrix, mesh.bounds)
                    : renderer.bounds;

                if (!any) { bounds = box; any = true; }
                else bounds.Encapsulate(box);
            }
            return any ? bounds : new Bounds(root.transform.position, Vector3.one * 0.5f);
        }

        static Bounds TransformBox(Matrix4x4 matrix, Bounds local)
        {
            var world = new Bounds(matrix.MultiplyPoint3x4(local.center), Vector3.zero);
            Vector3 e = local.extents;
            for (int i = 0; i < 8; i++)
            {
                var corner = new Vector3(
                    (i & 1) == 0 ? -e.x : e.x,
                    (i & 2) == 0 ? -e.y : e.y,
                    (i & 4) == 0 ? -e.z : e.z);
                world.Encapsulate(matrix.MultiplyPoint3x4(local.center + corner));
            }
            return world;
        }

        public bool AddAccessory(string id, int variant = 0, string attachBone = null)
        {
            try
            {
                return AddAccessoryCore(id, variant, attachBone);
            }
            catch (Exception e)
            {
                Error = e.Message;
                return false;
            }
        }

        bool AddAccessoryCore(string id, int variant, string attachBone)
        {
            Error = null;
            if (Root == null)
            {
                Error = "no character to hang an accessory on";
                return false;
            }

            RemoveAccessory();

            int parsedCharaId = 0;
            if (!string.IsNullOrEmpty(CharaId)) int.TryParse(CharaId, out parsedCharaId);
            var accParam = LoadAccParam(id, parsedCharaId);

            string meshHq = CgssBundles.AccessoryMeshPrefix + id + "_hq" + CgssBundles.Unity3dExt;
            string meshSd = CgssBundles.AccessoryMeshPrefix + id + CgssBundles.Unity3dExt;
            string chosenMeshBundle = (_index != null && _index.TryGet(meshHq, out var hqAcc) && hqAcc.Present)
                ? meshHq
                : meshSd;

            var instance = InstantiateAccessoryBundle(chosenMeshBundle, meshSd, "acc" + id, out string loadedMeshBundle);
            if (instance == null)
            {
                Error = chosenMeshBundle + ": will not load";
                return false;
            }

            var allTex = AccessoryTextures(id, variant);
            ApplyAccessoryMaterials(instance, loadedMeshBundle, allTex);

            bool autoMode = string.IsNullOrEmpty(attachBone);
            string autoBoneName = accParam.HasCharaOverride && !string.IsNullOrEmpty(accParam.AttachMain)
                ? accParam.AttachMain
                : (!string.IsNullOrEmpty(accParam.DefaultNode) ? accParam.DefaultNode : CgssSkeleton.DefaultAttachBone);

            string desiredBone = autoMode ? autoBoneName : attachBone;
            var bone = FindAttachBone(desiredBone);
            instance.transform.SetParent(bone, false);

            bool applyCharaOffset = accParam.HasCharaOverride &&
                                    (autoMode || string.Equals(bone.name, autoBoneName, StringComparison.Ordinal));
            instance.transform.localPosition = applyCharaOffset ? accParam.OffsetMain : Vector3.zero;
            instance.transform.localRotation = applyCharaOffset ? Quaternion.Euler(accParam.RotateMain) : Quaternion.identity;
            instance.transform.localScale = applyCharaOffset ? accParam.ScaleMain : Vector3.one;

            LastAttachBone = bone.name;
            LastUsedAccParam = autoMode && accParam.Found;
            _accessory.Add(instance);

            // Spawn paired sub-accessory (e.g. 3d_md_accXXXX_sub01_hq.unity3d) when specified by AccParam
            if (autoMode && accParam.HasCharaOverride && accParam.IdxSub > 0)
            {
                string subTag = $"_sub{accParam.IdxSub:D2}";
                string subHq = CgssBundles.AccessoryMeshPrefix + id + subTag + "_hq" + CgssBundles.Unity3dExt;
                string subSd = CgssBundles.AccessoryMeshPrefix + id + subTag + CgssBundles.Unity3dExt;
                string chosenSub = (_index != null && _index.TryGet(subHq, out var hqSub) && hqSub.Present) ? subHq : subSd;
                var subInst = InstantiateAccessoryBundle(chosenSub, subSd, "acc" + id + subTag, out string loadedSubBundle);
                if (subInst != null)
                {
                    ApplyAccessoryMaterials(subInst, loadedSubBundle, allTex);
                    string subBoneName = !string.IsNullOrEmpty(accParam.AttachSub) ? accParam.AttachSub : autoBoneName;
                    var subBone = FindAttachBone(subBoneName);
                    subInst.transform.SetParent(subBone, false);
                    subInst.transform.localPosition = accParam.OffsetSub;
                    subInst.transform.localRotation = Quaternion.Euler(accParam.RotateSub);
                    subInst.transform.localScale = accParam.ScaleSub;
                    _accessory.Add(subInst);
                }
            }

            return true;
        }

        CuttTimeline.AccPlacement LoadAccParam(string id, int charaId)
        {
            if (_host == null || string.IsNullOrEmpty(id))
                return new CuttTimeline.AccPlacement { ScaleMain = Vector3.one, ScaleSub = Vector3.one };

            string prmName = "3d_prm_acc" + id + CgssBundles.Unity3dExt;
            if (_index != null && (!_index.TryGet(prmName, out var info) || !info.Present))
                return new CuttTimeline.AccPlacement { ScaleMain = Vector3.one, ScaleSub = Vector3.one };

            try
            {
                return CuttTimeline.ReadAccParam(_host.ReadPlainUnityFs(prmName), charaId);
            }
            catch (Exception)
            {
                return new CuttTimeline.AccPlacement { ScaleMain = Vector3.one, ScaleSub = Vector3.one };
            }
        }

        GameObject InstantiateAccessoryBundle(string primaryBundle, string fallbackBundle, string objName, out string loadedBundleName)
        {
            loadedBundleName = primaryBundle;
            AssetBundle bundle = null;
            if (_index == null || (_index.TryGet(primaryBundle, out var pInfo) && pInfo.Present))
                bundle = _host.Load(primaryBundle);
            if (bundle == null && fallbackBundle != primaryBundle &&
                (_index == null || (_index.TryGet(fallbackBundle, out var fInfo) && fInfo.Present)))
            {
                loadedBundleName = fallbackBundle;
                bundle = _host.Load(fallbackBundle);
            }
            if (bundle == null) return null;

            var assets = bundle.LoadAllAssets();
            var prefab = PickModelPrefab(assets) ?? assets.OfType<GameObject>().FirstOrDefault();
            GameObject instance;
            if (prefab != null)
            {
                instance = UnityEngine.Object.Instantiate(prefab);
            }
            else
            {
                var mesh = assets.OfType<Mesh>().FirstOrDefault();
                if (mesh == null) return null;
                instance = new GameObject(objName);
                instance.AddComponent<MeshFilter>().sharedMesh = mesh;
                instance.AddComponent<MeshRenderer>();
            }
            instance.name = objName;
            return instance;
        }

        void ApplyAccessoryMaterials(GameObject instance, string meshBundleName, List<Texture2D> allTex)
        {
            var albedos = allTex.Where(t => t != null && !IsMaskTexture(t.name)).ToList();
            Texture preferred = albedos
                .OrderByDescending(t => (long)t.width * t.height)
                .FirstOrDefault();

            var matInfos = ReadBundleMaterials(meshBundleName);
            Texture2D flat = null;

            foreach (var renderer in instance.GetComponentsInChildren<Renderer>(true))
            {
                var mesh = MeshOf(renderer);
                bool mapped = mesh == null || !mesh.isReadable || mesh.uv.Length > 0;
                Texture usePreferred = mapped ? preferred : null;
                if (usePreferred == null && albedos.Count > 0)
                {
                    flat ??= FlatColour(albedos);
                    usePreferred = flat;
                }

                var origMats = renderer.sharedMaterials;
                int slots = origMats != null && origMats.Length > 0 ? origMats.Length : 1;
                var rebuilt = new Material[slots];
                for (int i = 0; i < slots; i++)
                {
                    Material orig = origMats != null && i < origMats.Length ? origMats[i] : null;
                    rebuilt[i] = BuildMaterial(renderer, orig, allTex, usePreferred, matInfos, isHead: false, _accessory);
                }
                renderer.sharedMaterials = rebuilt;
                if (renderer is SkinnedMeshRenderer skinned) skinned.updateWhenOffscreen = true;
            }
        }

        public void RemoveAccessory()
        {
            foreach (var created in _accessory)
                if (created != null) UnityEngine.Object.Destroy(created);
            _accessory.Clear();
            LastAttachBone = null;
            LastUsedAccParam = false;
        }

        public IReadOnlyList<string> AttachBones()
        {
            if (Root == null) return Array.Empty<string>();

            var wanted = new[] { CgssSkeleton.DefaultAttachBone, "Head_Attach_L01", "Head_Attach_R01",
                                 "Hand_Attach_L", "Hand_Attach_R" };
            var found = new List<string>();
            var transforms = Root.GetComponentsInChildren<Transform>(true);
            foreach (string name in wanted)
                if (transforms.Any(t => t.name == name)) found.Add(name);
            return found;
        }

        Transform FindAttachBone(string name)
        {
            var transforms = Root.GetComponentsInChildren<Transform>(true);
            if (!string.IsNullOrEmpty(name))
            {
                var chosen = transforms.FirstOrDefault(t => t.name == name);
                if (chosen != null) return chosen;
            }

            var attach = transforms.FirstOrDefault(t => t.name == CgssSkeleton.DefaultAttachBone);
            if (attach != null) return attach;

            var head = transforms.FirstOrDefault(t => t.name == CgssSkeleton.HeadBone);
            return head != null ? head : Root.transform;
        }

        List<Texture2D> AccessoryTextures(string id, int variant)
        {
            var found = new List<Texture2D>();
            int chosenV = variant;

            // 1. Diffuse / Albedo bundle
            (string bundle, int v)[] albedoCandidates =
            {
                ($"{CgssBundles.AccessoryTexPrefix}{id}_{variant}_hq{CgssBundles.Unity3dExt}", variant),
                ($"{CgssBundles.AccessoryTexPrefix}{id}_{variant}_dfhq{CgssBundles.Unity3dExt}", variant),
                ($"{CgssBundles.AccessoryTexPrefix}{id}_{variant}{CgssBundles.Unity3dExt}", variant),
                ($"{CgssBundles.AccessoryTexPrefix}{id}_0_hq{CgssBundles.Unity3dExt}", 0),
                ($"{CgssBundles.AccessoryTexPrefix}{id}_0_dfhq{CgssBundles.Unity3dExt}", 0),
                ($"{CgssBundles.AccessoryTexPrefix}{id}_0{CgssBundles.Unity3dExt}", 0),
            };

            foreach (var (name, v) in albedoCandidates)
            {
                if (_index != null && (!_index.TryGet(name, out var info) || !info.Present)) continue;
                var loaded = _host.Textures(name).Where(t => t != null).ToList();
                if (loaded.Count > 0)
                {
                    found.AddRange(loaded);
                    chosenV = v;
                    break;
                }
            }

            // 2. Companion _ControlMap bundle (_cthq / _multi)
            TryLoadFirstCompanion(found,
                $"{CgssBundles.AccessoryTexPrefix}{id}_{chosenV}_cthq{CgssBundles.Unity3dExt}",
                $"{CgssBundles.AccessoryTexPrefix}{id}_{chosenV}_multi{CgssBundles.Unity3dExt}",
                $"{CgssBundles.AccessoryTexPrefix}{id}_0_cthq{CgssBundles.Unity3dExt}",
                $"{CgssBundles.AccessoryTexPrefix}{id}_0_multi{CgssBundles.Unity3dExt}");

            // 3. Companion _SpecTex bundle (_sphq / _spec)
            TryLoadFirstCompanion(found,
                $"{CgssBundles.AccessoryTexPrefix}{id}_{chosenV}_sphq{CgssBundles.Unity3dExt}",
                $"{CgssBundles.AccessoryTexPrefix}{id}_{chosenV}_spec{CgssBundles.Unity3dExt}",
                $"{CgssBundles.AccessoryTexPrefix}{id}_0_sphq{CgssBundles.Unity3dExt}",
                $"{CgssBundles.AccessoryTexPrefix}{id}_0_spec{CgssBundles.Unity3dExt}");

            return found;
        }

        Texture2D FlatColour(IList<Texture2D> textures)
        {
            var source = textures[0];
            var pixels = source.GetPixels32();
            long r = 0, g = 0, b = 0, a = 0;
            foreach (var pixel in pixels)
            {
                r += pixel.r; g += pixel.g; b += pixel.b; a += pixel.a;
            }

            long count = Math.Max(1, pixels.Length);
            var colour = new Color32((byte)(r / count), (byte)(g / count), (byte)(b / count), (byte)(a / count));
            var flat = new Texture2D(1, 1, TextureFormat.RGBA32, false) { name = source.name + "_flat" };
            flat.SetPixels32(new[] { colour });
            flat.Apply();
            _accessory.Add(flat);
            return flat;
        }

        public void Dispose()
        {
            RemoveAccessory();

            if (Face != null)
            {
                Face.Dispose();
                Face = null;
            }

            foreach (var created in _created)
                if (created != null) UnityEngine.Object.Destroy(created);
            _created.Clear();
            _cheekRenderers.Clear();

            if (Root != null)
            {
                UnityEngine.Object.Destroy(Root);
                Root = null;
            }
            if (Body != null)
            {
                UnityEngine.Object.Destroy(Body);
                Body = null;
            }
            if (Head != null)
            {
                UnityEngine.Object.Destroy(Head);
                Head = null;
            }
        }
    }
}
