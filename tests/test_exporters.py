"""Exporter re-import verification tests (PLAN.md §6 & §8).

Verifies that exported glTF 2.0 and FBX ASCII 7.4 files re-import cleanly
and match expected vertex counts, bone counts, and texture presence.
"""
from __future__ import annotations

import json
import re
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

from PIL import Image

REPO_ROOT = Path(__file__).resolve().parents[1]
if str(REPO_ROOT) not in sys.path:
    sys.path.insert(0, str(REPO_ROOT))

from tools.re.config import load_game_config  # noqa: E402


class TestExporters(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        cls.cfg = load_game_config("cgss")
        cls.exe = cls.cfg.root_dir / "viewer" / "Build" / "CGSSViewer.exe"
        if not cls.exe.is_file():
            raise unittest.SkipTest("CGSSViewer.exe not built")

    def test_viewer_gltf_and_fbx_export_reimport(self) -> None:
        with tempfile.TemporaryDirectory(prefix="cgss_exp_") as tmp:
            tmp_dir = Path(tmp)
            gltf_dir = tmp_dir / "gltf"
            fbx_dir = tmp_dir / "fbx"

            r1 = subprocess.run(
                [str(self.exe), "--chara", "0020", "--costume", "9001", "--export-gltf", str(gltf_dir)],
                capture_output=True,
                text=True,
                timeout=120,
            )
            self.assertEqual(r1.returncode, 0, r1.stderr)
            gltf_path = gltf_dir / "0020.gltf"
            self.assertTrue(gltf_path.is_file(), "missing 0020.gltf")

            doc = json.loads(gltf_path.read_text(encoding="utf-8"))
            self.assertEqual(doc["asset"]["version"], "2.0")
            self.assertGreater(len(doc["meshes"]), 0)
            self.assertGreater(len(doc["skins"][0]["joints"]), 50)
            bin_path = gltf_dir / doc["buffers"][0]["uri"]
            self.assertTrue(bin_path.is_file())
            self.assertEqual(bin_path.stat().st_size, doc["buffers"][0]["byteLength"])
            self.assertGreater(len(doc.get("images", [])), 0)
            with Image.open(gltf_dir / doc["images"][0]["uri"]) as img:
                self.assertGreater(img.width, 0)

            gltf_verts = sum(
                doc["accessors"][prim["attributes"]["POSITION"]]["count"]
                for m in doc["meshes"]
                for prim in m["primitives"]
            )
            self.assertGreater(gltf_verts, 1000)

            r2 = subprocess.run(
                [str(self.exe), "--chara", "0020", "--costume", "9001", "--export-fbx", str(fbx_dir)],
                capture_output=True,
                text=True,
                timeout=120,
            )
            self.assertEqual(r2.returncode, 0, r2.stderr)
            fbx_path = fbx_dir / "0020.fbx"
            self.assertTrue(fbx_path.is_file(), "missing 0020.fbx")
            fbx_text = fbx_path.read_text(encoding="utf-8")
            self.assertIn("FBXVersion: 7400", fbx_text)
            fbx_verts = sum(int(m.group(1)) // 3 for m in re.finditer(r"Vertices:\s*\*(\d+)", fbx_text))
            self.assertGreater(fbx_verts, 1000)


if __name__ == "__main__":
    unittest.main()
