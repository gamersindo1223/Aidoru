using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CGSSViewer.Assets;
using CGSSViewer.Generated;
using UnityEngine;

namespace CGSSViewer.App
{
    /// <summary>
    /// Resolves CGSS character body meshes, body textures, and canonical live
    /// unit positions from <see cref="BundleIndex"/> and the master JSON tables.
    ///
    /// CGSS stores bodies in two families:
    ///   1. Unique dress bodies: <c>3d_md_body{dressId}[_hq].unity3d</c>
    ///   2. Shared/common bodies: <c>3d_md_body{dressId}_{height}_{weight}_{bust}[_hq].unity3d</c>
    ///      paired with <c>3d_tx_body{dressId}_{height}_{bust}_{skin}[_hq].unity3d</c>
    /// </summary>
    public sealed class BodyCatalog
    {
        [Serializable]
        sealed class CharaRow
        {
            public int chara_id;
            public string name;
            public int height;
            public int hand;
            public int model_height_id;
            public int model_weight_id;
            public int model_bust_id;
            public int model_skin_id;
            public int type;
        }

        [Serializable]
        sealed class CharaTable { public CharaRow[] rows; }

        [Serializable]
        sealed class LivePosRow
        {
            public int live_data_id;
            public int position_num;
            public int chara_position_1;
            public int dress_position_1;
            public int chara_position_2;
            public int dress_position_2;
            public int chara_position_3;
            public int dress_position_3;
            public int chara_position_4;
            public int dress_position_4;
            public int chara_position_5;
            public int dress_position_5;
        }

        [Serializable]
        sealed class LivePosTable { public LivePosRow[] rows; }

        public struct CharaModelSpec
        {
            public int HeightCm;
            public bool LeftHanded;
            public int Height;
            public int Weight;
            public int Bust;
            public int Skin;
            public int Attribute;
        }

        public struct ParamVariant
        {
            public string Bundle;
            public int A;
            public int B;
            public int C;
            public bool Hq;
        }

        public struct LiveSlotSpec
        {
            public string CharaId;
            public string DressId;
        }

        readonly Dictionary<string, CharaModelSpec> _specs = new Dictionary<string, CharaModelSpec>(StringComparer.Ordinal);
        readonly Dictionary<string, string> _exactMeshes = new Dictionary<string, string>(StringComparer.Ordinal);
        readonly Dictionary<string, List<ParamVariant>> _paramMeshes = new Dictionary<string, List<ParamVariant>>(StringComparer.Ordinal);
        readonly Dictionary<string, string> _exactTextures = new Dictionary<string, string>(StringComparer.Ordinal);
        readonly Dictionary<string, List<ParamVariant>> _paramTextures = new Dictionary<string, List<ParamVariant>>(StringComparer.Ordinal);
        readonly Dictionary<int, LiveSlotSpec[]> _livePositions = new Dictionary<int, LiveSlotSpec[]>();

        public int MeshDressCount => _exactMeshes.Count + _paramMeshes.Count;
        public int CharaSpecCount => _specs.Count;
        public int LiveLineupCount => _livePositions.Count;

        public BodyCatalog(BundleIndex index, string masterDir)
        {
            if (index != null) IndexBundles(index);
            if (!string.IsNullOrEmpty(masterDir))
            {
                LoadCharaSpecs(Path.Combine(masterDir, "tables", "chara_data.json"));
                LoadLivePositions(Path.Combine(masterDir, "tables", "live_data_position.json"));
            }
        }

        public bool TryGetCharaSpec(string charaId, out CharaModelSpec spec)
        {
            if (!string.IsNullOrEmpty(charaId) && _specs.TryGetValue(charaId, out spec))
                return true;
            spec = new CharaModelSpec { HeightCm = 158, Height = 1, Weight = 0, Bust = 1, Skin = 1, Attribute = 1 };
            return false;
        }

        /// <summary>Returns canonical 1..5 performer slots from live_data_position when defined.</summary>
        public LiveSlotSpec[] GetLiveLineup(int songId)
        {
            return _livePositions.TryGetValue(songId, out var slots) ? slots : null;
        }

        /// <summary>"3d_chara_head_0083_9005.unity3d" -> ("0083", "9005").</summary>
        public static void ParseHeadName(string headName, out string charaId, out string dressId)
        {
            charaId = null;
            dressId = null;
            if (string.IsNullOrEmpty(headName)) return;
            string stem = headName.EndsWith(CgssBundles.Unity3dExt, StringComparison.Ordinal)
                ? headName.Substring(0, headName.Length - CgssBundles.Unity3dExt.Length)
                : headName;
            string[] parts = stem.Split('_');
            if (parts.Length >= 4 && parts[3].Length >= 3) charaId = parts[3];
            if (parts.Length >= 5 && parts[4].Length >= 3) dressId = parts[4];
        }

        public string ResolveBodyMesh(string charaId, string dressId)
        {
            TryGetCharaSpec(charaId, out var spec);

            // 1. Exact dress mesh (e.g. 3d_md_body9005_hq.unity3d / 3d_md_body9005.unity3d)
            if (!string.IsNullOrEmpty(dressId))
            {
                if (_exactMeshes.TryGetValue(dressId, out string exact)) return exact;
                if (_paramMeshes.TryGetValue(dressId, out var list))
                    return BestMeshVariant(list, spec);
            }

            // 2. Character-ID mesh (NPCs like 0020 Chihiro)
            if (!string.IsNullOrEmpty(charaId))
            {
                if (_exactMeshes.TryGetValue(charaId, out string charaExact)) return charaExact;
                if (_paramMeshes.TryGetValue(charaId, out var charaList))
                    return BestMeshVariant(charaList, spec);
            }

            // 3. Common Cinderella stage dress matching idol's height/weight/bust
            foreach (string common in new[] { "0001", "0003", "0002" })
            {
                if (_paramMeshes.TryGetValue(common, out var commonList))
                    return BestMeshVariant(commonList, spec);
                if (_exactMeshes.TryGetValue(common, out string commonExact))
                    return commonExact;
            }

            return _exactMeshes.Values.FirstOrDefault()
                ?? _paramMeshes.Values.SelectMany(x => x).Select(x => x.Bundle).FirstOrDefault();
        }

        public string ResolveBodyTexture(string charaId, string dressId, string chosenMeshBundle)
        {
            TryGetCharaSpec(charaId, out var spec);

            // Derive actual dress ID from the chosen mesh so fallback meshes get matching UVs!
            string meshDressId = ExtractBodyId(chosenMeshBundle, CgssBundles.BodyMeshPrefix, out _, out _, out _, out _, out bool meshHasParams);
            string targetDress = !string.IsNullOrEmpty(meshDressId) ? meshDressId : dressId;

            if (!string.IsNullOrEmpty(targetDress))
            {
                if (!meshHasParams && _exactTextures.TryGetValue(targetDress, out string exact))
                    return exact;
                if (_paramTextures.TryGetValue(targetDress, out var pList))
                    return BestTexVariant(pList, spec);
                if (_exactTextures.TryGetValue(targetDress, out string exactFallback))
                    return exactFallback;
            }

            // Direct stem swap fallback
            if (!string.IsNullOrEmpty(chosenMeshBundle))
            {
                string swapped = chosenMeshBundle.Replace(CgssBundles.BodyMeshPrefix, CgssBundles.BodyTexPrefix);
                return swapped;
            }
            return null;
        }

        static string BestMeshVariant(List<ParamVariant> list, CharaModelSpec spec)
        {
            ParamVariant best = list[0];
            int bestScore = int.MaxValue;
            for (int i = 0; i < list.Count; i++)
            {
                var v = list[i];
                // Mesh params are (height, weight, bust)
                int dist = Math.Abs(v.A - spec.Height) * 100
                         + Math.Abs(v.B - spec.Weight) * 20
                         + Math.Abs(v.C - spec.Bust) * 10
                         - (v.Hq ? 1 : 0);
                if (dist < bestScore)
                {
                    bestScore = dist;
                    best = v;
                }
            }
            return best.Bundle;
        }

        static string BestTexVariant(List<ParamVariant> list, CharaModelSpec spec)
        {
            ParamVariant best = list[0];
            int bestScore = int.MaxValue;
            for (int i = 0; i < list.Count; i++)
            {
                var v = list[i];
                // Texture params in CGSS are (height, bust, skin) or (height, skin, bust)
                int distHbs = Math.Abs(v.A - spec.Height) * 100
                            + Math.Abs(v.B - spec.Bust) * 20
                            + Math.Abs(v.C - spec.Skin) * 10;
                int distHwb = Math.Abs(v.A - spec.Height) * 100
                            + Math.Abs(v.B - spec.Weight) * 20
                            + Math.Abs(v.C - spec.Skin) * 10;
                int dist = Math.Min(distHbs, distHwb) - (v.Hq ? 1 : 0);
                if (dist < bestScore)
                {
                    bestScore = dist;
                    best = v;
                }
            }
            return best.Bundle;
        }

        void IndexBundles(BundleIndex index)
        {
            foreach (string name in index.Names)
            {
                if (!name.EndsWith(CgssBundles.Unity3dExt, StringComparison.Ordinal)) continue;
                if (!index.TryGet(name, out var info) || !info.Present) continue;

                if (name.StartsWith(CgssBundles.BodyMeshPrefix, StringComparison.Ordinal))
                {
                    if (name.Contains("_flare") || name.Contains("_sub")) continue;
                    string id = ExtractBodyId(name, CgssBundles.BodyMeshPrefix, out int a, out int b, out int c, out bool hq, out bool hasParams);
                    if (string.IsNullOrEmpty(id)) continue;

                    if (!hasParams)
                    {
                        if (!_exactMeshes.TryGetValue(id, out string cur) || (hq && !cur.Contains("_hq")))
                            _exactMeshes[id] = name;
                    }
                    else
                    {
                        if (!_paramMeshes.TryGetValue(id, out var list))
                            _paramMeshes[id] = list = new List<ParamVariant>();
                        list.Add(new ParamVariant { Bundle = name, A = a, B = b, C = c, Hq = hq });
                    }
                }
                else if (name.StartsWith(CgssBundles.BodyTexPrefix, StringComparison.Ordinal))
                {
                    if (name.Contains("_multi") || name.Contains("_spec") || name.Contains("_sphq") ||
                        name.Contains("_cthq") || name.Contains("_mask") || name.Contains("_flare") || name.Contains("_sub"))
                        continue;
                    string id = ExtractBodyId(name, CgssBundles.BodyTexPrefix, out int a, out int b, out int c, out bool hq, out bool hasParams);
                    if (string.IsNullOrEmpty(id)) continue;

                    if (!hasParams)
                    {
                        if (!_exactTextures.TryGetValue(id, out string cur) || (hq && !cur.Contains("_hq")))
                            _exactTextures[id] = name;
                    }
                    else
                    {
                        if (!_paramTextures.TryGetValue(id, out var list))
                            _paramTextures[id] = list = new List<ParamVariant>();
                        list.Add(new ParamVariant { Bundle = name, A = a, B = b, C = c, Hq = hq });
                    }
                }
            }
        }

        static string ExtractBodyId(string bundleName, string prefix,
                                    out int a, out int b, out int c, out bool hq, out bool hasParams)
        {
            a = b = c = 0;
            hq = false;
            hasParams = false;
            if (string.IsNullOrEmpty(bundleName) || !bundleName.StartsWith(prefix, StringComparison.Ordinal) || ModelVariant.IsChibi(bundleName))
                return null;

            string stem = bundleName.EndsWith(CgssBundles.Unity3dExt, StringComparison.Ordinal)
                ? bundleName.Substring(prefix.Length, bundleName.Length - prefix.Length - CgssBundles.Unity3dExt.Length)
                : bundleName.Substring(prefix.Length);

            if (stem.EndsWith("_hq", StringComparison.Ordinal))
            {
                hq = true;
                stem = stem.Substring(0, stem.Length - 3);
            }

            string[] parts = stem.Split('_');
            if (parts.Length == 0 || parts[0].Length == 0 || !parts[0].All(char.IsDigit))
                return null;

            if (parts.Length >= 4 &&
                int.TryParse(parts[1], out a) &&
                int.TryParse(parts[2], out b) &&
                int.TryParse(parts[3], out c))
            {
                hasParams = true;
            }
            return parts[0];
        }

        void LoadCharaSpecs(string jsonPath)
        {
            if (!File.Exists(jsonPath)) return;
            try
            {
                string raw = File.ReadAllText(jsonPath);
                var table = JsonUtility.FromJson<CharaTable>("{\"rows\":" + raw + "}");
                if (table?.rows == null) return;
                foreach (var r in table.rows)
                {
                    if (r.chara_id <= 0) continue;
                    string key = r.chara_id.ToString("D4");
                    _specs[key] = new CharaModelSpec
                    {
                        HeightCm = r.height > 80 && r.height < 250 ? r.height : 158,
                        LeftHanded = r.hand == 3002,
                        Height = r.model_height_id,
                        Weight = r.model_weight_id,
                        Bust = r.model_bust_id,
                        Skin = r.model_skin_id,
                        Attribute = r.type,
                    };
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[body] chara_data.json: " + e.Message);
            }
        }

        void LoadLivePositions(string jsonPath)
        {
            if (!File.Exists(jsonPath)) return;
            try
            {
                string raw = File.ReadAllText(jsonPath);
                var table = JsonUtility.FromJson<LivePosTable>("{\"rows\":" + raw + "}");
                if (table?.rows == null) return;
                foreach (var r in table.rows)
                {
                    if (r.live_data_id <= 0) continue;
                    int[] cids = { r.chara_position_1, r.chara_position_2, r.chara_position_3, r.chara_position_4, r.chara_position_5 };
                    int[] dids = { r.dress_position_1, r.dress_position_2, r.dress_position_3, r.dress_position_4, r.dress_position_5 };
                    var list = new List<LiveSlotSpec>(5);
                    int count = Mathf.Clamp(r.position_num > 0 ? r.position_num : 5, 1, 5);
                    for (int i = 0; i < count; i++)
                    {
                        if (cids[i] <= 0) continue;
                        string dress = dids[i] > 0
                            ? (dids[i] < 10000 ? dids[i].ToString("D4") : dids[i].ToString())
                            : null;
                        list.Add(new LiveSlotSpec { CharaId = cids[i].ToString("D4"), DressId = dress });
                    }
                    if (list.Count > 0) _livePositions[r.live_data_id] = list.ToArray();
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[body] live_data_position.json: " + e.Message);
            }
        }
    }
}
