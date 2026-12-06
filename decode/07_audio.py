"""07_audio.py — handle CRI .acb/.awb audio (song/BGM/voice).

If vgmstream-cli is on PATH (or VGMSTREAM env), converts to WAV.
Otherwise prints ACB header info and fetches the .awb companion if needed.

Usage: python decode/07_audio.py l/song_1001.acb [more.acb ...] [--fetch]
"""
import os, shutil, struct, subprocess, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import common


def acb_info(path):
    with open(path, "rb") as f:
        hdr = f.read(64)
    if hdr[:4] == b"ACB":
        magic = "ACB"
    elif hdr[:4] == b"@UTF":
        # ACB is an @UTF table; signature row sits inside the table
        magic = "ACB (@UTF table)"
    else:
        return None
    ver = struct.unpack_from("<H", hdr, 8)[0] if len(hdr) > 10 else 0
    return {"magic": magic, "table_version": ver, "size": os.path.getsize(path)}


def main():
    args = [a for a in sys.argv[1:] if a != "--fetch"]
    fetch = "--fetch" in sys.argv
    if not args:
        print(__doc__)
        return 1
    vg = shutil.which("vgmstream-cli") or os.environ.get("VGMSTREAM")
    out = common.ensure_out("audio")
    for name in args:
        try:
            p = common.fetch(name, quiet=True) if fetch else common.resolve(name)
        except Exception as e:
            print(name, "->", type(e).__name__, e)
            continue
        if not p:
            print(name, "-> not in cache; retry with --fetch")
            continue
        info = acb_info(p)
        print(f"{name}: {info}")
        stem = os.path.splitext(os.path.basename(name))[0]
        awb = None
        try:
            awb = common.fetch(name.rsplit(".", 1)[0] + ".awb", quiet=True)
        except Exception:
            pass
        if vg:
            dst = os.path.join(out, stem)
            cmd = [vg, "-o", dst, p] + ([awb] if awb and name.endswith(".acb") else [])
            r = subprocess.run(cmd, capture_output=True, text=True)
            print("  vgmstream:", r.returncode, (r.stdout or r.stderr).strip()[:200])
        else:
            print("  (vgmstream-cli not found — install vgmstream to decode HCA to WAV;"
                  f" awb: {'yes' if awb else 'no'})")
    return 0


if __name__ == "__main__":
    sys.exit(main())
