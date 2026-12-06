# CGSS LZ4 Cache Container & Manifest Routing

## Source & Client Pin
- **Client:** `jp.co.bandainamcoent.BNEI0242` v`11.7.0` (`versionCode=439`, Unity `2022.3.62f2`)
- **IL2CPP references:** `LZ4Plugin` (`TypeDefIndex: 29109`, RVA `0x33AD4E8` `decompressSafe`), `Plat.PlatAssetBundleName` (`TypeDefIndex: 2330`), `Stage.StageAssetBundleName` (`TypeDefIndex: 18146`), `ResourcesManager` (`TypeDefIndex: 8503`).

## 1. Asset Manifest (`manifest.db`)
Plain SQLite 3 database (`30,515,200` bytes, SHA-256 `3e239a562dd4c9643103f95ee004649be47f38f2ee9fb4aea8d3995490d84ac7`).

Primary table: `manifests` (`220,866` rows):

| Column | Type | Meaning |
|---|---|---|
| `name` | `TEXT` | Logical asset name (`3d_chara_head_0020_9001.unity3d`, `l/song_1001.acb`, `m/live/high/2drich1001.usm`) |
| `hash` | `TEXT` | 32-hex lowercase MD5 of the **on-disk/CDN cached file** (before container unwrap) |
| `attr` | `INTEGER` | Asset attribute flags |
| `category` | `TEXT` | Download group (`every`, `common`, `tutorial_g1`..`g3`) |
| `size` | `INTEGER` | Expected compressed/on-disk size in bytes |
| `decrypt_key` | `TEXT` | Literal `'null'` across all 220,866 rows (no bundle-level cipher) |

## 2. Content-Addressed Cache Layout & CDN Delivery
- Local Viewer Cache: `<cache_root>/<hash[0:2]>/<hash>`
- CDN URL routing (`games/cgss.yaml` -> `cdn`):
  - Extension `.unity3d` -> `AssetBundles/<hash[0:2]>/<hash>`
  - Extension `.acb` / `.awb` / `.bytes` -> `Sound/<hash[0:2]>/<hash>`
  - Extension `.usm` -> `Movie/<hash[0:2]>/<hash>`
  - Required HTTP headers: `User-Agent: Dalvik/2.1.0` and `X-Unity-Version: 2020.3.8f1`.
  - 826 master/score `.bdb` entries return HTTP 403 on the public CDN and are served through authenticated API endpoints or recovered from the offline device dump.

## 3. 16-Byte LZ4 Container Header
Every `.unity3d` asset in the cache is wrapped in a 16-byte little-endian header followed by a single raw LZ4 block (`lz4.block`, **not** an LZ4 frame):

```text
Offset  Size  Type    Field            Expected / Rule
0x00    4     u32le   magic            100 (0x00000064)
0x04    4     u32le   raw_size         Uncompressed UnityFS byte length (> 0)
0x08    4     u32le   compressed_size  Byte length of payload starting at 0x10; 16 + compressed_size <= file_size
0x0C    4     u32le   method           1 = raw LZ4 block
0x10    ...   u8[]    payload          Raw LZ4 block; overlaps in match copies must copy byte-by-byte
```

Passthrough files: CRI `.acb`/`.awb` (`@UTF` / `AFS2`), `.usm` (`CRID`), and `.bdb` (`SQLite format 3\0`) are stored verbatim without the 16-byte wrapper. If `magic != 100`, parsers verify the expected inner magic (`UnityFS\0`, `@UTF`, `AFS2`, `SQLite format 3\0`) rather than silently assuming success.

## 4. Verification
- Byte-for-byte comparison between device-unpacked bundles and CDN-downloaded + LZ4-unwrapped bundles: **0 differing bytes**.
- Verified across `7,554` device-pulled LZ4 bundles and `219,556` indexed cache files (`stamp_010501`: `11,338 B -> 29,120 B`, exact match to `raw_size`).
