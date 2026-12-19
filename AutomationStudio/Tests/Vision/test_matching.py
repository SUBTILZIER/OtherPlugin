"""Synthetic-only regression suite. Run with the bundled Python; never capture a real screen."""
import hashlib
import importlib.util
import os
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

    def test_structure_perfect_threshold_is_not_a_rounded_correlation(self):
        target = np.random.default_rng(82).integers(0, 250, (250, 300, 3), dtype=np.uint8)
        near = target.copy()
        near[17, 41, 0] += np.uint8(1)
        for source in (near, target + np.uint8(3)):
            for method in ("auto", "structure"):
                strict = vision.find_template(source, target, 1.0, algorithm=method)
                self.assertFalse(strict["found"])
                self.assertLess(strict["score"], 1.0)
                fuzzy = vision.find_template(source, target, .99, algorithm=method)
                self.assertTrue(fuzzy["found"])
                self.assertLess(fuzzy["score"], 1.0)

    def test_real_perfect_hit_must_not_hide_behind_a_rounded_tie(self):
        target = np.full((160, 160, 3), 255, np.uint8)
        image = np.zeros((160, 800, 3), np.uint8)
        for x in (0, 320, 640):
            image[:, x:x+160] = target
        image[80, 80, 0] -= np.uint8(1)
        for method in ("color", "auto"):
            for limit in (1, 5):
                result = vision.find_template(image, target, 1.0, max_matches=limit, algorithm=method)
                self.assertTrue(result["found"])
                self.assertEqual([h["x"] for h in result["matches"]], [320, 640][:limit])
            # The first match and its score must not depend on the array limit.
            single = vision.find_template(image, target, .99, algorithm=method)
            many = vision.find_template(image, target, .99, max_matches=5, algorithm=method)
            self.assertEqual(single["matches"], many["matches"][:1])
            self.assertEqual((single["x"], single["score"]), (320, 1.0))

    def test_perfect_scaled_and_masked_matches(self):
        target = cv2.cvtColor(self.target, cv2.COLOR_BGR2BGRA)
        target[:12, :, 3] = 0
        scaled = cv2.resize(self.target, (105, 60))
        scaled[:18] = 125  # transparent; these colors do not participate
        scene = np.zeros_like(self.scene)
        scene[:60, 170:275] = scaled
        result = vision.find_template(scene, target, 1, multi_scale=True)
        self.assertEqual((result["x"], result["y"], result["scale"]), (170, 0, 1.5))
        scene[42, 185, 2] ^= np.uint8(1)
        self.assertFalse(vision.find_template(scene, target, 1, multi_scale=True)["found"])

    def test_dense_mask_skips_only_transparent_pixels(self):
        target = np.full((32, 32, 4), 255, np.uint8)
        target[0, 0, 3] = 0
        scene = np.full((160, 230, 3), 255, np.uint8)
        scene[10::30, 10::30] = 0
        self.assertFalse(vision.find_template(scene, target, 1)["found"])
        scene[-32:, -32:] = 255
        scene[-32, -32] = 0
        result = vision.find_template(scene, target, 1, -320, -210)
        self.assertTrue(result["found"])
        self.assertEqual((result["x"], result["y"]), (-122, -82))

    def test_replacing_same_size_same_time_template_changes_result(self):
        path = Path(self.folder.name, "同名模板.bmp")
        replacement = self.target[::-1].copy()
        scene = self.scene.copy()
        scene[100:140, 320:390] = replacement
        payload = dict(template_path=str(path), source_mode="ManualImage", threshold_percent=100,
                       source_image_path=self.save("源图", scene))
        cv2.imencode(".bmp", self.target)[1].tofile(path)
        before = path.stat()
        self.assertEqual(vision.process(payload)["x"], 20)
        cv2.imencode(".bmp", replacement)[1].tofile(path)
        os.utime(path, ns=(before.st_atime_ns, before.st_mtime_ns))
        self.assertEqual(path.stat().st_size, before.st_size)
        self.assertEqual(path.stat().st_mtime_ns, before.st_mtime_ns)
        self.assertEqual(vision.process(payload)["x"], 320)

    def test_manual_preview_identifies_its_actual_source_only_when_requested(self):
        path = Path(self.save("手动源", self.scene))
        payload = dict(template_path=self.save("图标", self.target), source_mode="ManualImage",
                       source_image_path=str(path))
        self.assertNotIn("sourceHash", vision.process(payload))
        first = vision.process({**payload, "preview": True})
        self.assertEqual(first["sourceHash"], hashlib.sha256(path.read_bytes()).hexdigest())
        self.save("手动源", np.zeros_like(self.scene))
        second = vision.process({**payload, "preview": True})
        self.assertNotEqual(first["sourceHash"], second["sourceHash"])
        self.assertFalse(second["found"])

    def test_manual_jpeg_uses_the_same_pixel_frame_as_the_template(self):
        path = Path(self.folder.name, "带方向的图片.jpg")
        image = Image.fromarray(self.target)
        for direction in range(1, 9):
            exif = image.getexif()
            exif[274] = direction
            image.save(path, exif=exif)
            found = vision.process(dict(source_mode="ManualImage", template_path=str(path),
                                        source_image_path=str(path), threshold_percent=100))
            self.assertTrue(found["found"], direction)
            self.assertEqual((found["sourceWidth"], found["sourceHeight"]), image.size)
            self.assertEqual((found["x"], found["y"]), (0, 0))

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

    def test_duplicate_peaks_do_not_consume_the_second_slot(self):
        target = np.full((60, 100, 3), 255, np.uint8)
        masked = cv2.cvtColor(target, cv2.COLOR_BGR2BGRA)
        masked[21:32, 30:42, 3] = 0
        for brightness, threshold in ((255, 1.0), (255, .99), (254, .99)):
            scene = np.zeros((110, 500, 3), np.uint8)
            scene[20:80, 10:162] = brightness
            scene[20:80, 345:445] = brightness
            for template in (target, masked):
                default = vision.find_template(scene, template, threshold)
                self.assertEqual(len(default["matches"]), 1)
                for limit in (2, 5, 20):
                    found = vision.find_template(scene, template, threshold, max_matches=limit)
                    hits = found["matches"]
                    self.assertEqual(len(hits), 2, found)
                    self.assertTrue(any(hit["x"] == 345 for hit in hits))
                    self.assertTrue(any(10 <= hit["x"] <= 62 for hit in hits))

    def test_multiscale_duplicate_does_not_hide_a_distinct_scaled_hit(self):
        scene = np.zeros((109, 500, 3), np.uint8)
        scene[5:65, 10:135] = 255
        scene[14:62, 345:425] = 255
        target = np.full((60, 100, 3), 255, np.uint8)
        for threshold in (1.0, .99):
            found = vision.find_template(scene, target, threshold, -500, -100, multi_scale=True, max_matches=2)
            self.assertEqual([(h["x"], h["scale"]) for h in found["matches"]], [(-490, 1.0), (-155, 0.8)])

    def test_masked_fuzzy_ranking_does_not_depend_on_number_requested(self):
        target = np.full((13, 21, 4), 245, np.uint8)
        target[:2, :, 3] = 0
        scene = np.zeros((48, 128, 3), np.uint8)
        for x, y, w, h, value in ((89, 13, 31, 12, 249), (10, 9, 31, 9, 235),
                                  (17, 35, 23, 23, 231), (97, 1, 17, 13, 238)):
            scene[y:y+h, x:x+w] = value

        def hits(limit):
            return vision.find_template(scene, target, .85, multi_scale=True, max_matches=limit)["matches"]

        many = hits(6)
        self.assertGreater(len(many), 2)
        self.assertEqual(many, sorted(many, key=lambda hit: -hit["score"]))
        self.assertEqual(hits(2), many[:2])
        self.assertEqual(hits(1), many[:1])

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

    def test_invalid_source_cannot_opt_into_desktop_capture(self):
        payload = dict(template_path=self.save("图标", self.target), source_image_path=self.save("原图", self.scene))
        with patch.object(vision.ImageGrab, "grab", side_effect=AssertionError("unexpected capture")) as grab:
            for raw in ("ManualIm", "2", "-1", "ManualImage,RealtimeScreenshot"):
                with self.assertRaisesRegex(ValueError, "查找源无效"):
                    vision.process({**payload, "source_mode": raw})
            self.assertTrue(vision.process({**payload, "source_mode": "0"})["found"])
            grab.assert_not_called()


if __name__ == "__main__":
    unittest.main(verbosity=2)
