"""Golden-file and round-trip tests for CGSS binary parsers (PLAN.md §6).

Samples are synthetic minimal fixtures (no redistributable game assets).
Regenerating goldens requires an explicit `--update-golden` flag.
"""
from __future__ import annotations

import argparse
import base64
import json
import struct
import sys
import unittest
from pathlib import Path
from typing import Any, Dict, List

import lz4.block

REPO_ROOT = Path(__file__).resolve().parents[1]
if str(REPO_ROOT) not in sys.path:
    sys.path.insert(0, str(REPO_ROOT))

from generated.cgss_generated import FORMATS  # noqa: E402

GOLDEN_DIR = REPO_ROOT / "tests" / "golden"
UPDATE_GOLDEN = False


def assert_matches_golden(test_case: unittest.TestCase, name: str, actual: Dict[str, Any]) -> None:
    GOLDEN_DIR.mkdir(parents=True, exist_ok=True)
    golden_path = GOLDEN_DIR / f"{name}.json"
    serialized = json.dumps(actual, indent=2, sort_keys=True, ensure_ascii=False) + "\n"
    if UPDATE_GOLDEN:
        golden_path.write_text(serialized, encoding="utf-8")
        return
    if not golden_path.is_file():
        test_case.fail(
            f"Missing golden file {golden_path}; run `python -I tests/test_parsers_golden.py --update-golden`"
        )
    expected = golden_path.read_text(encoding="utf-8")
    test_case.assertEqual(serialized, expected, f"Golden mismatch for {name}")


def _encode_story_arg(text: str, stride: int, mask: int) -> bytes:
    b64 = bytearray(base64.b64encode(text.encode("utf-8")))
    for i in range(0, len(b64), stride):
        b64[i] ^= mask
    return bytes(b64)


def _decode_story_stream(data: bytes, stride: int, mask: int) -> List[Dict[str, Any]]:
    at = 0
    rows: List[Dict[str, Any]] = []
    while at + 2 <= len(data):
        (cmd,) = struct.unpack_from(">H", data, at)
        at += 2
        args: List[str] = []
        while True:
            (arg_len,) = struct.unpack_from(">I", data, at)
            at += 4
            if arg_len == 0:
                break
            buf = bytearray(data[at : at + arg_len])
            at += arg_len
            for i in range(0, len(buf), stride):
                buf[i] ^= mask
            args.append(base64.b64decode(bytes(buf)).decode("utf-8").replace("\\n", "\n"))
        rows.append({"command": cmd, "args": args})
    if at != len(data):
        raise ValueError(f"trailing bytes: {len(data) - at}")
    return rows


class TestParsersGolden(unittest.TestCase):
    def test_lz4_container_roundtrip_and_golden(self) -> None:
        cfg = FORMATS["lz4_container"]
        magic = int(cfg["magic_u32_le"])
        method = int(cfg["method_lz4_raw"])
        payload = b"UnityFS\x00" + b"CGSS_SYNTHETIC_PAYLOAD_" * 8
        comp = lz4.block.compress(payload, store_size=False)
        blob = struct.pack("<IIII", magic, len(payload), len(comp), method) + comp

        m2, raw_sz, comp_sz, meth2 = struct.unpack_from("<IIII", blob, 0)
        unpacked = lz4.block.decompress(blob[16 : 16 + comp_sz], uncompressed_size=raw_sz)
        self.assertEqual(unpacked, payload)
        assert_matches_golden(
            self,
            "lz4_container",
            {
                "magic": m2,
                "method": meth2,
                "raw_size": raw_sz,
                "compressed_size": comp_sz,
                "inner_prefix": unpacked[:8].decode("ascii"),
            },
        )

    def test_bundle_index_cgbi_roundtrip_and_golden(self) -> None:
        cfg = FORMATS["bundle_index"]
        magic = cfg["magic"].encode("ascii")
        ver = int(cfg["version"])
        entries = [
            ("3d_live.unity3d", "0123456789abcdef0123456789abcdef", 12345, 1),
            ("story_storydata_1000001.unity3d", "fedcba9876543210fedcba9876543210", 6789, 0),
        ]
        buf = bytearray(magic)
        buf.extend(struct.pack("<HI", ver, len(entries)))
        for name, h, sz, pres in entries:
            nb = name.encode("utf-8")
            hb = h.encode("ascii")
            buf.extend(struct.pack("<H", len(nb)))
            buf.extend(nb)
            buf.extend(struct.pack("<H", len(hb)))
            buf.extend(hb)
            buf.extend(struct.pack("<QB", sz, pres))

        # Parse back
        at = 4
        ver_out, count = struct.unpack_from("<HI", buf, at)
        at += 6
        parsed = []
        for _ in range(count):
            (nl,) = struct.unpack_from("<H", buf, at)
            at += 2
            name = bytes(buf[at : at + nl]).decode("utf-8")
            at += nl
            (hl,) = struct.unpack_from("<H", buf, at)
            at += 2
            h = bytes(buf[at : at + hl]).decode("ascii")
            at += hl
            sz, pres = struct.unpack_from("<QB", buf, at)
            at += 9
            parsed.append({"name": name, "hash": h, "size": sz, "present": bool(pres)})
        self.assertEqual(at, len(buf))
        assert_matches_golden(self, "bundle_index_cgbi", {"version": ver_out, "entries": parsed})

    def test_label_index_cglb_roundtrip_and_golden(self) -> None:
        cfg = FORMATS["label_index"]
        magic = cfg["magic"].encode("ascii")
        ver = int(cfg["version"])
        tables = ["chara_data", "music_data"]
        entries = [(0, 101, "島村卯月"), (1, 1001, "お願い ! シンデレラ")]

        buf = bytearray(magic)
        buf.extend(struct.pack("<II", ver, len(tables)))
        for t in tables:
            tb = t.encode("utf-8")
            buf.extend(struct.pack("<I", len(tb)))
            buf.extend(tb)
        buf.extend(struct.pack("<I", len(entries)))
        for tidx, eid, name in entries:
            nb = name.encode("utf-8")
            buf.extend(struct.pack("<IqI", tidx, eid, len(nb)))
            buf.extend(nb)

        at = 4
        ver_out, tcount = struct.unpack_from("<II", buf, at)
        at += 8
        t_out = []
        for _ in range(tcount):
            (tl,) = struct.unpack_from("<I", buf, at)
            at += 4
            t_out.append(bytes(buf[at : at + tl]).decode("utf-8"))
            at += tl
        (ecount,) = struct.unpack_from("<I", buf, at)
        at += 4
        e_out = []
        for _ in range(ecount):
            tidx, eid, nl = struct.unpack_from("<IqI", buf, at)
            at += 16
            nm = bytes(buf[at : at + nl]).decode("utf-8")
            at += nl
            e_out.append({"table": t_out[tidx], "id": eid, "name": nm})
        self.assertEqual(at, len(buf))
        assert_matches_golden(self, "label_index_cglb", {"version": ver_out, "entries": e_out})

    def test_story_script_roundtrip_and_golden(self) -> None:
        cfg = FORMATS["story_script"]
        stride = int(cfg["xor_stride"])
        mask = int(cfg["xor_mask"])
        raw_rows = [
            (0, ["Episode 1"]),
            (11, ["bgm/bgm_commu_regular"]),
            (14, ["voice_1"]),
            (8, ["卯月", "おはようございます！\\n今日も頑張りましょう！"]),
        ]
        blob = bytearray()
        for cmd, args in raw_rows:
            blob.extend(struct.pack(">H", cmd))
            for a in args:
                enc = _encode_story_arg(a, stride, mask)
                blob.extend(struct.pack(">I", len(enc)))
                blob.extend(enc)
            blob.extend(struct.pack(">I", 0))

        parsed = _decode_story_stream(bytes(blob), stride, mask)
        assert_matches_golden(self, "story_script", {"rows": parsed})

    def test_cysp_container_golden(self) -> None:
        cfg = FORMATS["cysp"]
        hdr_sz = int(cfg["header_size"])
        ent_sz = int(cfg["entry_size"])
        chunk = b"SYNTH_SPINE_2_1_27C_DATA"
        hdr = bytearray(hdr_sz)
        struct.pack_into(">I", hdr, 12, 1)
        ent = bytearray(ent_sz)
        ent[0:4] = b"idle"
        struct.pack_into(">II", ent, 24, 0, len(chunk))
        blob = bytes(hdr) + bytes(ent) + chunk

        (n,) = struct.unpack_from(">I", blob, 12)
        name = blob[hdr_sz : hdr_sz + 24].split(b"\x00", 1)[0].decode("ascii")
        off, sz = struct.unpack_from(">II", blob, hdr_sz + 24)
        payload = blob[hdr_sz + n * ent_sz + off : hdr_sz + n * ent_sz + off + sz]
        self.assertEqual(payload, chunk)
        assert_matches_golden(
            self,
            "cysp_container",
            {"chunks": n, "name": name, "size": sz, "payload_ascii": payload.decode("ascii")},
        )


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--update-golden", action="store_true")
    args, rest = parser.parse_known_args()
    UPDATE_GOLDEN = args.update_golden
    unittest.main(argv=[sys.argv[0]] + rest)
