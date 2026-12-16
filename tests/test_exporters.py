"""Exporter re-import, skeleton, and skinning verification tests (PLAN.md §6 & §8).

Verifies that exported GLB, glTF 2.0, Binary FBX 7.4, and OBJ + MTL files pass
strict structural, texture, unified-bone-tree, skinning round-trip, posed
deformation, and bounding-box validation.
"""
from __future__ import annotations

import json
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
from tools.validate_export import validate_model  # noqa: E402


class TestExporters(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        cls.cfg = load_game_config("cgss")
        cls.exe = cls.cfg.root_dir / "viewer" / "Build" / "CGSSViewer.exe"
        if not cls.exe.is_file():
            raise unittest.SkipTest("CGSSViewer.exe not built")

    def _run_all_formats_check(self, chara: str, costume: str) -> None:
        with tempfile.TemporaryDirectory(prefix=f"cgss_exp_{chara}_") as tmp:
            tmp_dir = Path(tmp)
            glb_dir = tmp_dir / "glb"
            gltf_dir = tmp_dir / "gltf"
            fbx_dir = tmp_dir / "fbx"
            obj_dir = tmp_dir / "obj"

            res = subprocess.run(
                [
                    str(self.exe),
                    "--chara", chara,
                    "--costume", costume,
                    "--export-glb", str(glb_dir),
                    "--export-gltf", str(gltf_dir),
                    "--export-fbx", str(fbx_dir),
                    "--export-obj", str(obj_dir),
                ],
                capture_output=True,
                text=True,
                timeout=120,
            )
            self.assertEqual(res.returncode, 0, res.stderr)

            glb_path = glb_dir / f"{chara}.glb"
            gltf_path = gltf_dir / f"{chara}.gltf"
            fbx_path = fbx_dir / f"{chara}.fbx"
            obj_path = obj_dir / f"{chara}.obj"

            for p in (glb_path, gltf_path, fbx_path, obj_path):
                self.assertTrue(p.is_file(), f"missing exported file {p.name}")

            reports = {fmt: validate_model(p) for fmt, p in [
                ("glb", glb_path), ("gltf", gltf_path), ("fbx", fbx_path), ("obj", obj_path)
            ]}
            for fmt, rep in reports.items():
                self.assertTrue(rep.ok, f"{chara} {fmt} failed validation: {rep.errors}")
                self.assertGreater(rep.stats["vertices"], 1000)
                self.assertGreater(rep.stats["triangles"], 1000)

            # Single unified skeleton across GLB, glTF, and Binary FBX 7.4
            doc = json.loads(gltf_path.read_text(encoding="utf-8"))
            self.assertEqual(doc["asset"]["version"], "2.0")
            self.assertEqual(len(doc["skins"]), 1)
            self.assertEqual(doc["skins"][0]["skeleton"], 0)
            self.assertGreater(len(doc["skins"][0]["joints"]), 100)
            bin_path = gltf_dir / doc["buffers"][0]["uri"]
            self.assertTrue(bin_path.is_file())
            self.assertEqual(bin_path.stat().st_size, doc["buffers"][0]["byteLength"])
            with Image.open(gltf_dir / doc["images"][0]["uri"]) as img:
                self.assertGreater(img.width, 0)

            # Binary FBX 7.4 must match bone count, have Skin+Cluster deformers, deform Head on pose,
            # and embed full CGSS lightmap/control, spec, env matcap, outline normal, vertex color & facial preset data
            fbx_stats = reports["fbx"].stats
            self.assertEqual(fbx_stats["fbx_format"], "binary_7400")
            self.assertEqual(fbx_stats["bones"], reports["glb"].stats["bones"])
            self.assertGreater(fbx_stats["bones"], 100)
            self.assertGreater(fbx_stats["clusters"], 50)
            self.assertGreater(fbx_stats["head_pose_disp_m"], 0.02)
            self.assertGreater(reports["glb"].stats["head_pose_disp_m"], 0.02)
            self.assertGreaterEqual(fbx_stats["outline_normal_geos"], 2)
            self.assertGreaterEqual(fbx_stats["vertex_color_geos"], 2)
            self.assertGreaterEqual(fbx_stats["env_maps"], 2)
            self.assertGreaterEqual(fbx_stats["facial_presets"], 5)
            if chara == "0234":
                self.assertGreaterEqual(fbx_stats["control_maps"], 3)
                self.assertGreaterEqual(fbx_stats["spec_maps"], 3)

            # All 4 formats must produce identical world bounding height
            heights = [rep.stats["height_m"] for rep in reports.values()]
            self.assertLess(max(heights) - min(heights), 0.01, f"height mismatch across formats: {heights}")

    def test_viewer_gltf_and_fbx_export_reimport(self) -> None:
        self._run_all_formats_check("0020", "9001")

    def test_viewer_hq_nonreadable_bundle_export_all_formats(self) -> None:
        self._run_all_formats_check("0234", "3201")


if __name__ == "__main__":
    unittest.main()
