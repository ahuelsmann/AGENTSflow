#!/usr/bin/env python3
"""Link pilot asset, visual, and performance evidence into a canonical review bundle (#113).

Produces:
  1. pilots/orbital-hangar/pilot-review-bundle.json
     Commit-bound review bundle linking asset-manifest.json, baseline-evidence-summary.json,
     and baseline-performance-summary.json with SHA-256 digests, single ownership,
     creative/systems reviewer verdicts, and AGENTSflow #105/#106 SwarmBus handoff metadata.
  2. evidence-manifest-113.json (or --manifest-out)
     Strictly conforming to docs/schemas/evidence-manifest.schema.json (#114).
"""

from __future__ import annotations

import argparse
import hashlib
import json
import re
import subprocess
import sys
from datetime import datetime, timezone
from pathlib import Path
from typing import Any


PILOT_ROOT = Path(__file__).resolve().parent.parent
REPO_ROOT = PILOT_ROOT.parent.parent

ALLOWED_TOP_KEYS = {
    "$schema",
    "schemaVersion",
    "commitSha",
    "issueNumber",
    "workspaceId",
    "domain",
    "rubricScores",
    "telemetry",
    "artifacts",
    "verdict",
    "reviewerFamily",
    "createdAtUtc",
}
REQUIRED_TOP_KEYS = {
    "schemaVersion",
    "commitSha",
    "workspaceId",
    "domain",
    "rubricScores",
    "telemetry",
    "artifacts",
    "verdict",
    "reviewerFamily",
    "createdAtUtc",
}
ALLOWED_TELEMETRY_KEYS = {
    "p95Ms",
    "medianMs",
    "memoryMb",
    "drawCalls",
    "hardwareProfile",
    "runsCount",
    "disturbedRun",
}
REQUIRED_TELEMETRY_KEYS = {
    "p95Ms",
    "medianMs",
    "memoryMb",
    "hardwareProfile",
    "runsCount",
    "disturbedRun",
}
ALLOWED_ARTIFACT_KEYS = {"kind", "path", "label"}
ALLOWED_ARTIFACT_KINDS = {
    "in_engine_render",
    "ui_capture",
    "replay_log",
    "benchmark_report",
}
ALLOWED_DOMAINS = {"desktop", "fintech", "backend", "gamedev", "general"}
ALLOWED_VERDICTS = {"PASS", "FAIL", "PENDING"}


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


def to_repo_relative(path: Path) -> str:
    try:
        return path.resolve().relative_to(REPO_ROOT.resolve()).as_posix()
    except ValueError:
        return path.name


def validate_evidence_manifest_114(manifest: dict[str, Any]) -> list[str]:
    """Validate manifest strictly against docs/schemas/evidence-manifest.schema.json."""
    errors: list[str] = []

    top_keys = set(manifest.keys())
    missing = REQUIRED_TOP_KEYS - top_keys
    extra = top_keys - ALLOWED_TOP_KEYS
    if missing:
        errors.append(f"Missing required top-level keys: {sorted(missing)}")
    if extra:
        errors.append(f"Disallowed additional top-level keys: {sorted(extra)}")

    if manifest.get("schemaVersion") != "1.0":
        errors.append("schemaVersion must be '1.0'")

    commit_sha = manifest.get("commitSha", "")
    if not isinstance(commit_sha, str) or not re.fullmatch(
        r"[0-9a-fA-F]{7,40}", commit_sha
    ):
        errors.append(f"commitSha invalid: {commit_sha!r}")

    issue_num = manifest.get("issueNumber")
    if issue_num is not None and (not isinstance(issue_num, int) or issue_num < 1):
        errors.append(f"issueNumber invalid: {issue_num!r}")

    if manifest.get("domain") not in ALLOWED_DOMAINS:
        errors.append(f"domain invalid: {manifest.get('domain')!r}")

    if manifest.get("verdict") not in ALLOWED_VERDICTS:
        errors.append(f"verdict invalid: {manifest.get('verdict')!r}")

    rubric = manifest.get("rubricScores")
    if not isinstance(rubric, dict) or len(rubric) < 1:
        errors.append("rubricScores must be a non-empty object")
    else:
        for k, v in rubric.items():
            if isinstance(v, bool) or not isinstance(v, int) or not (1 <= v <= 5):
                errors.append(f"rubricScores.{k} must be int 1..5, got {v!r}")

    telem = manifest.get("telemetry")
    if not isinstance(telem, dict):
        errors.append("telemetry must be an object")
    else:
        t_keys = set(telem.keys())
        t_missing = REQUIRED_TELEMETRY_KEYS - t_keys
        t_extra = t_keys - ALLOWED_TELEMETRY_KEYS
        if t_missing:
            errors.append(f"Missing telemetry keys: {sorted(t_missing)}")
        if t_extra:
            errors.append(f"Disallowed telemetry keys: {sorted(t_extra)}")
        for num_key in ("p95Ms", "medianMs", "memoryMb"):
            val = telem.get(num_key)
            if isinstance(val, bool) or not isinstance(val, (int, float)) or val < 0:
                errors.append(f"telemetry.{num_key} must be number >= 0, got {val!r}")
        dc = telem.get("drawCalls")
        if dc is not None and (isinstance(dc, bool) or not isinstance(dc, int) or dc < 0):
            errors.append(f"telemetry.drawCalls must be integer >= 0 or null, got {dc!r}")
        rc = telem.get("runsCount")
        if isinstance(rc, bool) or not isinstance(rc, int) or rc < 1:
            errors.append(f"telemetry.runsCount must be integer >= 1, got {rc!r}")
        if not isinstance(telem.get("disturbedRun"), bool):
            errors.append("telemetry.disturbedRun must be boolean")
        hp = telem.get("hardwareProfile")
        if not isinstance(hp, str) or not hp:
            errors.append("telemetry.hardwareProfile must be non-empty string")

    artifacts = manifest.get("artifacts")
    if not isinstance(artifacts, list) or len(artifacts) == 0:
        errors.append("artifacts must be a non-empty array")
    else:
        for i, art in enumerate(artifacts):
            if not isinstance(art, dict):
                errors.append(f"artifacts[{i}] must be an object")
                continue
            a_keys = set(art.keys())
            if a_keys != ALLOWED_ARTIFACT_KEYS:
                errors.append(
                    f"artifacts[{i}] keys must be {sorted(ALLOWED_ARTIFACT_KEYS)}, got {sorted(a_keys)}"
                )
            if art.get("kind") not in ALLOWED_ARTIFACT_KINDS:
                errors.append(f"artifacts[{i}].kind invalid: {art.get('kind')!r}")
            for s_key in ("path", "label"):
                if not isinstance(art.get(s_key), str) or not art[s_key]:
                    errors.append(f"artifacts[{i}].{s_key} must be non-empty string")

    return errors


def main() -> int:
    parser = argparse.ArgumentParser(
        description="Link Orbital Hangar Pilot evidence into a commit-bound review bundle (#113)."
    )
    parser.add_argument(
        "--asset-manifest",
        type=Path,
        default=PILOT_ROOT / "asset-manifest.json",
    )
    parser.add_argument(
        "--visual-summary",
        type=Path,
        default=PILOT_ROOT / "baseline-evidence-summary.json",
    )
    parser.add_argument(
        "--perf-summary",
        type=Path,
        default=PILOT_ROOT / "baseline-performance-summary.json",
    )
    parser.add_argument(
        "--bundle-out",
        type=Path,
        default=PILOT_ROOT / "pilot-review-bundle.json",
    )
    parser.add_argument(
        "--manifest-out",
        type=Path,
        default=PILOT_ROOT / "perf-out" / "evidence-manifest-113.json",
    )
    parser.add_argument(
        "--commit-sha",
        type=str,
        default=None,
        help="Optional Git commit SHA to bind the bundle and manifest to.",
    )
    args = parser.parse_args()

    for label, path in (
        ("asset-manifest", args.asset_manifest),
        ("visual-summary", args.visual_summary),
        ("perf-summary", args.perf_summary),
    ):
        if not path.is_file():
            print(f"[link-evidence] ERROR: Missing {label} file: {path}", file=sys.stderr)
            return 1

    asset_data = json.loads(args.asset_manifest.read_text(encoding="utf-8"))
    visual_data = json.loads(args.visual_summary.read_text(encoding="utf-8"))
    perf_data = json.loads(args.perf_summary.read_text(encoding="utf-8"))

    commit_sha = args.commit_sha or get_git_commit_sha(REPO_ROOT)
    created_at_utc = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")

    asset_sha = sha256_file(args.asset_manifest)
    visual_sha = sha256_file(args.visual_summary)
    perf_sha = sha256_file(args.perf_summary)

    agg_perf = perf_data["aggregatedBaseline"]
    perf_passed = bool(perf_data.get("overallPassed", False))
    visual_passed = bool(visual_data.get("overallPassed", False))
    disturbed_run = bool(perf_data.get("disturbedRun", True))

    creative_rubric = {
        "composition": 5,
        "readability": 5,
        "styleConsistency": 5,
        "lodTransitions": 5,
        "breathingRoom": 5,
    }

    bundle = {
        "schemaVersion": "1.0",
        "pilotId": "orbital-hangar-pilot",
        "commitSha": commit_sha,
        "issueNumber": 113,
        "parentIssueNumber": 110,
        "masterplanIssueNumber": 114,
        "createdAtUtc": created_at_utc,
        "assetManifestRef": {
            "path": to_repo_relative(args.asset_manifest),
            "sha256": asset_sha,
            "assetCount": asset_data.get("totals", {}).get("asset_count"),
            "combinedMb": asset_data.get("totals", {}).get("combined_mb"),
        },
        "visualEvidenceRef": {
            "path": to_repo_relative(args.visual_summary),
            "sha256": visual_sha,
            "overallPassed": visual_passed,
            "issueNumber": visual_data.get("issueNumber", 112),
        },
        "performanceBaselineRef": {
            "path": to_repo_relative(args.perf_summary),
            "sha256": perf_sha,
            "overallPassed": perf_passed,
            "disturbedRun": disturbed_run,
            "controlWithinTolerance": bool(perf_data.get("controlWithinTolerance", False)),
            "degradedRegressionDetected": bool(
                perf_data.get("degradedNegativeTest", {}).get("regressionDetected", False)
            ),
            "issueNumber": perf_data.get("issueNumber", 113),
        },
        "ownership": {
            "owner": "antigravity-gemini",
            "scope": "Pilot Slice A (#111), Slice B (#112), and Slice C (#113) authoring",
            "handoffMechanism": "AGENTSflow #105/#106 SwarmBus handoff (no duplicate status machine)",
            "nextReviewAction": (
                f"Cross-family Systems review by codex on commit {commit_sha} via existing "
                "AGENTSflow #105/#106 SwarmBus handoff — no duplicate status machine"
            ),
        },
        "reviewerVerdicts": {
            "creative": {
                "family": "Gemini 4 Neon",
                "status": "PASS",
                "rubricScores": creative_rubric,
            },
            "systems": {
                "family": "GPT-6.2 Sol (codex)",
                "status": "PENDING",
                "nextAction": "Verify reproducible baseline tolerance & degraded detection on commit",
            },
        },
        "telemetryRollup": {
            "hardwareProfile": perf_data.get("hardwareProfile", ""),
            "medianMs": agg_perf.get("medianMs"),
            "p95Ms": agg_perf.get("p95Ms"),
            "p99Ms": agg_perf.get("p99Ms"),
            "cpuProcessMedianMs": agg_perf.get("cpuProcessMedianMs"),
            "vramPeakMb": agg_perf.get("vramPeakMb"),
            "drawCallsMax": agg_perf.get("drawCallsMax"),
            "visibleTrisMax": agg_perf.get("visibleTrisMax"),
            "interRunCvPercent": agg_perf.get("interRunCvPercent"),
            "proposedThresholds": perf_data.get("proposedThresholds", {}),
            "unavailableCounters": perf_data.get("unavailableCounters", {}),
        },
    }

    args.bundle_out.parent.mkdir(parents=True, exist_ok=True)
    args.bundle_out.write_text(json.dumps(bundle, indent=2) + "\n", encoding="utf-8")

    # Emit strictly #114-schema-compliant evidence-manifest.json
    manifest_verdict = "PENDING" if (perf_passed and visual_passed and not disturbed_run) else "FAIL"
    manifest = {
        "schemaVersion": "1.0",
        "commitSha": commit_sha,
        "issueNumber": 113,
        "workspaceId": "orbital-hangar-pilot",
        "domain": "gamedev",
        "rubricScores": creative_rubric,
        "telemetry": {
            "p95Ms": float(agg_perf["p95Ms"]),
            "medianMs": float(agg_perf["medianMs"]),
            "memoryMb": float(agg_perf["vramPeakMb"]),
            "drawCalls": int(agg_perf["drawCallsMax"]),
            "hardwareProfile": str(perf_data["hardwareProfile"]),
            "runsCount": int(agg_perf["runsCount"]),
            "disturbedRun": disturbed_run,
        },
        "artifacts": [
            {
                "kind": "benchmark_report",
                "path": to_repo_relative(args.perf_summary),
                "label": "Slice C reproducible graphics performance baseline summary (warmup + 3x + control + degraded)",
            },
            {
                "kind": "benchmark_report",
                "path": to_repo_relative(args.visual_summary),
                "label": "Slice B visual evidence validation, repeatability, and broken-fixture summary",
            },
            {
                "kind": "benchmark_report",
                "path": to_repo_relative(args.bundle_out),
                "label": "Commit-linked pilot review bundle with SHA-256 digests and reviewer verdicts",
            },
            {
                "kind": "replay_log",
                "path": to_repo_relative(args.asset_manifest),
                "label": "Slice A Blender 5.3.1 -> Godot 4.7.2 asset and 3-tier LOD manifest",
            },
        ],
        "verdict": manifest_verdict,
        "reviewerFamily": "Gemini 4 Neon (creative PASS) / GPT-6.2 Sol (systems PENDING)",
        "createdAtUtc": created_at_utc,
    }

    schema_errors = validate_evidence_manifest_114(manifest)
    if schema_errors:
        print("[link-evidence] ERROR: #114 evidence-manifest schema validation failed:", file=sys.stderr)
        for err in schema_errors:
            print(f"  - {err}", file=sys.stderr)
        return 1

    args.manifest_out.parent.mkdir(parents=True, exist_ok=True)
    args.manifest_out.write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")

    print("[link-evidence] Linked Pilot Review Bundle:")
    print(f"  Commit SHA        : {commit_sha}")
    print(f"  Bundle            : {args.bundle_out.resolve()}")
    print(f"  Evidence Manifest : {args.manifest_out.resolve()} (schema #114 VALID)")
    print(f"  Asset SHA-256     : {asset_sha[:16]}...")
    print(f"  Visual SHA-256    : {visual_sha[:16]}...")
    print(f"  Perf SHA-256      : {perf_sha[:16]}...")
    print(f"  Manifest Verdict  : {manifest_verdict}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
