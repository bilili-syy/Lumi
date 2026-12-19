#!/usr/bin/env python3
"""
Deterministic test sample generator for Section 7 of implementation_plan.md.

Generates H.264 / AAC / SDR / 30fps diagnostic MP4 test clips with:
- Left/Right saturated edge blocks (e.g. Left Red / Right Blue for Ambilight verification)
- Crisp top UP and bottom DOWN directional arrows (orientation & PICO vertical flip check)
- Exact 1:1 geometric circle (aspect ratio distortion check)
- Subtitle safe-area marker (crop check)
- Live FFmpeg timecode + synchronized 1-second audio beep pulses (A/V sync check)
- Supplementary edge cases: square, 90-deg rotation metadata, B/W flash, silent, corrupted.

Zero third-party Python dependencies (uses stdlib + ffmpeg/ffprobe).
"""

from __future__ import annotations

import hashlib
import json
import math
import os
import shutil
import struct
import subprocess
import sys
import tempfile
import zlib
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
SAMPLES_DIR = ROOT / "artifacts" / "samples"
STREAMING_SAMPLES_DIR = ROOT / "UnityProject" / "Assets" / "StreamingAssets" / "Samples"
DOCS_DIR = ROOT / "docs"
FONT_PATH = "C\\:/Windows/Fonts/arial.ttf"


def write_png_rgba(path: Path, width: int, height: int, rgba: bytearray) -> None:
    def chunk(tag: bytes, data: bytes) -> bytes:
        return (
            struct.pack(">I", len(data))
            + tag
            + data
            + struct.pack(">I", zlib.crc32(tag + data) & 0xFFFFFFFF)
        )

    stride = width * 4
    raw = bytearray()
    for y in range(height):
        raw.append(0)
        start = y * stride
        raw.extend(rgba[start : start + stride])

    ihdr = struct.pack(">IIBBBBB", width, height, 8, 6, 0, 0, 0)
    png = bytearray(b"\x89PNG\r\n\x1a\n")
    png.extend(chunk(b"IHDR", ihdr))
    png.extend(chunk(b"IDAT", zlib.compress(bytes(raw), level=6)))
    png.extend(chunk(b"IEND", b""))
    path.write_bytes(png)


def draw_rect(buf: bytearray, w: int, h: int, x0: int, y0: int, x1: int, y1: int, color: tuple[int, int, int, int]) -> None:
    x0 = max(0, min(w, x0))
    x1 = max(0, min(w, x1))
    y0 = max(0, min(h, y0))
    y1 = max(0, min(h, y1))
    if x1 <= x0 or y1 <= y0:
        return
    row = bytes(color) * (x1 - x0)
    for y in range(y0, y1):
        idx = (y * w + x0) * 4
        buf[idx : idx + len(row)] = row


def draw_circle_ring(
    buf: bytearray,
    w: int,
    h: int,
    cx: int,
    cy: int,
    radius: int,
    thickness: int,
    color: tuple[int, int, int, int],
) -> None:
    r_outer = radius + thickness / 2.0
    r_inner = max(0.0, radius - thickness / 2.0)
    r_outer2 = r_outer * r_outer
    r_inner2 = r_inner * r_inner
    y0 = max(0, int(cy - r_outer - 1))
    y1 = min(h, int(cy + r_outer + 2))
    x0 = max(0, int(cx - r_outer - 1))
    x1 = min(w, int(cx + r_outer + 2))
    c_bytes = bytes(color)
    for y in range(y0, y1):
        dy = y - cy
        dy2 = dy * dy
        row_base = y * w
        for x in range(x0, x1):
            dx = x - cx
            d2 = dx * dx + dy2
            if r_inner2 <= d2 <= r_outer2:
                idx = (row_base + x) * 4
                buf[idx : idx + 4] = c_bytes


def draw_arrow(
    buf: bytearray,
    w: int,
    h: int,
    cx: int,
    cy: int,
    size: int,
    pointing_up: bool,
    color: tuple[int, int, int, int],
) -> None:
    # Draw crisp triangle head + rectangular stem
    head_h = size // 2
    stem_h = size - head_h
    stem_w = max(8, size // 5)
    if pointing_up:
        top_y = cy - size // 2
        for dy in range(head_h):
            half_w = int((dy + 1) * (size * 0.55) / head_h)
            draw_rect(buf, w, h, cx - half_w, top_y + dy, cx + half_w, top_y + dy + 1, color)
        draw_rect(buf, w, h, cx - stem_w, top_y + head_h, cx + stem_w, top_y + size, color)
    else:
        bot_y = cy + size // 2
        for dy in range(head_h):
            half_w = int((dy + 1) * (size * 0.55) / head_h)
            y = bot_y - 1 - dy
            draw_rect(buf, w, h, cx - half_w, y, cx + half_w, y + 1, color)
        draw_rect(buf, w, h, cx - stem_w, bot_y - size, cx + stem_w, bot_y - head_h, color)


def build_diagnostic_plate(
    path: Path,
    width: int,
    height: int,
    left_rgb: tuple[int, int, int],
    right_rgb: tuple[int, int, int],
) -> None:
    # Dark neutral center background (#141820)
    buf = bytearray([20, 24, 32, 255] * (width * height))
    strip_w = max(80, int(width * 0.16))
    top_strip_h = max(36, int(height * 0.04))

    # Left and Right Ambilight color blocks
    draw_rect(buf, width, height, 0, 0, strip_w, height, (*left_rgb, 255))
    draw_rect(buf, width, height, width - strip_w, 0, width, height, (*right_rgb, 255))

    # Subtle top & bottom neutral accent bars to test full 4-side sampling
    draw_rect(buf, width, height, strip_w, 0, width - strip_w, top_strip_h, (245, 200, 66, 255))
    draw_rect(buf, width, height, strip_w, height - top_strip_h, width - strip_w, height, (46, 204, 180, 255))

    # White border frame inset 16px to verify zero edge clipping
    border = 6
    draw_rect(buf, width, height, 16, 16, width - 16, 16 + border, (255, 255, 255, 255))
    draw_rect(buf, width, height, 16, height - 16 - border, width - 16, height - 16, (255, 255, 255, 255))
    draw_rect(buf, width, height, 16, 16, 16 + border, height - 16, (255, 255, 255, 255))
    draw_rect(buf, width, height, width - 16 - border, 16, width - 16, height - 16, (255, 255, 255, 255))

    # Centered exact 1:1 circle + crosshair
    cx, cy = width // 2, height // 2
    radius = int(min(width, height) * 0.22)
    draw_circle_ring(buf, width, height, cx, cy, radius, 10, (255, 255, 255, 255))
    draw_rect(buf, width, height, cx - 2, cy - radius - 20, cx + 2, cy + radius + 20, (180, 190, 205, 255))
    draw_rect(buf, width, height, cx - radius - 20, cy - 2, cx + radius + 20, cy + 2, (180, 190, 205, 255))

    # Top UP arrow & Bottom DOWN arrow
    arrow_size = int(min(width, height) * 0.11)
    draw_arrow(buf, width, height, cx, int(height * 0.14), arrow_size, True, (255, 255, 255, 255))
    draw_arrow(buf, width, height, cx, int(height * 0.86), arrow_size, False, (255, 255, 255, 255))

    write_png_rgba(path, width, height, buf)


def run(cmd: list[str]) -> None:
    res = subprocess.run(cmd, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True)
    if res.returncode != 0:
        raise RuntimeError(f"Command failed ({res.returncode}): {' '.join(cmd)}\n{res.stderr}")


def encode_diagnostic_mp4(
    out_path: Path,
    width: int,
    height: int,
    duration: float,
    title: str,
    subtitle: str,
    left_rgb: tuple[int, int, int],
    right_rgb: tuple[int, int, int],
    tone_hz: int,
    silent: bool = False,
    display_rotation: int | None = None,
) -> None:
    with tempfile.TemporaryDirectory() as tmp:
        plate = Path(tmp) / "plate.png"
        build_diagnostic_plate(plate, width, height, left_rgb, right_rgb)

        font_big = max(36, int(min(width, height) * 0.055))
        font_mid = max(28, int(min(width, height) * 0.042))
        font_small = max(24, int(min(width, height) * 0.032))

        safe_title = title.replace(":", "\\:")
        safe_subtitle = subtitle.replace(":", "\\:")
        dot_s = max(36, int(min(width, height) * 0.06))
        dot_x = (width - dot_s) // 2
        dot_y = int(height * 0.60)
        vf = (
            f"drawtext=fontfile='{FONT_PATH}':text='{safe_title}':"
            f"fontcolor=white:fontsize={font_big}:x=(w-text_w)/2:y=h*0.24,"
            f"drawtext=fontfile='{FONT_PATH}':text='UP / TOP':"
            f"fontcolor=white:fontsize={font_small}:x=(w-text_w)/2:y=h*0.05,"
            f"drawtext=fontfile='{FONT_PATH}':text='TC %{{pts\\:hms}}  F=%{{n}}':"
            f"fontcolor=yellow:fontsize={font_mid}:x=(w-text_w)/2:y=h*0.50-text_h/2:"
            f"box=1:boxcolor=black@0.65:boxborderw=10,"
            f"drawbox=x={dot_x}:y={dot_y}:w={dot_s}:h={dot_s}:color=white:t=fill:enable='lt(mod(t,1),0.12)',"
            f"drawtext=fontfile='{FONT_PATH}':text='{safe_subtitle}':"
            f"fontcolor=white:fontsize={font_small}:x=(w-text_w)/2:y=h*0.74:"
            f"box=1:boxcolor=black@0.55:boxborderw=8,"
            f"drawtext=fontfile='{FONT_PATH}':text='DOWN / SUBTITLE SAFE':"
            f"fontcolor=white:fontsize={font_small}:x=(w-text_w)/2:y=h*0.92,"
            f"format=yuv420p"
        )

        cmd = [
            "ffmpeg",
            "-y",
            "-loop",
            "1",
            "-framerate",
            "30",
            "-i",
            str(plate),
        ]

        if not silent:
            # Synchronized 1-second beep (120ms pulse) + low bed tone for clear A/V sync verification
            ch = (
                f"0.45*sin(2*PI*{tone_hz}*t)*lt(mod(t,1),0.12)"
                f"+0.06*sin(2*PI*{tone_hz // 2}*t)"
            )
            cmd.extend(["-f", "lavfi", "-i", f"aevalsrc=exprs='{ch}|{ch}':s=48000:c=stereo:d={duration}"])

        cmd.extend(
            [
                "-t",
                str(duration),
                "-vf",
                vf,
                "-c:v",
                "libx264",
                "-profile:v",
                "high",
                "-level",
                "4.1",
                "-pix_fmt",
                "yuv420p",
                "-color_primaries",
                "bt709",
                "-color_trc",
                "bt709",
                "-colorspace",
                "bt709",
                "-r",
                "30",
                "-g",
                "30",
                "-crf",
                "20",
                "-movflags",
                "+faststart",
            ]
        )

        if silent:
            cmd.append("-an")
        else:
            cmd.extend(["-c:a", "aac", "-b:a", "128k", "-ar", "48000", "-ac", "2", "-shortest"])

        raw_out = out_path if display_rotation is None else Path(tmp) / "pre_rot.mp4"
        cmd.append(str(raw_out))
        run(cmd)

        if display_rotation is not None:
            # Remux with MP4 display rotation matrix metadata (no pixel re-encode)
            run(
                [
                    "ffmpeg",
                    "-y",
                    "-display_rotation",
                    str(display_rotation),
                    "-i",
                    str(raw_out),
                    "-c",
                    "copy",
                    "-movflags",
                    "+faststart",
                    str(out_path),
                ]
            )


def encode_bw_flash_mp4(out_path: Path, width: int = 1080, height: int = 1920, duration: float = 6.0) -> None:
    # Alternates 1s pure white (#FFFFFF) and 1s pure black (#000000) to test Ambilight decay & anti-flicker
    vf = (
        f"drawbox=x=0:y=0:w=iw:h=ih:color=white:t=fill:enable='lt(mod(t,2),1)',"
        f"drawtext=fontfile='{FONT_PATH}':text='05 BW FLASH TEST':"
        f"fontcolor=gray:fontsize=54:x=(w-text_w)/2:y=h*0.42,"
        f"drawtext=fontfile='{FONT_PATH}':text='TC %{{pts\\:hms}}':"
        f"fontcolor=gray:fontsize=46:x=(w-text_w)/2:y=h*0.52,"
        f"format=yuv420p"
    )
    run(
        [
            "ffmpeg",
            "-y",
            "-f",
            "lavfi",
            "-i",
            f"color=c=black:s={width}x{height}:r=30:d={duration}",
            "-f",
            "lavfi",
            "-i",
            f"aevalsrc=exprs='0.35*sin(2*PI*520*t)*lt(mod(t,2),0.12)|0.35*sin(2*PI*520*t)*lt(mod(t,2),0.12)':s=48000:c=stereo:d={duration}",
            "-vf",
            vf,
            "-c:v",
            "libx264",
            "-profile:v",
            "high",
            "-pix_fmt",
            "yuv420p",
            "-color_primaries",
            "bt709",
            "-color_trc",
            "bt709",
            "-colorspace",
            "bt709",
            "-r",
            "30",
            "-g",
            "30",
            "-crf",
            "20",
            "-c:a",
            "aac",
            "-b:a",
            "128k",
            "-movflags",
            "+faststart",
            "-shortest",
            str(out_path),
        ]
    )


def create_corrupted_mp4(out_path: Path, valid_src: Path) -> None:
    # Keep first 1024 bytes (valid ftyp header start) then inject broken bytes so players fail deterministically
    head = valid_src.read_bytes()[:1024]
    out_path.write_bytes(head + b"\x00\x00\x00\x20moovCORRUPTED_TEST_SAMPLE_TRUNCATED" * 16)


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(65536), b""):
            h.update(chunk)
    return h.hexdigest()


def probe_file(path: Path) -> dict:
    res = subprocess.run(
        [
            "ffprobe",
            "-v",
            "quiet",
            "-print_format",
            "json",
            "-show_format",
            "-show_streams",
            str(path),
        ],
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        text=True,
    )
    if res.returncode != 0:
        return {"error": res.stderr.strip() or f"ffprobe exit {res.returncode}"}
    return json.loads(res.stdout)


def main() -> int:
    SAMPLES_DIR.mkdir(parents=True, exist_ok=True)
    STREAMING_SAMPLES_DIR.mkdir(parents=True, exist_ok=True)
    DOCS_DIR.mkdir(parents=True, exist_ok=True)

    specs = [
        {
            "file": "sample_01_vertical_1080x1920.mp4",
            "role": "基线竖屏 9:16（左红右蓝溢光/方向/圆形/声画同步）",
            "bundle_m1": True,
            "fn": lambda p: encode_diagnostic_mp4(
                p, 1080, 1920, 8.0, "01 VERTICAL 9:16", "LEFT RED / RIGHT BLUE", (230, 42, 42), (30, 105, 255), 440
            ),
        },
        {
            "file": "sample_02_horizontal_1920x1080.mp4",
            "role": "基线横屏 16:9（左绿右橙溢光/切集清色/声画同步）",
            "bundle_m1": True,
            "fn": lambda p: encode_diagnostic_mp4(
                p, 1920, 1080, 8.0, "02 HORIZONTAL 16:9", "LEFT GREEN / RIGHT ORANGE", (24, 200, 100), (255, 122, 24), 660
            ),
        },
        {
            "file": "sample_03_square_1080x1080.mp4",
            "role": "补充方形 1:1（比例自适应与圆形不畸变）",
            "bundle_m1": True,
            "fn": lambda p: encode_diagnostic_mp4(
                p, 1080, 1080, 6.0, "03 SQUARE 1:1", "LEFT PURPLE / RIGHT CYAN", (168, 60, 240), (0, 200, 230), 550
            ),
        },
        {
            "file": "sample_04_rotated_90_metadata.mp4",
            "role": "补充旋转元数据（1920x1080 + 90° Display Matrix）",
            "bundle_m1": False,
            "fn": lambda p: encode_diagnostic_mp4(
                p,
                1920,
                1080,
                6.0,
                "04 ROTATED 90 META",
                "VERIFY ROTATION METADATA",
                (235, 64, 150),
                (50, 180, 255),
                494,
                display_rotation=90,
            ),
        },
        {
            "file": "sample_05_bw_flash.mp4",
            "role": "补充黑白交替（1s 白 / 1s 黑，测溢光黑场衰减与抗闪烁）",
            "bundle_m1": True,
            "fn": lambda p: encode_bw_flash_mp4(p, 1080, 1920, 6.0),
        },
        {
            "file": "sample_06_silent_1080x1920.mp4",
            "role": "补充无声竖屏（无音轨兼容与不报音频错）",
            "bundle_m1": False,
            "fn": lambda p: encode_diagnostic_mp4(
                p, 1080, 1920, 5.0, "06 SILENT VIDEO", "NO AUDIO STREAM", (240, 180, 20), (40, 120, 240), 440, silent=True
            ),
        },
        {
            "file": "sample_07_corrupted.mp4",
            "role": "补充损坏文件（T2 错误恢复与防崩溃测试）",
            "bundle_m1": False,
            "fn": lambda p: create_corrupted_mp4(p, SAMPLES_DIR / "sample_01_vertical_1080x1920.mp4"),
        },
    ]

    manifest_rows: list[str] = []
    json_entries: list[dict] = []

    for spec in specs:
        out_path = SAMPLES_DIR / spec["file"]
        print(f"Generating {spec['file']} ...")
        spec["fn"](out_path)
        digest = sha256_file(out_path)
        size_kb = out_path.stat().st_size / 1024.0
        probe = probe_file(out_path)

        v_summary = "损坏/不可解析"
        a_summary = "无"
        rot_summary = "0°"
        if "streams" in probe:
            v_streams = [s for s in probe["streams"] if s.get("codec_type") == "video"]
            a_streams = [s for s in probe["streams"] if s.get("codec_type") == "audio"]
            if v_streams:
                vs = v_streams[0]
                v_summary = (
                    f"{vs.get('codec_name')}/{vs.get('pix_fmt')} "
                    f"{vs.get('width')}x{vs.get('height')} @ {vs.get('r_frame_rate')}fps"
                )
                for sd in vs.get("side_data_list", []):
                    if "rotation" in sd:
                        rot_summary = f"{sd['rotation']}°"
            if a_streams:
                as_ = a_streams[0]
                a_summary = f"{as_.get('codec_name')} {as_.get('sample_rate')}Hz {as_.get('channels')}ch"

        if spec["bundle_m1"]:
            shutil.copy2(out_path, STREAMING_SAMPLES_DIR / spec["file"])

        manifest_rows.append(
            f"| `{spec['file']}` | {spec['role']} | {v_summary} | {a_summary} | {rot_summary} | "
            f"{size_kb:.1f} KB | {'是' if spec['bundle_m1'] else '否（外部导入测试）'} | `{digest[:16]}...` |"
        )
        json_entries.append(
            {
                "file": spec["file"],
                "role": spec["role"],
                "bundledInM1": spec["bundle_m1"],
                "sizeBytes": out_path.stat().st_size,
                "sha256": digest,
                "video": v_summary,
                "audio": a_summary,
                "rotation": rot_summary,
            }
        )

    # Write machine-readable manifest for StreamingAssets & artifacts
    (SAMPLES_DIR / "manifest.json").write_text(
        json.dumps({"samples": json_entries}, indent=2, ensure_ascii=False) + "\n", encoding="utf-8"
    )
    bundled_manifest = [e for e in json_entries if e["bundledInM1"]]
    (STREAMING_SAMPLES_DIR / "samples_index.json").write_text(
        json.dumps({"samples": bundled_manifest}, indent=2, ensure_ascii=False) + "\n", encoding="utf-8"
    )

    md = [
        "# 固定测试样片清单（第 7 节）",
        "",
        "所有样片由 `tools/generate_samples.py` 通过本机 FFmpeg 8.1.2 确定性生成，拥有完整分发权，无外部版权风险。",
        "",
        "## 复现命令",
        "",
        "```powershell",
        "python tools/generate_samples.py",
        "```",
        "",
        "## 样片规格与校验值",
        "",
        "| 文件名 | 用途 | 视频流 | 音频流 | 旋转元数据 | 体积 | 随 M1 内置 | SHA-256（前 16 位） |",
        "| --- | --- | --- | --- | --- | --- | --- | --- |",
        *manifest_rows,
        "",
        "## 完整 SHA-256 校验值",
        "",
        "```text",
        *[f"{e['sha256']}  artifacts/samples/{e['file']}" for e in json_entries],
        "```",
        "",
        "> 说明：HEVC、4K、60 fps、HDR 样片按第 7 节要求在真机到位后的专项测试阶段分开生成并按机型/解码器单列结果。",
        "",
    ]
    (DOCS_DIR / "samples-manifest.md").write_text("\n".join(md), encoding="utf-8")
    print("All samples and docs/samples-manifest.md generated successfully.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
