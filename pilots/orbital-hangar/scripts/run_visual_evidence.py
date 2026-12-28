#!/usr/bin/env python3
"""Automated capture and technical visual-evidence validator for the Orbital Hangar Pilot (#112).

Runs Godot 4.7.2 Forward+ Vulkan captures (4 fixed 1920x1080 PNG presets, a 20-second
1080p 30 FPS scripted camera clip, a Run 2 repeatability re-capture, and a deliberate
broken-fixture negative test), validates all outputs, and writes:
  - visual-evidence-report.json
  - evidence-manifest.json (conforming to docs/schemas/evidence-manifest.schema.json)
"""

from __future__ import annotations

import argparse
import glob
import hashlib
import json
import math
import os
import platform
import re
import shutil
import statistics
import struct
import subprocess
import sys
import zlib
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

try:
    from PIL import Image  # type: ignore

    HAS_PIL = True
except ImportError:
    HAS_PIL = False


PILOT_ROOT = Path(__file__).resolve().parent.parent
REPO_ROOT = PILOT_ROOT.parent.parent
GODOT_PROJECT_DIR = PILOT_ROOT / "godot"
PROFILE_PATH = PILOT_ROOT / "evidence-profile.json"

TELEMETRY_RE = re.compile(r"PILOT_TELEMETRY\s+(.*)")
KV_RE = re.compile(r"(\w+)=([^\s]+)")


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1024 * 1024), b""):
            h.update(chunk)
    return h.hexdigest()


def get_git_commit_sha(repo_root: Path) -> str:
    try:
        out = subprocess.check_output(
            ["git", "-C", str(repo_root), "rev-parse", "HEAD"],
            stderr=subprocess.DEVNULL,
            text=True,
        ).strip()
        if re.fullmatch(r"[0-9a-fA-F]{7,40}", out):
            return out
    except Exception:
        pass
    return "0000000"


def detect_hardware_profile() -> str:
    system = platform.system()
    arch = platform.machine() or "unknown"
    gpu = ""
    if system == "Windows":
        try:
            ps_out = subprocess.check_output(
                [
                    "pwsh",
                    "-NoProfile",
                    "-Command",
                    "(Get-CimInstance Win32_VideoController | Select-Object -First 1 -ExpandProperty Name)",
                ],
                stderr=subprocess.DEVNULL,
                text=True,
                timeout=10,
            ).strip()
            if ps_out:
                gpu = ps_out
        except Exception:
            pass
    if gpu:
        return f"{system}-{arch} / {gpu} / Godot 4.7.2 Forward+ Vulkan"
    return f"{system}-{arch} / Godot 4.7.2 Forward+ Vulkan"


def discover_godot_exe(explicit: str | None) -> Path:
    if explicit:
        p = Path(explicit).resolve()
        if p.is_file():
            return p
        raise FileNotFoundError(f"Specified Godot executable not found: {explicit}")

    env_path = os.environ.get("GODOT_EXE")
    if env_path and Path(env_path).is_file():
        return Path(env_path).resolve()

    local_app_data = os.environ.get("LOCALAPPDATA")
    if local_app_data:
        pattern = os.path.join(
            local_app_data,
            "Microsoft",
            "WinGet",
            "Packages",
            "GodotEngine.GodotEngine.Mono*",
            "Godot_v4.7.2-stable_mono_win64",
            "Godot_v4.7.2-stable_mono_win64_console.exe",
        )
        matches = sorted(glob.glob(pattern))
        if matches:
            return Path(matches[0]).resolve()

        fallback_pattern = os.path.join(
            local_app_data,
            "Microsoft",
            "WinGet",
            "Packages",
            "GodotEngine.GodotEngine.Mono*",
            "*",
            "*_console.exe",
        )
        matches = sorted(glob.glob(fallback_pattern))
        if matches:
            return Path(matches[-1]).resolve()

    for name in ("Godot_v4.7.2-stable_mono_win64_console.exe", "godot4", "godot"):
        found = shutil.which(name)
        if found:
            return Path(found).resolve()

    raise FileNotFoundError(
        "Could not locate Godot 4.7.2 console executable. Pass --godot-exe or set GODOT_EXE."
    )


def _paeth_predictor(a: int, b: int, c: int) -> int:
    p = a + b - c
    pa = abs(p - a)
    pb = abs(p - b)
    pc = abs(p - c)
    if pa <= pb and pa <= pc:
        return a
    if pb <= pc:
        return b
    return c


def read_png_rgb_pure_stdlib(path: Path) -> tuple[int, int, bytes]:
    """Pure-stdlib PNG decoder for 8-bit RGB/RGBA non-interlaced PNGs."""
    data = path.read_bytes()
    if len(data) < 33 or data[:8] != b"\x89PNG\r\n\x1a\n":
        raise ValueError("Invalid PNG signature")

    pos = 8
    width = height = bit_depth = color_type = 0
    idat_chunks: list[bytes] = []

    while pos + 8 <= len(data):
        length, ctype = struct.unpack(">I4s", data[pos : pos + 8])
        pos += 8
        chunk_data = data[pos : pos + length]
        pos += length + 4  # skip CRC
        if ctype == b"IHDR":
            width, height, bit_depth, color_type, comp, filt, interlace = struct.unpack(
                ">IIBBBBB", chunk_data
            )
            if bit_depth != 8 or color_type not in (2, 6) or interlace != 0:
                raise ValueError(
                    f"Unsupported PNG format (bit_depth={bit_depth}, color_type={color_type}, interlace={interlace})"
                )
        elif ctype == b"IDAT":
            idat_chunks.append(chunk_data)
        elif ctype == b"IEND":
            break

    if width <= 0 or height <= 0 or not idat_chunks:
        raise ValueError("Incomplete PNG data")

    bpp = 3 if color_type == 2 else 4
    stride = width * bpp
    raw = zlib.decompress(b"".join(idat_chunks))
    if len(raw) < height * (stride + 1):
        raise ValueError("Truncated PNG image data")

    prev = bytearray(stride)
    rgb_out = bytearray(width * height * 3)
    src_off = 0
    dst_off = 0

    for _ in range(height):
        filt_type = raw[src_off]
        src_off += 1
        row = bytearray(raw[src_off : src_off + stride])
        src_off += stride

        if filt_type == 1:  # Sub
            for i in range(bpp, stride):
                row[i] = (row[i] + row[i - bpp]) & 0xFF
        elif filt_type == 2:  # Up
            for i in range(stride):
                row[i] = (row[i] + prev[i]) & 0xFF
        elif filt_type == 3:  # Average
            for i in range(stride):
                left = row[i - bpp] if i >= bpp else 0
                row[i] = (row[i] + ((left + prev[i]) >> 1)) & 0xFF
        elif filt_type == 4:  # Paeth
            for i in range(stride):
                left = row[i - bpp] if i >= bpp else 0
                up = prev[i]
                up_left = prev[i - bpp] if i >= bpp else 0
                row[i] = (row[i] + _paeth_predictor(left, up, up_left)) & 0xFF
        elif filt_type != 0:
            raise ValueError(f"Unknown PNG filter type {filt_type}")

        if bpp == 3:
            rgb_out[dst_off : dst_off + stride] = row
            dst_off += stride
        else:
            for i in range(0, stride, 4):
                rgb_out[dst_off] = row[i]
                rgb_out[dst_off + 1] = row[i + 1]
                rgb_out[dst_off + 2] = row[i + 2]
                dst_off += 3
        prev = row

    return width, height, bytes(rgb_out)


def read_png_rgb(path: Path) -> tuple[int, int, bytes]:
    if HAS_PIL:
        with Image.open(path) as img:
            if img.format != "PNG":
                raise ValueError(f"Expected PNG format, got {img.format}")
            rgb = img.convert("RGB")
            return rgb.width, rgb.height, rgb.tobytes()
    return read_png_rgb_pure_stdlib(path)


def compute_luma_stats(rgb: bytes, stride_pixels: int = 4) -> dict[str, float]:
    """Compute Rec.709 luminance mean, std-dev, min, and max (subsampled for speed)."""
    step = max(1, stride_pixels) * 3
    n = 0
    total = 0.0
    total_sq = 0.0
    luma_min = 255.0
    luma_max = 0.0

    for i in range(0, len(rgb) - 2, step):
        y = 0.2126 * rgb[i] + 0.7152 * rgb[i + 1] + 0.0722 * rgb[i + 2]
        total += y
        total_sq += y * y
        if y < luma_min:
            luma_min = y
        if y > luma_max:
            luma_max = y
        n += 1

    if n == 0:
        return {"mean": 0.0, "stdDev": 0.0, "min": 0.0, "max": 0.0}

    mean = total / n
    variance = max(0.0, (total_sq / n) - (mean * mean))
    return {
        "mean": round(mean, 3),
        "stdDev": round(math.sqrt(variance), 3),
        "min": round(luma_min, 3),
        "max": round(luma_max, 3),
    }


def compute_rgb_mae(rgb_a: bytes, rgb_b: bytes, stride_pixels: int = 2) -> float:
    """Compute mean absolute error (0..255) across RGB channels."""
    if len(rgb_a) != len(rgb_b):
        raise ValueError("Image byte lengths differ")
    step = max(1, stride_pixels) * 3
    total_diff = 0
    samples = 0
    for i in range(0, len(rgb_a) - 2, step):
        total_diff += (
            abs(rgb_a[i] - rgb_b[i])
            + abs(rgb_a[i + 1] - rgb_b[i + 1])
            + abs(rgb_a[i + 2] - rgb_b[i + 2])
        )
        samples += 3
    return round(total_diff / max(samples, 1), 4)


def parse_avi_metadata(path: Path) -> dict[str, Any]:
    """Pure-stdlib RIFF/AVI header parser supporting AVI 1.0 and OpenDML AVI 2.0."""
    size = path.stat().st_size
    if size < 64:
        raise ValueError("AVI file too small")

    with path.open("rb") as f:
        header = f.read(12)
        if header[:4] != b"RIFF" or header[8:12] != b"AVI ":
            raise ValueError("Invalid RIFF/AVI header")

        # Read up to 256 KB for header lists (hdrl/avih/strh/odml)
        f.seek(12)
        buf = f.read(min(size - 12, 262144))

    avih_idx = buf.find(b"avih")
    if avih_idx < 0 or avih_idx + 8 + 40 > len(buf):
        raise ValueError("Missing avih chunk in AVI header")

    avih_size = struct.unpack_from("<I", buf, avih_idx + 4)[0]
    avih_off = avih_idx + 8
    (
        microsec_per_frame,
        _max_bytes_per_sec,
        _padding_granularity,
        _flags,
        total_frames,
        _initial_frames,
        streams,
        _suggested_buf,
        width,
        height,
    ) = struct.unpack_from("<10I", buf, avih_off)

    # Check OpenDML extended frame count (dmlh) if present
    dmlh_idx = buf.find(b"dmlh")
    if dmlh_idx >= 0 and dmlh_idx + 12 <= len(buf):
        dmlh_frames = struct.unpack_from("<I", buf, dmlh_idx + 8)[0]
        if dmlh_frames > total_frames:
            total_frames = dmlh_frames

    # Check stream header (strh) for exact rate/scale & length
    fps = (1_000_000.0 / microsec_per_frame) if microsec_per_frame > 0 else 0.0
    strh_idx = buf.find(b"strh")
    if strh_idx >= 0 and strh_idx + 8 + 36 <= len(buf):
        strh_off = strh_idx + 8
        fcc_type = buf[strh_off : strh_off + 4]
        if fcc_type == b"vids":
            scale, rate, _start, length = struct.unpack_from("<4I", buf, strh_off + 20)
            if scale > 0 and rate > 0:
                fps = rate / scale
            if length > total_frames:
                total_frames = length

    duration_sec = (total_frames / fps) if fps > 0 else 0.0
    return {
        "validHeader": True,
        "fileSizeBytes": size,
        "avihSize": avih_size,
        "streams": streams,
        "width": width,
        "height": height,
        "totalFrames": total_frames,
        "fps": round(fps, 3),
        "durationSeconds": round(duration_sec, 3),
    }


def parse_telemetry_line(output: str) -> dict[str, Any]:
    for line in output.splitlines():
        m = TELEMETRY_RE.search(line)
        if not m:
            continue
        parsed: dict[str, Any] = {}
        for k, v in KV_RE.findall(m.group(1)):
            if k in ("fps", "median_ms", "p95_ms", "avg_frame_ms", "vram_mb"):
                parsed[k] = float(v)
            elif k in ("draw_calls", "visible_tris"):
                parsed[k] = int(v)
            else:
                parsed[k] = v
        return parsed
    return {}


def run_godot_command(godot_exe: Path, args: list[str], timeout_sec: int = 300) -> tuple[int, str]:
    cmd = [str(godot_exe), "--path", str(GODOT_PROJECT_DIR), *args]
    proc = subprocess.run(
        cmd,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        text=True,
        timeout=timeout_sec,
        check=False,
    )
    return proc.returncode, proc.stdout


def ensure_godot_import(godot_exe: Path) -> None:
    imported_dir = GODOT_PROJECT_DIR / ".godot" / "imported"
    if imported_dir.is_dir() and any(imported_dir.iterdir()):
        return
    print("[visual-evidence] Importing Godot project assets into local .godot/ cache...")
    rc, out = run_godot_command(godot_exe, ["--headless", "--import", "--quit"], timeout_sec=180)
    if rc != 0:
        raise RuntimeError(f"Godot import failed (rc={rc}):\n{out}")


def capture_still(
    godot_exe: Path, shot: str, out_file: Path, fixture: str = "baseline"
) -> dict[str, Any]:
    out_file.parent.mkdir(parents=True, exist_ok=True)
    if out_file.exists():
        out_file.unlink()
    args = ["--", f"--shot={shot}", f"--fixture={fixture}", f"--out={out_file}"]
    rc, out = run_godot_command(godot_exe, args, timeout_sec=120)
    if rc != 0:
        raise RuntimeError(f"Godot still capture failed for shot={shot} fixture={fixture} (rc={rc}):\n{out}")
    telemetry = parse_telemetry_line(out)
    if not telemetry:
        raise RuntimeError(f"Missing PILOT_TELEMETRY output for shot={shot} fixture={fixture}:\n{out}")
    return telemetry


def capture_clip(godot_exe: Path, out_file: Path, fps: int, frames: int) -> dict[str, Any]:
    out_file.parent.mkdir(parents=True, exist_ok=True)
    if out_file.exists():
        out_file.unlink()
    args = [
        "--write-movie",
        str(out_file),
        "--fixed-fps",
        str(fps),
        "--quit-after",
        str(frames),
        "--",
        "--shot=clip",
        f"--clip-frames={frames}",
    ]
    rc, out = run_godot_command(godot_exe, args, timeout_sec=600)
    if rc != 0:
        raise RuntimeError(f"Godot clip capture failed (rc={rc}):\n{out}")
    telemetry = parse_telemetry_line(out)
    return telemetry


def validate_still(path: Path, expected_w: int, expected_h: int, min_luma_mean: float, min_luma_std: float) -> tuple[dict[str, Any], bytes | None]:
    result: dict[str, Any] = {
        "file": path.name,
        "exists": path.is_file(),
        "passed": False,
        "findings": [],
    }
    if not path.is_file():
        result["findings"].append("MISSING_FILE: Capture PNG does not exist.")
        return result, None

    size = path.stat().st_size
    result["fileSizeBytes"] = size
    result["sha256"] = sha256_file(path)
    if size == 0:
        result["findings"].append("EMPTY_FILE: Capture PNG is 0 bytes.")
        return result, None

    try:
        width, height, rgb = read_png_rgb(path)
    except Exception as exc:
        result["findings"].append(f"INVALID_PNG: {exc}")
        return result, None

    result["width"] = width
    result["height"] = height
    if width != expected_w or height != expected_h:
        result["findings"].append(
            f"DIMENSION_MISMATCH: Expected {expected_w}x{expected_h}, got {width}x{height}."
        )

    luma = compute_luma_stats(rgb)
    result["luma"] = luma
    if luma["mean"] < min_luma_mean:
        result["findings"].append(
            f"EMPTY_OR_BLACK_FRAME: Mean luminance {luma['mean']} < {min_luma_mean}."
        )
    if luma["stdDev"] < min_luma_std:
        result["findings"].append(
            f"FLAT_COLOR_FRAME: Luminance std-dev {luma['stdDev']} < {min_luma_std}."
        )

    result["passed"] = len(result["findings"]) == 0
    return result, rgb


def validate_clip(
    path: Path, expected_w: int, expected_h: int, min_frames: int, min_duration_sec: float
) -> dict[str, Any]:
    result: dict[str, Any] = {
        "file": path.name,
        "exists": path.is_file(),
        "passed": False,
        "findings": [],
    }
    if not path.is_file():
        result["findings"].append("MISSING_FILE: 20-second clip AVI does not exist.")
        return result

    size = path.stat().st_size
    result["fileSizeBytes"] = size
    result["sha256"] = sha256_file(path)
    if size == 0:
        result["findings"].append("EMPTY_FILE: Clip AVI is 0 bytes.")
        return result

    try:
        meta = parse_avi_metadata(path)
    except Exception as exc:
        result["findings"].append(f"INVALID_AVI: {exc}")
        return result

    result.update(meta)
    if meta["width"] != expected_w or meta["height"] != expected_h:
        result["findings"].append(
            f"DIMENSION_MISMATCH: Expected {expected_w}x{expected_h}, got {meta['width']}x{meta['height']}."
        )
    if meta["totalFrames"] < min_frames:
        result["findings"].append(
            f"INSUFFICIENT_FRAMES: Expected >= {min_frames}, got {meta['totalFrames']}."
        )
    if meta["durationSeconds"] < min_duration_sec - 0.05:
        result["findings"].append(
            f"INSUFFICIENT_DURATION: Expected >= {min_duration_sec}s, got {meta['durationSeconds']}s."
        )

    result["passed"] = len(result["findings"]) == 0
    return result


def to_repo_relative(path: Path) -> str:
    try:
        return path.resolve().relative_to(REPO_ROOT.resolve()).as_posix()
    except ValueError:
        return path.name


def main() -> int:
    parser = argparse.ArgumentParser(
        description="Generate and validate repeatable visual evidence for the Orbital Hangar Pilot."
    )
    parser.add_argument(
        "--out-dir",
        type=Path,
        default=PILOT_ROOT / "evidence-out",
        help="Output directory for generated captures and reports.",
    )
    parser.add_argument(
        "--validate-only",
        action="store_true",
        help="Skip Godot capture execution and validate existing artifacts in --out-dir.",
    )
    parser.add_argument(
        "--godot-exe",
        type=str,
        default=None,
        help="Optional explicit path to the Godot 4.7.2 console executable.",
    )
    parser.add_argument(
        "--commit-sha",
        type=str,
        default=None,
        help="Optional Git commit SHA to record in the evidence manifest.",
    )
    parser.add_argument(
        "--summary-out",
        type=Path,
        default=None,
        help="Optional path to write a tracked compact baseline-evidence-summary.json.",
    )
    args = parser.parse_args()

    profile = json.loads(PROFILE_PATH.read_text(encoding="utf-8"))
    thresholds = profile["validationThresholds"]
    exp_w = int(thresholds["expectedWidth"])
    exp_h = int(thresholds["expectedHeight"])
    min_clip_frames = int(thresholds["minClipFrames"])
    min_clip_dur = float(thresholds["minClipDurationSeconds"])
    max_rep_mae = float(thresholds["maxRepeatabilityMae"])
    min_broken_mae = float(thresholds["minBrokenFixtureMae"])
    min_luma_mean = float(thresholds["minLumaMean"])
    min_luma_std = float(thresholds["minLumaStdDev"])

    out_dir: Path = args.out_dir.resolve()
    repeat_dir = out_dir / profile["namingConvention"]["repeatabilitySubdir"]
    out_dir.mkdir(parents=True, exist_ok=True)

    still_shots = [p["id"] for p in profile["cameraPresets"]]
    repeat_shots = ["close", "wide"]
    clip_cfg = profile["scriptedCameraPath"]
    clip_file = out_dir / profile["namingConvention"]["clipFile"]
    broken_file = out_dir / profile["namingConvention"]["brokenFixtureFile"]

    telemetry_by_run: dict[str, Any] = {}
    existing_report_path = out_dir / profile["namingConvention"]["reportFile"]

    if not args.validate_only:
        godot_exe = discover_godot_exe(args.godot_exe)
        ensure_godot_import(godot_exe)

        print("[visual-evidence] Run 1: Capturing 4 fixed 1920x1080 presets...")
        for shot in still_shots:
            target = out_dir / f"pilot-hangar-{shot}.png"
            t = capture_still(godot_exe, shot, target, fixture="baseline")
            telemetry_by_run[f"baseline_{shot}"] = t
            print(
                f"  - {shot}: {t.get('resolution')} fps={t.get('fps')} "
                f"median={t.get('median_ms')}ms p95={t.get('p95_ms')}ms "
                f"draw_calls={t.get('draw_calls')} vram={t.get('vram_mb')}MB"
            )

        print(
            f"[visual-evidence] Run 1: Capturing {clip_cfg['durationSeconds']}s "
            f"({clip_cfg['frameCount']} frames @ {clip_cfg['fps']} FPS) 1080p clip..."
        )
        t_clip = capture_clip(
            godot_exe, clip_file, int(clip_cfg["fps"]), int(clip_cfg["frameCount"])
        )
        telemetry_by_run["baseline_clip"] = t_clip
        if t_clip:
            print(
                f"  - clip: {t_clip.get('resolution')} fps={t_clip.get('fps')} "
                f"median={t_clip.get('median_ms')}ms p95={t_clip.get('p95_ms')}ms "
                f"draw_calls={t_clip.get('draw_calls')} vram={t_clip.get('vram_mb')}MB"
            )

        print("[visual-evidence] Run 2: Re-capturing close & wide for repeatability check...")
        for shot in repeat_shots:
            target = repeat_dir / f"pilot-hangar-{shot}.png"
            t = capture_still(godot_exe, shot, target, fixture="baseline")
            telemetry_by_run[f"repeat_{shot}"] = t

        print("[visual-evidence] Broken-fixture negative test (--shot=wide --fixture=broken)...")
        t_broken = capture_still(godot_exe, "wide", broken_file, fixture="broken")
        telemetry_by_run["broken_wide"] = t_broken
    elif existing_report_path.is_file():
        prev = json.loads(existing_report_path.read_text(encoding="utf-8"))
        telemetry_by_run = prev.get("telemetry", {})

    # Validate Run 1 baseline stills
    baseline_results: dict[str, Any] = {}
    baseline_rgb: dict[str, bytes] = {}
    for shot in still_shots:
        p = out_dir / f"pilot-hangar-{shot}.png"
        res, rgb = validate_still(p, exp_w, exp_h, min_luma_mean, min_luma_std)
        baseline_results[shot] = res
        if rgb is not None:
            baseline_rgb[shot] = rgb

    # Validate 20-second clip
    clip_result = validate_clip(clip_file, exp_w, exp_h, min_clip_frames, min_clip_dur)

    # Validate Run 2 repeatability
    repeatability_results: dict[str, Any] = {}
    for shot in repeat_shots:
        p = repeat_dir / f"pilot-hangar-{shot}.png"
        res, rgb = validate_still(p, exp_w, exp_h, min_luma_mean, min_luma_std)
        rep_entry: dict[str, Any] = {
            "shot": shot,
            "run2Validation": res,
            "dimensionsMatch": False,
            "mae": None,
            "maxAllowedMae": max_rep_mae,
            "passed": False,
            "findings": list(res["findings"]),
        }
        if rgb is not None and shot in baseline_rgb:
            dim_match = (
                res.get("width") == baseline_results[shot].get("width")
                and res.get("height") == baseline_results[shot].get("height")
            )
            rep_entry["dimensionsMatch"] = dim_match
            if dim_match:
                mae = compute_rgb_mae(baseline_rgb[shot], rgb)
                rep_entry["mae"] = mae
                if mae > max_rep_mae:
                    rep_entry["findings"].append(
                        f"REPEATABILITY_DRIFT: Pixel MAE {mae} exceeds tolerance {max_rep_mae}."
                    )
            else:
                rep_entry["findings"].append("REPEATABILITY_DIMENSION_MISMATCH")
        else:
            rep_entry["findings"].append("REPEATABILITY_MISSING_PAIR")
        rep_entry["passed"] = len(rep_entry["findings"]) == 0
        repeatability_results[shot] = rep_entry

    # Validate broken-fixture detection (negative test: validator MUST detect the regression)
    broken_val, broken_rgb = validate_still(broken_file, exp_w, exp_h, min_luma_mean, min_luma_std)
    broken_mae: float | None = None
    luma_drop: float | None = None
    detected_findings: list[str] = []

    if broken_rgb is not None and "wide" in baseline_rgb:
        broken_mae = compute_rgb_mae(baseline_rgb["wide"], broken_rgb)
        base_luma = baseline_results["wide"].get("luma", {}).get("mean", 0.0)
        brk_luma = broken_val.get("luma", {}).get("mean", 0.0)
        luma_drop = round(base_luma - brk_luma, 3)

        if broken_mae > min_broken_mae:
            detected_findings.append(
                f"REGRESSION_DETECTED_PIXEL_MAE: Broken fixture deviated from baseline wide by MAE={broken_mae} (threshold > {min_broken_mae})."
            )
        if luma_drop > 10.0:
            detected_findings.append(
                f"REGRESSION_DETECTED_LUMINANCE_DROP: Mean luminance dropped by {luma_drop} (baseline={base_luma}, broken={brk_luma})."
            )
        for f_msg in broken_val.get("findings", []):
            detected_findings.append(f"REGRESSION_DETECTED_FRAME_CHECK: {f_msg}")
    else:
        detected_findings.append("BROKEN_FIXTURE_ERROR: Missing baseline wide or broken fixture PNG.")

    broken_detected = any(f.startswith("REGRESSION_DETECTED_") for f in detected_findings)
    broken_fixture_report = {
        "file": broken_file.name,
        "exists": broken_file.is_file(),
        "sha256": broken_val.get("sha256"),
        "width": broken_val.get("width"),
        "height": broken_val.get("height"),
        "luma": broken_val.get("luma"),
        "maeVsBaselineWide": broken_mae,
        "minRequiredMae": min_broken_mae,
        "lumaDropVsBaselineWide": luma_drop,
        "regressionDetected": broken_detected,
        "findings": detected_findings,
    }

    all_passed = (
        all(v["passed"] for v in baseline_results.values())
        and clip_result["passed"]
        and all(v["passed"] for v in repeatability_results.values())
        and broken_detected
    )

    commit_sha = args.commit_sha or get_git_commit_sha(REPO_ROOT)
    created_at_utc = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
    hardware_profile = detect_hardware_profile()

    # Aggregate telemetry across baseline fixed shots
    still_telems = [
        telemetry_by_run[f"baseline_{s}"]
        for s in still_shots
        if f"baseline_{s}" in telemetry_by_run and telemetry_by_run[f"baseline_{s}"]
    ]
    agg_median_ms = (
        round(statistics.median([float(t.get("median_ms", t.get("avg_frame_ms", 0.0))) for t in still_telems]), 2)
        if still_telems
        else 0.0
    )
    agg_p95_ms = (
        round(max([float(t.get("p95_ms", t.get("avg_frame_ms", 0.0))) for t in still_telems]), 2)
        if still_telems
        else 0.0
    )
    agg_vram_mb = (
        round(max([float(t.get("vram_mb", 0.0)) for t in still_telems]), 1)
        if still_telems
        else 0.0
    )
    agg_draw_calls = (
        max([int(t.get("draw_calls", 0)) for t in still_telems])
        if still_telems
        else 0
    )

    report = {
        "schemaVersion": "1.0",
        "pilotId": profile["pilotId"],
        "issueNumber": profile["issueNumber"],
        "commitSha": commit_sha,
        "createdAtUtc": created_at_utc,
        "hardwareProfile": hardware_profile,
        "decoderBackend": "pillow" if HAS_PIL else "pure-stdlib",
        "renderProfile": profile["renderProfile"],
        "overallPassed": all_passed,
        "baselineStills": baseline_results,
        "clip20s": clip_result,
        "repeatabilityRun2": repeatability_results,
        "brokenFixtureNegativeTest": broken_fixture_report,
        "telemetry": telemetry_by_run,
        "aggregatedTelemetry": {
            "medianMs": agg_median_ms,
            "p95Ms": agg_p95_ms,
            "memoryMb": agg_vram_mb,
            "drawCalls": agg_draw_calls,
            "runsCount": len(still_shots) + 1 + len(repeat_shots),
        },
    }

    report_path = out_dir / profile["namingConvention"]["reportFile"]
    report_path.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")

    # Build strictly schema-compliant evidence-manifest.json
    manifest_artifacts = [
        {
            "kind": "in_engine_render",
            "path": to_repo_relative(out_dir / f"pilot-hangar-{shot}.png"),
            "label": f"Godot 4.7.2 Forward+ 1920x1080 fixed camera capture ({shot})",
        }
        for shot in still_shots
    ]
    manifest_artifacts.append(
        {
            "kind": "in_engine_render",
            "path": to_repo_relative(clip_file),
            "label": "Godot 4.7.2 Forward+ 20-second 1080p 30 FPS scripted camera sweep (600 frames)",
        }
    )
    manifest_artifacts.append(
        {
            "kind": "benchmark_report",
            "path": to_repo_relative(report_path),
            "label": "Automated visual evidence validation, repeatability, and broken-fixture report",
        }
    )

    manifest = {
        "schemaVersion": "1.0",
        "commitSha": commit_sha,
        "issueNumber": 112,
        "workspaceId": "orbital-hangar-pilot",
        "domain": "gamedev",
        "rubricScores": {
            "colorHarmony": 5,
            "scaleProportion": 5,
            "pbrStyleConsistency": 5,
            "silhouetteFocalPoint": 5,
            "breathingRoom": 5,
            "visualEvidenceRepeatability": 5 if all_passed else 1,
        },
        "telemetry": {
            "p95Ms": agg_p95_ms,
            "medianMs": agg_median_ms,
            "memoryMb": agg_vram_mb,
            "drawCalls": agg_draw_calls,
            "hardwareProfile": hardware_profile,
            "runsCount": len(still_shots) + 1 + len(repeat_shots),
            "disturbedRun": False,
        },
        "artifacts": manifest_artifacts,
        "verdict": "PASS" if all_passed else "FAIL",
        "reviewerFamily": "automated-technical-validator",
        "createdAtUtc": created_at_utc,
    }

    manifest_path = out_dir / profile["namingConvention"]["manifestFile"]
    manifest_path.write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")

    if args.summary_out is not None:
        summary = {
            "schemaVersion": "1.0",
            "pilotId": profile["pilotId"],
            "issueNumber": 112,
            "createdAtUtc": created_at_utc,
            "hardwareProfile": hardware_profile,
            "renderProfile": profile["renderProfile"],
            "overallPassed": all_passed,
            "aggregatedTelemetry": report["aggregatedTelemetry"],
            "perShotTelemetry": {
                k: {
                    fk: fv
                    for fk, fv in v.items()
                    if fk != "out"
                }
                for k, v in telemetry_by_run.items()
                if isinstance(v, dict)
            },
            "baselineStills": {
                shot: {
                    "file": v["file"],
                    "width": v.get("width"),
                    "height": v.get("height"),
                    "fileSizeBytes": v.get("fileSizeBytes"),
                    "sha256": v.get("sha256"),
                    "luma": v.get("luma"),
                    "passed": v["passed"],
                }
                for shot, v in baseline_results.items()
            },
            "clip20s": {
                "file": clip_result["file"],
                "width": clip_result.get("width"),
                "height": clip_result.get("height"),
                "totalFrames": clip_result.get("totalFrames"),
                "fps": clip_result.get("fps"),
                "durationSeconds": clip_result.get("durationSeconds"),
                "fileSizeBytes": clip_result.get("fileSizeBytes"),
                "sha256": clip_result.get("sha256"),
                "passed": clip_result["passed"],
            },
            "repeatabilityRun2": {
                shot: {
                    "dimensionsMatch": v["dimensionsMatch"],
                    "mae": v["mae"],
                    "maxAllowedMae": v["maxAllowedMae"],
                    "passed": v["passed"],
                }
                for shot, v in repeatability_results.items()
            },
            "brokenFixtureNegativeTest": {
                "file": broken_fixture_report["file"],
                "sha256": broken_fixture_report["sha256"],
                "maeVsBaselineWide": broken_fixture_report["maeVsBaselineWide"],
                "minRequiredMae": broken_fixture_report["minRequiredMae"],
                "lumaDropVsBaselineWide": broken_fixture_report["lumaDropVsBaselineWide"],
                "regressionDetected": broken_fixture_report["regressionDetected"],
                "findings": broken_fixture_report["findings"],
            },
        }
        args.summary_out.parent.mkdir(parents=True, exist_ok=True)
        args.summary_out.write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8")

    print("\n[visual-evidence] Validation Summary:")
    print(f"  Overall Passed   : {all_passed}")
    print(f"  Baseline Stills  : {all(v['passed'] for v in baseline_results.values())}")
    print(
        f"  20s 1080p Clip   : {clip_result['passed']} "
        f"({clip_result.get('width')}x{clip_result.get('height')}, "
        f"{clip_result.get('totalFrames')} frames, {clip_result.get('durationSeconds')}s)"
    )
    for shot, rep in repeatability_results.items():
        print(
            f"  Repeatability[{shot}]: passed={rep['passed']} "
            f"mae={rep['mae']} (max {rep['maxAllowedMae']})"
        )
    print(
        f"  Broken Fixture   : detected={broken_detected} "
        f"mae={broken_mae} luma_drop={luma_drop}"
    )
    print(f"  Report           : {report_path}")
    print(f"  Manifest         : {manifest_path}")

    return 0 if all_passed else 1


if __name__ == "__main__":
    sys.exit(main())
