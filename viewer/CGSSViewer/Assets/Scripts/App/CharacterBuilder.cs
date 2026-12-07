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

        readonly BundleIndex _index;
        readonly BundleHost _host;
        readonly Dictionary<string, string> _bodies;
        readonly BodyCatalog _catalog;
        readonly List<UnityEngine.Object> _created = new List<UnityEngine.Object>();
        readonly List<UnityEngine.Object> _accessory = new List<UnityEngine.Object>();

        public GameObject Root { get; private set; }
        public GameObject Body { get; private set; }
        public GameObject Head { get; private set; }
        public string Error { get; private set; }
        public string CharaId { get; private set; }
        public string DressId { get; private set; }
        public string BodyName { get; private set; }
        public string LastAttachBone { get; private set; }
        public FaceSet Face { get; private set; }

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
            if (_opaque == null) _opaque = Shader.Find("CGSS/Opaque") ?? Shader.Find(CgssShaders.UnlitOpaque);
            if (_cheek == null) _cheek = Shader.Find("CGSS/Cheek") ?? _transparent;
            if (_transparent == null) _transparent = Shader.Find("CGSS/Transparent") ?? Shader.Find(CgssShaders.UnlitTransparent);
            if (_additive == null) _additive = Shader.Find("CGSS/Additive") ?? _transparent;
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

                string bodyName = ResolveBodyBundle(charaId, dressId);
                if (!string.IsNullOrEmpty(bodyName))
                {
                    var body = AttachBody(head, bodyName, charaId, dressId);
                    if (body != null) Root = body;
                }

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

            foreach (string texBundle in candidates)
            {
                if (_index == null || !_index.TryGet(texBundle, out var info) || !info.Present) continue;
                try
                {
                    // Keep ALL textures (including _multi and _spec masks!) in `textures` for CharaDefaultRich
                    var allDecoded = _host.Textures(texBundle).Where(t => t != null).ToList();
                    var albedos = allDecoded.Where(t => !IsMaskTexture(t.name)).ToList();
                    if (albedos.Count > 0)
                    {
                        textures.AddRange(allDecoded);
                        return albedos.OrderByDescending(t => (long)t.width * t.height).First();
                    }

                    var allLoaded = _host.Load(texBundle)?.LoadAllAssets().OfType<Texture2D>().Where(t => t != null).ToList();
                    if (allLoaded != null && allLoaded.Count > 0)
                    {
                        textures.AddRange(allLoaded);
                        var main = allLoaded.FirstOrDefault(t => !IsMaskTexture(t.name));
                        if (main != null) return main;
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[chara] {texBundle}: texture load failed, {e.Message}");
                }
            }

            return textures
                .Where(t => t != null && !IsMaskTexture(t.name))
                .OrderByDescending(t => (long)t.width * t.height)
                .FirstOrDefault();
        }

        static bool IsMaskTexture(string texName)
        {
            if (string.IsNullOrEmpty(texName)) return false;
            string low = texName.ToLowerInvariant();
            return low.EndsWith("_multi", StringComparison.Ordinal)
                || low.EndsWith("_multi_hq", StringComparison.Ordinal)
                || low.Contains("_multi_")
                || low.EndsWith("_spec", StringComparison.Ordinal)
                || low.EndsWith("_spec_hq", StringComparison.Ordinal)
                || low.Contains("_spec_")
                || low.Contains("_ctrl");
        }

        void Remap(GameObject go, IList<Texture2D> textures, Texture preferred,
                   Dictionary<string, CuttTimeline.StageMatInfo> matInfos, bool isHead)
        {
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
                    rebuilt[i] = BuildMaterial(renderer, orig, textures, preferred, matInfos, isHead);
                }
                renderer.sharedMaterials = rebuilt;

                if (renderer is SkinnedMeshRenderer skinned) skinned.updateWhenOffscreen = true;
            }
        }

        static Mesh MeshOf(Renderer renderer)
        {
            if (renderer is SkinnedMeshRenderer skinned) return skinned.sharedMesh;
            var filter = renderer.GetComponent<MeshFilter>();
            return filter != null ? filter.sharedMesh : null;
        }

        Material BuildMaterial(Renderer renderer, Material origMat, IList<Texture2D> textures, Texture preferred,
                               Dictionary<string, CuttTimeline.StageMatInfo> matInfos, bool isHead)
        {
            string rawMatName = origMat != null ? CleanMatName(origMat.name) : "";
            CuttTimeline.StageMatInfo info = default;
            if (matInfos != null && !string.IsNullOrEmpty(rawMatName))
                matInfos.TryGetValue(rawMatName, out info);

            string combinedLow = NameOf(renderer, origMat).ToLowerInvariant();
            string shaderLow = (info.ShaderName ?? "").ToLowerInvariant();

            // 1. Cygames Transparent2Tex split-alpha cheek blush (cheek_C + cheek_A)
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
                _created.Add(cheekMat);
                return cheekMat;
            }

            // 2. Explicit glass / translucent parts
            if (combinedLow.Contains("glass") || combinedLow.Contains("_alpha"))
            {
                Texture glassTex = FindExact(textures, info.MainTexName) ?? PickTexture(renderer, origMat, textures);
                var glassMat = new Material(_transparent) { mainTexture = glassTex };
                if (info.Name != null && glassMat.HasProperty("_Color"))
                    glassMat.SetColor("_Color", info.Tint);
                _created.Add(glassMat);
                return glassMat;
            }

            // 3. Cygames CharaDefaultRich / CharaMayuRich with _ControlMap, _SpecTex, and cel outline
            Texture mainTex = FindExact(textures, info.MainTexName);
            if (mainTex == null && rawMatName.IndexOf("_obj", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                mainTex = textures?.FirstOrDefault(t => t != null &&
                    t.name.IndexOf("_obj", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    !IsMaskTexture(t.name));
            }
            mainTex ??= preferred ?? PickTexture(renderer, origMat, textures);

            var ctrlTex = FindExact(textures, info.ControlMapName) ?? FindCompanionMask(textures, mainTex?.name, "_multi");
            var specTex = FindExact(textures, info.SpecTexName) ?? FindCompanionMask(textures, mainTex?.name, "_spec");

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

            if (info.Name != null)
            {
                if (material.HasProperty("_bSpecular")) material.SetFloat("_bSpecular", info.DisableSpecular);
                if (material.HasProperty("_SpecColor")) material.SetColor("_SpecColor", info.SpecColor);
                if (material.HasProperty("_SpecPower")) material.SetFloat("_SpecPower", Mathf.Max(1f, info.SpecPower));
                if (material.HasProperty("_SpecRate")) material.SetFloat("_SpecRate", info.SpecRate);
                if (material.HasProperty("_RimColor")) material.SetColor("_RimColor", info.RimColor);
                if (material.HasProperty("_RimPower")) material.SetFloat("_RimPower", Mathf.Max(0.5f, info.RimPower));
                if (material.HasProperty("_RimRate")) material.SetFloat("_RimRate", info.RimRate);
            }

            bool isMayu = combinedLow.Contains("mayu") || shaderLow.Contains("mayu");
            if (isMayu)
            {
                if (material.HasProperty("_OutlineWidth")) material.SetFloat("_OutlineWidth", 0f);
                if (material.HasProperty("_DefaultRimMask")) material.SetFloat("_DefaultRimMask", 0f);
            }
            else if (isHead && ctrlTex == null && !rawMatName.Contains("_obj"))
            {
                // Prevent rim-light washout on SD faces/eyeballs that lack a _multi mask
                if (material.HasProperty("_DefaultRimMask")) material.SetFloat("_DefaultRimMask", 0.06f);
            }

            if (material.HasProperty("_Cutoff"))
            {
                float cutoff = info.Name != null && info.Cutoff >= 0f
                    ? info.Cutoff
                    : ((combinedLow.Contains("face") || combinedLow.Contains("skin")) ? 0.02f : 0.25f);
                material.SetFloat("_Cutoff", cutoff);
            }

            _created.Add(material);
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

        static Texture2D FindCompanionMask(IList<Texture2D> textures, string mainTexName, string roleSuffix)
        {
            if (textures == null || string.IsNullOrEmpty(mainTexName)) return null;
            string stem = mainTexName.EndsWith("_hq", StringComparison.OrdinalIgnoreCase)
                ? mainTexName.Substring(0, mainTexName.Length - 3)
                : mainTexName;

            string wantHq = stem + roleSuffix + "_hq";
            string wantSd = stem + roleSuffix;
            return textures.FirstOrDefault(t => t != null &&
                       (string.Equals(t.name, wantHq, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(t.name, wantSd, StringComparison.OrdinalIgnoreCase)));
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

            string meshHq = CgssBundles.AccessoryMeshPrefix + id + "_hq" + CgssBundles.Unity3dExt;
            string meshSd = CgssBundles.AccessoryMeshPrefix + id + CgssBundles.Unity3dExt;
            string meshName = (_index != null && _index.TryGet(meshHq, out var hqAcc) && hqAcc.Present) ? meshHq : meshSd;

            var bundle = _host.Load(meshName) ?? (meshName != meshSd ? _host.Load(meshSd) : null);
            if (bundle == null)
            {
                Error = meshName + ": will not load";
                return false;
            }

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
                if (mesh == null)
                {
                    Error = meshName + ": no GameObject or mesh inside";
                    return false;
                }

                instance = new GameObject("acc" + id);
                instance.AddComponent<MeshFilter>().sharedMesh = mesh;
                instance.AddComponent<MeshRenderer>();
            }

            instance.name = "acc" + id;

            var allTex = AccessoryTextures(id, variant);
            var albedos = allTex.Where(t => !IsMaskTexture(t.name)).ToList();
            Texture2D flat = null;
            foreach (var renderer in instance.GetComponentsInChildren<Renderer>(true))
            {
                var mesh = MeshOf(renderer);
                bool mapped = mesh == null || !mesh.isReadable || mesh.uv.Length > 0;
                Texture texture = mapped ? (Texture)albedos.FirstOrDefault() : null;
                if (texture == null && albedos.Count > 0)
                {
                    flat ??= FlatColour(albedos);
                    texture = flat;
                }

                var material = new Material(_opaque) { mainTexture = texture };
                var ctrlTex = FindCompanionMask(allTex, texture?.name, "_multi");
                var specTex = FindCompanionMask(allTex, texture?.name, "_spec");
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
                // Accessories without vertex color channels shouldn't extrude full-weight outlines
                if (mesh != null && mesh.isReadable && mesh.colors32.Length == 0 && material.HasProperty("_OutlineWidth"))
                    material.SetFloat("_OutlineWidth", 0.35f);

                _accessory.Add(material);
                renderer.sharedMaterials = Enumerable.Repeat(material, Mathf.Max(1, renderer.sharedMaterials.Length)).ToArray();
            }

            var bone = FindAttachBone(attachBone);
            instance.transform.SetParent(bone, false);
            instance.transform.localPosition = Vector3.zero;
            instance.transform.localRotation = Quaternion.identity;
            instance.transform.localScale = Vector3.one;

            LastAttachBone = bone.name;
            _accessory.Add(instance);
            return true;
        }

        public void RemoveAccessory()
        {
            foreach (var created in _accessory)
                if (created != null) UnityEngine.Object.Destroy(created);
            _accessory.Clear();
            LastAttachBone = null;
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
            foreach (string name in new[]
            {
                $"{CgssBundles.AccessoryTexPrefix}{id}_{variant}_hq{CgssBundles.Unity3dExt}",
                $"{CgssBundles.AccessoryTexPrefix}{id}_{variant}{CgssBundles.Unity3dExt}",
                $"{CgssBundles.AccessoryTexPrefix}{id}_0_hq{CgssBundles.Unity3dExt}",
                $"{CgssBundles.AccessoryTexPrefix}{id}_0{CgssBundles.Unity3dExt}",
            })
            {
                if (_index == null || !_index.TryGet(name, out var info) || !info.Present) continue;
                if (found.Count > 0) break;
                found.AddRange(_host.Textures(name).Where(t => t != null));
            }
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

            if (Root != null)
            {
                UnityEngine.Object.Destroy(Root);
                Root = null;
            }
            Body = null;
            Head = null;
        }
    }
}
