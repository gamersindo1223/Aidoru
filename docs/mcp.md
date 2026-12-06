# MCP server

`mcp/idolmaster_mcp.py` exposes 20 offline/device tools; `mcp/idol_live.py` adds 10
frida tools when frida is importable. Registered as **Idolmaster** in
`~/.zcode/cli/config.json`.

```json
{
  "mcpServers": {
    "Idolmaster": {
      "command": "python",
      "args": ["C:/Users/Lenovo/Downloads/idolMaster/mcp/idolmaster_mcp.py"],
      "env": { "IDOL_ROOT": "C:/Users/Lenovo/Downloads/idolMaster" }
    }
  }
}
```

Env: `IDOL_ROOT`, `IDOL_PACKAGE` (default `jp.co.bandainamcoent.BNEI0242`),
`IDOL_SERIAL`, `IDOL_ADB_PORTS` (default `16384,7555,5555`).

Self-check: `python mcp/idolmaster_mcp.py --selftest` (prints root, serial, dump stats).

## Device / APK

| tool | signature | notes |
|---|---|---|
| `status` | `()` | root, serial, ABI, APK files, dump stats |
| `adb_devices` | `()` | `adb devices -l` |
| `device_ls` | `(path)` | `ls -la` on device |
| `device_pull` | `(path, name="")` | to `work/device/<name>`; returns file/byte counts |
| `adb_shell` | `(command)` | raw adb shell (non-root) |
| `pull_root` | `(path, name="")` | root-only paths via `/data/local/tmp` staging |
| `pull_apk` | `(package=PACKAGE)` | `pm path` → pull all splits to `work/apk` |
| `list_apk` | `(apk="", filter="")` | zip entry listing |
| `extract_entry` | `(apk, entry, out_name="")` | extract one zip entry |
| `fetch_game_binaries` | `(package=PACKAGE)` | pull `libil2cpp.so` + `global-metadata.dat` |

Example: `device_pull("/sdcard/Android/data/jp.co.bandainamcoent.BNEI0242/files/a", "cache_a")`.

## IL2CPP dump / query

| tool | signature | notes |
|---|---|---|
| `dump_il2cpp` | `(force=False)` | runs Il2CppDumper → `work/dump/dump.cs` + `index.json` |
| `find_types` | `(query, namespace="", limit=40)` | substring over type names |
| `get_type` | `(name, max_methods=300)` | declaration, fields, methods |
| `get_fields` | `(name)` | field offsets |
| `get_methods` | `(name, max_methods=300)` | RVAs |
| `find_members` | `(query, limit=60, kinds="field,method")` | member-name search |

`arm64: VA = module base + RVA` (dump generated with `ForceVersion 29`).

## Assets

| tool | signature | notes |
|---|---|---|
| `unpack_cache` | `(src="", out="", manifest="")` | default `work/device/cache/raw` → `work/assets` |
| `decrypt_asset` | `(path, out="")` | one file; device paths pulled first; verifies `UnityFS` |
| `export_assets` | `(src="", out="", jobs=6)` | dir or single file → PNG/TextAsset/WAV |
| `manifest_search` | `(query="", limit=50)` | LIKE on name/category in `manifest.db` |

Examples:

```
unpack_cache()
decrypt_asset("/sdcard/Android/data/<pkg>/files/a/00096fa0…")   # -> .unity3d
manifest_search("stamp_0105")
export_assets("work/assets", "work/export", jobs=8)
```

## Live layer (frida)

| tool | signature | notes |
|---|---|---|
| `live_status` | `()` | attached pid/process |
| `live_attach` | `(pkg=PACKAGE)` | pushes + starts `frida-server64` if needed, wakes game |
| `live_detach` | `()` | |
| `live_maps` | `(filter="", pid=0)` | `/proc/<pid>/maps` rows |
| `live_modules` | `(filter="")` | module list |
| `live_read` | `(addr, size=64)` | hex dump |
| `live_write` | `(addr, hex)` | |
| `live_scan` | `(pattern, max_hits=32, file_filter="", max_mb=512)` | frida pattern syntax |
| `live_eval` | `(code)` | JS in process; use `send(x)` |

Limits: the game is arm64 running under Houdini on x86_64, so frida sees an x64
process — read/write/scan work, direct arm64 `NativeFunction` calls do not.
Android freezes background apps; `live_attach` re-launches via `monkey`.
