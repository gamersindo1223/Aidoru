# CLI tools & workflows

Dependencies: `pip install lz4 UnityPy pillow` (UnityPy pulls Pillow).

All scripts are plain `argparse` CLIs, safe to re-run (existing outputs are skipped).

## tools/decrypt.py — one file

```bash
python -I tools/decrypt.py <in> <out>
# work/device/cache/raw/a/00096fa0…: lz4-unityfs 11338 -> 29120 bytes -> x.unity3d
```

Auto-detects container → `UnityFS` (LZ4 unpack, size checked), plain `UnityFS`,
`@UTF` ACB, `SQLite format 3`, else copies with kind `unknown`. No keys involved.

## tools/unpack_cache.py — whole cache

```bash
python -I tools/unpack_cache.py <cache_dir> <out_dir> \
       [--manifest work/device/cache/manifest.db] [--jobs 8]
```

* walks `cache_dir` recursively; input may be a device dump (`work/device/cache/raw`)
* md5 of each cached file → `manifests.name` / `category`
* output: `<out>/<category>/<name>` for named bundles, `<out>/_raw/...` otherwise
* not a container → copied (ACB/DB)
* prints progress every 500 files and a final stat line:
  `done {"lz4": 7554, "raw": 96, "named": 7633, "bytes": 2617577428, "unnamed": 17}`

## tools/export_assets.py — UnityPy export

```bash
python -I tools/export_assets.py <bundle_dir|bundle_file> <out_dir> [--jobs 6]
```

Writes `textures/<m_Name>.png`, `text/<name>`, `audio/<name>.wav`; skips objects
that already exist (dedupe by name). Exports `Texture2D`, `Sprite`, `TextAsset`,
`AudioClip`; other object types are counted as `skip`.

Latest run on 7,554 bundles: 8,182 Texture2D + 17 Sprite + TextAssets,
26,538 skipped components, 68 parse errors (ACB/SQLite in the bundle sweep).

## End-to-end workflow

```bash
adb connect 127.0.0.1:16384
D=/sdcard/Android/data/jp.co.bandainamcoent.BNEI0242/files
adb pull $D/a work/device/cache/raw/a        # Git Bash: MSYS_NO_PATHCONV=1
adb pull $D/b work/device/cache/raw/b        # + l r s v d
adb pull $D/manifest work/device/cache/manifest

python -I tools/unpack_cache.py work/device/cache/raw work/assets \
       --manifest work/device/cache/manifest.db
python -I tools/export_assets.py work/assets work/export
```

Via MCP the same is `unpack_cache()` then `export_assets()`.

## Notes / gotchas

* Windows Git Bash: prefix adb file paths with `MSYS_NO_PATHCONV=1` or use `C:/...`
  destinations; `/c/...` destinations fail.
* Only assets the game has already downloaded exist on device (~7,570 of 220,866).
  The in-game bulk downloader fetches the rest — see
  [download-and-dump.md](download-and-dump.md). The CDN URL scheme itself remains
  unknown (no host strings in the binary, DNS-over-TLS); notes in the same doc.
* `stamp_010501` is a good smoke test: 11,338 B cache → 29,120 B bundle → 110×110 PNG.
* `.acb` are CRI ACB (AFS2 + HCA); decode with vgmstream for WAV.
* WAV writer assumes 16-bit PCM from `AudioClip.samples`.

## cysp -> skel (spine)

```bash
python -I tools/cysp2skel.py work/export/text -o work/export/skel
python -I tools/cysp2skel.py <file.cysp|dir>... [--no-merge] [--raw]
```

`DRAG_DROP_convert.bat` (drop .cysp files/folders) calls `tools/drop_convert.py`
and writes `.skel` next to each input. Animation packs (`SPCate*`, `SPChara*`,
`SPCate9100*`) are merged onto the matching room/bus skeleton automatically.
Format details: [cysp.md](cysp.md). Preview `.skel`/`.atlas`/`.png` by dropping
them on `preview/index.html`.
