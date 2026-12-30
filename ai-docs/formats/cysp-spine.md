# `.cysp` Spine 2.1.27C Container Format

## Source & Client Pin
- **Client:** CGSS `11.7.0` (`439`)
- **IL2CPP references:** `Plat.PlatAssetBundleName` (`SPINE_ROOM_CHARA_COMMON = "room_spine_common.unity3d"`, `SPINE_ROOM_SPINE_ANIMATION = "room_spine_anim_spcate{0:0000}.unity3d"`, `SPINE_ROOM_ITEM = "room_spine_item_{0:000000}_{1:00}.unity3d"`).

## 1. Layout
`.cysp` files (stored as `TextAsset` payloads inside Spine bundles) wrap standard **Spine `2.1.27C`** binary `.skel` skeletons or standalone animation chunks without encryption:

```text
0x00  u8[32]  file_header
                0x00..0x0B: zeros / flags
                0x0C: u32be chunk_count (N >= 1)
0x20  Entry[N] (32 bytes each, total N * 32 bytes):
                +0x00: char[24] name (null-padded ASCII animation/skeleton name)
                +0x18: u32be    offset (relative to payload start at 0x20 + N*32, or file offset)
                +0x1C: u32be    size   (byte length of chunk)
0x20 + N*32:
      u8[]    concatenated chunk payloads (sum(size) == remaining bytes)
```

- Single-skeleton `.cysp` (`N == 1`, or base skeleton file): payload is a verbatim Spine `2.1.27C` `.skel` binary starting with length-prefixed hash string + version string `"2.1.27C"`.
- Animation-pack `.cysp` (`N >= 1` animation entries): each chunk is a standalone Spine `2.1.27C` animation record that can be appended to the base skeleton's animation count + animation table (`tools/cysp2skel.py`).

## 2. Verification
- `17 / 17` cached `.cysp` files unpacked and merged cleanly (`sum(chunk.size) == payload_len` asserted on every file).
