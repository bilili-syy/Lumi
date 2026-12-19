#!/usr/bin/env python3
"""
Compiles all Java sources in AndroidPlugin/source-bridge/ using local JDK 17 javac
against minimal compile-only Android SDK API stubs (generated in a temporary directory).
Verifies 0 syntax/type/signature errors across upstream douyin-tv protocol + our Unity bridge.
"""

from __future__ import annotations

import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
SRC_DIR = ROOT / "AndroidPlugin" / "source-bridge" / "src" / "main" / "java"

STUBS: dict[str, str] = {
    "android/content/Context.java": """
package android.content;
import android.content.pm.PackageManager;
import java.io.File;
public abstract class Context {
    public static final int MODE_PRIVATE = 0;
    public static final String WINDOW_SERVICE = "window";
    public abstract Context getApplicationContext();
    public abstract SharedPreferences getSharedPreferences(String name, int mode);
    public abstract Object getSystemService(String name);
    public abstract File getExternalFilesDir(String type);
    public abstract File getFilesDir();
    public abstract File getCacheDir();
    public abstract PackageManager getPackageManager();
    public abstract String getPackageName();
}
""",
    "android/content/pm/PackageManager.java": """
package android.content.pm;
public abstract class PackageManager {
    public abstract PackageInfo getPackageInfo(String pkg, int flags) throws Exception;
}
""",
    "android/content/pm/PackageInfo.java": """
package android.content.pm;
public class PackageInfo { public String versionName = ""; }
""",
    "android/content/SharedPreferences.java": """
package android.content;
import java.util.Map;
import java.util.Set;
public interface SharedPreferences {
    String getString(String key, String defValue);
    int getInt(String key, int defValue);
    long getLong(String key, long defValue);
    boolean getBoolean(String key, boolean defValue);
    Set<String> getStringSet(String key, Set<String> defValues);
    Map<String, ?> getAll();
    boolean contains(String key);
    Editor edit();
    interface Editor {
        Editor putString(String key, String value);
        Editor putInt(String key, int value);
        Editor putLong(String key, long value);
        Editor putBoolean(String key, boolean value);
        Editor putStringSet(String key, Set<String> values);
        Editor remove(String key);
        Editor clear();
        void apply();
        boolean commit();
    }
}
""",
    "android/os/Build.java": """
package android.os;
public class Build {
    public static String BRAND = "";
    public static String MODEL = "";
    public static String[] SUPPORTED_ABIS = new String[]{"arm64-v8a"};
    public static class VERSION { public static int SDK_INT = 32; }
}
""",
    "android/os/SystemClock.java": """
package android.os;
public class SystemClock {
    public static long elapsedRealtime() { return System.currentTimeMillis(); }
    public static void sleep(long ms) { try { Thread.sleep(ms); } catch (InterruptedException ignored) {} }
}
""",
    "android/util/Log.java": """
package android.util;
public class Log {
    public static int d(String tag, String msg) { return 0; }
    public static int i(String tag, String msg) { return 0; }
    public static int w(String tag, String msg) { return 0; }
    public static int w(String tag, String msg, Throwable tr) { return 0; }
    public static int e(String tag, String msg) { return 0; }
    public static int e(String tag, String msg, Throwable tr) { return 0; }
}
""",
    "android/util/Base64.java": """
package android.util;
public class Base64 {
    public static final int DEFAULT = 0;
    public static final int NO_WRAP = 2;
    public static final int URL_SAFE = 8;
    public static final int NO_PADDING = 1;
    public static byte[] decode(String str, int flags) { return new byte[0]; }
    public static byte[] decode(byte[] input, int flags) { return new byte[0]; }
    public static String encodeToString(byte[] input, int flags) { return ""; }
    public static byte[] encode(byte[] input, int flags) { return new byte[0]; }
}
""",
    "android/net/Uri.java": """
package android.net;
public abstract class Uri {
    public static Uri parse(String uriString) { return null; }
    public abstract String getHost();
}
""",
    "android/graphics/Point.java": """
package android.graphics;
public class Point { public int x; public int y; }
""",
    "android/view/Display.java": """
package android.view;
import android.graphics.Point;
public class Display {
    public Mode getMode() { return new Mode(); }
    public void getRealSize(Point outSize) {}
    public static class Mode {
        public int getPhysicalWidth() { return 2064; }
        public int getPhysicalHeight() { return 2208; }
    }
}
""",
    "android/view/WindowManager.java": """
package android.view;
public interface WindowManager {
    Display getDefaultDisplay();
}
""",
    "android/media/MediaCodecInfo.java": """
package android.media;
public final class MediaCodecInfo {
    public boolean isEncoder() { return false; }
    public String getName() { return ""; }
    public String[] getSupportedTypes() { return new String[0]; }
    public CodecCapabilities getCapabilitiesForType(String type) { return null; }
    public static final class CodecCapabilities {
        public VideoCapabilities getVideoCapabilities() { return null; }
    }
    public static final class VideoCapabilities {
        public boolean isSizeSupported(int w, int h) { return false; }
    }
}
""",
    "android/media/MediaCodecList.java": """
package android.media;
public final class MediaCodecList {
    public static final int REGULAR_CODECS = 0;
    public MediaCodecList(int kind) {}
    public MediaCodecInfo[] getCodecInfos() { return new MediaCodecInfo[0]; }
}
""",
    "org/json/JSONException.java": """
package org.json;
public class JSONException extends Exception {
    public JSONException(String s) { super(s); }
}
""",
    "org/json/JSONObject.java": """
package org.json;
import java.util.Iterator;
import java.util.Map;
public class JSONObject {
    public static final Object NULL = new Object();
    public JSONObject() {}
    public JSONObject(String json) throws JSONException {}
    public JSONObject(Map<?, ?> copyFrom) {}
    public JSONObject put(String name, Object value) throws JSONException { return this; }
    public JSONObject put(String name, boolean value) throws JSONException { return this; }
    public JSONObject put(String name, int value) throws JSONException { return this; }
    public JSONObject put(String name, long value) throws JSONException { return this; }
    public JSONObject put(String name, double value) throws JSONException { return this; }
    public Object opt(String name) { return null; }
    public String getString(String name) throws JSONException { return ""; }
    public String optString(String name) { return ""; }
    public String optString(String name, String fallback) { return fallback; }
    public int optInt(String name) { return 0; }
    public int optInt(String name, int fallback) { return fallback; }
    public long optLong(String name) { return 0L; }
    public long optLong(String name, long fallback) { return fallback; }
    public double optDouble(String name) { return 0.0; }
    public double optDouble(String name, double fallback) { return fallback; }
    public boolean optBoolean(String name) { return false; }
    public boolean optBoolean(String name, boolean fallback) { return fallback; }
    public JSONObject optJSONObject(String name) { return null; }
    public JSONArray optJSONArray(String name) { return null; }
    public JSONArray names() { return new JSONArray(); }
    public boolean has(String name) { return false; }
    public boolean isNull(String name) { return true; }
    public Iterator<String> keys() { return java.util.Collections.emptyIterator(); }
    public int length() { return 0; }
    public Object remove(String name) { return null; }
    public String toString() { return "{}"; }
}
""",
    "org/json/JSONArray.java": """
package org.json;
public class JSONArray {
    public JSONArray() {}
    public JSONArray(String json) throws JSONException {}
    public JSONArray put(Object value) { return this; }
    public JSONArray put(int value) { return this; }
    public JSONArray put(long value) { return this; }
    public int length() { return 0; }
    public Object opt(int index) { return null; }
    public String optString(int index) { return ""; }
    public String optString(int index, String fallback) { return fallback; }
    public int optInt(int index) { return 0; }
    public int optInt(int index, int fallback) { return fallback; }
    public long optLong(int index) { return 0L; }
    public JSONObject optJSONObject(int index) { return null; }
    public JSONArray optJSONArray(int index) { return null; }
    public String toString() { return "[]"; }
}
""",
}


def main() -> int:
    java_files = sorted(SRC_DIR.rglob("*.java"))
    if not java_files:
        print("[FAIL] No Java files found in", SRC_DIR)
        return 1

    with tempfile.TemporaryDirectory() as tmp:
        tmp_path = Path(tmp)
        stub_src = tmp_path / "stubs"
        stub_out = tmp_path / "stub_classes"
        bridge_out = tmp_path / "bridge_classes"
        stub_out.mkdir()
        bridge_out.mkdir()

        stub_files: list[str] = []
        for rel, code in STUBS.items():
            p = stub_src / rel
            p.parent.mkdir(parents=True, exist_ok=True)
            p.write_text(code.strip() + "\n", encoding="utf-8")
            stub_files.append(str(p))

        # 1. Compile Android SDK compile-only stubs
        r1 = subprocess.run(
            ["javac", "-encoding", "UTF-8", "--release", "11", "-d", str(stub_out), *stub_files],
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            text=True,
            errors="replace",
        )
        if r1.returncode != 0:
            print("[FAIL] Stub compilation failed:\n", r1.stderr)
            return 1

        # Compile the bridge separately from the JVM-only HTTP test fixture.
        r2 = subprocess.run(
            [
                "javac",
                "-encoding",
                "UTF-8",
                "--release",
                "11",
                "-cp",
                str(stub_out),
                "-d",
                str(bridge_out),
                *[str(f) for f in java_files],
            ],
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            text=True,
            errors="replace",
        )
        if r2.returncode != 0:
            print("[FAIL] Java bridge compilation failed:\n", r2.stderr)
            return 1

        class_count = len(list(bridge_out.rglob("*.class")))
        print(f"[PASS] Compiled {len(java_files)} Java source files -> {class_count} .class files (Java 11 bytecode, 0 errors).")
        if r2.stderr.strip():
            print("[INFO] javac warnings:\n" + r2.stderr.strip())
        if '--proxy-test' in sys.argv:
            import os
            cp = os.pathsep.join((str(bridge_out), str(stub_out)))
            fixture = ROOT / 'docs' / 'qa' / 'StreamPrefixTest.java'
            subprocess.run(['javac', '--release', '11', '-encoding', 'UTF-8', '-cp', cp,
                            '-d', str(bridge_out), str(fixture)], check=True)
            subprocess.run(['java', '-cp', cp, 'com.photonvr.douyin.StreamPrefixTest'],
                           check=True, timeout=25)
        return 0


if __name__ == "__main__":
    raise SystemExit(main())
