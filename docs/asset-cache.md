# Asset cache format

Everything the game downloads is served/stored through a **16-byte header + raw LZ4 block**
container. It is *compression*, not encryption: no key is needed.

## Container spec

```
offset  size  type    field
0x00    4     u32 LE  magic      = 100 (0x64)
0x04    4     u32 LE  raw_size   uncompressed size
0x08    4     u32 LE  comp_size  compressed payload size
0x0C    4     u32 LE  method     = 1 (raw LZ4 block, no frame header)
0x10    comp  bytes   payload    LZ4 block
```

Payload decompresses (`lz4.block.decompress(payload, uncompressed_size=raw_size)`)
to `UnityFS ...` for bundles. Any other LZ4 frame/offset variant fails.

Example (`a/00096fa0…`, 11,338 B):

```
64 00 00 00  c0 71 00 00  3a 2c 00 00  01 00 00 00
magic=100    raw=29120    comp=11322    method=1
```

→ 29,120 B `UnityFS` (Unity 2022.3.40f1) containing `stamp_010501` Texture2D.
Other bundles report 2020.3.8f1; the app runtime is 2022.3.62f2.

## Naming / manifest

`work/device/cache/manifest.db` (SQLite, 220,866 rows):

```sql
CREATE TABLE manifests (
  name text primary key,   -- live_atlas_liveui.unity3d, stamp_010501.unity3d, ...
  hash text not null,      -- md5 of the CACHED (compressed) file
  attr integer,
  category text,           -- every, common, tutorial_g1, ...
  size integer,            -- cached size (header included)
  decrypt_key blob         -- literal text 'null' for every row
);
```

Device filenames under `files/{a,b,l,r,s,v,d}` are 40-hex (sha1-shaped) and do **not**
match `sha1(name)`, `sha1(md5(name))` or content hashes — mapping is done by
**md5(cached file)**, which matches `manifests.hash` exactly (verified).
`asset_hash_local_data` in `LocalData.db` is the client's own version index.

## What is in the cache

| dir | files | size | content |
|---|---|---|---|
| `a` | 7,570 | 889 MB | LZ4 bundles + 116 MB plain SQLite master DB |
| `b` | 21 | 52 MB | CRI ACB audio |
| `l` | 8 | 10 MB | CRI ACB audio |
| `r` | 3 | 0.5 MB | CRI ACB audio |
| `s` | 10 | 40 MB | CRI ACB audio |
| `v` | 37 | 67 MB | CRI ACB audio |
| `d` | 1 | 1.2 MB | LocalData.db |

* **Bundles**: 16-byte header + LZ4 → `UnityFS`, plain Unity AssetBundles
  (blocksInfo/blocks are stock LZ4/LZMA; UnityPy loads them directly after unpack).
* **Audio**: `@UTF` CRI ACB (AFS2 + HCA). Not encrypted; needs a CRI/HCA decoder
  (vgmstream) for WAV.
* **Master DB**: one cache file is a plain `SQLite format 3` database (116 MB),
  no container and no manifest row.
* **Unencrypted pass-through**: 96 files (ACB, SQLite, 17 unnamed `.bin`).

## Detection order (tools/decrypt.py)

1. `100` header + `method=1` + size checks → LZ4 unpack, require `UnityFS` magic
2. `UnityFS` → already plain
3. `@UTF` → ACB (copy)
4. `SQLite format 3` → DB (copy)
5. otherwise → copy, kind `unknown`
