"""Local vision adapter. Supports the original file protocol and a bounded JSON-lines worker."""
import ctypes
import hashlib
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


def read_image(path: str, *, template=False, source_info=None):
    if not path:
        raise ValueError("请选择图片文件。")
    with open(path, "rb") as file:
        size = os.fstat(file.fileno()).st_size
        if not 0 < size <= 128 * 1024 * 1024:
            raise ValueError("图片为空或文件过大。")
        data = np.fromfile(file, dtype=np.uint8, count=size)
        if data.size != size:
            raise ValueError("读取时图片已发生变化。")
    # An asset can be replaced preserving its path, length and timestamp.
    # Identify the precise bytes we will decode, not the file metadata.
    key = hashlib.sha256(data).digest() if template else None
    if source_info is not None:
        source_info["sourceHash"] = hashlib.sha256(data).hexdigest()
    if template and key in _CACHE:
        _CACHE.move_to_end(key)
        return _CACHE[key]
    # Template decoding and WPF use stored pixel coordinates. Applying EXIF
    # orientation only to the source would rotate or mirror the search area.
    flags = cv2.IMREAD_UNCHANGED if template else cv2.IMREAD_COLOR | cv2.IMREAD_IGNORE_ORIENTATION
    image = cv2.imdecode(data, flags)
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


def _overlap_limit(w, h, other_w, other_h):
    return min(w*h, other_w*other_h) * 45 // 100


def _overlaps(item, prev):
    w = min(item["x"] + item["width"], prev["x"] + prev["width"]) - max(item["x"], prev["x"])
    h = min(item["y"] + item["height"], prev["y"] + prev["height"]) - max(item["y"], prev["y"])
    return w > 0 and h > 0 and w * h > _overlap_limit(
        item["width"], item["height"], prev["width"], prev["height"])


def _suppress(grid, w, h, x, y, pw, ph, value):
    """Mask all duplicate origins before they consume a result slot.
    For a fixed row, overlap > 45% is a single interval in x. No full
    frame mask or repeated peak search is needed, even on a plateau."""
    if w == pw and h == ph:
        # Preserve the same-scale centre suppression used for nearby peaks.
        grid[max(0, y-h//2):y+h//2+1, max(0, x-w//2):x+w//2+1] = value
    limit = _overlap_limit(w, h, pw, ph)
    min_height = limit // min(w, pw) + 1
    if min_height > min(h, ph):
        return
    for row in range(max(0, y+min_height-h), min(grid.shape[0], y+ph-min_height+1)):
        overlap = min(row+h, y+ph) - max(row, y)
        min_width = limit // overlap + 1
        grid[row, max(0, x+min_width-w):x+pw-min_width+1] = value


def _exact_positions(screen, target, mask, limit, *, excluded=()):
    """Find pixel-identical windows without relying on rounded OpenCV scores."""
    sh, sw = screen.shape[:2]
    h, w = target.shape[:2]
    if h > sh or w > sw:
        return []

    # Contrasting anchors eliminate most windows in one or two byte maps.
    # Transparent anchors are not evidence. Even a one-pixel mask is valid.
    anchors = [(int(y), int(x)) for y in np.linspace(0, h - 1, 5)
               for x in np.linspace(0, w - 1, 5) if mask is None or mask[int(y), int(x)]]
    if not anchors:
        x, y = cv2.minMaxLoc(mask)[3]
        anchors = [(y, x)]
    pixels = np.array([target[y, x] for y, x in anchors], dtype=np.int32)
    delta = pixels - pixels.mean(axis=0)
    first = int(np.argmax(np.sum(delta * delta, axis=1)))
    second = int(np.argmax(np.sum((pixels - pixels[first]) ** 2, axis=1)))

    def at(ay, ax, top=0, rows=sh-h+1):
        sample = target[ay, ax]
        plane = screen[ay+top:ay+top+rows, ax:ax+sw-w+1]
        return cv2.inRange(plane, sample, sample)

    candidates = None
    for index in dict.fromkeys([first, second, len(anchors)//2]):
        matches = at(*anchors[index])
        if candidates is None:
            candidates = matches
        else:
            cv2.bitwise_and(candidates, matches, dst=candidates)
        count = cv2.countNonZero(candidates)
        if count == 0:
            return []
        if count <= 24:
            positions = []
            for prior in excluded:
                _suppress(candidates, w, h, *prior, 0)
            if excluded and not cv2.countNonZero(candidates):
                return []
            for x, y in cv2.findNonZero(candidates).reshape(-1, 2):
                x, y = int(x), int(y)
                if not candidates[y, x]:
                    continue
                if cv2.norm(screen[y:y+h, x:x+w], target, cv2.NORM_INF, mask) == 0:
                    positions.append((x, y))
                    if len(positions) == limit:
                        break
                    _suppress(candidates, w, h, x, y, w, h, 0)
            return positions
    del matches

    # For a solid template, a zero count of unequal pixels proves equality.
    # Saturating the sum to a byte is sufficient: only zero matters.
    if mask is None and cv2.countNonZero(cv2.inRange(target, target[0, 0], target[0, 0])) == h * w:
        del candidates
        unequal = cv2.inRange(screen, target[0, 0], target[0, 0]) == 0
        totals = cv2.boxFilter(unequal.view(np.uint8), -1, (w, h), anchor=(0, 0), normalize=False)
        candidates = cv2.inRange(totals[:sh-h+1, :sw-w+1], 0, 0)
        del unequal, totals

    positions = []
    for prior in excluded:
        _suppress(candidates, w, h, *prior, 0)
    # A dense texture may require many refinements. Scan forward in raster
    # order and constrain a strip, not the entire desktop on every mismatch.
    y = 0
    while y < candidates.shape[0] and len(positions) < limit:
        strip = candidates[y:y+16]
        _, valid, _, (x, dy) = cv2.minMaxLoc(strip)
        if not valid:
            y += strip.shape[0]
            continue
        y += dy
        patch = screen[y:y+h, x:x+w]
        if cv2.norm(patch, target, cv2.NORM_INF, mask) != 0:
            # The same failed template anchor eliminates distant origins.
            # Conversely this screen pixel can disprove an entire block of
            # nearby origins (e.g. a single dark dot in an otherwise flat UI).
            different = cv2.bitwise_not(cv2.inRange(cv2.absdiff(patch, target), (0, 0, 0), (0, 0, 0)))
            ax, ay = cv2.minMaxLoc(different, mask=mask)[3]
            cv2.bitwise_and(strip, at(ay, ax, y-dy, strip.shape[0]), dst=strip)
            sx, sy = x + ax, y + ay
            x0, y0 = max(0, sx-w+1), max(0, sy-h+1)
            x1, y1 = min(sx+1, sw-w+1), min(sy+1, sh-h+1)
            local = np.s_[sy-y1+1:sy-y0+1, sx-x1+1:sx-x0+1]
            compatible = cv2.inRange(target[local], screen[sy, sx], screen[sy, sx])
            if mask is not None:
                cv2.bitwise_or(compatible, cv2.bitwise_not(mask[local]), dst=compatible)
            candidates[y0:y1, x0:x1] &= compatible[::-1, ::-1]
            continue
        positions.append((x, y))
        if len(positions) < limit:
            _suppress(candidates, w, h, x, y, w, h, 0)
    return positions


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

    def variants(only=None):
        tested = set()
        for scale in (_SCALES if multi_scale else (1.0,)):
            if only is not None and scale != only:
                continue
            w, h = max(1, round(w0 * scale)), max(1, round(h0 * scale))
            # OpenCV may silently swap source and template if the latter is larger.
            if w > sw or h > sh or (w, h) in tested:
                continue
            tested.add((w, h))
            target, active_mask = template, mask
            if scale != 1.0:
                target = cv2.resize(template, (w, h), interpolation=cv2.INTER_AREA if scale < 1 else cv2.INTER_LINEAR)
                if mask is not None:
                    active_mask = cv2.resize(mask, (w, h), interpolation=cv2.INTER_NEAREST)
                    if not cv2.countNonZero(active_mask):
                        continue
                if method == "structure" and cv2.meanStdDev(target)[1].max() < 3.0:
                    continue
            yield scale, w, h, target, active_mask

    # A rounded best score may hide an exact window behind a near miss.
    # For 100%, look for pixel matches at every valid scale before scoring
    # a miss. Generate one size at a time instead of retaining scaled images.
    # Perfect hits also outrank every fuzzy peak. Seed multi-hit NMS with
    # those winners, so a repeated desktop pattern need not be rescored.
    exact = []
    for scale, w, h, target, active_mask in variants():
        prior = [(hit["x"]-offset_x, hit["y"]-offset_y, hit["width"], hit["height"]) for hit in exact]
        for ix, iy in _exact_positions(screen, target, active_mask, max_matches - len(exact), excluded=prior):
            x, y = ix + offset_x, iy + offset_y
            exact.append(dict(x=x, y=y, width=w, height=h, centerX=x+w//2, centerY=y+h//2, scale=scale, score=1.0))
        if len(exact) == max_matches:
            break
    if exact and (threshold == 1 or len(exact) == max_matches):
        return dict(found=True, matches=exact, **exact[0], method=method, flat=bool(low_information),
                    masked=mask is not None, exact=True)

    # Merge per-scale peaks in score order. A peak hidden by a stronger
    # winner at another scale is not a result. Refill only that scale,
    # excluding confirmed winners, rather than holding eight score maps.
    best = 0.0
    matches = exact
    sparse = {}

    def peaks(variant):
        nonlocal best
        scale, w, h, target, active_mask = variant
        if scale in sparse:
            shape, indices, values = sparse[scale]
            scores = np.full(shape, -2, dtype=np.float32)
            scores.ravel()[indices] = values
        else:
            scores = _scores(screen, target, active_mask, method)
            if multi_scale and max_matches > 1:
                # Cache only plausible peaks for refills, never eight dense
                # maps. 8 scales × 65536 × (index + score) <= 6 MiB on x64.
                # Include the entire band subject to near-perfect rescoring.
                likely = scores >= min(threshold, 0.998)
                if 0 < np.count_nonzero(likely) <= 65536:
                    indices = np.flatnonzero(likely)
                    sparse[scale] = scores.shape, indices, scores.ravel()[indices]
                del likely
        for prev in matches:
            _suppress(scores, w, h, prev["x"]-offset_x, prev["y"]-offset_y,
                      prev["width"], prev["height"], -2)
        batch = []
        slots = max_matches - len(matches)
        for rank in range(slots):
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
                elif cv2.norm(patch, target, cv2.NORM_INF, active_mask) == 0:
                    score = 1.0
                else:
                    score = min(score, math.nextafter(1.0, 0.0))
            best = max(score, best)
            if score < threshold or score < 0:
                break
            x, y = ix + offset_x, iy + offset_y
            hit = dict(x=x, y=y, width=w, height=h, centerX=x+w//2, centerY=y+h//2, scale=scale, score=score)
            batch.append(hit)
            if rank + 1 < slots:
                _suppress(scores, w, h, ix, iy, w, h, -2)
        return batch

    batches = {}
    for variant in variants():
        batch = peaks(variant)
        batches[variant[0]] = batch

    while len(matches) < max_matches:
        winner = max((batch[0] for batch in batches.values() if batch),
                     key=lambda hit: hit["score"], default=None)
        if winner is None:
            break
        scale = winner["scale"]
        if any(_overlaps(winner, prev) for prev in matches):
            batches[scale] = peaks(next(variants(scale)))
        else:
            matches.append(winner)
            batches[scale].pop(0)

    if not matches:
        result = _empty("below_threshold" if batches else "template_larger_than_region", best)
    else:
        matches.sort(key=lambda row: -row["score"])
        result = dict(found=True, matches=matches, **matches[0])
        if result["score"] == 1.0:
            result["exact"] = True
    result.update(method=method, flat=bool(low_information), masked=mask is not None)
    return result


def process(request):
    # The legacy two-argument protocol omits source_mode. Never default an
    # unknown explicit mode to screen capture.
    mode = str(request.get("source_mode", "")).strip().lower()
    if mode not in ("", "realtimescreenshot", "1", "manualimage", "0"):
        raise ValueError("查找源无效，请重新选择本地图片或实时截屏。")
    template = read_image(request["template_path"], template=True)
    manual = mode in ("manualimage", "0")
    source_info = {}
    if manual:
        image = read_image(request.get("source_image_path", ""),
                           source_info=source_info if request.get("preview") else None)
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
    result.update(originX=origin_x, originY=origin_y, sourceWidth=width, sourceHeight=height, **source_info)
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
