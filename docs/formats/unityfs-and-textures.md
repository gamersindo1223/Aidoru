# UnityFS Archives, SerializedFile TypeTrees, and Texture Formats

## Source & Client Pin
- **Client:** CGSS `11.7.0` (`439`), shipping bundles authored across Unity `2017.4.2f2` (`SerializedFile` v17, UnityFS v6), `2018.2.20f1` / `2018.3.8f1` (`SerializedFile` v17, UnityFS v6), `2020.3.8f1` (`SerializedFile` v22, UnityFS v7), and `2022.3.40f1` (`SerializedFile` v22, UnityFS v8).
- **IL2CPP reference:** `UnityEngine.TextureFormat` (`TypeDefIndex: 27472`).

## 1. UnityFS Archive Header (v6 / v7 / v8)
Big-endian header after LZ4 container unwrap:

```text
cstr   signature       "UnityFS\0"
u32be  archiveVersion  6, 7, or 8
cstr   unityVersion    e.g. "5.x.x\0"
cstr   unityRevision   e.g. "2020.3.8f1\0" or "2022.3.40f1\0"
i64be  fileSize        total archive byte length
u32be  infoStored      compressed blocksInfo byte length
u32be  infoRaw         uncompressed blocksInfo byte length
u32be  flags           compression mask = flags & 0x3F (0=none, 2=LZ4, 3=LZ4HC)
                       0x80  = BlocksInfoAtTheEnd
                       0x200 = BlockInfoNeedPaddingAtStart (UnityFS v8 / Unity 2022+)
```

### Quirks (Critical!)
1. **Header alignment (`archiveVersion >= 7`):** advance cursor `p = (p + 15) & ~15` after `flags`.
2. **`BlocksInfoAtTheEnd` (`flags & 0x80 != 0`):** `blocksInfo` sits at `fileSize - infoStored`; `blockData` starts at `p` (after any `0x200` 16-byte alignment).
3. **`BlockInfoNeedPaddingAtStart` (`flags & 0x200 != 0`, standard in `2022.3.40f1` v8 bundles):** when `blocksInfo` is at the front (`(flags & 0x80) == 0`), `blockData` does **not** begin immediately at `infoStart + infoStored`; it aligns to the next 16-byte boundary: `dataStart = (infoStart + infoStored + 15) & ~15`. Omitting this corrupts decompression on all `2022.3.40f1` sprite bundles (`chara_101_00_base.unity3d`).

## 2. Android -> StandaloneWindows64 In-Memory Retargeting
- CGSS bundles carry `m_TargetPlatform = 13` (`BuildTarget.Android`) inside each `SerializedFile`.
- Standalone Windows players reject platform 13 (`File's Build target is: 13`).
- `BundlePlatform.Retarget` decompresses archive blocks, rewrites each non-resource `SerializedFile` node's `m_TargetPlatform` int32 (located immediately after `cstr unityVersion` in the `SerializedFile` header) from `13` to `19` (`StandaloneWindows64`), and emits an uncompressed UnityFS archive in memory.

## 3. `SerializedFile` Header & Embedded `TypeTree` (`Texture2D`, ClassID `28`)
- `SerializedFile` v17 (`2017.4` / `2018.x`): 20-byte header (`u32be metadataSize, fileSize, version, dataOffset`, `u8 endian`, `u8[3] reserved`).
- `SerializedFile` v22 (`2020.3` / `2022.3`): followed by 24-byte extended big-endian header (`u32be metadataSize`, `i64be fileSize`, `i64be dataOffset`, `i64be unknown`).
- **Why fixed positional offsets fail:** CGSS bundles span at least four distinct `Texture2D` layouts:
  - `2017.4.2f2` (`sfv=17`): no `m_IsAlphaChannelOptional`, no `m_MipsStripped`, no `m_StreamingMipmapsPriority`, no `m_PlatformBlob`.
  - `2018.3.8f1` (`sfv=17`): **adds** `m_StreamingMipmaps` + `m_StreamingMipmapsPriority` while still at `sfv=17`.
  - `2020.3.8f1` (`sfv=22`): adds `m_IsAlphaChannelOptional`, `m_MipsStripped`, `m_IsPreProcessed`, `m_IgnoreMasterTextureLimit`, `m_PlatformBlob`.
  - `2022.3.40f1` (`sfv=22`): replaces `m_IgnoreMasterTextureLimit` with `bool m_IgnoreMipmapLimit` (`align=true`) + **`string m_MipmapLimitGroupName`** before `m_StreamingMipmaps`.
- **Solution:** Every CGSS bundle ships `TypeTreeEnabled = true` (`version >= 19` -> 32-byte `TypeTreeNode` records; `version < 19` -> 24-byte records, plus common/local string buffers). Walking the `Texture2D` `TypeTree` dynamically reads `m_Name`, `m_Width`, `m_Height`, `m_CompleteImageSize`, `m_TextureFormat`, `m_MipCount`, `image data`, and `m_StreamData` (`offset`, `size`, `path`) across **all** Unity versions with zero version-specific offset hacks.

## 4. CGSS Texture Format Census & Decoding
800-bundle stratified census across all `.unity3d` categories (`1,339` `Texture2D` objects):

| `TextureFormat` ID | Enum Name | Census Count | BPP / Block | Used In | Decoder Path |
|---:|---|---:|---|---|---|
| `13` | `RGBA4444` | 895 | 16 bpp (`RRRRGGGGBBBBAAAA` -> `u16le`: `A=v&0xF, B=(v>>4)&0xF, G=(v>>8)&0xF, R=(v>>12)&0xF`, expand `* 17`) | Story titles, room sets, UI atlases | Software RGBA32 |
| `34` | `ETC_RGB4` (ETC1) | 236 | 4 bpp (4x4 block, 8 bytes, column-major bit planes) | 3D idol heads/bodies, stages, UV movies, BGs | Software RGBA32 (pixel-exact vs Unity Editor) |
| `7` | `RGB565` | 77 | 16 bpp (`u16le`: `B=v&0x1F, G=(v>>5)&0x3F, R=(v>>11)&0x1F`) | Card art (`_xl`/`_l`), 4-koma comics, jackets | Software RGBA32 |
| `45` | `ETC2_RGB` | 60 | 4 bpp (4x4 block, 8 bytes: individual/diff + T/H/Planar modes) | Newer 3D/stage/prop textures | Software RGBA32 (`ETC2` superset of `ETC1`) |
| `46` / `47` | `ETC2_RGBA1` / `ETC2_RGBA8` | — | 4 bpp / 8 bpp (8B EAC alpha + 8B ETC2 RGB) | Transparent Android textures | Software RGBA32 |
| `4` | `RGBA32` | 57 | 32 bpp (`R,G,B,A`) | `2022.3.40f1` 2D sprites (`chara_*_base`, `chara_*_face_*`) | Software RGBA32 |
| `3` / `5` / `14` | `RGB24` / `ARGB32` / `BGRA32` | 9 | 24 / 32 bpp | Misc UI/stage textures | Software RGBA32 |
| `1` / `2` | `Alpha8` / `ARGB4444` | 1 | 8 / 16 bpp | Masks / legacy UI | Software RGBA32 |
| `48`..`53` | `ASTC_4x4`..`ASTC_12x12` (`51`=`8x8`) | 4 | 16 bytes per `BxB` block (`LDR` ASTC) | Rare newer effect/UI sheets | Software LDR ASTC block decoder |

## 5. Verification
- ETC1 verified pixel-for-pixel against Unity Editor across 5 reference textures (`0` differing pixels).
- `TypeTree` walker + `RGBA4444`/`ETC2`/`RGBA32`/`ASTC` decoders covered by golden tests in `tests/test_parsers_golden.py` and verified on `chara_101_00_base.unity3d` (`512x512` `RGBA32`) and `story_title_1000001.unity3d` (`1024x256` `RGBA4444`).
