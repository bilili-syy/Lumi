#!/usr/bin/env python3
"""
Repeatable Performance Baseline Runner for PhotonDouyinXR.

Runs the Unity PlayMode PerformanceBaselineBenchmarks suite N times (default: 5),
captures static asset footprint and machine/URP settings, and aggregates median,
min, max, IQR, spread, mean, and CV% across runs into summary.json and summary.csv.

Usage:
    python tools/run_perf_baseline.py --runs 5
    python tools/run_perf_baseline.py --aggregate-only --output-dir artifacts/perf-baseline
"""

from __future__ import annotations

import argparse
import csv
import json
import math
import os
import platform
import re
import shutil
import statistics
import subprocess
import sys
import time
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

ROOT = Path(__file__).resolve().parent.parent
DEFAULT_EDITOR = Path(r"E:\Unity\Editors\6000.3.30f1\Editor\Unity.exe")
DEFAULT_OUTPUT_DIR = ROOT / "artifacts" / "perf-baseline"


def run_cmd_capture(cmd: list[str], timeout: int = 15) -> str:
    try:
        res = subprocess.run(
            cmd,
            cwd=str(ROOT),
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            text=True,
            errors="replace",
            timeout=timeout,
        )
        if res.returncode == 0:
            return res.stdout.strip()
    except Exception:
        pass
    return ""


def collect_machine_info(editor_path: Path) -> dict[str, Any]:
    info: dict[str, Any] = {
        "os": platform.platform(),
        "python": platform.python_version(),
        "editorPath": str(editor_path),
        "gitBranch": run_cmd_capture(["git", "branch", "--show-current"]),
        "gitCommit": run_cmd_capture(["git", "rev-parse", "--short", "HEAD"]),
        "gitDirty": bool(run_cmd_capture(["git", "status", "--porcelain"])),
        "utcCapturedAt": datetime.now(timezone.utc).isoformat(),
    }
    if os.name == "nt":
        ps = (
            "$cpu = Get-CimInstance Win32_Processor | Select-Object -First 1 Name,NumberOfCores,NumberOfLogicalProcessors;"
            "$gpus = @(Get-CimInstance Win32_VideoController | Select-Object -ExpandProperty Name);"
            "$ram = [math]::Round((Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory / 1GB, 2);"
            "@{cpu=$cpu.Name;cores=$cpu.NumberOfCores;threads=$cpu.NumberOfLogicalProcessors;ramGB=$ram;gpus=$gpus} | ConvertTo-Json -Compress"
        )
        raw = run_cmd_capture(["pwsh", "-NoProfile", "-Command", ps], timeout=20)
        if raw:
            try:
                info["hardware"] = json.loads(raw)
            except json.JSONDecodeError:
                info["hardwareRaw"] = raw

    urp_path = ROOT / "UnityProject" / "Assets" / "Settings" / "PhotonURPAsset.asset"
    if urp_path.exists():
        text = urp_path.read_text(encoding="utf-8", errors="replace")
        urp_cfg: dict[str, Any] = {}
        for key in (
            "m_MSAA",
            "m_RenderScale",
            "m_SupportsHDR",
            "m_UseSRPBatcher",
            "m_MainLightShadowsSupported",
            "m_AdditionalLightShadowsSupported",
            "m_RequireDepthTexture",
            "m_RequireOpaqueTexture",
            "m_UseAdaptivePerformance",
        ):
            m = re.search(rf"^\s*{re.escape(key)}:\s*([^\r\n]+)", text, re.MULTILINE)
            if m:
                urp_cfg[key] = m.group(1).strip()
        info["urpSettings"] = urp_cfg
    return info


def dir_size_bytes(path: Path, exclude_exts: tuple[str, ...] = (".meta",)) -> tuple[int, int]:
    if not path.exists():
        return 0, 0
    total = 0
    count = 0
    for f in path.rglob("*"):
        if f.is_file() and f.suffix.lower() not in exclude_exts:
            total += f.stat().st_size
            count += 1
    return total, count


def collect_asset_footprint() -> dict[str, Any]:
    assets = ROOT / "UnityProject" / "Assets"
    total_bytes, total_files = dir_size_bytes(assets)
    env_tex_bytes, env_tex_count = dir_size_bytes(assets / "Textures" / "Environments")
    env_mat_bytes, env_mat_count = dir_size_bytes(assets / "Materials" / "Environments")
    samples_bytes, samples_count = dir_size_bytes(assets / "StreamingAssets" / "Samples")
    shaders_bytes, shaders_count = dir_size_bytes(assets / "Shaders")
    scripts_bytes, scripts_count = dir_size_bytes(assets / "Scripts")
    scene_file = assets / "Scenes" / "MinimalPlayer.unity"
    scene_bytes = scene_file.stat().st_size if scene_file.exists() else 0

    all_files = [
        (f.stat().st_size, f.relative_to(ROOT).as_posix())
        for f in assets.rglob("*")
        if f.is_file() and f.suffix.lower() != ".meta"
    ]
    all_files.sort(key=lambda x: x[0], reverse=True)
    top10 = [
        {"path": p, "sizeMB": round(sz / (1024 * 1024), 3)}
        for sz, p in all_files[:10]
    ]

    return {
        "totalAssetsMB": round(total_bytes / (1024 * 1024), 3),
        "totalAssetFiles": total_files,
        "environmentTexturesMB": round(env_tex_bytes / (1024 * 1024), 3),
        "environmentTextureFiles": env_tex_count,
        "environmentMeshesAndMaterialsMB": round(env_mat_bytes / (1024 * 1024), 3),
        "environmentMeshAndMaterialFiles": env_mat_count,
        "minimalPlayerSceneMB": round(scene_bytes / (1024 * 1024), 3),
        "streamingSamplesMB": round(samples_bytes / (1024 * 1024), 3),
        "streamingSampleFiles": samples_count,
        "shaderFiles": shaders_count,
        "shaderKB": round(shaders_bytes / 1024, 1),
        "runtimeScriptFiles": scripts_count,
        "runtimeScriptKB": round(scripts_bytes / 1024, 1),
        "top10LargestAssets": top10,
    }


def quantile(sorted_vals: list[float], q: float) -> float:
    if not sorted_vals:
        return 0.0
    if len(sorted_vals) == 1:
        return sorted_vals[0]
    pos = (len(sorted_vals) - 1) * q
    lo = int(math.floor(pos))
    hi = int(math.ceil(pos))
    if lo == hi:
        return sorted_vals[lo]
    return sorted_vals[lo] + (sorted_vals[hi] - sorted_vals[lo]) * (pos - lo)


def summarize_values(vals: list[float]) -> dict[str, Any]:
    s = sorted(vals)
    med = statistics.median(s)
    mn = s[0]
    mx = s[-1]
    q1 = quantile(s, 0.25)
    q3 = quantile(s, 0.75)
    mean = statistics.mean(s)
    stdev = statistics.stdev(s) if len(s) > 1 else 0.0
    cv_pct = (stdev / mean * 100.0) if abs(mean) > 1e-9 else 0.0
    return {
        "n": len(s),
        "median": round(med, 4),
        "min": round(mn, 4),
        "max": round(mx, 4),
        "spread": round(mx - mn, 4),
        "q1": round(q1, 4),
        "q3": round(q3, 4),
        "iqr": round(q3 - q1, 4),
        "mean": round(mean, 4),
        "stdev": round(stdev, 4),
        "cvPct": round(cv_pct, 2),
        "values": [round(v, 4) for v in vals],
    }


def run_single_iteration(
    run_idx: int,
    editor_path: Path,
    unity_cli: str,
    test_filter: str,
    out_dir: Path,
    timeout_sec: int,
) -> Path:
    json_out = out_dir / f"run_{run_idx:02d}.json"
    xml_out = out_dir / f"test_{run_idx:02d}.xml"
    if json_out.exists():
        json_out.unlink()

    env = os.environ.copy()
    env["PHOTON_PERF_OUT"] = str(json_out)
    env["PHOTON_PERF_RUN_INDEX"] = str(run_idx)

    cmd = [
        unity_cli,
        "test",
        str(ROOT / "UnityProject"),
        "--editor-path",
        str(editor_path),
        "--mode",
        "PlayMode",
        "--filter",
        test_filter,
        "--output",
        str(xml_out),
        "--no-banner",
    ]
    t0 = time.perf_counter()
    print(f"[Run {run_idx}] Starting Unity PlayMode benchmark ({test_filter})...", flush=True)
    res = subprocess.run(
        cmd,
        cwd=str(ROOT),
        env=env,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        text=True,
        errors="replace",
        timeout=timeout_sec,
    )
    elapsed = time.perf_counter() - t0
    if res.returncode != 0 or not json_out.exists():
        print(f"[Run {run_idx}] FAILED (exit={res.returncode}, {elapsed:.1f}s)", file=sys.stderr)
        if res.stdout:
            print("--- STDOUT ---\n" + res.stdout[-4000:], file=sys.stderr)
        if res.stderr:
            print("--- STDERR ---\n" + res.stderr[-4000:], file=sys.stderr)
        raise RuntimeError(f"Benchmark run {run_idx} failed (exit={res.returncode})")

    print(f"[Run {run_idx}] Completed in {elapsed:.1f}s -> {json_out.name}", flush=True)
    return json_out


def aggregate_runs(out_dir: Path, editor_path: Path, run_files: list[Path] | None = None) -> dict[str, Any]:
    selected_files = list(run_files) if run_files is not None else sorted(out_dir.glob("run_*.json"))
    if not selected_files:
        raise RuntimeError(f"No run_*.json files found in {out_dir}")

    runs_data = [json.loads(p.read_text(encoding="utf-8-sig")) for p in selected_files]
    runs_data.sort(key=lambda r: r.get("runIndex", 0))

    workload_order: list[str] = []
    workload_desc: dict[str, str] = {}
    metric_order: dict[str, list[str]] = {}
    metric_units: dict[tuple[str, str], str] = {}
    metric_series: dict[tuple[str, str], list[float]] = {}

    for run in runs_data:
        for wl in run.get("workloads", []):
            wname = wl["name"]
            if wname not in workload_order:
                workload_order.append(wname)
                workload_desc[wname] = wl.get("description", "")
                metric_order[wname] = []
            for m in wl.get("metrics", []):
                mkey = m["key"]
                if mkey not in metric_order[wname]:
                    metric_order[wname].append(mkey)
                metric_units[(wname, mkey)] = m.get("unit", "")
                metric_series.setdefault((wname, mkey), []).append(float(m["value"]))

    aggregated_workloads = []
    csv_rows = []
    for wname in workload_order:
        metrics_out = []
        for mkey in metric_order[wname]:
            vals = metric_series[(wname, mkey)]
            stats = summarize_values(vals)
            unit = metric_units[(wname, mkey)]
            entry = {"key": mkey, "unit": unit, **stats}
            metrics_out.append(entry)
            csv_rows.append(
                {
                    "workload": wname,
                    "metric": mkey,
                    "unit": unit,
                    "n": stats["n"],
                    "median": stats["median"],
                    "min": stats["min"],
                    "max": stats["max"],
                    "spread": stats["spread"],
                    "iqr": stats["iqr"],
                    "mean": stats["mean"],
                    "cv_pct": stats["cvPct"],
                }
            )
        aggregated_workloads.append(
            {
                "name": wname,
                "description": workload_desc[wname],
                "metrics": metrics_out,
            }
        )

    first_run = runs_data[0]
    summary = {
        "schemaVersion": 1,
        "runCount": len(runs_data),
        "machine": collect_machine_info(editor_path),
        "runtimeSettings": {
            "unityVersion": first_run.get("unityVersion"),
            "graphicsDeviceName": first_run.get("graphicsDeviceName"),
            "graphicsDeviceType": first_run.get("graphicsDeviceType"),
            "screenWidth": first_run.get("screenWidth"),
            "screenHeight": first_run.get("screenHeight"),
            "vSyncCount": first_run.get("vSyncCount"),
            "targetFrameRate": first_run.get("targetFrameRate"),
            "isBatchMode": first_run.get("isBatchMode"),
        },
        "staticAssetFootprint": collect_asset_footprint(),
        "workloads": aggregated_workloads,
    }

    summary_json = out_dir / "summary.json"
    summary_json.write_text(json.dumps(summary, indent=2, ensure_ascii=False), encoding="utf-8")

    summary_csv = out_dir / "summary.csv"
    with summary_csv.open("w", newline="", encoding="utf-8") as fh:
        writer = csv.DictWriter(
            fh,
            fieldnames=["workload", "metric", "unit", "n", "median", "min", "max", "spread", "iqr", "mean", "cv_pct"],
        )
        writer.writeheader()
        writer.writerows(csv_rows)

    print("\n=== Performance Baseline Summary (n=%d runs) ===" % len(runs_data))
    for wl in aggregated_workloads:
        print(f"\n[{wl['name']}] {wl['description']}")
        print(f"  {'Metric':<36} {'Median':>10} {'Min..Max':>22} {'IQR':>10} {'CV%':>7} {'Unit'}")
        for m in wl["metrics"]:
            rng = f"{m['min']:.2f}..{m['max']:.2f}"
            print(
                f"  {m['key']:<36} {m['median']:>10.2f} {rng:>22} {m['iqr']:>10.2f} {m['cvPct']:>6.1f}% {m['unit']}"
            )
    print(f"\nSaved: {summary_json}")
    print(f"Saved: {summary_csv}")
    return summary


def main() -> int:
    parser = argparse.ArgumentParser(description="Run PhotonDouyinXR PlayMode performance baseline N times.")
    parser.add_argument("--runs", type=int, default=5, help="Number of independent runs (default: 5)")
    parser.add_argument(
        "--editor-path",
        type=Path,
        default=Path(os.environ.get("UNITY_EDITOR_PATH", str(DEFAULT_EDITOR))),
        help="Path to Unity.exe",
    )
    parser.add_argument("--output-dir", type=Path, default=DEFAULT_OUTPUT_DIR, help="Output directory for run JSON/CSV")
    parser.add_argument(
        "--filter",
        type=str,
        default="PerformanceBaselineBenchmarks",
        help="PlayMode test filter",
    )
    parser.add_argument("--timeout", type=int, default=300, help="Per-run timeout in seconds")
    parser.add_argument("--aggregate-only", action="store_true", help="Only aggregate existing run_*.json files")
    args = parser.parse_args()

    out_dir = args.output_dir if args.output_dir.is_absolute() else (ROOT / args.output_dir)
    out_dir.mkdir(parents=True, exist_ok=True)

    produced_files: list[Path] | None = None
    if not args.aggregate_only:
        if args.runs <= 0:
            print(f"ERROR: --runs must be a positive integer (got {args.runs}).", file=sys.stderr)
            return 2
        unity_cli = shutil.which("unity")
        if not unity_cli:
            print("ERROR: 'unity' CLI not found on PATH.", file=sys.stderr)
            return 2
        if not args.editor_path.exists():
            print(f"ERROR: Unity Editor not found at {args.editor_path}", file=sys.stderr)
            return 2
        produced_files = []
        for i in range(1, args.runs + 1):
            produced_files.append(
                run_single_iteration(i, args.editor_path, unity_cli, args.filter, out_dir, args.timeout)
            )

    aggregate_runs(out_dir, args.editor_path, run_files=produced_files)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
