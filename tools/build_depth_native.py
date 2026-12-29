#!/usr/bin/env python3
"""Build, verify, and deploy PhotonDouyinXR native depth inference libraries.

Targets:
  1. Host unit tests: test_depth_stabilizer.exe (MinGW g++)
  2. Android arm64-v8a: libphoton_depth.so (Unity NDK r27c + CMake + Ninja + prebuilt MNN 3.6.2)
  3. Windows x86_64: photon_depth.dll (MinGW g++ + official onnxruntime_c_api.h dynamic loader)
  4. Deploy plugins into UnityProject/Assets/Plugins/Android/libs/arm64-v8a and x86_64
  5. Optional end-to-end real ONNX inference smoke test when zipdepth_320x192.onnx is present
"""

from __future__ import annotations

import argparse
import hashlib
import os
import platform
import shutil
import subprocess
import sys
import urllib.request
import uuid
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parent.parent
NATIVE_DIR = REPO_ROOT / "AndroidPlugin" / "depth-native"
BUILD_ROOT = NATIVE_DIR / "build"

DEFAULT_UNITY_ANDROID_ROOT = Path(
    r"E:\Unity\Editors\6000.3.30f1\Editor\Data\PlaybackEngines\AndroidPlayer"
)
DEFAULT_NDK = DEFAULT_UNITY_ANDROID_ROOT / "NDK"
DEFAULT_UNITY_CMAKE = DEFAULT_UNITY_ANDROID_ROOT / "SDK" / "cmake" / "3.22.1" / "bin" / "cmake.exe"

MNN_INCLUDE_DIR = (
    REPO_ROOT
    / "artifacts"
    / "poc-2d3d"
    / "mnn"
    / "win"
    / "mnn_3.6.2_windows_x64_cpu_opencl_vulkan_avx512"
    / "include"
)
MNN_ANDROID_ARM64_DIR = (
    REPO_ROOT
    / "artifacts"
    / "poc-2d3d"
    / "mnn"
    / "android"
    / "mnn_3.6.2_android_armv7_armv8_cpu_opencl_vulkan"
    / "arm64-v8a"
)
ORT_CAPI_DIR = (
    REPO_ROOT
    / "artifacts"
    / "poc-2d3d"
    / ".venv"
    / "Lib"
    / "site-packages"
    / "onnxruntime"
    / "capi"
)
ORT_INCLUDE_DIR = REPO_ROOT / "artifacts" / "poc-2d3d" / "ort_include"
ORT_HEADER_PATH = ORT_INCLUDE_DIR / "onnxruntime_c_api.h"
ORT_HEADER_URL = (
    "https://raw.githubusercontent.com/microsoft/onnxruntime/v1.22.0/"
    "include/onnxruntime/core/session/onnxruntime_c_api.h"
)

VENV_PYTHON64 = REPO_ROOT / "artifacts" / "poc-2d3d" / ".venv" / "Scripts" / "python.exe"
MNN_MODEL_SRC = REPO_ROOT / "artifacts" / "poc-2d3d" / "zipdepth_320x192_fp16.mnn"
ONNX_MODEL_PATH = REPO_ROOT / "artifacts" / "poc-2d3d" / "zipdepth_320x192.onnx"

UNITY_ANDROID_ARM64_DIR = (
    REPO_ROOT / "UnityProject" / "Assets" / "Plugins" / "Android" / "libs" / "arm64-v8a"
)
UNITY_WIN64_DIR = REPO_ROOT / "UnityProject" / "Assets" / "Plugins" / "x86_64"
UNITY_STREAMING_DEPTH_DIR = REPO_ROOT / "UnityProject" / "Assets" / "StreamingAssets" / "Depth3D"

RVM_DIR = REPO_ROOT / "artifacts" / "poc-rvm"
RVM_ONNX = RVM_DIR / "rvm_256x256.onnx"

EXPECTED_SYMBOLS = [
    "photon_depth_create",
    "photon_depth_destroy",
    "photon_depth_reset_stabilizer",
    "photon_depth_infer_rgba8",
    "photon_depth_backend_name",
    "photon_matting_create",
    "photon_matting_destroy",
    "photon_matting_reset_state",
    "photon_matting_infer_rgba8",
    "photon_matting_backend_name",
]


def run_cmd(
    cmd: list[str],
    cwd: Path | None = None,
    capture: bool = False,
    log_label: str | None = None,
) -> subprocess.CompletedProcess[str]:
    print(f"[CMD] {log_label if log_label else ' '.join(cmd)}")
    res = subprocess.run(
        cmd,
        cwd=str(cwd) if cwd else None,
        text=True,
        capture_output=capture,
        check=False,
    )
    if res.returncode != 0:
        if capture:
            if res.stdout:
                print(res.stdout)
            if res.stderr:
                print(res.stderr, file=sys.stderr)
        raise RuntimeError(f"Command failed (exit {res.returncode}): {' '.join(cmd)}")
    return res


def find_tool(preferred: Path | None, fallback_name: str) -> str:
    if preferred is not None and preferred.is_file():
        return str(preferred)
    found = shutil.which(fallback_name)
    if found:
        return found
    raise FileNotFoundError(f"Required tool not found: {preferred or fallback_name}")


def ensure_ort_header() -> Path:
    if ORT_HEADER_PATH.is_file() and ORT_HEADER_PATH.stat().st_size > 10_000:
        return ORT_HEADER_PATH
    ORT_INCLUDE_DIR.mkdir(parents=True, exist_ok=True)
    print(f"[INFO] Downloading official onnxruntime_c_api.h -> {ORT_HEADER_PATH}")
    urllib.request.urlretrieve(ORT_HEADER_URL, str(ORT_HEADER_PATH))
    if not ORT_HEADER_PATH.is_file() or ORT_HEADER_PATH.stat().st_size < 10_000:
        raise RuntimeError(f"Failed to download valid onnxruntime_c_api.h to {ORT_HEADER_PATH}")
    return ORT_HEADER_PATH


def build_and_run_host_tests(gxx: str) -> Path:
    print("\n=== [1/5] Build & run test_depth_stabilizer.exe ===")
    out_dir = BUILD_ROOT / "host"
    out_dir.mkdir(parents=True, exist_ok=True)
    exe_path = out_dir / "test_depth_stabilizer.exe"
    run_cmd(
        [
            gxx,
            "-std=c++17",
            "-O2",
            "-Wall",
            "-Wextra",
            f"-I{NATIVE_DIR}",
            str(NATIVE_DIR / "test_depth_stabilizer.cpp"),
            "-o",
            str(exe_path),
        ]
    )
    run_cmd([str(exe_path)])
    return exe_path


def build_and_verify_android_so(ndk_root: Path, cmake_exe: str, ninja_exe: str) -> Path:
    print("\n=== [2/5] Build & verify Android arm64-v8a libphoton_depth.so ===")
    toolchain = ndk_root / "build" / "cmake" / "android.toolchain.cmake"
    if not toolchain.is_file():
        raise FileNotFoundError(f"Android NDK toolchain not found: {toolchain}")
    if not (MNN_INCLUDE_DIR / "MNN" / "Interpreter.hpp").is_file():
        raise FileNotFoundError(f"MNN headers not found: {MNN_INCLUDE_DIR}")
    for name in ("libMNN.so", "libMNN_CL.so"):
        if not (MNN_ANDROID_ARM64_DIR / name).is_file():
            raise FileNotFoundError(f"Prebuilt {name} not found: {MNN_ANDROID_ARM64_DIR}")

    build_dir = BUILD_ROOT / "android-arm64-v8a"
    build_dir.mkdir(parents=True, exist_ok=True)

    run_cmd(
        [
            cmake_exe,
            "-S",
            str(NATIVE_DIR),
            "-B",
            str(build_dir),
            "-G",
            "Ninja",
            f"-DCMAKE_MAKE_PROGRAM={ninja_exe}",
            f"-DCMAKE_TOOLCHAIN_FILE={toolchain}",
            "-DANDROID_ABI=arm64-v8a",
            "-DANDROID_PLATFORM=android-29",
            "-DANDROID_STL=c++_shared",
            "-DCMAKE_BUILD_TYPE=Release",
            f"-DMNN_INCLUDE_DIR={MNN_INCLUDE_DIR}",
            f"-DMNN_LIB_DIR={MNN_ANDROID_ARM64_DIR}",
        ]
    )
    run_cmd([cmake_exe, "--build", str(build_dir), "--config", "Release"])

    so_path = build_dir / "libphoton_depth.so"
    if not so_path.is_file():
        raise FileNotFoundError(f"Expected output not found: {so_path}")

    llvm_readelf = (
        ndk_root
        / "toolchains"
        / "llvm"
        / "prebuilt"
        / "windows-x86_64"
        / "bin"
        / "llvm-readelf.exe"
    )
    readelf_exe = find_tool(llvm_readelf, "readelf")

    for library in (so_path, MNN_ANDROID_ARM64_DIR / "libMNN_CL.so"):
        hdr = run_cmd([readelf_exe, "-h", str(library)], capture=True).stdout
        if "AArch64" not in hdr or "ELF64" not in hdr or "DYN" not in hdr:
            raise RuntimeError(f"{library.name} is not an AArch64 ELF shared library!\n{hdr}")
        print(f"[PASS] {library.name} is an AArch64 ELF shared library.")

    dyn = run_cmd([readelf_exe, "-d", str(so_path)], capture=True).stdout
    needed_lines = [line.strip() for line in dyn.splitlines() if "NEEDED" in line]
    print("[INFO] Android libphoton_depth.so NEEDED entries:")
    for line in needed_lines:
        print(f"       {line}")
    if not any("libMNN.so" in line for line in needed_lines):
        raise RuntimeError(f"libphoton_depth.so missing NEEDED libMNN.so!\n{dyn}")

    syms = run_cmd([readelf_exe, "--dyn-syms", str(so_path)], capture=True).stdout
    missing = [s for s in EXPECTED_SYMBOLS if s not in syms]
    if missing:
        raise RuntimeError(f"libphoton_depth.so missing exported symbols: {missing}")

    print(f"[PASS] Verified AArch64 ELF, NEEDED libMNN.so, and all {len(EXPECTED_SYMBOLS)} C ABI exports.")
    return so_path


def build_and_verify_win64_dll(gxx: str) -> Path:
    print("\n=== [3/5] Build & verify Windows x86_64 photon_depth.dll ===")
    ensure_ort_header()
    out_dir = BUILD_ROOT / "win64"
    out_dir.mkdir(parents=True, exist_ok=True)
    dll_path = out_dir / "photon_depth.dll"

    run_cmd(
        [
            gxx,
            "-std=c++17",
            "-O3",
            "-Wall",
            "-Wextra",
            "-shared",
            "-DPHOTON_DEPTH_EXPORTS",
            f"-I{NATIVE_DIR}",
            "-isystem",
            str(ORT_INCLUDE_DIR),
            str(NATIVE_DIR / "photon_depth_ort.cpp"),
            str(NATIVE_DIR / "photon_matting_ort.cpp"),
            "-static",
            "-static-libgcc",
            "-static-libstdc++",
            "-o",
            str(dll_path),
        ]
    )
    if not dll_path.is_file():
        raise FileNotFoundError(f"Expected output not found: {dll_path}")

    objdump = shutil.which("objdump")
    if objdump:
        pe_info = run_cmd([objdump, "-p", str(dll_path)], capture=True).stdout
        dll_imports = [line.strip() for line in pe_info.splitlines() if "DLL Name:" in line]
        print("[INFO] Windows photon_depth.dll DLL imports:")
        for line in dll_imports:
            print(f"       {line}")
        for forbidden in ("libstdc++", "libgcc_s", "libwinpthread"):
            if any(forbidden in line.lower() for line in dll_imports):
                raise RuntimeError(f"photon_depth.dll unexpectedly depends on MinGW runtime DLL: {forbidden}")
        missing = [s for s in EXPECTED_SYMBOLS if s not in pe_info]
        if missing:
            raise RuntimeError(f"photon_depth.dll missing exported symbols: {missing}")
        print(f"[PASS] Verified zero MinGW runtime DLL deps and all {len(EXPECTED_SYMBOLS)} C ABI exports.")

    return dll_path


def sha256_hex(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1024 * 1024), b""):
            h.update(chunk)
    return h.hexdigest()


def deploy_plugins(android_so: Path, win64_dll: Path, ndk_root: Path, allow_missing_models: bool) -> None:
    print("\n=== [4/5] Deploy plugins & models to UnityProject ===")

    # libMNN_CL.so is loaded on demand, so it does not appear in libphoton_depth.so DT_NEEDED.
    ndk_libcxx = (
        ndk_root
        / "toolchains"
        / "llvm"
        / "prebuilt"
        / "windows-x86_64"
        / "sysroot"
        / "usr"
        / "lib"
        / "aarch64-linux-android"
        / "libc++_shared.so"
    )
    UNITY_ANDROID_ARM64_DIR.mkdir(parents=True, exist_ok=True)
    android_copies = [
        (android_so, UNITY_ANDROID_ARM64_DIR / "libphoton_depth.so"),
        (MNN_ANDROID_ARM64_DIR / "libMNN.so", UNITY_ANDROID_ARM64_DIR / "libMNN.so"),
        (MNN_ANDROID_ARM64_DIR / "libMNN_CL.so", UNITY_ANDROID_ARM64_DIR / "libMNN_CL.so"),
        (ndk_libcxx, UNITY_ANDROID_ARM64_DIR / "libc++_shared.so"),
    ]
    for src, dst in android_copies:
        if not src.is_file():
            raise FileNotFoundError(f"Missing Android artifact to deploy: {src}")
        shutil.copy2(src, dst)
        print(f"[DEPLOY] {src} -> {dst} ({dst.stat().st_size / 1024:.1f} KB)")

    # This generated directory is gitignored. Unity infers Android/ARM64 from the path,
    # just like libMNN.so. Preserve any existing Unity GUID and importer settings.
    cl_meta = UNITY_ANDROID_ARM64_DIR / "libMNN_CL.so.meta"
    if not cl_meta.exists():
        cl_meta.write_text(f"fileFormatVersion: 2\nguid: {uuid.uuid4().hex}\n", encoding="utf-8")
        print(f"[DEPLOY] Created {cl_meta}")

    # Windows x86_64: deploy photon_depth.dll, onnxruntime.dll, onnxruntime_providers_shared.dll
    UNITY_WIN64_DIR.mkdir(parents=True, exist_ok=True)
    win_copies = [
        (win64_dll, UNITY_WIN64_DIR / "photon_depth.dll"),
        (ORT_CAPI_DIR / "onnxruntime.dll", UNITY_WIN64_DIR / "onnxruntime.dll"),
        (
            ORT_CAPI_DIR / "onnxruntime_providers_shared.dll",
            UNITY_WIN64_DIR / "onnxruntime_providers_shared.dll",
        ),
    ]
    for src, dst in win_copies:
        if not src.is_file():
            raise FileNotFoundError(f"Missing Win64 artifact to deploy: {src}")
        shutil.copy2(src, dst)
        print(f"[DEPLOY] {src} -> {dst} ({dst.stat().st_size / 1024:.1f} KB)")

    # Sync StreamingAssets/Depth3D models (fail loudly by default when models are missing)
    model_copies = [
        (MNN_MODEL_SRC, UNITY_STREAMING_DEPTH_DIR / "zipdepth_320x192.mnn", True),
        (ONNX_MODEL_PATH, UNITY_STREAMING_DEPTH_DIR / "zipdepth_320x192.onnx", False),
        (RVM_DIR / "rvm_256x256_fp16.mnn", UNITY_STREAMING_DEPTH_DIR / "rvm_256x256.mnn", True),
        (RVM_ONNX, UNITY_STREAMING_DEPTH_DIR / RVM_ONNX.name, False),
    ]
    for src, dst, write_sha_file in model_copies:
        if not src.is_file():
            if allow_missing_models:
                print(f"[SKIP] Model source not found (--allow-missing-models): {src}")
                continue
            raise FileNotFoundError(
                f"Required depth model artifact not found: {src} "
                f"(pass --allow-missing-models for library-only builds)"
            )
        UNITY_STREAMING_DEPTH_DIR.mkdir(parents=True, exist_ok=True)
        shutil.copy2(src, dst)
        digest = sha256_hex(dst)
        if write_sha_file:
            sha_path = dst.with_name(dst.name + ".sha256")
            sha_path.write_text(digest + "\n", encoding="utf-8")
        print(
            f"[DEPLOY] {src} -> {dst} ({dst.stat().st_size / (1024 * 1024):.2f} MB, sha256={digest[:12]})"
        )


def run_win64_ort_smoke_test() -> None:
    print("\n=== [5/5] End-to-end Win64 photon_depth.dll real ONNX inference smoke test ===")
    if not ONNX_MODEL_PATH.is_file():
        print(f"[SKIP] ONNX model not found at {ONNX_MODEL_PATH}; skipping real inference test.")
        return

    deployed_dll = UNITY_WIN64_DIR / "photon_depth.dll"
    py64 = str(VENV_PYTHON64) if VENV_PYTHON64.is_file() else (
        sys.executable if platform.architecture()[0] == "64bit" else None
    )
    if not py64:
        print("[SKIP] No 64-bit Python interpreter found to load x86_64 photon_depth.dll.")
        return

    smoke_code = r"""
import ctypes, os, sys
from pathlib import Path

dll_path = Path(sys.argv[1])
model_path = Path(sys.argv[2])
repo_root = Path(sys.argv[3])

W, H = 320, 192
if hasattr(os, "add_dll_directory"):
    os.add_dll_directory(str(dll_path.parent))

lib = ctypes.CDLL(str(dll_path))
lib.photon_depth_create.argtypes = [
    ctypes.c_char_p, ctypes.c_int, ctypes.c_int, ctypes.c_int, ctypes.c_int,
    ctypes.c_char_p, ctypes.c_int
]
lib.photon_depth_create.restype = ctypes.c_void_p
lib.photon_depth_destroy.argtypes = [ctypes.c_void_p]
lib.photon_depth_destroy.restype = None
lib.photon_depth_reset_stabilizer.argtypes = [ctypes.c_void_p]
lib.photon_depth_reset_stabilizer.restype = None
lib.photon_depth_infer_rgba8.argtypes = [
    ctypes.c_void_p, ctypes.c_void_p, ctypes.c_int, ctypes.c_int,
    ctypes.c_void_p, ctypes.POINTER(ctypes.c_float), ctypes.POINTER(ctypes.c_int)
]
lib.photon_depth_infer_rgba8.restype = ctypes.c_int
lib.photon_depth_backend_name.argtypes = [ctypes.c_void_p]
lib.photon_depth_backend_name.restype = ctypes.c_char_p

err_buf = ctypes.create_string_buffer(512)
handle = lib.photon_depth_create(
    str(model_path).encode("utf-8"), W, H, 2, 0, err_buf, len(err_buf)
)
if not handle:
    raise RuntimeError(f"photon_depth_create failed: {err_buf.value.decode('utf-8', 'replace')}")

try:
    backend = lib.photon_depth_backend_name(handle).decode("utf-8")
    print(f"[SMOKE] backend={backend}")
    assert backend == "ort-cpu", f"unexpected backend name: {backend}"

    def load_rgba_image(img_path: Path) -> bytes:
        try:
            from PIL import Image
            img = Image.open(img_path).convert("RGBA").resize((W, H), Image.Resampling.BILINEAR)
            return img.tobytes()
        except Exception:
            # Deterministic synthetic textured RGB fallback
            buf = bytearray(W * H * 4)
            for y in range(H):
                for x in range(W):
                    i = (y * W + x) * 4
                    buf[i + 0] = (x * 255) // (W - 1)
                    buf[i + 1] = (y * 255) // (H - 1)
                    buf[i + 2] = 180 if (W // 3 < x < 2 * W // 3 and H // 3 < y < 2 * H // 3) else 40
                    buf[i + 3] = 255
            return bytes(buf)

    sample1 = repo_root / "artifacts" / "poc-2d3d" / "ZipDepth" / "assets" / "qualitative" / "car_show_rgb.jpg"
    sample2 = repo_root / "artifacts" / "poc-2d3d" / "ZipDepth" / "assets" / "qualitative" / "close_up_rgb.jpg"
    img1 = load_rgba_image(sample1)
    img2 = load_rgba_image(sample2)
    print(f"[SMOKE] Loaded real images: {sample1.name} ({sample1.is_file()}), {sample2.name} ({sample2.is_file()})")

    out0 = (ctypes.c_uint8 * (W * H))()
    infer_ms = ctypes.c_float(0.0)
    scene_cut = ctypes.c_int(0)

    # Run 3 frames of image 1 (warm-up + steady-state timing)
    times = []
    for i in range(3):
        rc = lib.photon_depth_infer_rgba8(
            handle, ctypes.c_char_p(img1), W * 4, 0, out0, ctypes.byref(infer_ms), ctypes.byref(scene_cut)
        )
        assert rc == 0, f"infer failed with rc={rc}"
        times.append(infer_ms.value)
        vals = bytes(out0)
        mn, mx = min(vals), max(vals)
        mean = sum(vals) / len(vals)
        print(f"[SMOKE] frame={i} flip_y=0 ms={infer_ms.value:.2f} scene_cut={scene_cut.value} R8[min={mn}, max={mx}, mean={mean:.1f}]")
        assert mn < 25 and mx > 230, f"unexpected flat/invalid depth range: [{mn}, {mx}]"

    # Verify flip_y=1 symmetry on a fresh stabilizer reset:
    # Flip input rows vertically -> infer with flip_y=1 -> flip output rows back -> must equal flip_y=0 output!
    lib.photon_depth_reset_stabilizer(handle)
    out_upright = (ctypes.c_uint8 * (W * H))()
    rc = lib.photon_depth_infer_rgba8(handle, ctypes.c_char_p(img1), W * 4, 0, out_upright, ctypes.byref(infer_ms), ctypes.byref(scene_cut))
    assert rc == 0

    row_rgba = W * 4
    img1_flipped = b"".join(img1[(H - 1 - y) * row_rgba : (H - y) * row_rgba] for y in range(H))
    lib.photon_depth_reset_stabilizer(handle)
    out_flipped = (ctypes.c_uint8 * (W * H))()
    rc = lib.photon_depth_infer_rgba8(handle, ctypes.c_char_p(img1_flipped), W * 4, 1, out_flipped, ctypes.byref(infer_ms), ctypes.byref(scene_cut))
    assert rc == 0

    b_up = bytes(out_upright)
    b_fl = bytes(out_flipped)
    b_fl_unflipped = b"".join(b_fl[(H - 1 - y) * W : (H - y) * W] for y in range(H))
    assert b_up == b_fl_unflipped, "flip_y=1 round-trip output did not match flip_y=0!"
    print("[SMOKE] Verified flip_y=0 vs flip_y=1 exact pixel-for-pixel symmetry.")

    # Verify scene cut detection when switching to a distinct real photo
    rc = lib.photon_depth_infer_rgba8(handle, ctypes.c_char_p(img2), W * 4, 0, out0, ctypes.byref(infer_ms), ctypes.byref(scene_cut))
    assert rc == 0
    vals2 = bytes(out0)
    print(f"[SMOKE] scene_switch img2 ms={infer_ms.value:.2f} scene_cut={scene_cut.value} R8[min={min(vals2)}, max={max(vals2)}, mean={sum(vals2)/len(vals2):.1f}]")
    assert min(vals2) < 25 and max(vals2) > 230
    print(f"[PASS] Real ONNX inference smoke test passed (first={times[0]:.2f} ms, steady={times[-1]:.2f} ms).")
finally:
    lib.photon_depth_destroy(handle)

if not (repo_root / "artifacts/poc-rvm/rvm_256x256.onnx").is_file():
    sys.exit(0)  # library-only build
from PIL import Image
W = H = 256
rgba = Image.open(sample1).convert("RGBA").resize((W,H), Image.Resampling.BILINEAR).tobytes()
for suffix in ("create", "destroy", "infer_rgba8", "backend_name", "reset_state"):
    depth = getattr(lib, "photon_depth_" + ("reset_stabilizer" if suffix == "reset_state" else suffix))
    fn = getattr(lib, "photon_matting_" + suffix)
    fn.argtypes, fn.restype = depth.argtypes, depth.restype
model = repo_root / "UnityProject/Assets/StreamingAssets/Depth3D/rvm_256x256.onnx"
handle = lib.photon_matting_create(str(model).encode(), W, H, 2, 0, err_buf, len(err_buf))
if not handle:
    raise RuntimeError(err_buf.value.decode(errors="replace"))
try:
    assert lib.photon_matting_backend_name(handle) == b"ort-cpu"
    alpha = (ctypes.c_uint8 * (W*H))()
    def infer(frame, flip=0, cut=0):
        rc = lib.photon_matting_infer_rgba8(handle, ctypes.c_char_p(frame), W*4, flip, alpha,
                                           ctypes.byref(infer_ms), ctypes.byref(scene_cut))
        assert rc == 0 and scene_cut.value == cut, (rc, scene_cut.value, cut)
        return bytes(alpha), infer_ms.value
    def reverse_rows(data, stride):
        return b"".join(data[i*stride:(i+1)*stride] for i in reversed(range(H)))
    first, ms1 = infer(rgba)
    second, ms2 = infer(rgba)
    foreground = sum(x > 230 for x in first)
    # The full photo is mostly a car. Check the visible person on the far left,
    # then compare both frames against the model with explicit recurrent feedback.
    assert foreground > 200 and first.count(0) > 60000 and first != second
    assert sum(first[y*W+x] > 230 for y in range(30,130) for x in range(10)) > 150
    import numpy as np
    import onnxruntime as ort
    reference = ort.InferenceSession(str(model), providers=["CPUExecutionProvider"])
    feed = {t.name: np.zeros(t.shape, np.float32) for t in reference.get_inputs()}
    feed["src"] = np.frombuffer(rgba, np.uint8).reshape(1,H,W,4)[:,:,:,:3].transpose(0,3,1,2).astype(np.float32)/255
    for actual in (first, second):
        pha, *states = reference.run(["pha","r1o","r2o","r3o","r4o"], feed)
        expected = (pha.clip(0,1)*255+0.5).astype(np.uint8).ravel()
        np.testing.assert_allclose(np.frombuffer(actual,np.uint8), expected, atol=1, rtol=0)
        feed.update({f"r{i}i": state for i,state in enumerate(states, 1)})
    mad = sum(abs(a-b) for a,b in zip(first,second))/len(first)
    assert mad < 12, mad
    lib.photon_matting_reset_state(handle)
    assert infer(rgba)[0] == first
    lib.photon_matting_reset_state(handle)
    flipped, _ = infer(reverse_rows(rgba,W*4), flip=1)
    assert reverse_rows(flipped,W) == first
    infer(bytes(len(rgba)), cut=1)
    assert infer(rgba, cut=1)[0] == first
    print(f"[PASS] RVM car_show_rgb.jpg frames={ms1:.2f}/{ms2:.2f}ms foreground={foreground} "
          f"transparent={first.count(0)} MAD={mad:.3f} reset/flip_y/cut pixel-exact")
finally:
    lib.photon_matting_destroy(handle)
"""
    run_cmd(
        [py64, "-c", smoke_code, str(deployed_dll), str(ONNX_MODEL_PATH), str(REPO_ROOT)],
        log_label=f"{py64} <win64-ort-smoke-test> {deployed_dll.name} {ONNX_MODEL_PATH.name}",
    )


def main() -> int:
    parser = argparse.ArgumentParser(description="Build and deploy Photon depth native libraries.")
    parser.add_argument("--ndk", type=Path, default=DEFAULT_NDK, help="Path to Android NDK root")
    parser.add_argument("--skip-smoke", action="store_true", help="Skip Win64 ONNX runtime smoke test")
    parser.add_argument(
        "--allow-missing-models",
        action="store_true",
        help="Allow building native libraries when .mnn/.onnx model files are absent",
    )
    args = parser.parse_args()

    gxx = find_tool(None, "g++")
    cmake_exe = find_tool(DEFAULT_UNITY_CMAKE, "cmake")
    ninja_exe = find_tool(None, "ninja")

    print(f"[INFO] Repo root: {REPO_ROOT}")
    print(f"[INFO] g++      : {gxx}")
    print(f"[INFO] cmake    : {cmake_exe}")
    print(f"[INFO] ninja    : {ninja_exe}")
    print(f"[INFO] NDK      : {args.ndk}")

    build_and_run_host_tests(gxx)
    android_so = build_and_verify_android_so(args.ndk, cmake_exe, ninja_exe)
    win64_dll = build_and_verify_win64_dll(gxx)
    deploy_plugins(android_so, win64_dll, args.ndk, args.allow_missing_models)

    if not args.skip_smoke:
        run_win64_ort_smoke_test()

    print("\nALL depth-native build, verification, and deployment steps SUCCEEDED.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
