# Idolmaster toolkit — docs

IL2CPP dump, root device access, live memory layer, **asset cache decryption**, and
**spine cysp unpacking** for **THE iDOLM@STER CINDERELLA GIRLS Starlight Stage**
(`jp.co.bandainamcoent.BNEI0242`, Unity, arm64 on x86_64 MuMu).

## Docs index

| file | content |
|---|---|
| [asset-cache.md](asset-cache.md) | cache layout, LZ4 container spec, manifest join, what is/isn't encrypted |
| [cysp.md](cysp.md) | `.cysp` spine container format + `tools/cysp2skel.py` converter |
| [download-and-dump.md](download-and-dump.md) | full device dump + in-game bulk download procedure |
| [pseudo-c.md](pseudo-c.md) | pseudo-C decompilation pipeline (dump.cs index → offline ARM64 lifter → per-subsystem C; IDA/Hex-Rays batch instructions) |
| [decode-playbook.md](decode-playbook.md) | offline decoding playbook for every asset type (models/rigs, shaders, charts, USM, LocalData…) for another AI/session |
| [../decode/README.md](../decode/README.md) | **decode/ toolkit**: runnable Python decoders (glTF rig export, live-show assembly, textures, shaders, audio) with verified examples |
| [mcp.md](mcp.md) | MCP server setup + full tool reference |
| [scripts.md](scripts.md) | CLI tools (`unpack_cache.py`, `decrypt.py`, `export_assets.py`) + workflows |
| [cgss-viewer.md](cgss-viewer.md) | the playable Unity viewer: controls, in-memory asset pipeline, MV/comic/face/accessory support |
| [cgss-viewer-reproduce.md](cgss-viewer-reproduce.md) | **full reinstall/reproduce guide**: MuMu reinstall, transfer restore, cache/index rebuild, master dump, Unity build, run flags |

## Project layout

```
tools/Il2CppDumper/     Il2CppDumper.exe + config.json (ForceVersion 29)
tools/frida/            frida-server 16.7.19 (x86_64)
tools/unpack_cache.py   batch cache unpacker (LZ4 containers -> named .unity3d)
tools/decrypt.py        single-file decrypt / unpack (auto-detect)
tools/export_assets.py  UnityPy exporter (PNG / TextAsset / WAV)
tools/cysp2skel.py      spine cysp container -> standard .skel (2.1.27C)
tools/drop_convert.py   drag & drop wrapper (used by DRAG_DROP_convert.bat)
preview/index.html      browser drag & drop asset viewer (PNG/WAV/atlas/cysp/skel)
mcp/idolmaster_mcp.py   MCP server: device, APK, dump, query, asset tools
mcp/idol_live.py        live layer: frida attach, memory read/write/scan/eval
docs/                   this documentation
work/apk/               base.apk + arm64 split
work/lib/               libil2cpp.so (141 MB, arm64)
work/metadata/          global-metadata.dat (29 MB, metadata v31)
work/dump/              dump.cs (21,891 types) + index.json
work/device/cache/      manifest.db, LocalData.db, raw/<a|b|l|r|s|v|d> cache
work/device/dump/       full device dump (sdcard 1.1 GB + private 14 MB)
work/assets/            unpacked bundles (2.6 GB, real names)
work/export/            exported textures / text / skel (848 MB)
```

## Quickstart

```bash
adb connect 127.0.0.1:16384                     # MuMu
python -I tools/unpack_cache.py work/device/cache/raw work/assets \
       --manifest work/device/cache/manifest.db
python -I tools/export_assets.py work/assets work/export
python -I tools/cysp2skel.py work/export/text -o work/export/skel
```

Preview: open `preview/index.html` in a browser and drop files onto it.
Convert: drop `.cysp` files onto `DRAG_DROP_convert.bat` (`.skel` lands next to input).

MCP: registered in `~/.zcode/cli/config.json` as **Idolmaster**; env overrides
`IDOL_ROOT`, `IDOL_PACKAGE`, `IDOL_SERIAL`, `IDOL_ADB_PORTS`.

## Verified results (2026-11-05)

* cache pulled: **7,650 files / 1.0 GB**
* unpacked: **7,554 LZ4 bundles + 96 passthrough**, 7,633 named, **2.6 GB**
* exported: **8,197 PNG**, all **66 TextAssets** (14 `.skel`, 14 `.atlas`, 17 `.cysp`, …)
* spine: **17/17 `.cysp` → `.skel`** (container format reversed & verified)
* manifest: 220,866 entries; ~3.4% cached on device; bulk download of the rest
  (~40 GB) triggered in-game — see [download-and-dump.md](download-and-dump.md)
