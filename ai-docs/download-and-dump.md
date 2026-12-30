# Device dump & bulk download (CGSS)

Game: **THE iDOLM@STER Cinderella Girls Starlight Stage**
package `jp.co.bandainamcoent.BNEI0242`, API host `apis.game.starlight-stage.jp`,
emulator `127.0.0.1:16384` (rooted, KernelSU). Other serials `:5555` / `:7555`
are clones of the same instance.

## 1. What is already dumped

`work/device/dump/` (pull of 2026-11-05):

```
sdcard/   1.1 GB   /sdcard/Android/data/jp.co.bandainamcoent.BNEI0242
                   files/{a,b,d,l,m,p,r,s,v,manifest,il2cpp,...} asset cache
private/  14 MB    /data/data/jp.co.bandainamcoent.BNEI0242
                   (LocalData.db, shared_prefs, databases, app_webview, ...)
```

`files/a` holds the asset bundles, named **sha1(manifest name)** — verified on
7570/7570 cached bundles against `manifest.db`. Manifest decryption & export see
`docs/asset-cache.md`.

## 2. Force-download everything (in-game bulk download)

The game has a bulk downloader that fetches **every** asset (~40 GB):
menu → **ダウンロード管理** (download management), switch the top-right toggle
from データクリア (clear) to **ダウンロード**, select all tabs
(ゲームデータ / 楽曲データ / ムービーデータ) with 全て選択, then ダウンロード → OK.

Automated tap script used (screen 1600×900):

```
home → メニュー            tap 1365 847
menu → ダウンロード管理     tap 390 420   (after scrolling the menu panel)
toggle データクリア→ダウンロード  tap 1345 70
tab 楽曲データ + 全て選択   tap 820 165 ; tap 795 800
tab ムービーデータ + 全て選択 tap 1225 165 ; tap 795 800
tab ゲームデータ            tap 415 165
ダウンロード → confirm OK   tap 1035 800 ; tap 915 555
```

Pitfalls hit while automating:

- The dialog opens in **データクリア** (data CLEAR) mode — the pink bottom button
  reads キャッシュクリア there. Never press it with boxes ticked; switch the
  top-right toggle first.
- Checkboxes are grey-✓ = **unselected**, pink-✓ = selected. 全て選択 (795, 800)
  is what actually selects; the rightmost button (1035, 800) is ダウンロード.
- Confirm dialog reports total size (was 約40919 MB) and needs OK at (915, 555).

## 3. Re-pulling after the download finishes

```bash
export MSYS_NO_PATHCONV=1          # git-bash path mangling guard
S=127.0.0.1:16384
adb -s $S pull /sdcard/Android/data/jp.co.bandainamcoent.BNEI0242 work/device/dump/sdcard --sync
adb -s $S shell "su -c 'tar -cf /sdcard/bnei_private.tar -C /data/data jp.co.bandainamcoent.BNEI0242'"
adb -s $S pull /sdcard/bnei_private.tar work/device/dump/
tar -xf work/device/dump/bnei_private.tar -C work/device/dump/private
```

Progress check while it runs:

```bash
adb -s $S shell "ls /sdcard/Android/data/jp.co.bandainamcoent.BNEI0242/files/a | wc -l"
adb -s $S exec-out screencap -p > prog.png   # ダウンロード中 N%
```

## 4. Asset CDN (SOLVED 2026-11-15)

```
URL      https://asset-starlight-stage.akamaized.net/dl/resources/AssetBundles//{h2}/{md5}
HEADER   X-Unity-Version: 2020.3.8f1     <- the whole auth; without it Akamai returns 403
```

- `{md5}` = `manifests.hash` = **md5 of the file content** (published by the game's build
  system); `{h2}` = first two chars. The double slash is part of the real path.
- Everything else (UA, referer, cookies, TLS fingerprint) is irrelevant — 403 comes
  solely from the missing `X-Unity-Version` header.
- How it was found: frida/adb memory scan of the game *while a download was active*
  (region-aware `dd` over `/proc/<pid>/maps`) → URL strings in the arm64 heap;
  header identified by matching bundle-header Unity version.
- Full-manifest download: `tools/cdn_pull.py` — parallel (default 64 workers),
  md5-verified, resumable (state json + on-disk size check), disk-floor guard.

```bash
python -I tools/cdn_pull.py --out E:/IdolMaster/cache --workers 64 --min-free-gb 10
```

Full manifest = 220,866 assets / **97.64 GB**, fetched 2026-11-15:

* `E:\IdolMaster\cache\{h2}\{md5}` — 220,037 files (97.46 GB)
* `F:\IdolMaster_cache\{h2}\{md5}` — 675 large movies (22.3 GB) spilled onto F: (disk floor)
* final coverage **220,040 / 220,866 = 99.63 %** — every model, spine, song, BGM,
  stage and movie present, md5-verified
* the 826 files never served by the CDN (403 on every path class) are API-delivered
  signed-session files: `master.mdb`, `master_*.bdb`, `musicscores_m*.bdb` (~0 bytes of
  substance; note charts also exist inside master data blobs). Obtainable only with a
  logged-in session (see decode-playbook.md runtime section).
* resume tool: `python -I tools/cdn_pull.py --out <dir> [--list missing.json]`
