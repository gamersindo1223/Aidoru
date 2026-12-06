#!/usr/bin/env python3
"""Export Unity assets from unpacked bundles: textures/sprites -> PNG, TextAsset, AudioClip -> WAV.

Usage: python tools/export_assets.py <bundle_dir> <out_dir> [--jobs N]
Skips files already exported; dedupes by (type, name).
"""
import argparse, json, os, struct, sys, wave
from concurrent.futures import ThreadPoolExecutor

import UnityPy


def export_bundle(args):
    path, out_root = args
    bundle = os.path.splitext(os.path.basename(path))[0]
    done = {"Texture2D": 0, "Sprite": 0, "TextAsset": 0, "AudioClip": 0, "skip": 0}
    try:
        env = UnityPy.load(path)
    except Exception:
        return path, {"error": 1}
    for obj in env.objects:
        try:
            if obj.type.name in ("Texture2D", "Sprite"):
                data = obj.read()
                name = getattr(data, "m_Name", "") or f"{obj.type.name}_{obj.path_id}"
                dst = os.path.join(out_root, "textures", f"{name}.png")
                if not os.path.exists(dst):
                    os.makedirs(os.path.dirname(dst), exist_ok=True)
                    img = data.image
                    if img:
                        img.save(dst)
                        done[obj.type.name] += 1
            elif obj.type.name == "TextAsset":
                data = obj.read()
                name = getattr(data, "m_Name", "") or f"text_{obj.path_id}"
                dst = os.path.join(out_root, "text", name)
                if not os.path.exists(dst) or os.path.getsize(dst) == 0:
                    script = data.m_Script
                    if isinstance(script, str):
                        # UnityPy decodes TextAsset bytes with utf-8/surrogateescape
                        script = script.encode("utf-8", "surrogateescape")
                    os.makedirs(os.path.dirname(dst), exist_ok=True)
                    with open(dst, "wb") as f:
                        f.write(script)
                    done["TextAsset"] += 1
            elif obj.type.name == "AudioClip":
                data = obj.read()
                name = getattr(data, "m_Name", "") or f"audio_{obj.path_id}"
                dst = os.path.join(out_root, "audio", f"{name}.wav")
                if not os.path.exists(dst):
                    os.makedirs(os.path.dirname(dst), exist_ok=True)
                    samples = data.samples
                    if samples:
                        ch = samples[0]
                        with wave.open(dst, "wb") as w:
                            w.setnchannels(len(ch))
                            w.setsampwidth(2)
                            w.setframerate(data.m_Frequency)
                            w.writeframes(b"".join(
                                struct.pack("<h", max(-32768, min(32767, int(s * 32767))))
                                for frame in zip(*ch) for s in frame))
                        done["AudioClip"] += 1
            else:
                done["skip"] += 1
        except Exception:
            done["error"] = done.get("error", 0) + 1
    return bundle, done


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("src")
    ap.add_argument("out")
    ap.add_argument("--jobs", type=int, default=6)
    a = ap.parse_args()
    files = [a.src] if os.path.isfile(a.src) else [
        os.path.join(dp, f) for dp, _d, fs in os.walk(a.src) for f in fs]
    print(f"{len(files)} bundles -> {a.out}")
    total = {}
    with ThreadPoolExecutor(a.jobs) as ex:
        for i, (bundle, done) in enumerate(ex.map(export_bundle, [(f, a.out) for f in files]), 1):
            for k, v in done.items():
                total[k] = total.get(k, 0) + v
            if i % 100 == 0:
                print(i, json.dumps(total), flush=True)
    print("done", json.dumps(total))


if __name__ == "__main__":
    main()
