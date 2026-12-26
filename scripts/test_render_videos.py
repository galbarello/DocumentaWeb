import importlib.util
import pathlib
import subprocess
import sys
import unittest

SCRIPTS_DIR = pathlib.Path(__file__).resolve().parent
SPEC = importlib.util.spec_from_file_location("render_marketing_videos", SCRIPTS_DIR / "render-marketing-videos.py")
MOD = importlib.util.module_from_spec(SPEC)
assert SPEC and SPEC.loader
SPEC.loader.exec_module(MOD)


class RenderVideosTests(unittest.TestCase):
    def test_parse_scene_duration(self):
        self.assertEqual(MOD.parse_scene_duration("0:00-0:15"), 15.0)
        self.assertEqual(MOD.parse_scene_duration("0:55-1:15"), 20.0)
        self.assertEqual(MOD.parse_scene_duration("invalid"), 10.0)

    def test_build_scene_ffmpeg_cmd_escapes_text(self):
        cmd = MOD.build_scene_ffmpeg_cmd(
            pathlib.Path("shot.png"),
            12.0,
            "100% Offline: ES256 'QR'",
            pathlib.Path("seg.mp4"),
        )
        self.assertEqual(cmd[0], "ffmpeg")
        self.assertIn("100\\% Offline\\: ES256 \\'QR\\'", " ".join(cmd))

    def test_dry_run_render_and_publish(self):
        r1 = subprocess.run(
            [sys.executable, str(SCRIPTS_DIR / "render-marketing-videos.py"), "--video", "VID-01", "--tts-mode", "silent", "--dry-run"],
            capture_output=True, text=True, check=True,
        )
        self.assertIn("[DRY-RUN] VID-01", r1.stdout)

        r2 = subprocess.run(
            [sys.executable, str(SCRIPTS_DIR / "publish-marketing-videos.py"), "--video", "VID-01", "--dry-run"],
            capture_output=True, text=True, check=True,
        )
        self.assertIn("DRY_RUN_FILE_ID", r2.stdout)


if __name__ == "__main__":
    unittest.main()
