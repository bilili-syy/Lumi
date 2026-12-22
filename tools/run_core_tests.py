#!/usr/bin/env python3
"""
Standalone compilation & verification runner when Unity Editor is not yet installed:
1. Compiles all PhotonVR.Core C# files + EditMode test classes using .NET csc.exe and runs every test.
2. Static-checks all URP XR shaders for stereo instancing macros and zero GrabPass usage.
3. Tests Quest -> PICO -> Quest -> Editor profile isolation switching.
4. Verifies all bundled StreamingAssets sample files match SHA-256 manifest.
"""

from __future__ import annotations

import hashlib
import json
import re
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
CSC = Path(r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe")

NUNIT_SHIM_CS = r"""
using System;
using System.Collections.Generic;
using System.Reflection;

namespace NUnit.Framework
{
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class TestFixtureAttribute : Attribute { }

    [AttributeUsage(AttributeTargets.Method)]
    public sealed class TestAttribute : Attribute { }

    public static class Assert
    {
        public static void IsTrue(bool cond, string msg = null)
        {
            if (!cond) throw new Exception("Assert.IsTrue failed" + (msg != null ? ": " + msg : ""));
        }
        public static void IsFalse(bool cond, string msg = null)
        {
            if (cond) throw new Exception("Assert.IsFalse failed" + (msg != null ? ": " + msg : ""));
        }
        public static void IsNotNull(object obj, string msg = null)
        {
            if (obj == null) throw new Exception("Assert.IsNotNull failed" + (msg != null ? ": " + msg : ""));
        }
        public static void AreEqual<T>(T expected, T actual, string msg = null)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
                throw new Exception(string.Format("Assert.AreEqual failed: expected <{0}>, actual <{1}>{2}", expected, actual, msg != null ? " (" + msg + ")" : ""));
        }
        public static void AreEqual(float expected, float actual, float delta, string msg = null)
        {
            if (Math.Abs(expected - actual) > delta)
                throw new Exception(string.Format("Assert.AreEqual(float) failed: expected {0} +/- {1}, actual {2}{3}", expected, delta, actual, msg != null ? " (" + msg + ")" : ""));
        }
        public static void Greater(float a, float b, string msg = null)
        {
            if (!(a > b)) throw new Exception(string.Format("Assert.Greater failed: {0} > {1}", a, b));
        }
        public static void GreaterOrEqual(int a, int b, string msg = null)
        {
            if (!(a >= b)) throw new Exception(string.Format("Assert.GreaterOrEqual failed: {0} >= {1}", a, b));
        }
        public static void Less(float a, float b, string msg = null)
        {
            if (!(a < b)) throw new Exception(string.Format("Assert.Less failed: {0} < {1}", a, b));
        }
        public static void LessOrEqual(float a, float b, string msg = null)
        {
            if (!(a <= b)) throw new Exception(string.Format("Assert.LessOrEqual failed: {0} <= {1}", a, b));
        }
    }
}

public static class StandaloneTestRunner
{
    public static int Main()
    {
        int passed = 0;
        int failed = 0;
        Assembly asm = Assembly.GetExecutingAssembly();
        foreach (Type t in asm.GetTypes())
        {
            if (t.GetCustomAttributes(typeof(NUnit.Framework.TestFixtureAttribute), false).Length == 0)
                continue;
            object instance = Activator.CreateInstance(t);
            foreach (MethodInfo m in t.GetMethods(BindingFlags.Public | BindingFlags.Instance))
            {
                if (m.GetCustomAttributes(typeof(NUnit.Framework.TestAttribute), false).Length == 0)
                    continue;
                try
                {
                    m.Invoke(instance, null);
                    Console.WriteLine("  [PASS] " + t.Name + "." + m.Name);
                    passed++;
                }
                catch (TargetInvocationException ex)
                {
                    Console.WriteLine("  [FAIL] " + t.Name + "." + m.Name + " -> " + (ex.InnerException != null ? ex.InnerException.Message : ex.Message));
                    failed++;
                }
            }
        }
        Console.WriteLine(string.Format("Summary: {0} passed, {1} failed", passed, failed));
        return failed == 0 ? 0 : 1;
    }
}
"""


def test_csharp_core() -> bool:
    print("=== [1/4] Compile & Test PhotonVR.Core (C#) ===")
    if not CSC.exists():
        print(f"  [SKIP] csc.exe not found at {CSC}")
        return False

    core_files = sorted((ROOT / "UnityProject" / "Assets" / "Scripts" / "Core").glob("*.cs"))
    test_files = sorted((ROOT / "UnityProject" / "Assets" / "Tests" / "EditMode").glob("*.cs"))

    with tempfile.TemporaryDirectory() as tmp:
        tmp_path = Path(tmp)
        shim = tmp_path / "NUnitShim.cs"
        shim.write_text(NUNIT_SHIM_CS, encoding="utf-8")
        exe_out = tmp_path / "PhotonVRCoreTests.exe"

        cmd = [
            str(CSC),
            "/nologo",
            "/warn:4",
            "/target:exe",
            f"/out:{exe_out}",
            str(shim),
            *[str(f) for f in core_files],
            *[str(f) for f in test_files],
        ]
        res = subprocess.run(cmd, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True, errors="replace")
        if res.returncode != 0:
            print("  [FAIL] C# Compilation failed:")
            print(res.stdout)
            print(res.stderr)
            return False
        if res.stdout.strip():
            print("  [INFO] Compiler output:\n" + res.stdout.strip())
        print(f"  [PASS] Compiled {len(core_files)} Core files + {len(test_files)} Test files with 0 errors.")

        run_res = subprocess.run([str(exe_out)], stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True, errors="replace")
        print(run_res.stdout.rstrip())
        if run_res.returncode != 0:
            print(run_res.stderr)
            return False
        return True


def test_shaders_static() -> bool:
    print("\n=== [2/4] Static Verify URP XR Shaders ===")
    shader_dir = ROOT / "UnityProject" / "Assets" / "Shaders"
    ok = True
    for sh in sorted(shader_dir.glob("*.shader")):
        text = sh.read_text(encoding="utf-8")
        non_comment = "\n".join(line.split("//", 1)[0] for line in text.splitlines())
        issues = []
        if "GrabPass" in non_comment:
            issues.append("Forbidden GrabPass directive found (breaks mobile VR performance / PICO passthrough)")
        if "UniversalPipeline" not in text:
            issues.append("Missing UniversalPipeline tag")
        if text.count("{") != text.count("}"):
            issues.append("Unbalanced curly braces")
        # World-space shaders must declare Single-Pass Stereo Instancing macros;
        # Blit.hlsl fullscreen stereo shaders inherit VERTEX_INPUT/OUTPUT from Blit.hlsl and must call POST_VERTEX.
        if sh.name == "PhotonGlassBackdropBlur.shader":
            for macro in ("Blit.hlsl", "UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX", "SAMPLE_TEXTURE2D_X"):
                if macro not in text:
                    issues.append(f"Missing stereo blit macro {macro}")
        elif sh.name != "AmbientKawaseBlur.shader":
            for macro in ("UNITY_VERTEX_INPUT_INSTANCE_ID", "UNITY_VERTEX_OUTPUT_STEREO", "UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX"):
                if macro not in text:
                    issues.append(f"Missing stereo macro {macro}")
        if issues:
            print(f"  [FAIL] {sh.name}: {'; '.join(issues)}")
            ok = False
        else:
            print(f"  [PASS] {sh.name}: URP tag, stereo macros, zero GrabPass, balanced braces OK")
    return ok


def test_update_permissions() -> bool:
    directory = ROOT / 'UnityProject/Assets/Plugins/Android'
    ok = True
    for flavor in ('quest', 'quest.xr_only', 'pico'):
        path = directory / f'AndroidManifest.{flavor}.xml'
        try:
            permissions = {e.get('{http://schemas.android.com/apk/res/android}name')
                           for e in ET.parse(path).findall('uses-permission')}
            if ('android.permission.REQUEST_INSTALL_PACKAGES' not in permissions
                    or 'android.permission.INSTALL_PACKAGES' in permissions):
                raise ValueError('expected REQUEST_INSTALL_PACKAGES only for user-confirmed installation')
            print(f'  [PASS] {path.name} REQUEST_INSTALL_PACKAGES')
        except (OSError, ET.ParseError, ValueError) as exc:
            print(f'  [FAIL] {path.name}: {exc}')
            ok = False
    return ok


def test_profile_isolation() -> bool:
    print("\n=== [3/4] Verify Quest -> PICO -> Quest -> Editor Manifest Isolation (T7 Prep) ===")
    switcher = ROOT / "tools" / "switch_xr_profile.py"
    pkg_manifest = ROOT / "UnityProject" / "Packages" / "manifest.json"
    android_manifest = ROOT / "UnityProject" / "Assets" / "Plugins" / "Android" / "AndroidManifest.xml"

    checks = [
        ("quest", "com.unity.xr.meta-openxr", "com.unity.xr.openxr.picoxr", "com.oculus.feature.PASSTHROUGH"),
        ("pico", "com.unity.xr.openxr.picoxr", "com.unity.xr.meta-openxr", "com.picovr.feature.passthrough"),
        ("quest", "com.unity.xr.meta-openxr", "com.unity.xr.openxr.picoxr", "com.oculus.feature.PASSTHROUGH"),
        ("editor", "com.unity.xr.openxr", "com.unity.xr.meta-openxr", None),
    ]

    for profile, must_have, must_not_have, expected_pkg in checks:
        res = subprocess.run([sys.executable, str(switcher), profile], stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True)
        if res.returncode != 0:
            print(f"  [FAIL] switch_xr_profile.py {profile} failed: {res.stderr}")
            return False
        pkg_text = pkg_manifest.read_text(encoding="utf-8")
        if must_have not in pkg_text or must_not_have in pkg_text:
            print(f"  [FAIL] Profile {profile} manifest isolation failed")
            return False
        if expected_pkg is not None:
            am_text = android_manifest.read_text(encoding="utf-8")
            if expected_pkg not in am_text:
                print(f"  [FAIL] Profile {profile} AndroidManifest missing {expected_pkg}")
                return False
        else:
            if android_manifest.exists():
                print("  [FAIL] Editor profile should remove platform AndroidManifest.xml")
                return False
        print(f"  [PASS] Profile '{profile}' isolated cleanly")
    return True


def test_samples_integrity() -> bool:
    print("\n=== [4/4] Verify Section 7 Sample Integrity & Bundled StreamingAssets ===")
    manifest_file = ROOT / "artifacts" / "samples" / "manifest.json"
    streaming_dir = ROOT / "UnityProject" / "Assets" / "StreamingAssets" / "Samples"
    if not manifest_file.exists():
        print("  [FAIL] artifacts/samples/manifest.json missing")
        return False

    data = json.loads(manifest_file.read_text(encoding="utf-8"))
    for entry in data["samples"]:
        p = ROOT / "artifacts" / "samples" / entry["file"]
        if not p.exists():
            print(f"  [FAIL] Missing sample {p}")
            return False
        h = hashlib.sha256(p.read_bytes()).hexdigest()
        if h != entry["sha256"]:
            print(f"  [FAIL] SHA-256 mismatch for {entry['file']}")
            return False
        if entry["bundledInM1"]:
            sp = streaming_dir / entry["file"]
            if not sp.exists() or hashlib.sha256(sp.read_bytes()).hexdigest() != entry["sha256"]:
                print(f"  [FAIL] Bundled M1 sample mismatch: {sp}")
                return False
        print(f"  [PASS] {entry['file']} ({entry['sizeBytes']} B) SHA-256 verified")
    return True


def test_build_channel_info() -> bool:
    source = (ROOT / 'UnityProject/Assets/Scripts/Core/BuildChannelInfo.cs').read_text(encoding='utf-8')
    url = 'https://github.com/bilili-syy/Lumi/releases/latest/download/releases.json'
    cert = 'a118930b4bc293bfe22a8edfb899a0c188850fe166a15ffc3e3418a14cc30c00'
    # Allow only the public channel constants, fixed public certificate digest and expected URL.
    allowed = {'quest', 'pico', 'personal', 'stable', 'com.photonvr.player.', ':', url, cert}
    ok = (re.findall(r'\bManifestUrl\s*=\s*"([^"]+)"\s*;', source) == [url]
          and set(re.findall(r'"([^"]*)"', source)) == allowed
          and not re.search(r'(?i)token|password|secret|bearer|api[_-]?key|private[_-]?key|gh[pousr]_|github_pat_', source))
    print('  [%s] BuildChannelInfo public GitHub Releases URL and credential-free constants' % ('PASS' if ok else 'FAIL'))
    return ok


def main() -> int:
    results = [
        test_csharp_core(),
        test_build_channel_info(),
        test_shaders_static(),
        test_update_permissions(),
        test_profile_isolation(),
        test_samples_integrity(),
    ]
    print("\n========================================")
    if all(results):
        print("ALL STANDALONE VERIFICATION CHECKS PASSED.")
        return 0
    print("SOME CHECKS FAILED.")
    return 1


if __name__ == "__main__":
    raise SystemExit(main())
