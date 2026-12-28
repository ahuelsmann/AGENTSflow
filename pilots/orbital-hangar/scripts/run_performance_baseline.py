#!/usr/bin/env python3
"""Reproducible graphics performance baseline runner for the Orbital Hangar Pilot (#113).

Implements the AGENTSflow #113 measurement protocol using Godot 4.7.2 Forward+ Vulkan
on the deterministic 1920x1080 CameraPath sweep without movie-encoding overhead:
  1. Warm-up run (1x, discarded from statistics — primes Vulkan pipeline & shader cache)
  2. Measurement repetitions (3x: rep_1, rep_2, rep_3)
  3. Control run (1x: control — verified within tolerance of repetitions)
  4. Intentionally degraded run (1x: --fixture=degraded — verified to trigger regression)

Records OS, CPU, GPU adapter & driver version, Godot version & renderer, power plan,
and AC/battery status. Automatically detects and rejects disturbed/unstable samples,
reports unavailable hardware counters transparently without fabrication, and derives
proposed numeric thresholds from measured variation prior to hard gate enforcement.
"""

from __future__ import annotations

import argparse
import glob
import json
import math
import os
import platform
import re
import shutil
import statistics
import subprocess
import sys
from datetime import datetime, timezone
from pathlib import Path
from typing import Any


PILOT_ROOT = Path(__file__).resolve().parent.parent
REPO_ROOT = PILOT_ROOT.parent.parent
GODOT_PROJECT_DIR = PILOT_ROOT / "godot"
PROFILE_PATH = PILOT_ROOT / "evidence-profile.json"

BENCH_JSON_PREFIX = "PILOT_BENCH_JSON="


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


def _run_pwsh_json(script: str, timeout: int = 12) -> Any:
    for shell in ("pwsh", "powershell"):
        if not shutil.which(shell):
            continue
        try:
            out = subprocess.check_output(
                [shell, "-NoProfile", "-Command", script],
                stderr=subprocess.DEVNULL,
                text=True,
                timeout=timeout,
            ).strip()
            if out:
                return json.loads(out)
        except Exception:
            continue
    return None


def _run_text_cmd(cmd: list[str], timeout: int = 10) -> str:
    try:
        return subprocess.check_output(
            cmd, stderr=subprocess.DEVNULL, text=True, timeout=timeout
        ).strip()
    except Exception:
        return ""


def capture_environment(godot_exe: Path) -> dict[str, Any]:
    system = platform.system()
    arch = platform.machine() or "unknown"
    os_release = platform.release()
    os_version = platform.version()
    cpu_name = platform.processor() or "unknown"
    logical_cores = os.cpu_count() or 0

    godot_version = _run_text_cmd([str(godot_exe), "--version"]) or "unknown"

    gpu_adapter = "unknown"
    gpu_driver_version = "unknown"
    power_plan = "unknown"
    battery_present = False
    battery_status_code: int | None = None
    battery_percent: int | None = None
    on_battery = False
    power_source = "AC"

    if system == "Windows":
        cpu_info = _run_pwsh_json(
            "Get-CimInstance Win32_Processor | Select-Object -First 1 Name,NumberOfCores,NumberOfLogicalProcessors | ConvertTo-Json -Compress"
        )
        if isinstance(cpu_info, dict) and cpu_info.get("Name"):
            cpu_name = str(cpu_info["Name"]).strip()

        gpu_info = _run_pwsh_json(
            "Get-CimInstance Win32_VideoController | Select-Object Name,DriverVersion,AdapterCompatibility | ConvertTo-Json -Compress"
        )
        gpu_list: list[dict[str, Any]] = []
        if isinstance(gpu_info, dict):
            gpu_list = [gpu_info]
        elif isinstance(gpu_info, list):
            gpu_list = [g for g in gpu_info if isinstance(g, dict)]
        if gpu_list:
            # Prefer non-basic display adapters
            chosen = next(
                (
                    g
                    for g in gpu_list
                    if "basic" not in str(g.get("Name", "")).lower()
                ),
                gpu_list[0],
            )
            gpu_adapter = str(chosen.get("Name", "unknown")).strip()
            gpu_driver_version = str(chosen.get("DriverVersion", "unknown")).strip()

        scheme_out = _run_text_cmd(["powercfg", "/getactivescheme"])
        if scheme_out:
            # Extract GUID and parenthesized scheme name cleanly
            m = re.search(r"([0-9a-fA-F-]{36})\s+\(([^)]+)\)", scheme_out)
            if m:
                power_plan = f"{m.group(2).strip()} ({m.group(1)})"
            else:
                power_plan = scheme_out

        bat_info = _run_pwsh_json(
            "Get-CimInstance Win32_Battery | Select-Object -First 1 BatteryStatus,EstimatedChargeRemaining | ConvertTo-Json -Compress"
        )
        if isinstance(bat_info, dict) and bat_info.get("BatteryStatus") is not None:
            battery_present = True
            battery_status_code = int(bat_info["BatteryStatus"])
            if bat_info.get("EstimatedChargeRemaining") is not None:
                battery_percent = int(bat_info["EstimatedChargeRemaining"])
            # Win32_Battery.BatteryStatus: 1 == Discharging (on battery);
            # 2 == AC Power, 6/7/8/9 == Charging (AC connected).
            on_battery = battery_status_code == 1
            power_source = "Battery" if on_battery else "AC"
    elif system == "Linux":
        # Graceful Linux power supply detection
        ps_root = Path("/sys/class/power_supply")
        if ps_root.is_dir():
            for entry in sorted(ps_root.iterdir()):
                try:
                    ptype = (entry / "type").read_text(encoding="utf-8").strip()
                    if ptype == "Mains":
                        online = (entry / "online").read_text(encoding="utf-8").strip()
                        on_battery = online == "0"
                        power_source = "Battery" if on_battery else "AC"
                    elif ptype == "Battery":
                        battery_present = True
                        cap = entry / "capacity"
                        if cap.is_file():
                            battery_percent = int(cap.read_text(encoding="utf-8").strip())
                except Exception:
                    continue

    return {
        "os": f"{system} {os_release}",
        "osVersion": os_version,
        "architecture": arch,
        "cpu": cpu_name,
        "logicalCores": logical_cores,
        "gpuAdapter": gpu_adapter,
        "gpuDriverVersion": gpu_driver_version,
        "godotVersion": godot_version,
        "renderer": "Forward+ Vulkan",
        "powerPlan": power_plan,
        "powerSource": power_source,
        "batteryPresent": battery_present,
        "batteryStatusCode": battery_status_code,
        "batteryChargePercent": battery_percent,
        "onBattery": on_battery,
    }


def run_godot_command(
    godot_exe: Path, args: list[str], timeout_sec: int = 240
) -> tuple[int, str]:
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
    print("[perf-baseline] Importing Godot project assets into local .godot/ cache...")
    rc, out = run_godot_command(
        godot_exe, ["--headless", "--import", "--quit"], timeout_sec=180
    )
    if rc != 0:
        raise RuntimeError(f"Godot import failed (rc={rc}):\n{out}")


def parse_bench_json(output: str) -> dict[str, Any] | None:
    for line in output.splitlines():
        idx = line.find(BENCH_JSON_PREFIX)
        if idx >= 0:
            raw = line[idx + len(BENCH_JSON_PREFIX) :].strip()
            return json.loads(raw)
    return None


def execute_bench_run(
    godot_exe: Path,
    run_id: str,
    fixture: str,
    bench_frames: int,
    warmup_frames: int,
) -> dict[str, Any]:
    args = [
        "--",
        "--mode=bench",
        f"--fixture={fixture}",
        f"--bench-frames={bench_frames}",
        f"--warmup-frames={warmup_frames}",
    ]
    rc, out = run_godot_command(godot_exe, args, timeout_sec=240)
    parsed = parse_bench_json(out)
    result: dict[str, Any] = {
        "runId": run_id,
        "fixture": fixture,
        "exitCode": rc,
        "parsed": parsed is not None,
    }
    if parsed is not None:
        result.update(parsed)
    else:
        result["error"] = "Missing PILOT_BENCH_JSON telemetry output."
        result["rawTail"] = "\n".join(out.splitlines()[-15:])
    return result


def strip_frame_arrays(run_entry: dict[str, Any]) -> dict[str, Any]:
    return {k: v for k, v in run_entry.items() if k != "frame_times_ms"}


def main() -> int:
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(line_buffering=True)
    parser = argparse.ArgumentParser(
        description="Run reproducible graphics performance baseline for the Orbital Hangar Pilot (#113)."
    )
    parser.add_argument(
        "--out-dir",
        type=Path,
        default=PILOT_ROOT / "perf-out",
        help="Output directory for full performance-baseline-report.json.",
    )
    parser.add_argument(
        "--summary-out",
        type=Path,
        default=PILOT_ROOT / "baseline-performance-summary.json",
        help="Tracked compact summary JSON output path.",
    )
    parser.add_argument(
        "--godot-exe",
        type=str,
        default=None,
        help="Optional explicit path to the Godot 4.7.2 console executable.",
    )
    parser.add_argument(
        "--bench-frames",
        type=int,
        default=120,
        help="Number of timed CameraPath sweep frames per run (default: 120).",
    )
    parser.add_argument(
        "--warmup-frames",
        type=int,
        default=20,
        help="Number of per-run warm-up frames before timing begins (default: 20).",
    )
    parser.add_argument(
        "--allow-battery",
        action="store_true",
        help="Allow running on battery power without marking the run as disturbed.",
    )
    parser.add_argument(
        "--commit-sha",
        type=str,
        default=None,
        help="Optional Git commit SHA to embed in the performance report.",
    )
    args = parser.parse_args()

    out_dir: Path = args.out_dir.resolve()
    out_dir.mkdir(parents=True, exist_ok=True)

    godot_exe = discover_godot_exe(args.godot_exe)
    ensure_godot_import(godot_exe)

    env_info = capture_environment(godot_exe)
    profile = json.loads(PROFILE_PATH.read_text(encoding="utf-8"))
    commit_sha = args.commit_sha or get_git_commit_sha(REPO_ROOT)
    created_at_utc = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")

    print("[perf-baseline] Environment:")
    print(f"  OS / Arch     : {env_info['os']} ({env_info['architecture']})")
    print(f"  CPU           : {env_info['cpu']} ({env_info['logicalCores']} logical cores)")
    print(f"  GPU / Driver  : {env_info['gpuAdapter']} (driver {env_info['gpuDriverVersion']})")
    print(f"  Godot         : {env_info['godotVersion']} / {env_info['renderer']}")
    print(
        f"  Power         : {env_info['powerSource']} | Plan: {env_info['powerPlan']}"
        + (
            f" | Battery: {env_info['batteryChargePercent']}%"
            if env_info["batteryPresent"]
            else ""
        )
    )

    # 1. Warm-up run (discarded from statistics)
    print(
        f"\n[perf-baseline] [1/6] Warm-up run (discarded, {args.warmup_frames}+{args.bench_frames} frames)..."
    )
    warmup_run = execute_bench_run(
        godot_exe, "warmup", "baseline", args.bench_frames, args.warmup_frames
    )
    print(
        f"  warmup  : rc={warmup_run['exitCode']} median={warmup_run.get('median_ms')}ms "
        f"p95={warmup_run.get('p95_ms')}ms draws={warmup_run.get('draw_calls_max')} "
        f"vram={warmup_run.get('vram_peak_mb')}MB (discarded)"
    )

    # 2. 3x measurement repetitions
    repetitions: list[dict[str, Any]] = []
    for idx in range(1, 4):
        run_id = f"rep_{idx}"
        print(f"[perf-baseline] [{idx + 1}/6] Measurement repetition {run_id}...")
        rep = execute_bench_run(
            godot_exe, run_id, "baseline", args.bench_frames, args.warmup_frames
        )
        repetitions.append(rep)
        print(
            f"  {run_id:7s} : rc={rep['exitCode']} median={rep.get('median_ms')}ms "
            f"p95={rep.get('p95_ms')}ms p99={rep.get('p99_ms')}ms "
            f"cpu_med={rep.get('cpu_process_median_ms')}ms "
            f"draws={rep.get('draw_calls_max')} tris={rep.get('visible_tris_max')} "
            f"vram={rep.get('vram_peak_mb')}MB"
        )

    # 3. Control run
    print("[perf-baseline] [5/6] Control run (baseline verification)...")
    control_run = execute_bench_run(
        godot_exe, "control", "baseline", args.bench_frames, args.warmup_frames
    )
    print(
        f"  control : rc={control_run['exitCode']} median={control_run.get('median_ms')}ms "
        f"p95={control_run.get('p95_ms')}ms p99={control_run.get('p99_ms')}ms "
        f"draws={control_run.get('draw_calls_max')} tris={control_run.get('visible_tris_max')} "
        f"vram={control_run.get('vram_peak_mb')}MB"
    )

    # 4. Intentionally degraded run
    print("[perf-baseline] [6/6] Intentionally degraded run (--fixture=degraded)...")
    degraded_run = execute_bench_run(
        godot_exe, "degraded", "degraded", args.bench_frames, args.warmup_frames
    )
    print(
        f"  degraded: rc={degraded_run['exitCode']} median={degraded_run.get('median_ms')}ms "
        f"p95={degraded_run.get('p95_ms')}ms p99={degraded_run.get('p99_ms')}ms "
        f"draws={degraded_run.get('draw_calls_max')} tris={degraded_run.get('visible_tris_max')} "
        f"vram={degraded_run.get('vram_peak_mb')}MB"
    )

    # Enrich GPU/renderer metadata from Godot runtime if WMI was unavailable
    first_valid = next((r for r in repetitions if r.get("parsed")), None)
    if first_valid:
        if env_info["gpuAdapter"] == "unknown" and first_valid.get("gpu_adapter_name"):
            env_info["gpuAdapter"] = str(first_valid["gpu_adapter_name"])
        if first_valid.get("renderer_name"):
            env_info["godotRendererDetail"] = str(first_valid["renderer_name"])

    hardware_profile = (
        f"{platform.system()}-{env_info['architecture']} / {env_info['gpuAdapter']} "
        f"(driver {env_info['gpuDriverVersion']}) / Godot 4.7.2 Forward+ Vulkan"
    )

    # --- Disturbed / Unstable Sample Detection ---
    disturbed_reasons: list[str] = []

    if env_info["onBattery"] and not args.allow_battery:
        disturbed_reasons.append(
            "ON_BATTERY_POWER: Host is running on battery power without --allow-battery."
        )

    baseline_and_control = [*repetitions, control_run]
    for r in baseline_and_control:
        rid = r["runId"]
        if r.get("exitCode") != 0 or not r.get("parsed"):
            disturbed_reasons.append(
                f"RUN_FAILED({rid}): exitCode={r.get('exitCode')}, parsed={r.get('parsed')}."
            )
            continue
        fc = int(r.get("frame_count", 0))
        if fc < args.bench_frames:
            disturbed_reasons.append(
                f"INSUFFICIENT_FRAMES({rid}): expected {args.bench_frames}, got {fc}."
            )
        med = float(r.get("median_ms", 0.0))
        p95 = float(r.get("p95_ms", 0.0))
        if med > 0.0 and p95 > 2.5 * med and (p95 - med) > 20.0:
            disturbed_reasons.append(
                f"ABNORMAL_P95_SPIKE({rid}): p95={p95:.2f}ms > 2.5*median ({med:.2f}ms) and delta > 20ms."
            )

    valid_reps = [r for r in repetitions if r.get("exitCode") == 0 and r.get("parsed")]
    valid_all_baseline = [
        r for r in baseline_and_control if r.get("exitCode") == 0 and r.get("parsed")
    ]

    rep_medians = [float(r["median_ms"]) for r in valid_reps]
    rep_p95s = [float(r["p95_ms"]) for r in valid_reps]
    rep_p99s = [float(r["p99_ms"]) for r in valid_reps]
    rep_cpu_meds = [float(r["cpu_process_median_ms"]) for r in valid_reps]
    rep_cpu_p95s = [float(r["cpu_process_p95_ms"]) for r in valid_reps]
    rep_vrams = [float(r["vram_peak_mb"]) for r in valid_reps]
    rep_draws = [int(r["draw_calls_max"]) for r in valid_reps]
    rep_tris = [int(r["visible_tris_max"]) for r in valid_reps]

    rep_mean_median = statistics.mean(rep_medians) if rep_medians else 0.0
    rep_std_median = statistics.stdev(rep_medians) if len(rep_medians) >= 2 else 0.0
    rep_cv_median_pct = (
        (rep_std_median / rep_mean_median) * 100.0 if rep_mean_median > 0.0 else 0.0
    )

    rep_mean_p95 = statistics.mean(rep_p95s) if rep_p95s else 0.0
    rep_std_p95 = statistics.stdev(rep_p95s) if len(rep_p95s) >= 2 else 0.0
    rep_cv_p95_pct = (
        (rep_std_p95 / rep_mean_p95) * 100.0 if rep_mean_p95 > 0.0 else 0.0
    )

    if len(rep_medians) < 3:
        disturbed_reasons.append(
            f"INCOMPLETE_REPETITIONS: Expected 3 valid repetitions, got {len(rep_medians)}."
        )
    elif rep_cv_median_pct > 15.0:
        disturbed_reasons.append(
            f"HIGH_INTER_RUN_CV: Median frame-time CV across rep_1..rep_3 is {rep_cv_median_pct:.2f}% (> 15.0%)."
        )

    disturbed_run = len(disturbed_reasons) > 0

    # --- Control Run Tolerance Verification ---
    control_findings: list[str] = []
    control_within_tolerance = False
    control_median_tol_ms = round(
        max(3.0 * rep_std_median, 0.15 * rep_mean_median, 1.5), 3
    )
    control_p95_tol_ms = round(max(3.0 * rep_std_p95, 0.20 * rep_mean_p95, 3.0), 3)

    if control_run.get("exitCode") == 0 and control_run.get("parsed") and valid_reps:
        ctrl_med = float(control_run["median_ms"])
        ctrl_p95 = float(control_run["p95_ms"])
        ctrl_draws = int(control_run["draw_calls_max"])
        rep_max_draws = max(rep_draws)

        med_delta = abs(ctrl_med - rep_mean_median)
        p95_delta = abs(ctrl_p95 - rep_mean_p95)
        draw_delta = abs(ctrl_draws - rep_max_draws)

        if med_delta > control_median_tol_ms:
            control_findings.append(
                f"CONTROL_MEDIAN_OUT_OF_TOLERANCE: |{ctrl_med:.3f} - {rep_mean_median:.3f}| = {med_delta:.3f}ms > {control_median_tol_ms:.3f}ms."
            )
        if p95_delta > control_p95_tol_ms:
            control_findings.append(
                f"CONTROL_P95_OUT_OF_TOLERANCE: |{ctrl_p95:.3f} - {rep_mean_p95:.3f}| = {p95_delta:.3f}ms > {control_p95_tol_ms:.3f}ms."
            )
        if draw_delta > 5:
            control_findings.append(
                f"CONTROL_DRAW_CALL_DRIFT: |{ctrl_draws} - {rep_max_draws}| = {draw_delta} (> 5)."
            )
        control_within_tolerance = len(control_findings) == 0
    else:
        control_findings.append("CONTROL_RUN_INVALID: Control run failed or repetitions incomplete.")

    # --- Intentionally Degraded Case Regression Detection ---
    degraded_findings: list[str] = []
    degraded_detected = False
    degraded_deltas: dict[str, Any] = {}

    if degraded_run.get("exitCode") == 0 and degraded_run.get("parsed") and valid_reps:
        deg_med = float(degraded_run["median_ms"])
        deg_p95 = float(degraded_run["p95_ms"])
        deg_draws = int(degraded_run["draw_calls_max"])
        deg_tris = int(degraded_run["visible_tris_max"])
        deg_vram = float(degraded_run["vram_peak_mb"])

        base_draws = max(rep_draws)
        base_tris = max(rep_tris)
        base_vram = max(rep_vrams)

        med_ratio = deg_med / max(rep_mean_median, 0.001)
        p95_ratio = deg_p95 / max(rep_mean_p95, 0.001)
        draw_ratio = deg_draws / max(base_draws, 1)

        degraded_deltas = {
            "medianMsDelta": round(deg_med - rep_mean_median, 3),
            "medianMsRatio": round(med_ratio, 2),
            "p95MsDelta": round(deg_p95 - rep_mean_p95, 3),
            "p95MsRatio": round(p95_ratio, 2),
            "drawCallsDelta": deg_draws - base_draws,
            "drawCallsRatio": round(draw_ratio, 2),
            "visibleTrisDelta": deg_tris - base_tris,
            "vramPeakMbDelta": round(deg_vram - base_vram, 1),
        }

        if deg_med > rep_mean_median * 1.35 and (deg_med - rep_mean_median) > 3.0:
            degraded_findings.append(
                f"DEGRADED_FRAME_TIME_REGRESSION: Degraded median {deg_med:.2f}ms vs baseline {rep_mean_median:.2f}ms ({med_ratio:.2f}x, +{deg_med - rep_mean_median:.2f}ms)."
            )
        if deg_draws > int(base_draws * 1.5):
            degraded_findings.append(
                f"DEGRADED_DRAW_CALL_REGRESSION: Degraded max draw calls {deg_draws} vs baseline {base_draws} ({draw_ratio:.2f}x)."
            )
        degraded_detected = len(degraded_findings) > 0
    else:
        degraded_findings.append("DEGRADED_RUN_ERROR: Degraded fixture run failed to produce telemetry.")

    # --- Aggregate 4 Clean Baseline Runs (3 Reps + Control) & Propose Numeric Thresholds ---
    all_medians = [float(r["median_ms"]) for r in valid_all_baseline]
    all_p95s = [float(r["p95_ms"]) for r in valid_all_baseline]
    all_p99s = [float(r["p99_ms"]) for r in valid_all_baseline]
    all_cpu_meds = [float(r["cpu_process_median_ms"]) for r in valid_all_baseline]
    all_cpu_p95s = [float(r["cpu_process_p95_ms"]) for r in valid_all_baseline]
    all_vrams = [float(r["vram_peak_mb"]) for r in valid_all_baseline]
    all_draws = [int(r["draw_calls_max"]) for r in valid_all_baseline]
    all_tris = [int(r["visible_tris_max"]) for r in valid_all_baseline]

    agg_median_mean = statistics.mean(all_medians) if all_medians else 0.0
    agg_median_std = statistics.stdev(all_medians) if len(all_medians) >= 2 else 0.0
    agg_p95_mean = statistics.mean(all_p95s) if all_p95s else 0.0
    agg_p95_std = statistics.stdev(all_p95s) if len(all_p95s) >= 2 else 0.0
    agg_p99_mean = statistics.mean(all_p99s) if all_p99s else 0.0
    agg_cpu_med_mean = statistics.mean(all_cpu_meds) if all_cpu_meds else 0.0
    agg_cpu_p95_mean = statistics.mean(all_cpu_p95s) if all_cpu_p95s else 0.0
    agg_vram_peak = max(all_vrams) if all_vrams else 0.0
    agg_draws_max = max(all_draws) if all_draws else 0
    agg_tris_max = max(all_tris) if all_tris else 0

    proposed_max_median_ms = round(
        max(agg_median_mean + 4.0 * agg_median_std, agg_median_mean * 1.25), 2
    )
    proposed_max_p95_ms = round(
        max(agg_p95_mean + 4.0 * agg_p95_std, agg_p95_mean * 1.30), 2
    )
    proposed_max_vram_mb = round(agg_vram_peak * 1.15, 1)
    proposed_max_draw_calls = int(math.ceil(agg_draws_max * 1.15))

    proposed_thresholds = {
        "enforcementStatus": "PROPOSED_BASELINE_ONLY",
        "derivationBasis": "Derived from mean + 4*stddev (with >=25%/30% headroom floor) across 3 measurement repetitions + 1 control run prior to enabling an enforced regression gate.",
        "maxMedianMs": proposed_max_median_ms,
        "maxP95Ms": proposed_max_p95_ms,
        "maxVramMb": proposed_max_vram_mb,
        "maxDrawCalls": proposed_max_draw_calls,
        "measuredBasis": {
            "sampleRuns": len(valid_all_baseline),
            "medianMeanMs": round(agg_median_mean, 3),
            "medianStdDevMs": round(agg_median_std, 3),
            "p95MeanMs": round(agg_p95_mean, 3),
            "p95StdDevMs": round(agg_p95_std, 3),
            "vramPeakMb": round(agg_vram_peak, 1),
            "drawCallsMax": agg_draws_max,
        },
    }

    unavailable_counters = {
        "gpu_hardware_timestamp_ms": (
            "Godot CLI runtime does not expose isolated Vulkan GPU-queue timestamp queries "
            "without an external profiler; total frame time (median_ms, p95_ms, p99_ms) and "
            "CPU process time (cpu_process_median_ms, cpu_process_p95_ms) are reported instead."
        ),
        "shader_compilation_stalls_count": (
            "Godot Performance monitors do not expose per-frame Vulkan pipeline/shader "
            "compilation counters; warm-up run priming and P95/P99 tail frame times are "
            "tracked as proxy indicators."
        ),
    }

    overall_passed = (
        (not disturbed_run) and control_within_tolerance and degraded_detected
    )

    aggregated_summary = {
        "runsCount": len(valid_all_baseline),
        "repetitionsCount": len(valid_reps),
        "medianMs": round(agg_median_mean, 3),
        "medianStdDevMs": round(agg_median_std, 3),
        "interRunCvPercent": round(rep_cv_median_pct, 2),
        "p95Ms": round(agg_p95_mean, 3),
        "p95StdDevMs": round(agg_p95_std, 3),
        "p95InterRunCvPercent": round(rep_cv_p95_pct, 2),
        "p99Ms": round(agg_p99_mean, 3),
        "cpuProcessMedianMs": round(agg_cpu_med_mean, 3),
        "cpuProcessP95Ms": round(agg_cpu_p95_mean, 3),
        "vramPeakMb": round(agg_vram_peak, 1),
        "drawCallsMax": agg_draws_max,
        "visibleTrisMax": agg_tris_max,
    }

    full_report = {
        "schemaVersion": "1.0",
        "pilotId": profile["pilotId"],
        "issueNumber": 113,
        "commitSha": commit_sha,
        "createdAtUtc": created_at_utc,
        "hardwareProfile": hardware_profile,
        "environment": env_info,
        "renderProfile": profile["renderProfile"],
        "protocol": {
            "mode": "bench",
            "cameraPath": "Cameras/CameraPath (deterministic 4-segment sweep, V-Sync disabled)",
            "warmupRuns": 1,
            "measurementRepetitions": 3,
            "controlRuns": 1,
            "degradedRuns": 1,
            "perRunWarmupFrames": args.warmup_frames,
            "perRunTimedFrames": args.bench_frames,
        },
        "overallPassed": overall_passed,
        "disturbedRun": disturbed_run,
        "disturbedReasons": disturbed_reasons,
        "controlWithinTolerance": control_within_tolerance,
        "controlToleranceCheck": {
            "medianToleranceMs": control_median_tol_ms,
            "p95ToleranceMs": control_p95_tol_ms,
            "findings": control_findings,
        },
        "degradedNegativeTest": {
            "fixture": "degraded",
            "regressionDetected": degraded_detected,
            "deltasVsBaseline": degraded_deltas,
            "findings": degraded_findings,
        },
        "aggregatedBaseline": aggregated_summary,
        "proposedThresholds": proposed_thresholds,
        "unavailableCounters": unavailable_counters,
        "runs": {
            "warmup": warmup_run,
            "repetitions": repetitions,
            "control": control_run,
            "degraded": degraded_run,
        },
    }

    full_report_path = out_dir / "performance-baseline-report.json"
    full_report_path.write_text(
        json.dumps(full_report, indent=2) + "\n", encoding="utf-8"
    )

    if args.summary_out is not None:
        compact_summary = {
            k: v for k, v in full_report.items() if k != "runs"
        }
        compact_summary["runs"] = {
            "warmup": strip_frame_arrays(warmup_run),
            "repetitions": [strip_frame_arrays(r) for r in repetitions],
            "control": strip_frame_arrays(control_run),
            "degraded": strip_frame_arrays(degraded_run),
        }
        args.summary_out.parent.mkdir(parents=True, exist_ok=True)
        args.summary_out.write_text(
            json.dumps(compact_summary, indent=2) + "\n", encoding="utf-8"
        )

    print("\n[perf-baseline] Summary:")
    print(f"  Overall Passed          : {overall_passed}")
    print(f"  Disturbed Run           : {disturbed_run}")
    if disturbed_reasons:
        for reason in disturbed_reasons:
            print(f"    - {reason}")
    print(
        f"  Baseline (3x + Control) : median={aggregated_summary['medianMs']}ms "
        f"(CV={aggregated_summary['interRunCvPercent']}%), "
        f"p95={aggregated_summary['p95Ms']}ms, "
        f"cpu_med={aggregated_summary['cpuProcessMedianMs']}ms, "
        f"vram={aggregated_summary['vramPeakMb']}MB, "
        f"draws={aggregated_summary['drawCallsMax']}"
    )
    print(f"  Control Within Tolerance: {control_within_tolerance}")
    print(
        f"  Degraded Detected       : {degraded_detected} "
        f"(deltas={degraded_deltas})"
    )
    print(
        f"  Proposed Thresholds     : maxMedian={proposed_max_median_ms}ms, "
        f"maxP95={proposed_max_p95_ms}ms, maxVram={proposed_max_vram_mb}MB, "
        f"maxDraws={proposed_max_draw_calls}"
    )
    print(f"  Full Report             : {full_report_path}")
    if args.summary_out is not None:
        print(f"  Compact Summary         : {args.summary_out.resolve()}")

    return 0 if overall_passed else 1


if __name__ == "__main__":
    sys.exit(main())
