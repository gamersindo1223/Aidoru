# CGSS desktop viewer — full reproduction guide

This is the recovery/rebuild guide for the playable desktop viewer. It covers the
case you asked about: **CGSS is uninstalled from MuMu and later reinstalled**.
The short version is that the desktop viewer does not need the game at all once
the cache and `bundles.bin` exist — but the steps below rebuild every layer from
scratch if something is lost.

Verified on **2026-11-28** against the current install and cache.

---

## 0. What survives an uninstall, and what does not

Uninstalling `jp.co.bandainamcoent.BNEI0242` deletes the app's private data
(`/data/data/jp.co.bandainamcoent.BNEI0242`) and its external app folder. It does
**not** touch any of the desktop files below, because they are ordinary Windows
folders.

| Path | What it is | Survives uninstall? |
|---|---|---|
| `G:\R\Aidoru\viewer\Build\CGSSViewer.exe` | the playable viewer | yes |
| `G:\R\Aidoru\viewer\Data\bundles.bin` | name → cache-hash index | yes |
| `G:\R\Aidoru\cache\{xx}\{hash}` | viewer-ready asset cache | yes |
| `G:\R\Aidoru\viewer\Data\master\` | dumped master tables/labels | yes |
| `C:\Users\Lenovo\Downloads\idolMaster\work\apk\` | base + arm64 split APKs | yes |
| `C:\Users\Lenovo\Downloads\idolMaster\work\device\cache\manifest.db` | 220,866-row asset manifest | yes |
| `C:\Users\Lenovo\Downloads\idolMaster\work\assets\_raw\` | raw exports, incl. the master SQLite DB | yes |
| `E:\IdolMaster\cache` + `F:\IdolMaster_cache` | full CDN archive (split) | yes |
| `E:\IdolMaster\TRANSFER_CREDENTIALS.txt` | CGSS transfer ID/password | yes |

**The viewer never talks to MuMu or adb.** If those desktop folders are intact,
you can play on the desktop with CGSS uninstalled and MuMu closed.

### Back up these five things now

At minimum, copy these to another drive:

```text
G:\R\Aidoru\viewer\Build\
G:\R\Aidoru\viewer\Data\bundles.bin
G:\R\Aidoru\viewer\Data\master\
C:\Users\Lenovo\Downloads\idolMaster\work\device\cache\manifest.db
C:\Users\Lenovo\Downloads\idolMaster\work\apk\base.apk + split_arm64.apk
```

The cache itself is large: the current `G:` viewer cache is 75.42 GB, and the
full CDN set is ~97 GB. If you do not want to copy it, keep the existing
`G:\R\Aidoru\cache` folder in place; reinstalling the game does not delete it.

---

## 1. Reinstall CGSS in MuMu

You only need this section if you want the game itself back. It is not required
to run the desktop viewer.

### 1.1 Connect adb

The adb binary is not on `PATH`:

```bash
export MSYS_NO_PATHCONV=1
ADB=/d/coding-essentials/apps/platform-tools/adb.exe

"$ADB" devices -l
"$ADB" connect 127.0.0.1:16384
"$ADB" devices -l
```

Use whichever serial is in the `device` state. On this machine both
`emulator-5554` and `127.0.0.1:16384` normally point at the same MuMu instance.
If the TCP endpoint disappears after an adb daemon restart, use
`emulator-5554` or reconnect.

### 1.2 Install the APK pair

The install is split: `base.apk` plus `split_arm64.apk`.

```bash
export MSYS_NO_PATHCONV=1
ADB=/d/coding-essentials/apps/platform-tools/adb.exe
DEV=emulator-5554
APK="C:/Users/Lenovo/Downloads/idolMaster/work/apk"

"$ADB" -s "$DEV" install-multiple -r \
  "$APK/base.apk" \
  "$APK/split_arm64.apk"
```

If Android refuses a downgrade, add `-d`. If it refuses because the signatures
differ, the only fix is to uninstall the package first — that deletes the app's
local data, so use the transfer code in the next step.

Check the package:

```bash
"$ADB" -s "$DEV" shell pm list packages | grep BNEI0242
```

Expected:

```text
package:jp.co.bandainamcoent.BNEI0242
```

### 1.3 Launch the game

```bash
"$ADB" -s "$DEV" shell am start -n \
  jp.co.bandainamcoent.BNEI0242/jp.co.cygames.stage.StageUnityPlayerActivity
```

The first launch shows a notification-permission dialog. Tap **DON'T ALLOW** (or
allow it; the viewer does not care). The dialog is not part of the asset setup.

Keep CGSS in the foreground while it downloads. MuMu freezes and eventually kills
a backgrounded game, especially while Project Sekai is also running.

### 1.4 Restore the account

The transfer ID and password are stored in:

```text
E:\IdolMaster\TRANSFER_CREDENTIALS.txt
```

Open that file and use the game's **引き継ぎ / Transfer** flow on the title
screen. Do not paste the credentials into chat or a public document. If the file
is gone, the account cannot be reconstructed from the APK or cache.

### 1.5 Get the assets back (only if the cache is missing)

There are three cases:

| Situation | Action |
|---|---|
| `G:\R\Aidoru\cache` still exists and the viewer already runs | nothing; run the viewer (§5) |
| full archive still on `E:`/`F:` | rebuild the index against it, or copy the missing files into `G:\R\Aidoru\cache` |
| no cache anywhere | download again with the game or with `tools/cdn_pull.py` |

In-game bulk download is about **40.9 GB** and lands in the app's cache. The
full CDN manifest is **220,866 assets / 97.64 GB**; the CDN serves 220,040 of
them. The 826 files it refuses are the API-only master/chart files, which is why
the master DB is dumped separately in §4.

The current viewer uses this layout:

```text
G:\R\Aidoru\
  cache\
    00\  01\  02\ ... ff\        # content-addressed files: cache/<hash[0:2]>/<hash>
  viewer\
    Data\
      bundles.bin                # name -> hash index read by the player
      bundles.json               # same data, human-readable
      master\                    # §4 output
    Build\
      CGSSViewer.exe
```

`ViewerPaths` resolves the root in this order:

1. `--root <path>` on the command line
2. a folder beside the executable containing `Data/bundles.bin` (with `cache/`
   alongside it)
3. `viewer-root.txt` beside the executable or one folder above it
4. the compiled default `G:/R/Aidoru`

Note that the data folder is `<root>\viewer\Data`, not `<root>\Data`. The root is
`G:\R\Aidoru`, not `G:\R\Aidoru\viewer`.

If you want to rebuild from the full CDN archive instead of the current curated
cache, the downloader is:

```bash
cd "C:/Users/Lenovo/Downloads/idolMaster"

python -I tools/cdn_pull.py \
  --manifest "work/device/cache/manifest.db" \
  --out "G:/R/Aidoru/cache" \
  --workers 48 \
  --min-free-gb 12
```

It verifies each file's MD5 and resumes from the on-disk state. The full set is
large; do not run it onto a drive with less than ~100 GB free unless you use
`--priority` to fetch only the categories you need.

---

## 2. Rebuild the bundle index

`bundles.bin` is what turns a bundle name such as `3d_chara_head_0020_1` into the
content hash on disk. It is built by joining `manifest.db` against the cache.

The builder now accepts explicit paths (the old defaults were `E:` only):

```bash
cd "C:/Users/Lenovo/Downloads/idolMaster"

python -I tools/build_bundle_index.py \
  --manifest "C:/Users/Lenovo/Downloads/idolMaster/work/device/cache/manifest.db" \
  --cache "G:/R/Aidoru/cache" \
  --out "G:/R/Aidoru/viewer/Data/bundles.json" \
  --out-bin "G:/R/Aidoru/viewer/Data/bundles.bin"
```

Expected shape of the output:

```text
220,866 bundles in the manifest, <N> on disk (<X> GB)
  comic_* ..., live_* ...
wrote G:/R/Aidoru/viewer/Data/bundles.json (... MB)
wrote G:/R/Aidoru/viewer/Data/bundles.bin (... MB)
```

`present: false` entries are kept in the index so the viewer can report a missing
bundle instead of throwing a file-not-found. The current `G:` cache has 219,556
of 220,866 bundles (75.42 GB); that is enough for the idol, MV and comic paths
the viewer uses. If you rebuild against a different cache, expect a different
"on disk" count.

You do **not** need to rebuild `bundles.bin` after reinstalling the game. It is a
desktop-side index and does not depend on the app being installed.

---

## 3. Dump the master data (offline, no game required)

CGSS's master data is a **single SQLite database** with 908 tables. It has no
manifest row and no stable filename — the copy in the existing raw export is
named after its content hash. The dumper therefore discovers it by content:

* walks the roots you give it
* accepts a file only if its first 16 bytes are `SQLite format 3\0`
* opens each candidate read-only
* chooses the database with the **most tables** as the master
* exports **every** table, with no table-name or column-name list in the code

Run it against the existing raw export:

```bash
cd "G:/R/Aidoru"

python -I tools/dump_master.py \
  --root "C:/Users/Lenovo/Downloads/idolMaster/work/assets/_raw" \
  --out "G:/R/Aidoru/viewer/Data/master"
```

The dumper prints the discovery result and then writes:

```text
viewer/Data/master/
  master.sqlite          verbatim copy of the discovered master DB
  master_manifest.json   source path, SHA-256, table/column/row inventory
  tables/<table>.json    every row of every table, as JSON arrays
  labels.json            id -> name pairs discovered from the schema
  labels.bin             compact numeric index of the same pairs (viewer fast path)
```

The current run produces **908 tables / 1,530,796 rows** and **497,912**
schema-discovered label pairs. `labels.json` is deliberately broad: it includes
every table that has both an id-like and a name-like column, not just idols and
songs. Consumers should use its `table` and `kind` fields to choose the subset
they need.

`labels.bin` is the same data in a flat index (`CGLB` v1: table-name list, then
`table index / int64 id / UTF-8 name` entries). It is 20 MB and loads in well
under a second, whereas parsing the 56 MB indented JSON takes about a minute.
The current index holds **143 tables / 497,894 entries**; the 18 labels with
non-numeric ids stay in the JSON only. Both files are regenerated together, and
the viewer falls back to `labels.json` if the binary is absent or unreadable.

If you only need to regenerate labels after changing the discovery rules, use:

```bash
python -I tools/dump_master.py \
  --out "G:/R/Aidoru/viewer/Data/master" \
  --labels-only
```

That reads the existing `master.sqlite` and does not re-export 1.5 million rows.

The current run produces:

```text
master: ...\b6edb9c1144262cb70db8c7eb5b674b2.bin (116477952 bytes, 908 tables)
candidate 908 tables  ...b6edb9c1144262cb70db8c7eb5b674b2.bin
candidate  17 tables  ...ef60f9cad74e72e32f2f0e4aadb378ae.bin
```

The 116 MB file is the master DB; the 17-table file is a smaller local database
and is correctly not chosen. Do **not** hardcode either hash in a script — the
script above does not.

### Why not the APK?

`base.apk` contains no named master database. Its Unity data is stored under
hashed `assets/bin/Data/*` names, and inspection found no named master entry.
The game also does not write `.bdb`/`.mdb` files into its data directory on this
install. The working source is the SQLite file already present in
`work/assets/_raw`; keep a backup of that folder.

### If the master DB is lost

The dumper is an offline discovery/export tool, not a downloader. It cannot
recreate a database that is not on disk. Restore it from a backup of
`work/assets/_raw` (or from `viewer/Data/master/master.sqlite`). The 826
API-only files are still 403 on the CDN, so a fresh game install alone will not
necessarily give you this file.

### Quick test without exporting 908 tables

```bash
python -I tools/dump_master.py \
  --root "C:/Users/Lenovo/Downloads/idolMaster/work/assets/_raw" \
  --out "G:/R/Aidoru/work/master_probe" \
  --limit 5
```

This writes at most five rows per table, which is enough to verify discovery and
schema handling in a few seconds.

---

## 3a. Export song audio (optional — needed only for sound)

MV visuals and story scenes run without this step. To hear songs, convert the
game's CRI ACB/HCA files once, offline:

```bash
cd "G:/R/Aidoru"

# one song, or every cached song (parallel, resumable)
python -I tools/export_song_audio.py --ids 1001
python -I tools/export_song_audio.py --all --jobs 4
python -I tools/export_song_audio.py --all --skip-existing --jobs 4   # resume
```

Outputs go to `viewer/Data/audio/song_<music id>.ogg` (~2.4 MB each; the 541 song
ACBs in this cache are 1.3 GB). The script reads the ACBs straight from the content-addressed
cache, copies each to a temporary `.acb` name (vgmstream's CLI refuses
extensionless files), decodes HCA with
`tools/vgmstream-r2168/vgmstream-cli.exe` (r2168, permissive license), then
compresses the WAV to OGG Vorbis with ffmpeg. Override any path with
`--vgmstream`, `--ffmpeg`, `--cache` or `--out`. Unity streams the OGG at
runtime, so no ACB/HCA decoder ships in the player.

Story scripts need no export step: the viewer decodes them from their bundles
at runtime. For offline inspection, use:

```bash
python -I tools/dump_story.py --bundle story_storydata_1000001.unity3d
python -I tools/dump_story.py --file work/export/text/storydata_4000001
```

---

## 4. Build the viewer

Requirements:

* Unity **2022.3.62f3** at
  `C:\Program Files\Unity\Hub\Editor\2022.3.62f3\Editor\Unity.exe`
* the project at `G:\R\Aidoru\viewer\CGSSViewer`
* a build copy at `G:\R\Aidoru\viewer\CGSSViewer-build` (the batch build uses the
  copy so an open Editor does not lock the canonical project)

If the build copy does not exist:

```bash
cd "G:/R/Aidoru/viewer"
cp -a CGSSViewer CGSSViewer-build
```

Update the copy and build:

```bash
cd "G:/R/Aidoru/viewer"

cp -au CGSSViewer/Assets/. CGSSViewer-build/Assets/

"C:/Program Files/Unity/Hub/Editor/2022.3.62f3/Editor/Unity.exe" \
  -batchmode -quit \
  -projectPath "G:/R/Aidoru/viewer/CGSSViewer-build" \
  -executeMethod CGSSViewer.EditorTools.BuildApp.BuildWindows \
  -logFile "G:/R/Aidoru/work/unity_build.log"
```

Close the Unity Editor first if it has the project open. The build method creates
`Assets/Scenes/Main.unity`, sets it as the only build scene, and writes:

```text
G:\R\Aidoru\viewer\Build\CGSSViewer.exe
G:\R\Aidoru\viewer\Build\CGSSViewer_Data\
```

Check the log for:

```text
[build] Succeeded ... -> G:/R/Aidoru/viewer/Build/CGSSViewer.exe
```

The build is a normal Windows standalone player. It is not an EditorWindow and
does not require Unity to run.

---

## 5. Play

Default (uses `G:/R/Aidoru`):

```bash
"G:/R/Aidoru/viewer/Build/CGSSViewer.exe"
```

Useful command-line modes:

```bash
# specific idol and costume
CGSSViewer.exe --chara 0020 --costume 9001

# expression + accessory
CGSSViewer.exe --face smile --acc 0003

# one MV
CGSSViewer.exe --song 1

# 4-koma reader
CGSSViewer.exe --comic comic_002

# story reader, or print a decoded script and quit
CGSSViewer.exe --story 1000001
CGSSViewer.exe --story 1000001 --stories

# song player (starts the first song that has decoded audio)
CGSSViewer.exe --jukebox

# screenshot and quit
CGSSViewer.exe --shot "G:/R/Aidoru/work/idol.png"

# print the song table and quit
CGSSViewer.exe --songs

# use a different data root
CGSSViewer.exe --root "D:/CGSS"
```

If you move the viewer to another drive, keep this layout under the new root:

```text
<root>\viewer\Data\bundles.bin
<root>\cache\<2 hex>\<hash>
```

or pass `--root <root>` explicitly.

### Controls

| key | action |
|---|---|
| right-drag / wheel | orbit / zoom |
| ← / → | previous / next idol (or comic panel) |
| ↑ / ↓ | costume |
| F / G | cycle facial expression |
| A / Z | cycle accessory |
| `[` / `]` | cycle attachment bone |
| L | song list |
| N / B | next / previous song |
| space, `,`, `.` | play-pause, scrub back, scrub forward |
| Y | enter/leave story reader |
| space / → (story) | next dialogue line; ← goes back |
| C | try the game camera rig (orbit remains the default) |
| M | toggle comic reader |
| R / Tab / Esc | reframe / hide panels / quit |

---

## 6. Verification checklist

After a rebuild, these are the expected signs:

```text
[viewer] 243 idols, 927 costumes, 62 bodies from .../viewer/Data/bundles.bin
[live] 610 songs from 3d_live
[labels] 497,894 indexed pairs from .../viewer/Data/master/labels.bin; idols chara_data 243/243, songs music_data 389/389
```

The `[labels]` line shows the schema-chosen tables: the loader keeps every table
that contains the requested ids and picks the one with the best coverage, so
`chara_data` and `music_data` win without being named in the code. The counts
after the table name are `resolved/requested`. If they show `0/243`, the master
dump is missing or was built from the wrong database.

Run:

```bash
"G:/R/Aidoru/viewer/Build/CGSSViewer.exe" --songs
```

The log should end with `[song] 610 total` (or the current count if the cache has
been updated).

Story and audio spot checks:

```bash
"G:/R/Aidoru/viewer/Build/CGSSViewer.exe" --story 1000001 --stories
# [story] story_storydata_1000001.unity3d  ·  1856 commands  ·  528 lines
# [story] 卯月: おはようございます !

"G:/R/Aidoru/viewer/Build/CGSSViewer.exe" --song 1
# [audio] song_1001.ogg 126.17s   (close the window when done)
```

If the audio line is missing, run §3a. A story line count of zero means the
TextAsset did not decode; check `tools/dump_story.py --bundle ... --rows`.

Take one screenshot to verify the whole character path:

```bash
"G:/R/Aidoru/viewer/Build/CGSSViewer.exe" \
  --chara 0020 --costume 9001 \
  --shot "G:/R/Aidoru/work/repro_check.png"
```

A good screenshot shows a full body with a textured face and clothes. The static
`--shot` path does not start a dance, so the character standing in a T-pose is
normal; what matters is that the model and textures are present, not a blank
magenta or untextured silhouette.

Master-data spot check:

```bash
python -I -c "
import json, sys
sys.stdout.reconfigure(encoding='utf-8')
for name in ['card_data', 'chara_data', 'music_data', 'live_data']:
    rows = json.load(open(r'G:/R/Aidoru/viewer/Data/master/tables/' + name + '.json', encoding='utf-8'))
    print(name, len(rows), rows[0])
"
```

Expected first rows include readable Japanese names such as
`島村卯月` and `お願い ! シンデレラ`.

---

## 7. Troubleshooting

### `adb: device offline` / endpoint disappears

The adb daemon restarted. Run `adb devices -l`; if `127.0.0.1:16384` is gone,
reconnect or use `emulator-5554`. Do not restart MuMu while Project Sekai is
downloading.

### `su: inaccessible or not found`

The MuMu adb shell is already root (`uid=0`, `u:r:su:s0`). Do not wrap commands in
`su -c`; run them directly.

### adb pulls a Windows path as the remote path

Git Bash rewrites `/sdcard/...` into `D:/coding-essentials/apps/git/sdcard/...`.
Prefix the command with:

```bash
export MSYS_NO_PATHCONV=1
```

or use `adb exec-out cat ... > local-file`.

### CGSS gets killed while downloading

Keep it in the foreground. MuMu freezes background apps; Project Sekai running
at the same time makes this worse. Do not force-stop Project Sekai.

### Viewer says "no characters in the cache"

Check:

```text
G:\R\Aidoru\viewer\Data\bundles.bin
G:\R\Aidoru\cache\
```

and rebuild the index with §2. The viewer's error message includes the cache path
it resolved.

### Unity build fails or hangs

* close the Unity Editor before running the batch build
* make sure `CGSSViewer-build` exists and `Assets` was copied
* read `G:/R/Aidoru/work/unity_build.log`
* do not build into a project currently open in the Editor

### Textures are blank in the standalone player

The player cannot import Android ETC textures. The viewer decodes ETC1/RGB565 in
memory (`SerializedFile` + `BundleTextures`) and retargets the bundle platform;
this is already handled. If a new bundle format appears, the decoder falls back
and the texture may be blank — check the Unity log for the bundle name.

### Master dump takes a long time

It exports all 908 tables. Point `--root` at the small `_raw` folder, not at the
97 GB cache. Use `--limit 5` for a smoke test, and run the full export once.

### Master dump finds the 17-table DB instead of the 116 MB one

The selector is "most tables", so this should not happen. Check that the 116 MB
file is actually under the `--root` you passed. Do not rename files to force a
choice; pass the correct root.

---

## 8. Known gaps (not blockers for desktop play)

These are still open in the viewer, and are documented so a later session does
not mistake them for setup failures:

* **Game camera** — some `3d_cutt_ac_*` clips do not bind to the matching
  `3d_cutt_*` rig. Orbit camera is the MV default; `C` tries the game rig.
* **Labels for non-numeric ids** — `labels.bin` indexes only integer ids; the 18
  labels with non-numeric ids are still in `labels.json` and are not used by the
  viewer, which looks up character and music ids only.

---

## 9. File map

```text
G:\R\Aidoru\
  cache\                               viewer-ready content-addressed cache
  viewer\
    CGSSViewer\                        canonical Unity project
    CGSSViewer-build\                  batch-build copy
    Data\
      bundles.bin                      name -> hash index
      bundles.json                     readable index
      master\                          master dump output
      audio\                           decoded song OGGs (§3a)
    Build\
      CGSSViewer.exe                   the player
  tools\
    dump_master.py                     offline master discovery/export
    dump_story.py                      offline story TextAsset decoder
    export_song_audio.py               ACB/HCA -> OGG for the jukebox
  docs\
    cgss-viewer.md                     viewer features/controls
    cgss-viewer-reproduce.md           this guide

C:\Users\Lenovo\Downloads\idolMaster\
  tools\
    build_bundle_index.py              manifest + cache -> bundles.bin
    cdn_pull.py                        resumable CDN downloader
    unpack_cache.py                    cache container -> named bundles
    export_assets.py                   UnityPy exporter
  work\
    apk\base.apk, split_arm64.apk      reinstall source
    device\cache\manifest.db           220,866-row manifest
    assets\_raw\                       master SQLite DB lives here
```

If you only remember one thing: **back up `G:\R\Aidoru\viewer\Data\bundles.bin`
and the `master` folder, and keep the cache folder in place.** Those are the
pieces that are expensive or impossible to recreate from a fresh game install.
