"""Synthetic-only regression suite. Run with the bundled Python; never capture a real screen."""
import importlib.util
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

import cv2
import numpy as np
from PIL import Image

spec = importlib.util.spec_from_file_location("vision", Path(__file__).resolve().parents[2] / "Python/find_image.py")
vision = importlib.util.module_from_spec(spec)
spec.loader.exec_module(vision)


class MatcherTests(unittest.TestCase):
    def setUp(self):
        self.folder = tempfile.TemporaryDirectory()
        self.addCleanup(self.folder.cleanup)
        rng = np.random.default_rng(410)
        self.scene = rng.integers(0, 160, (180, 530, 3), dtype=np.uint8)
        self.target = rng.integers(0, 255, (40, 70, 3), dtype=np.uint8)
        self.blue = np.full((24, 42, 3), [255, 163, 79], np.uint8)
        self.scene[40:80, 20:90] = self.target

    def save(self, name, data):
        file = Path(self.folder.name, name + ".png")
        cv2.imencode(".png", data)[1].tofile(file)
        return str(file)

    def test_absent_solid_not_perfect(self):
        for target in (self.blue, np.zeros_like(self.blue), np.full_like(self.blue, 255)):
            for mode in ("auto", "structure", "color"):
                r = vision.find_template(self.scene, target, .99, algorithm=mode)
                self.assertTrue(r["flat"])
                self.assertEqual(r["method"], "color")
                self.assertFalse(r["found"])
                self.assertLess(r["score"], .99)

    def test_perfect_threshold_matches_exact_pixels(self):
        for t in (self.target, self.blue, np.zeros_like(self.blue), np.full_like(self.blue, 255)):
            image = self.scene.copy()
            image[40:80, 20:90] = 117
            h, w = t.shape[:2]
            image[27:27+h, 304:304+w] = t
            for method in ("auto", "color"):
                r = vision.find_template(image, t, 1, algorithm=method)
                self.assertTrue(r["found"], r)
                self.assertEqual((r["x"], r["y"]), (304, 27))

    def test_bright_one_pixel_change_is_not_perfect_color_match(self):
        solid = np.full((110, 240, 3), 255, np.uint8)
        scene = solid.copy()
        scene[54, 200, 1] -= 1
        result = vision.find_template(scene, solid, 1.0, algorithm="color")
        self.assertFalse(result["found"])
        self.assertLess(result["score"], 1.0)

    def test_full_resolution_exact_fast_path_and_fallback(self):
        scene = np.zeros((720, 1280, 3), dtype=np.uint8)
        scene[-40:, -70:] = self.target
        result = vision.find_template(scene, self.target, .98, -1280, -720)
        self.assertTrue(result.get("exact"))
        self.assertEqual((result["x"], result["y"]), (-70, -40))
        scene[-34:-30, -46:-40] = 0
        changed = vision.find_template(scene, self.target, .95)
        self.assertTrue(changed["found"])
        self.assertLess(changed["score"], 1.0)
        self.assertNotIn("exact", changed)
        self.assertFalse(vision.find_template(np.zeros_like(scene), self.target, .8)["found"])

    def test_too_wide_or_tall(self):
        for scene in (self.scene[:16, :24], self.scene[:16], self.scene[:, :24]):
            result = vision.find_template(scene, self.target, .8)
            self.assertFalse(result["found"])
            self.assertEqual(result["reason"], "template_larger_than_region")

    def test_many_matches_nms_and_limit(self):
        scene = self.scene.copy()
        scene[100:140, 150:220] = self.target
        scene[50:90, 380:450] = self.target
        r = vision.find_template(scene, self.target, .99, max_matches=15, multi_scale=True)
        self.assertEqual({(h["x"], h["y"]) for h in r["matches"]}, {(20, 40), (150, 100), (380, 50)})
        self.assertEqual(len(r["matches"]), 3)
        self.assertEqual(len(vision.find_template(scene, self.target, .99, max_matches=2)["matches"]), 2)

    def test_scaled_match(self):
        scene = np.zeros_like(self.scene)
        scene[0:60, 270:375] = cv2.resize(self.target, (105, 60))
        self.assertFalse(vision.find_template(scene, self.target, .96)["found"])
        result = vision.find_template(scene, self.target, .96, multi_scale=True)
        self.assertEqual((result["x"], result["y"], result["scale"]), (270, 0, 1.5))

    def test_alpha(self):
        target = cv2.cvtColor(self.target, cv2.COLOR_BGR2BGRA)
        target[:20, :] = 0
        result = vision.find_template(self.scene, target, .995)
        self.assertEqual((result["x"], result["y"]), (20, 40))
        self.assertTrue(result["masked"])
        with self.assertRaises(ValueError):
            vision.find_template(self.scene, np.zeros_like(target), .99)

    def test_crop_to_virtual_negative_origin(self):
        screen = Image.fromarray(cv2.cvtColor(self.scene, cv2.COLOR_BGR2RGB))
        with patch.object(vision, "desktop_origin", return_value=(-1920, -250)), \
                patch.object(vision.ImageGrab, "grab", return_value=screen):
            payload = {"template_path": self.save("模板", self.target)}
            for region in ({}, dict(use_region=True, region_x=-1910, region_y=-216, region_width=84, region_height=66),
                           dict(use_region=True, region_x=-2110, region_y=-350, region_width=300, region_height=210)):
                r = vision.process({**payload, **region})
                self.assertEqual((r["centerX"], r["centerY"]), (-1865, -190))
            bad = dict(use_region=True, region_x=10, region_y=12, region_width=12, region_height=12)
            self.assertIn("error", vision.run_request({**payload, **bad}))

    def test_manual_never_captures_desktop_and_reloads_source(self):
        with patch.object(vision.ImageGrab, "grab", side_effect=AssertionError("unexpected capture")):
            payload = dict(template_path=self.save("图标", self.target), source_image_path=self.save("原图", self.scene),
                           source_mode="ManualImage", use_region=True, region_x=20, region_y=34,
                           region_width=124, region_height=69)
            r = vision.process(payload)
            self.assertEqual((r["centerX"], r["centerY"]), (55, 60))
            self.save("原图", np.zeros_like(self.scene))
            self.assertFalse(vision.process(payload)["found"])
            for bad in ({"region_width": 0}, {"threshold_percent": 0}, {"threshold_percent": 101},
                        {"region_height": -10}, {"algorithm": "invalid"}):
                self.assertIn("error", vision.run_request({**payload, **bad}))


if __name__ == "__main__":
    unittest.main(verbosity=2)
