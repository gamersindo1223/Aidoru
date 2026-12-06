#!/usr/bin/env python3
"""export_song_audio.py — CRI ACB -> OGG/WAV for the Unity viewer.

The game's songs are `l/song_<music id>.acb` (the format string lives in
`StageAssetBundleName.MUSIC` in the IL2CPP dump; this script does not guess
ids). vgmstream decodes their HCA streams, but its CLI refuses an extensionless
cache file, so each ACB is copied to a temporary *.acb name first. ffmpeg then
compresses the WAV to OGG Vorbis, which Unity can stream at runtime.

    python -I tools/export_song_audio.py --ids 1001 1002
    python -I tools/export_song_audio.py --all --out <data_dir>/audio

Paths and tools can be overridden with --manifest, --cache, --vgmstream and
--ffmpeg; no song list is stored in this file.
"""
import argparse
import concurrent.futures
import os
import re
import shutil
import sqlite3
import subprocess
import sys
import tempfile

REPO_ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
if REPO_ROOT not in sys.path:
    sys.path.insert(0, REPO_ROOT)
from tools.re.config import load_game_config  # noqa: E402

_CFG = load_game_config("cgss")
MANIFEST = str(_CFG.manifest_db_path)
CACHES = [str(p) for p in _CFG.cache_dirs]
OUT = str(_CFG.data_dir / "audio")
_vgm = _CFG.tool_path("CGSS_VGMSTREAM_CLI", ["vgmstream-cli.exe", "vgmstream-cli"])
_ffm = _CFG.tool_path("CGSS_FFMPEG", ["ffmpeg.exe", "ffmpeg"])
VGMSTREAM = str(_vgm) if _vgm else "vgmstream-cli"
FFMPEG = str(_ffm) if _ffm else "ffmpeg"


def find_acb(manifest, wanted):
    """music id -> (name, cache path) for the songs actually on disk."""
    db = sqlite3.connect("file:" + manifest + "?mode=ro", uri=True)
    rows = db.execute("select name, hash from manifests where name like 'l/song_%.acb'")
    found = {}
    for name, digest in rows:
        match = re.fullmatch(r"l/song_(\d+)\.acb", name)
        if not match:
            continue
        song_id = int(match.group(1))
        if wanted is not None and song_id not in wanted:
            continue
        for base in CACHES:
            path = os.path.join(base, digest[:2], digest)
            if os.path.isfile(path):
                found[song_id] = (name, path)
                break
    return found


def decode_one(song_id, source, out_dir, vgmstream, ffmpeg, keep_wav):
    """Returns (output path, message). An empty path means failure."""
    with tempfile.TemporaryDirectory(prefix="cgss-acb-") as tmp:
        named = os.path.join(tmp, "song_%04d.acb" % song_id)
        shutil.copyfile(source, named)

        wav = os.path.join(tmp, "song.wav")
        cmd = [vgmstream, "-o", wav, named]
        result = subprocess.run(cmd, capture_output=True, text=True)
        if result.returncode != 0 or not os.path.isfile(wav):
            return "", (result.stderr or result.stdout or "vgmstream failed").strip()[:200]

        if ffmpeg and os.path.isfile(ffmpeg) and not keep_wav:
            dst = os.path.join(out_dir, "song_%04d.ogg" % song_id)
            cmd = [ffmpeg, "-hide_banner", "-loglevel", "error", "-y",
                   "-i", wav, "-c:a", "libvorbis", "-q:a", "4", dst]
            result = subprocess.run(cmd, capture_output=True, text=True)
            if result.returncode != 0 or not os.path.isfile(dst):
                return "", (result.stderr or "ffmpeg failed").strip()[:200]
        else:
            dst = os.path.join(out_dir, "song_%04d.wav" % song_id)
            shutil.copyfile(wav, dst)

        return dst, "%d bytes" % os.path.getsize(dst)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--ids", type=int, nargs="+",
                        help="music ids to export (default: all songs in the manifest)")
    parser.add_argument("--all", action="store_true",
                        help="explicitly export every cached song (the default)")
    parser.add_argument("--jobs", type=int, default=1,
                        help="parallel decoders (default 1)")
    parser.add_argument("--skip-existing", action="store_true",
                        help="keep outputs already in --out")
    parser.add_argument("--out", default=OUT)
    parser.add_argument("--manifest", default=MANIFEST)
    parser.add_argument("--cache", action="append",
                        help="cache root, repeatable; replaces the built-in list")
    parser.add_argument("--vgmstream", default=os.environ.get("VGMSTREAM", VGMSTREAM))
    parser.add_argument("--ffmpeg", default=FFMPEG)
    parser.add_argument("--wav", action="store_true", help="keep PCM WAV instead of OGG")
    args = parser.parse_args()

    global CACHES
    if args.cache:
        CACHES = args.cache

    if not os.path.isfile(args.vgmstream):
        raise SystemExit("vgmstream-cli not found at " + args.vgmstream)
    os.makedirs(args.out, exist_ok=True)

    wanted = set(args.ids) if args.ids else None
    songs = find_acb(args.manifest, wanted)
    if not songs:
        raise SystemExit("no song ACBs found in " + args.manifest)

    print("[audio] %d cached song ACB(s), decoding to %s" % (len(songs), args.out), flush=True)
    suffix = "wav" if args.wav else "ogg"
    todo = []
    for song_id in sorted(songs):
        name, path = songs[song_id]
        existing = os.path.join(args.out, "song_%04d.%s" % (song_id, suffix))
        if args.skip_existing and os.path.isfile(existing) and os.path.getsize(existing) > 0:
            continue
        todo.append((song_id, name, path))

    def decode(item):
        song_id, name, path = item
        dst, info = decode_one(song_id, path, args.out, args.vgmstream,
                               None if args.wav else args.ffmpeg, args.wav)
        return name, dst, info

    done = 0
    failed = []
    with concurrent.futures.ThreadPoolExecutor(max_workers=max(1, args.jobs)) as pool:
        for name, dst, info in pool.map(decode, todo):
            if dst:
                done += 1
                print("[audio] %-20s -> %s (%s)" % (name, os.path.basename(dst), info), flush=True)
            else:
                failed.append((name, info))
                print("[audio] FAILED %s: %s" % (name, info), flush=True)

    print("[audio] wrote %d/%d; %d failed" % (done, len(todo), len(failed)), flush=True)
    return 0 if done else 1


if __name__ == "__main__":
    sys.exit(main())
