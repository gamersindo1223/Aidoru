# Idolmaster IL2CPP toolkit

Offline **IL2CPP dump**, **root adb access**, **live memory layer**, **asset-cache
decryption**, and **spine cysp unpacking** for **THE iDOLM@STER CINDERELLA GIRLS
Starlight Stage** (デレステ)
(`jp.co.bandainamcoent.BNEI0242`, Unity, arm64 APK on x86_64 MuMu).

Full docs: **[docs/README.md](docs/README.md)**

```bash
adb connect 127.0.0.1:16384
python -I tools/unpack_cache.py work/device/cache/raw work/assets \
       --manifest work/device/cache/manifest.db
python -I tools/export_assets.py work/assets work/export
python -I tools/cysp2skel.py work/export/text -o work/export/skel   # spine cysp -> .skel
```

* Cache container = `u32 100 | raw_size | comp_size | method=1` + raw LZ4 block →
  plain `UnityFS`. Manifest `hash` is the md5 of the cached file, so names restore
  exactly. Details: [docs/asset-cache.md](docs/asset-cache.md).
* `.cysp` spine container = plain Spine 2.1.27C binary + chunk table (no
  encryption). Converter: [tools/cysp2skel.py](tools/cysp2skel.py) — or drag
  `.cysp` files onto **DRAG_DROP_convert.bat**. Format: [docs/cysp.md](docs/cysp.md).
* **preview/index.html** — open in a browser and drop PNG / WAV / atlas / cysp /
  skel files (or whole folders) to browse them.
* MCP server (`mcp/idolmaster_mcp.py`, registered as **Idolmaster**): device, APK,
  dump, query, asset + frida live tools. Reference: [docs/mcp.md](docs/mcp.md).
* CLI usage & workflows: [docs/scripts.md](docs/scripts.md).
* Device dump + in-game bulk download (~40 GB, all assets):
  [docs/download-and-dump.md](docs/download-and-dump.md).

## Layout

```
tools/Il2CppDumper/  Il2CppDumper.exe (ForceVersion 29)
tools/frida/         frida-server 16.7.19 x86_64
tools/               unpack_cache.py, decrypt.py, export_assets.py, cysp2skel.py, drop_convert.py
mcp/                 idolmaster_mcp.py, idol_live.py
preview/             index.html (drag & drop asset viewer)
DRAG_DROP_convert.bat  drop .cysp here -> .skel
docs/                documentation
work/apk|lib|metadata|dump/   game binaries + dump.cs (21,891 types)
work/device/cache/   manifest.db, LocalData.db, raw/ cache (1.0 GB)
work/device/dump/    full device dump (sdcard 1.1 GB + /data/data 14 MB)
work/assets/         unpacked bundles (2.6 GB, real names)
work/export/         textures / text / skel export (848 MB)
```

## Status (2026-11-05)

* cache: 7,650 files / 1.0 GB pulled; 7,554 LZ4 bundles + 96 passthrough unpacked
  (7,633 named, 2.6 GB); 8,197 PNG exported; all 66 TextAssets export correctly.
* spine: all 17 `.cysp` containers unpacked → 17 `.skel` (skeleton merges included);
  format fully documented in [docs/cysp.md](docs/cysp.md).
* only ~3.4% of the 220,866 manifest assets were cached on device; a full
  ~40 GB in-game bulk download was triggered (see docs/download-and-dump.md).
* ACB audio not decoded yet; `.acb` needs vgmstream.
* Live layer: root/frida read-write-scan works; arm64 method calls are impossible on
  Houdini (x64 process, arm64 code) — see docs/mcp.md.
