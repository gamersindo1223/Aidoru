"""Regression guards for viewer rendering, native icons, persistence, and recording.

Prevents known cross-viewer and UI regressions from reappearing:
  1. Per-vertex outline collapse tearing in shaders (Smart Falcon 1046_01 streaks).
  2. ZZZ untextured NapAvatarScreen overlays covering painted eyes (Aria Robot).
  3. Native per-character PNG icon extraction & priority (GI, HSR, WuWa, PJSK).
  4. Stage Formation auto-save / restore without clobbering CLI overrides.
  5. Rec Clip (F9) & Rec Full MV auto-start/auto-stop recording controls.
  6. Single concise Uma DB scanning status string.
"""
from __future__ import annotations

import os
import re
import unittest
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[1]
RESOURCES_DIR = REPO_ROOT / "viewer" / "CGSSViewer" / "Assets" / "Resources"
APP_SCRIPTS = REPO_ROOT / "viewer" / "CGSSViewer" / "Assets" / "Scripts" / "App"
MODEL_IMPORT = REPO_ROOT / "tools" / "model_import"


class TestViewerRegressions(unittest.TestCase):
    def test_no_per_vertex_outline_collapse_in_shaders(self) -> None:
        shaders = sorted(RESOURCES_DIR.glob("*.shader"))
        self.assertGreater(len(shaders), 0, "Expected Unity shaders in Resources/")

        outline_shaders_checked = 0
        for shader in shaders:
            text = shader.read_text(encoding="utf-8", errors="replace")
            if "vertOutline" not in text:
                continue
            outline_shaders_checked += 1

            # Extract vertOutline body up to the next fragment function or ENDCG.
            m = re.search(r"vertOutline\s*\([^)]*\)\s*\{(.*?)(?:\n\s*fixed4\s+frag|\n\s*half4\s+frag|\n\s*ENDCG)", text, re.S)
            self.assertIsNotNone(m, f"Could not locate vertOutline body in {shader.name}")
            body = m.group(1)

            # Never teleport individual zero-weight vertices to clip-space center (0, 0, -2, 1).
            self.assertNotRegex(
                body,
                r"if\s*\(\s*weight\s*<=",
                f"{shader.name}: per-vertex weight early-discard causes triangle tearing (Smart Falcon bug)",
            )
            self.assertNotIn(
                "float4(0.0, 0.0, -2.0, 1.0)",
                body,
                f"{shader.name}: clip-space (0,0,-2,1) teleport tears triangles toward screen center",
            )
            # Uniform-only discard must remain present.
            self.assertIn(
                "_OutlineWidth <= 0.0001",
                body,
                f"{shader.name}: expected uniform-only outline discard check",
            )

        self.assertGreaterEqual(outline_shaders_checked, 2, "Expected GuestToon and CGSSOpaque outline passes")

    def test_zzz_nap_avatar_screen_empty_overlay_discarded(self) -> None:
        src = (APP_SCRIPTS / "GmdlModels.cs").read_text(encoding="utf-8")
        self.assertIn("NapAvatarScreen", src)
        self.assertIn("bool emptyScreen = pm.Diffuse == null", src)
        self.assertIn("new Color(0f, 0f, 0f, 0f)", src)
        self.assertIn("masked = true;", src)

    def test_native_icons_preferred_and_supported(self) -> None:
        ext_src = (APP_SCRIPTS / "ExternalModelCatalog.cs").read_text(encoding="utf-8")
        # .png must be checked before .rgba in FindPortrait.
        png_idx = ext_src.find('k + ".png"')
        rgba_idx = ext_src.find('k + ".rgba"')
        self.assertGreater(png_idx, 0, "ExternalModelCatalog.FindPortrait must check .png portraits")
        self.assertGreater(rgba_idx, 0, "ExternalModelCatalog.FindPortrait must keep .rgba fallback")
        self.assertLess(png_idx, rgba_idx, "Native .png icons must take priority over legacy .rgba portraits")

        self.assertIn("public static Texture2D LoadPortrait(", ext_src)
        self.assertIn("tex.LoadImage(", ext_src)
        self.assertIn("SupportsNativeIcons", ext_src)
        self.assertIn("ExtractNativeIconsSync", ext_src)
        self.assertIn("--extract-icons", ext_src)
        self.assertIn('"gamersindo1223", "LiveCache", "models"', ext_src)
        self.assertIn('gameKey == "zzz"', ext_src)
        self.assertIn('gameKey == "silver-palace"', ext_src)

        vm_src = (APP_SCRIPTS / "ViewerModels.cs").read_text(encoding="utf-8")
        self.assertIn("ExternalModelCatalog.LoadPortrait(path)", vm_src)
        self.assertNotIn("ExternalModelCatalog.LoadRgbaPortrait(path)", vm_src)
        self.assertIn("MaybeStartNativeIconExtract(", vm_src)
        self.assertIn("ExternalModelCatalog.PortraitsCacheDir(gameKey)", vm_src)
        self.assertIn("SekaiModels.GetPortrait(", vm_src)

        uma_src = (APP_SCRIPTS / "UmaModels.cs").read_text(encoding="utf-8")
        self.assertIn('ExternalModelCatalog.PortraitsCacheDir("uma")', uma_src)

        sekai_src = (APP_SCRIPTS / "SekaiModels.cs").read_text(encoding="utf-8")
        self.assertIn("ExternalModelCatalog.LoadPortrait(path)", sekai_src)
        self.assertNotIn("TryLoadPortraitBundle", sekai_src, "Android PJSK portrait bundle cannot load directly on Windows Unity")

        wuwa_src = (MODEL_IMPORT / "WuWa" / "Program.cs").read_text(encoding="utf-8")
        self.assertIn("--extract-icons", wuwa_src)
        self.assertIn("IconRoleHeadCircle256", wuwa_src)

        sp_src = (MODEL_IMPORT / "SilverPalace" / "Program.cs").read_text(encoding="utf-8")
        self.assertIn("--extract-icons", sp_src)
        self.assertIn("c_characterclienttable.data", sp_src)
        self.assertIn("CharacterHead", sp_src)

        hsr_prog = (MODEL_IMPORT / "StarRail" / "Program.cs").read_text(encoding="utf-8")
        self.assertIn("--extract-icons", hsr_prog)
        self.assertIn("Zzz.ExtractIcons", hsr_prog)

        zzz_src = (MODEL_IMPORT / "StarRail" / "Zzz.cs").read_text(encoding="utf-8")
        self.assertIn("internal static void ExtractIcons(", zzz_src)
        self.assertIn("IconRoleCircle", zzz_src)
        self.assertIn("AvatarSkin_", zzz_src)

        icon_ext = (MODEL_IMPORT / "StarRail" / "IconExtractor.cs").read_text(encoding="utf-8")
        self.assertIn("ExtractHsrIcons", icon_ext)
        self.assertIn("ExtractGenshinIcons", icon_ext)
        self.assertIn("ExtractPjskIcons", icon_ext)
        self.assertIn("custom_profile/character_icon", icon_ext)
        for cid in range(1, 27):
            self.assertIn(f"= {cid}", icon_ext, f"Missing PJSK portrait key for character {cid}")

        # Verify any runtime-cached portraits in shared LocalAppData LiveCache are valid PNGs.
        local_app_data = os.environ.get("LOCALAPPDATA")
        if local_app_data:
            shared_root = Path(local_app_data) / "gamersindo1223" / "LiveCache" / "models"
            for proj in ("Genshin", "StarRail", "WuWa", "ZZZ", "SilverPalace", "Sekai", "Uma"):
                pdir = shared_root / proj / "portraits"
                if pdir.is_dir():
                    pngs = list(pdir.glob("*.png"))
                    if pngs:
                        sample = pngs[0].read_bytes()[:8]
                        self.assertEqual(sample, b"\x89PNG\r\n\x1a\n", f"Invalid PNG header in {pngs[0]}")

    def test_stage_formation_persistence(self) -> None:
        vm_src = (APP_SCRIPTS / "ViewerModels.cs").read_text(encoding="utf-8")
        va_src = (APP_SCRIPTS / "ViewerApp.cs").read_text(encoding="utf-8")

        self.assertIn("PrefSavedFormation", vm_src)
        self.assertIn("void SaveStageFormation()", vm_src)
        self.assertIn("void PrepareRestoredStageFormation()", vm_src)
        self.assertIn("void ApplyRestoredUnitHeads()", vm_src)
        # Must skip restoring saved formation during CLI headless/shot/record runs.
        self.assertIn("if (HasCommandModelArgs()) return;", vm_src)
        self.assertIn("_shot", vm_src)
        self.assertIn("_recordPath", vm_src)

        self.assertIn("PrepareRestoredStageFormation();", va_src)
        self.assertIn("ApplyRestoredUnitHeads();", va_src)
        self.assertGreaterEqual(va_src.count("SaveStageFormation();"), 3)

    def test_rec_clip_and_rec_full_mv_controls(self) -> None:
        va_src = (APP_SCRIPTS / "ViewerApp.cs").read_text(encoding="utf-8")
        self.assertGreaterEqual(va_src.count("● Rec Clip (F9)"), 2, "Expected Rec Clip in header and inspector")
        self.assertGreaterEqual(va_src.count("● Rec Full MV"), 2, "Expected Rec Full MV in header and inspector")
        self.assertIn("void StartFullMvRecording()", va_src)
        self.assertIn("_live.Loop = false;", va_src)
        self.assertIn("_live.Speed = 1f;", va_src)
        self.assertIn("_live.Seek(0f);", va_src)
        self.assertIn("audioOffset = fullMv ? 0f", va_src)
        self.assertIn("if (_recordingFullMv)", va_src)
        self.assertIn("_live.Loop = _recSavedLoop;", va_src)

    def test_uma_scan_status_single_concise_message(self) -> None:
        vm_src = (APP_SCRIPTS / "ViewerModels.cs").read_text(encoding="utf-8")
        self.assertIn("Scanning umamusume db...", vm_src)
        self.assertNotIn("Scanning Uma Musume protected database in background", vm_src)

    def test_video_recording_async_realtime_and_explorer(self) -> None:
        vr_src = (APP_SCRIPTS / "VideoRecorder.cs").read_text(encoding="utf-8")
        va_src = (APP_SCRIPTS / "ViewerApp.cs").read_text(encoding="utf-8")

        # Non-blocking capture + background writer + fast encode preset + always vflip.
        self.assertIn("AsyncGPUReadback.Request", vr_src)
        self.assertIn("VideoRecorderWriter", vr_src)
        self.assertIn("-vf vflip -c:v libx264 -preset veryfast", vr_src)
        # Interactive recording must not force Time.captureFramerate (causes speedup/slowdown).
        self.assertIn("bool useFixedTimestep = false", vr_src)
        self.assertIn("if (_useFixedTimestep)\n                    Time.captureFramerate = _fps;", vr_src)
        self.assertIn("ComputeRealtimeRepeat(", vr_src)

        # Interactive StartRecording must use realtime mode, and StopRecording must reveal output in Explorer.
        self.assertIn("useFixedTimestep: false", va_src)
        self.assertIn("RevealInExplorer(path);", va_src)
        self.assertIn('FileName = "explorer.exe"', va_src)
        self.assertIn('/select,\\"{winPath}\\"', va_src)


if __name__ == "__main__":
    unittest.main()
