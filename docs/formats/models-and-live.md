# 3D Models, Skeletons, Facial Clips, and Live MV Assembly

## Source & Client Pin
- **Client:** CGSS `11.7.0` (`439`)
- **IL2CPP references:** `Stage.StageAssetBundleName` (`TypeDefIndex: 18146`), `Stage3DAssetBundleName` (`TypeDefIndex: 18144`), `Cutt.LiveTimelineKeyDataType` (`TypeDefIndex: 19980`).

## 1. 3D Character Rig & Assembly
- **Head bundle (`3d_chara_head_<chara4>_<costume4>.unity3d`):** Contains head/hair `SkinnedMeshRenderer`s, textures (`tx_chr<chara>_<costume>*`, ETC1/RGB565), `AnimatorController` with **58** 1-frame facial `AnimationClip`s (`face00_eyeL_*`, `face00_eyeR_*`, `face00_mouth_*`), and head skeleton rooted at `Neck -> Head -> Head_Attach / Eye_L / Eye_R / Temple_*`.
- **Body bundle (`3d_md_body<id>_*.unity3d` + `3d_tx_body<id>_*.unity3d`):** Standard 89–170 joint humanoid skeleton (`Root -> Hip -> Waist -> Chest -> Neck -> Head`, `Shoulder_L/R -> Arm_L/R -> Elbow_L/R -> Hand_L/R_Attach`).
- **Assembly rule:** Instantiate body + head, compute rigid world-space alignment matching head's `Head` bone to body's `Head` bone, and parent head root under body `Neck`.
- **Accessories (`3d_md_acc<id>.unity3d` + `3d_tx_acc<id>.unity3d`):** Static/skinned meshes attached to `Head_Attach` (or `Temple_L/R_Attach`, `Hand_L/R_Attach`).

## 2. Live / MV Table (`3d_live.unity3d`)
Contains a CSV `TextAsset` (`610` playable song rows) with columns:
- `id` — live entry ID
- `debug_music_data_id` — joins to master `music_data.id` (`1001` = *お願い ! シンデレラ*) and audio `l/song_{music_id:04d}.acb` + `jacket_{music_id}.unity3d`
- `cutt` — choreography formation/timeline bundle `3d_cutt_<cutt>.unity3d`
- `camera` — camera clip bundle `3d_cutt_ac_<camera>.unity3d`
- `chara_motion` — body dance `AnimationClip` bundle `3d_cutt_an_<chara_motion>.unity3d`
- `bg` — 3D stage bundle `3d_stage_<bg>.unity3d`
- `uvmovie00..15` — stage monitor flipbook bundles `3d_uvm_<name>.unity3d`

## 3. UV Movie Flipbooks (`3d_uvm_*.unity3d`)
Contains one `Texture2D` sheet (typically `512x512`, `8x8` grid) and one JSON `TextAsset`:
```json
{
  "FrameInfo": {"Count": 60, "Fps": 30, "IsLoop": true, "Size": {"x": 0.125, "y": 0.125}},
  "FremePerImage": 64,
  "FremePerWidth": 8,
  "ImageCount": 1,
  "Name": "uv_movie_1000_001_tex_00"
}
```
Note the game's own spelling `FremePerImage` / `FremePerWidth`.

## 4. Verification
- Verified across `243` idols (`927` complete costumes, `62` bodies), `610` songs, `30 / 33` non-placeholder accessories, and glTF 2.0 export (`decode/05_model.py`: 89 bones, 7,230 vertices, 57 animation channels).
