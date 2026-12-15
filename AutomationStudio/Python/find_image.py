"""Local vision adapter. Supports the original file protocol and a bounded JSON-lines worker."""
import ctypes
import json
import math
import os
import sys
import time
from collections import OrderedDict

os.environ.setdefault("OPENCV_IO_MAX_IMAGE_PIXELS", "48000000")

import cv2
import numpy as np
from PIL import ImageGrab

# Only templates are cached. Never cache captured desktops or changing source images.
_CACHE = OrderedDict()
_CACHE_LIMIT = 64 * 1024 * 1024
_MAX_PIXELS = 48_000_000
_SCALES = (1.0, 0.8, 1.25, 1.5, 0.75, 0.9, 1.1, 2.0)


def read_image(path: str, *, template=False):
    if not path:
        raise ValueError("请选择图片文件。")
    info = os.stat(path)
    if info.st_size == 0 or info.st_size > 128 * 1024 * 1024:
        raise ValueError("图片为空或文件过大。")
    key = (os.path.normcase(os.path.abspath(path)), info.st_mtime_ns, info.st_size)
    if template and key in _CACHE:
        _CACHE.move_to_end(key)
        return _CACHE[key]
    data = np.fromfile(path, dtype=np.uint8)
    image = cv2.imdecode(data, cv2.IMREAD_UNCHANGED if template else cv2.IMREAD_COLOR)
    if image is None or image.size == 0:
        raise ValueError(f"图片读取失败：{os.path.basename(path)}")
    if image.shape[0] * image.shape[1] > _MAX_PIXELS:
        raise ValueError("图片尺寸过大。")
    if image.dtype == np.uint16:
        image = (image >> 8).astype(np.uint8)
    if image.ndim == 2:
        image = cv2.cvtColor(image, cv2.COLOR_GRAY2BGR)
    if template and image.nbytes <= _CACHE_LIMIT:
        while _CACHE and (len(_CACHE) >= 32 or sum(a.nbytes for a in _CACHE.values()) + image.nbytes > _CACHE_LIMIT):
            _CACHE.popitem(last=False)
        _CACHE[key] = image
    return image


def desktop_origin():
    if sys.platform != "win32":
        return 0, 0
    user = ctypes.windll.user32
    return user.GetSystemMetrics(76), user.GetSystemMetrics(77)


def _set_physical_dpi():
    if sys.platform == "win32":
        # Only this child process. Per-monitor V2 aligns ImageGrab and GetSystemMetrics
        # with the WPF picker and SetCursorPos; the latter accepts negative coordinates.
        try:
            ctypes.windll.user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))
        except AttributeError:
            ctypes.windll.user32.SetProcessDPIAware()


def _empty(reason, score=0.0):
    return dict(found=False, centerX=0, centerY=0, score=float(score), reason=reason, matches=[])


def _scores(source, target, mask, method):
    if method == "structure":
        return cv2.matchTemplate(source, target, cv2.TM_CCOEFF_NORMED)
    # CCOEFF_NORMED returns 1 everywhere for a constant patch. For flat or
    # alpha-masked targets use absolute RGB error, including pure black.
    area = target.shape[0] * target.shape[1] if mask is None else int(cv2.countNonZero(mask))
    result = cv2.matchTemplate(source, target, cv2.TM_SQDIFF, mask=mask)
    np.maximum(result, 0, out=result)
    result /= (area * 3 * 255.0 * 255.0)
    np.sqrt(result, out=result)
    np.subtract(1.0, result, out=result)
    return result


def _overlaps(item, prev):
    w = min(item["x"] + item["width"], prev["x"] + prev["width"]) - max(item["x"], prev["x"])
    h = min(item["y"] + item["height"], prev["y"] + prev["height"]) - max(item["y"], prev["y"])
    return w > 0 and h > 0 and w * h > 0.45 * min(
        item["width"] * item["height"], prev["width"] * prev["height"])


def _exact_position(screen, target):
    """Cheap proof of a perfect hit for unchanged UI. A miss here is never
    interpreted as absence: textured/scaled images still use full matching."""
    sh, sw = screen.shape[:2]
    h, w = target.shape[:2]
    if h > sh or w > sw or sh * sw < 4096 or h < 3 or w < 3:
        return None
    # Prefer a contrasting anchor over the template background. Bound the
    # candidates before enumerating any coordinates (e.g. solid desktops).
    anchors = [(int(y), int(x)) for y in np.linspace(0, h - 1, 5) for x in np.linspace(0, w - 1, 5)]
    pixels = np.array([target[y, x] for y, x in anchors], dtype=np.int32)
    delta = pixels - pixels.mean(axis=0)
    first = int(np.argmax(np.sum(delta * delta, axis=1)))
    second = int(np.argmax(np.sum((pixels - pixels[first]) ** 2, axis=1)))
    candidates = None
    for index in (first, second, 12):
        ay, ax = anchors[index]
        sample = target[ay, ax]
        plane = screen[ay:ay+sh-h+1, ax:ax+sw-w+1]
        mask = cv2.inRange(plane, sample, sample)
        if candidates is None:
            candidates = mask
        else:
            cv2.bitwise_and(candidates, mask, dst=candidates)
        count = cv2.countNonZero(candidates)
        if count == 0:
            return None
        if count <= 24:
            # Raster order makes exact ties deterministic. Verify all channels
            # of the entire proposed rectangle; never accept an anchor alone.
            for x, y in cv2.findNonZero(candidates).reshape(-1, 2):
                x, y = int(x), int(y)
                if np.array_equal(screen[y:y+h, x:x+w], target):
                    return x, y
            return None
    return None


def find_template(screen, template, threshold, offset_x=0, offset_y=0, *,
                  algorithm="auto", multi_scale=False, max_matches=1):
    if screen is None or template is None or screen.size == 0 or template.size == 0:
        return _empty("empty_image")
    if algorithm not in ("auto", "structure", "color"):
        raise ValueError("未知匹配方式。")
    max_matches = min(20, max(1, int(max_matches)))
    h0, w0 = template.shape[:2]
    sh, sw = screen.shape[:2]
    mask = None
    if template.shape[2] == 4:
        alpha = template[:, :, 3]
        if np.any(alpha < 255):
            mask = np.uint8(alpha >= 128) * 255
            if not np.any(mask):
                raise ValueError("模板没有可识别的不透明像素。")
        template = np.ascontiguousarray(template[:, :, :3])
    low_information = cv2.meanStdDev(template, mask=mask)[1].max() < 3.0
    method = "color" if mask is not None or low_information or algorithm == "color" else "structure"
    if max_matches == 1 and mask is None and not low_information:
        position = _exact_position(screen, template)
        if position is not None:
            x, y = position[0] + offset_x, position[1] + offset_y
            hit = dict(x=x, y=y, width=w0, height=h0, centerX=x+w0//2, centerY=y+h0//2, scale=1.0, score=1.0)
            return dict(found=True, matches=[hit], **hit, method=method, flat=False, masked=False, exact=True)
    candidates = []
    best = 0.0
    tested = set()
    for scale in (_SCALES if multi_scale else (1.0,)):
        w, h = max(1, round(w0 * scale)), max(1, round(h0 * scale))
        # OpenCV may silently swap source and template if the latter is larger.
        if w > sw or h > sh or (w, h) in tested:
            continue
        tested.add((w, h))
        target = template
        active_mask = mask
        if scale != 1.0:
            target = cv2.resize(template, (w, h), interpolation=cv2.INTER_AREA if scale < 1 else cv2.INTER_LINEAR)
            if mask is not None:
                active_mask = cv2.resize(mask, (w, h), interpolation=cv2.INTER_NEAREST)
                if not cv2.countNonZero(active_mask):
                    continue
            if method == "structure" and cv2.meanStdDev(target)[1].max() < 3.0:
                continue
        scores = _scores(screen, target, active_mask, method)
        for _ in range(max_matches):
            _, score, _, (ix, iy) = cv2.minMaxLoc(scores)
            if not math.isfinite(score):
                break
            score = min(1.0, score)
            # FFT rounding in matchTemplate can report 0.99999976 for an
            # identical patch. Promote only after comparing the actual pixels.
            if score > 0.998:
                patch = screen[iy:iy+h, ix:ix+w]
                if method == "color":
                    # TM_SQDIFF rounds tiny differences to zero on large bright
                    # patches. Enforce an exact 100% threshold in both directions.
                    area = h * w if active_mask is None else cv2.countNonZero(active_mask)
                    score = 1.0 - cv2.norm(patch, target, cv2.NORM_L2, active_mask) / math.sqrt(area * 3 * 255 ** 2)
                elif score < 1.0 and cv2.norm(patch, target, cv2.NORM_INF, active_mask) == 0:
                    score = 1.0
            best = max(score, best)
            if score < threshold or score < 0:
                break
            x, y = ix + offset_x, iy + offset_y
            candidates.append(dict(x=x, y=y, width=w, height=h, centerX=x+w//2, centerY=y+h//2,
                                   scale=scale, score=score))
            if max_matches == 1:
                break
            scores[max(0, iy-h//2):iy+h//2+1, max(0, ix-w//2):ix+w//2+1] = -2
        if max_matches == 1 and best >= 0.99999 and candidates:
            break

    if not candidates:
        result = _empty("below_threshold" if tested else "template_larger_than_region", best)
    else:
        matches = []
        for item in sorted(candidates, key=lambda row: -row["score"]):
            if not any(_overlaps(item, other) for other in matches):
                matches.append(item)
            if len(matches) == max_matches:
                break
        result = dict(found=True, matches=matches, **matches[0])
    result.update(method=method, flat=bool(low_information), masked=mask is not None)
    return result


def process(request):
    template = read_image(request["template_path"], template=True)
    manual = request.get("source_mode", "").lower() == "manualimage"
    if manual:
        image = read_image(request.get("source_image_path", ""))
        origin_x, origin_y = 0, 0
        height, width = image.shape[:2]
    else:
        origin_x, origin_y = desktop_origin()
        picture = ImageGrab.grab(all_screens=True)
        width, height = picture.size
    left, top, right, bottom = 0, 0, width, height
    if request.get("use_region", False):
        x, y, w, h = (int(float(request.get("region_" + k, 0))) for k in ("x", "y", "width", "height"))
        if w <= 0 or h <= 0:
            raise ValueError("识别区域的宽高必须大于零。")
        # Convert physical virtual-screen coordinates to local raster coordinates once.
        left, top = max(0, x-origin_x), max(0, y-origin_y)
        right, bottom = min(width, x-origin_x+w), min(height, y-origin_y+h)
        if left >= right or top >= bottom:
            raise ValueError("识别区域完全位于图像或屏幕之外。")
    if manual:
        image = image[top:bottom, left:right]
    else:
        if (left, top, right, bottom) != (0, 0, width, height):
            picture = picture.crop((left, top, right, bottom))
        image = cv2.cvtColor(np.asarray(picture), cv2.COLOR_RGB2BGR)
    threshold = float(request.get("threshold_percent", 80))
    if not math.isfinite(threshold) or not 0 < threshold <= 100:
        raise ValueError("匹配阈值必须大于 0，且不超过 100%。")
    result = find_template(image, template, threshold / 100, origin_x + left, origin_y + top,
                           algorithm=request.get("algorithm", "auto"),
                           multi_scale=bool(request.get("multi_scale", False)),
                           max_matches=request.get("max_matches", 1))
    result.update(originX=origin_x, originY=origin_y, sourceWidth=width, sourceHeight=height)
    return result


def run_request(request):
    start = time.perf_counter()
    try:
        result = process(request)
    except Exception as error:
        result = dict(found=False, error=str(error)[:1024])
    result["elapsedMs"] = round((time.perf_counter() - start) * 1000, 3)
    return result


def main():
    _set_physical_dpi()
    cv2.setNumThreads(min(4, cv2.getNumberOfCPUs()))
    if len(sys.argv) == 2 and sys.argv[1] == "--worker":
        for line in sys.stdin.buffer:
            try:
                message = json.loads(line)
                response = run_request(message["request"])
                response["id"] = message["id"]
            except Exception as error:
                response = dict(found=False, error=str(error)[:1024])
            print(json.dumps(response, ensure_ascii=True, allow_nan=False), flush=True)
        return
    if len(sys.argv) == 2:
        with open(sys.argv[1], "r", encoding="utf-8-sig") as f:
            request = json.load(f)
    elif len(sys.argv) == 3:
        request = dict(template_path=sys.argv[1], threshold_percent=float(sys.argv[2]))
    else:
        print(json.dumps(dict(found=False, error="Expected a request file.")))
        sys.exit(1)
    response = run_request(request)
    print(json.dumps(response, ensure_ascii=True, allow_nan=False))
    if "error" in response:
        sys.exit(1)


if __name__ == "__main__":
    main()
