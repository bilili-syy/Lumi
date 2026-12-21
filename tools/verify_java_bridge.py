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
    public static long elapsedRealtimeNanos() { return System.nanoTime(); }
    public static void sleep(long ms) { try { Thread.sleep(ms); } catch (InterruptedException ignored) {} }
}
""",
    "android/os/Looper.java": """
package android.os;
public final class Looper {
    public static Looper getMainLooper() { return null; }
    public static Looper myLooper() { return null; }
}
""",
    "android/os/Handler.java": """
package android.os;
public class Handler {
    public Handler() {}
    public Handler(Looper looper) {}
    public boolean post(Runnable r) { return false; }
    public boolean postDelayed(Runnable r, long delayMillis) { return false; }
    public void removeCallbacks(Runnable r) {}
}
""",
    "android/os/HandlerThread.java": """
package android.os;
public class HandlerThread extends Thread {
    public HandlerThread(String name) { super(name); }
    public Looper getLooper() { return new Looper(); }
    public boolean quitSafely() { return true; }
}
""",
    "android/graphics/Bitmap.java": """
package android.graphics;
import java.io.OutputStream;
import java.nio.charset.StandardCharsets;
public final class Bitmap {
    public enum CompressFormat { JPEG, PNG, WEBP }
    private final int width;
    private final int height;
    private final boolean alpha;
    private boolean recycled;
    public Bitmap(int width, int height, boolean alpha) {
        this.width = width;
        this.height = height;
        this.alpha = alpha;
    }
    public int getWidth() { return width; }
    public int getHeight() { return height; }
    public boolean hasAlpha() { return alpha; }
    public boolean isRecycled() { return recycled; }
    public void recycle() { recycled = true; }
    public boolean compress(CompressFormat format, int quality, OutputStream stream) {
        if (recycled || format == null || stream == null) return false;
        try {
            String tag = format.name() + ":" + width + "x" + height + ":q" + quality;
            stream.write(tag.getBytes(StandardCharsets.US_ASCII));
            return true;
        } catch (Exception ignored) {
            return false;
        }
    }
    public static Bitmap createScaledBitmap(Bitmap src, int dstWidth, int dstHeight, boolean filter) {
        if (src == null) return null;
        if (src.width == dstWidth && src.height == dstHeight) return src;
        return new Bitmap(dstWidth, dstHeight, src.alpha);
    }
}
""",
    "android/graphics/BitmapFactory.java": """
package android.graphics;
import java.nio.charset.StandardCharsets;
public class BitmapFactory {
    public static Bitmap decodeByteArray(byte[] data, int offset, int length) {
        if (data == null || offset < 0 || length <= 0 || offset + length > data.length) return null;
        String s = new String(data, offset, length, StandardCharsets.US_ASCII);
        if (s.startsWith("STUB_IMG:")) {
            String[] parts = s.split(":");
            if (parts.length == 4) {
                try {
                    boolean alpha = "ALPHA".equals(parts[1]);
                    int w = Integer.parseInt(parts[2]);
                    int h = Integer.parseInt(parts[3]);
                    return new Bitmap(w, h, alpha);
                } catch (Exception ignored) {}
            }
        }
        return null;
    }
}
""",
    "android/graphics/SurfaceTexture.java": """
package android.graphics;
import android.os.Handler;
public class SurfaceTexture {
    public interface OnFrameAvailableListener {
        void onFrameAvailable(SurfaceTexture surfaceTexture);
    }
    public SurfaceTexture(int texName) {}
    public void setOnFrameAvailableListener(OnFrameAvailableListener listener) {}
    public void setOnFrameAvailableListener(OnFrameAvailableListener listener, Handler handler) {}
    public void updateTexImage() {}
    public void getTransformMatrix(float[] mtx) {}
    public void release() {}
}
""",
    "android/view/Surface.java": """
package android.view;
import android.graphics.SurfaceTexture;
public class Surface {
    private boolean released;
    public Surface(SurfaceTexture surfaceTexture) {}
    public boolean isValid() { return !released; }
    public void release() { released = true; }
}
""",
    "android/media/AudioAttributes.java": """
package android.media;
public final class AudioAttributes {
    public static final int USAGE_MEDIA = 1;
    public static final int CONTENT_TYPE_MOVIE = 3;
    public static final class Builder {
        public Builder setUsage(int usage) { return this; }
        public Builder setContentType(int contentType) { return this; }
        public AudioAttributes build() { return new AudioAttributes(); }
    }
}
""",
    "android/os/PersistableBundle.java": """
package android.os;
public class PersistableBundle { public int getInt(String key, int fallback) { return fallback; } }
""",
    "android/media/MediaPlayer.java": """
package android.media;
import android.view.Surface;
import java.io.IOException;
public class MediaPlayer {
    public static class MetricsConstants { public static final String FRAMES="frames", FRAMES_DROPPED="dropped"; }
    public android.os.PersistableBundle getMetrics() { return null; }
    public static final int MEDIA_INFO_VIDEO_RENDERING_START = 3;
    public interface OnPreparedListener { void onPrepared(MediaPlayer mp); }
    public interface OnVideoSizeChangedListener { void onVideoSizeChanged(MediaPlayer mp, int width, int height); }
    public interface OnInfoListener { boolean onInfo(MediaPlayer mp, int what, int extra); }
    public interface OnCompletionListener { void onCompletion(MediaPlayer mp); }
    public interface OnErrorListener { boolean onError(MediaPlayer mp, int what, int extra); }
    public void setAudioAttributes(AudioAttributes attributes) {}
    public void setSurface(Surface surface) {}
    public void setVolume(float leftVolume, float rightVolume) {}
    public void setDataSource(String path) throws IOException {}
    public void prepareAsync() {}
    public void start() {}
    public void pause() {}
    public void reset() {}
    public void release() {}
    public boolean isPlaying() { return false; }
    public int getVideoWidth() { return 0; }
    public int getVideoHeight() { return 0; }
    public void setOnPreparedListener(OnPreparedListener listener) {}
    public void setOnVideoSizeChangedListener(OnVideoSizeChangedListener listener) {}
    public void setOnInfoListener(OnInfoListener listener) {}
    public void setOnCompletionListener(OnCompletionListener listener) {}
    public void setOnErrorListener(OnErrorListener listener) {}
}
""",
    "android/opengl/EGLDisplay.java": """
package android.opengl;
public class EGLDisplay {}
""",
    "android/opengl/EGLContext.java": """
package android.opengl;
public class EGLContext {}
""",
    "android/opengl/EGLSurface.java": """
package android.opengl;
public class EGLSurface {}
""",
    "android/opengl/EGLConfig.java": """
package android.opengl;
public class EGLConfig {}
""",
    "android/opengl/EGL14.java": """
package android.opengl;
public class EGL14 {
    public static final int EGL_DEFAULT_DISPLAY = 0;
    public static final EGLDisplay EGL_NO_DISPLAY = null;
    public static final EGLContext EGL_NO_CONTEXT = null;
    public static final EGLSurface EGL_NO_SURFACE = null;
    public static final int EGL_RED_SIZE = 0x3024;
    public static final int EGL_GREEN_SIZE = 0x3023;
    public static final int EGL_BLUE_SIZE = 0x3022;
    public static final int EGL_ALPHA_SIZE = 0x3021;
    public static final int EGL_RENDERABLE_TYPE = 0x3040;
    public static final int EGL_OPENGL_ES2_BIT = 0x0004;
    public static final int EGL_SURFACE_TYPE = 0x3033;
    public static final int EGL_PBUFFER_BIT = 0x0001;
    public static final int EGL_CONTEXT_CLIENT_VERSION = 0x3098;
    public static final int EGL_WIDTH = 0x3057;
    public static final int EGL_HEIGHT = 0x3056;
    public static final int EGL_NONE = 0x3038;
    public static EGLDisplay eglGetDisplay(int displayId) { return null; }
    public static boolean eglInitialize(EGLDisplay dpy, int[] major, int majorOffset, int[] minor, int minorOffset) { return false; }
    public static boolean eglChooseConfig(EGLDisplay dpy, int[] attribList, int attribOffset, EGLConfig[] configs, int configsOffset, int configSize, int[] numConfig, int numConfigOffset) { return false; }
    public static EGLContext eglCreateContext(EGLDisplay dpy, EGLConfig config, EGLContext shareContext, int[] attribList, int offset) { return null; }
    public static EGLSurface eglCreatePbufferSurface(EGLDisplay dpy, EGLConfig config, int[] attribList, int offset) { return null; }
    public static boolean eglMakeCurrent(EGLDisplay dpy, EGLSurface draw, EGLSurface read, EGLContext ctx) { return false; }
    public static boolean eglDestroySurface(EGLDisplay dpy, EGLSurface surface) { return false; }
    public static boolean eglDestroyContext(EGLDisplay dpy, EGLContext ctx) { return false; }
    public static boolean eglTerminate(EGLDisplay dpy) { return false; }
}
""",
    "android/opengl/GLES11Ext.java": """
package android.opengl;
public class GLES11Ext {
    public static final int GL_TEXTURE_EXTERNAL_OES = 0x8D65;
}
""",
    "android/opengl/GLES20.java": """
package android.opengl;
import java.nio.Buffer;
public class GLES20 {
    public static final int GL_TEXTURE_2D = 0x0DE1;
    public static final int GL_TEXTURE0 = 0x84C0;
    public static final int GL_TEXTURE_MIN_FILTER = 0x2801;
    public static final int GL_TEXTURE_MAG_FILTER = 0x2800;
    public static final int GL_TEXTURE_WRAP_S = 0x2802;
    public static final int GL_TEXTURE_WRAP_T = 0x2803;
    public static final int GL_LINEAR = 0x2601;
    public static final int GL_CLAMP_TO_EDGE = 0x812F;
    public static final int GL_RGBA = 0x1908;
    public static final int GL_UNSIGNED_BYTE = 0x1401;
    public static final int GL_FLOAT = 0x1406;
    public static final int GL_TRIANGLE_STRIP = 0x0005;
    public static final int GL_FRAMEBUFFER = 0x8D40;
    public static final int GL_COLOR_ATTACHMENT0 = 0x8CE0;
    public static final int GL_FRAMEBUFFER_COMPLETE = 0x8CD5;
    public static final int GL_PACK_ALIGNMENT = 0x0D05;
    public static final int GL_VERTEX_SHADER = 0x8B31;
    public static final int GL_FRAGMENT_SHADER = 0x8B30;
    public static final int GL_COMPILE_STATUS = 0x8B81;
    public static final int GL_LINK_STATUS = 0x8B82;
    public static final int GL_NO_ERROR = 0;
    public static int glGetError() { return GL_NO_ERROR; }
    public static void glGenTextures(int n, int[] textures, int offset) {}
    public static void glDeleteTextures(int n, int[] textures, int offset) {}
    public static void glBindTexture(int target, int texture) {}
    public static void glActiveTexture(int texture) {}
    public static void glTexParameteri(int target, int pname, int param) {}
    public static void glTexImage2D(int target, int level, int internalformat, int width, int height, int border, int format, int type, Buffer pixels) {}
    public static void glGenFramebuffers(int n, int[] framebuffers, int offset) {}
    public static void glDeleteFramebuffers(int n, int[] framebuffers, int offset) {}
    public static void glBindFramebuffer(int target, int framebuffer) {}
    public static void glFramebufferTexture2D(int target, int attachment, int textarget, int texture, int level) {}
    public static int glCheckFramebufferStatus(int target) { return GL_FRAMEBUFFER_COMPLETE; }
    public static void glViewport(int x, int y, int width, int height) {}
    public static int glCreateShader(int type) { return 0; }
    public static void glShaderSource(int shader, String string) {}
    public static void glCompileShader(int shader) {}
    public static void glGetShaderiv(int shader, int pname, int[] params, int offset) {}
    public static String glGetShaderInfoLog(int shader) { return ""; }
    public static void glDeleteShader(int shader) {}
    public static int glCreateProgram() { return 0; }
    public static void glAttachShader(int program, int shader) {}
    public static void glLinkProgram(int program) {}
    public static void glGetProgramiv(int program, int pname, int[] params, int offset) {}
    public static String glGetProgramInfoLog(int program) { return ""; }
    public static void glDeleteProgram(int program) {}
    public static void glUseProgram(int program) {}
    public static int glGetAttribLocation(int program, String name) { return -1; }
    public static int glGetUniformLocation(int program, String name) { return -1; }
    public static void glUniform1i(int location, int x) {}
    public static void glUniformMatrix4fv(int location, int count, boolean transpose, float[] value, int offset) {}
    public static void glEnableVertexAttribArray(int index) {}
    public static void glDisableVertexAttribArray(int index) {}
    public static void glVertexAttribPointer(int indx, int size, int type, boolean normalized, int stride, Buffer ptr) {}
    public static void glDrawArrays(int mode, int first, int count) {}
    public static void glPixelStorei(int pname, int param) {}
    public static void glReadPixels(int x, int y, int width, int height, int format, int type, Buffer pixels) {}
}
""",
    "android/opengl/GLES30.java": """
package android.opengl;
import java.nio.Buffer;
public class GLES30 extends GLES20 {
    public static final int GL_PIXEL_PACK_BUFFER = 0x88EB;
    public static final int GL_STREAM_READ = 0x88E1;
    public static final int GL_MAP_READ_BIT = 0x0001;
    public static void glGenBuffers(int n, int[] buffers, int offset) {}
    public static void glBindBuffer(int target, int buffer) {}
    public static void glBufferData(int target, int size, Buffer data, int usage) {}
    public static void glReadPixels(int x, int y, int width, int height, int format, int type, int offset) {}
    public static Buffer glMapBufferRange(int target, int offset, int length, int access) { return null; }
    public static boolean glUnmapBuffer(int target) { return true; }
    public static void glDeleteBuffers(int n, int[] buffers, int offset) {}
}
""",
    "android/webkit/CookieManager.java": """
package android.webkit;
public abstract class CookieManager {
    public static CookieManager getInstance() { return null; }
    public abstract void setAcceptCookie(boolean accept);
    public abstract void setCookie(String url, String value);
    public abstract String getCookie(String url);
    public abstract void flush();
}
""",
    "android/webkit/WebSettings.java": """
package android.webkit;
public abstract class WebSettings {
    public abstract void setJavaScriptEnabled(boolean flag);
    public abstract void setDomStorageEnabled(boolean flag);
    public abstract void setUserAgentString(String ua);
}
""",
    "android/webkit/WebViewClient.java": """
package android.webkit;
import android.graphics.Bitmap;
public class WebViewClient {
    public void onPageStarted(WebView view, String url, Bitmap favicon) {}
    public void onPageFinished(WebView view, String url) {}
}
""",
    "android/webkit/WebView.java": """
package android.webkit;
import android.content.Context;
public class WebView {
    public WebView(Context context) {}
    public WebSettings getSettings() { return null; }
    public void setWebViewClient(WebViewClient client) {}
    public void loadUrl(String url) {}
    public void stopLoading() {}
    public void destroy() {}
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
    "org/json/JSONObject.java": r"""
package org.json;
import java.util.Iterator;
import java.util.LinkedHashMap;
import java.util.Map;
public class JSONObject {
    public static final Object NULL = new Object();
    private final Map<String, Object> map = new LinkedHashMap<>();
    public JSONObject() {}
    public JSONObject(String json) throws JSONException {
        if (json == null) throw new JSONException("null");
        Object parsed = new MiniJsonParser(json).parseValue();
        if (!(parsed instanceof JSONObject)) throw new JSONException("Expected JSONObject");
        this.map.putAll(((JSONObject) parsed).map);
    }
    public JSONObject(Map<?, ?> copyFrom) {
        if (copyFrom != null) {
            for (Map.Entry<?, ?> e : copyFrom.entrySet()) {
                if (e.getKey() != null) map.put(String.valueOf(e.getKey()), e.getValue());
            }
        }
    }
    public JSONObject put(String name, Object value) throws JSONException {
        if (name == null) throw new JSONException("null key");
        if (value == null) map.remove(name); else map.put(name, value);
        return this;
    }
    public JSONObject put(String name, boolean value) throws JSONException { return put(name, Boolean.valueOf(value)); }
    public JSONObject put(String name, int value) throws JSONException { return put(name, Integer.valueOf(value)); }
    public JSONObject put(String name, long value) throws JSONException { return put(name, Long.valueOf(value)); }
    public JSONObject put(String name, double value) throws JSONException { return put(name, Double.valueOf(value)); }
    public Object opt(String name) { return name == null ? null : map.get(name); }
    public String getString(String name) throws JSONException {
        Object v = opt(name);
        if (v == null || v == NULL) throw new JSONException("Missing " + name);
        return String.valueOf(v);
    }
    public String optString(String name) { return optString(name, ""); }
    public String optString(String name, String fallback) {
        Object v = opt(name);
        return (v == null || v == NULL) ? fallback : String.valueOf(v);
    }
    public int optInt(String name) { return optInt(name, 0); }
    public int optInt(String name, int fallback) {
        Object v = opt(name);
        if (v instanceof Number) return ((Number) v).intValue();
        if (v instanceof String) { try { return Integer.parseInt((String) v); } catch (Exception ignored) {} }
        return fallback;
    }
    public long optLong(String name) { return optLong(name, 0L); }
    public long optLong(String name, long fallback) {
        Object v = opt(name);
        if (v instanceof Number) return ((Number) v).longValue();
        if (v instanceof String) { try { return Long.parseLong((String) v); } catch (Exception ignored) {} }
        return fallback;
    }
    public double optDouble(String name) { return optDouble(name, Double.NaN); }
    public double optDouble(String name, double fallback) {
        Object v = opt(name);
        if (v instanceof Number) return ((Number) v).doubleValue();
        if (v instanceof String) { try { return Double.parseDouble((String) v); } catch (Exception ignored) {} }
        return fallback;
    }
    public boolean optBoolean(String name) { return optBoolean(name, false); }
    public boolean optBoolean(String name, boolean fallback) {
        Object v = opt(name);
        if (v instanceof Boolean) return ((Boolean) v).booleanValue();
        if (v instanceof String) return Boolean.parseBoolean((String) v);
        return fallback;
    }
    public JSONObject optJSONObject(String name) {
        Object v = opt(name);
        return v instanceof JSONObject ? (JSONObject) v : null;
    }
    public JSONArray optJSONArray(String name) {
        Object v = opt(name);
        return v instanceof JSONArray ? (JSONArray) v : null;
    }
    public JSONArray names() {
        if (map.isEmpty()) return null;
        JSONArray a = new JSONArray();
        for (String k : map.keySet()) a.put(k);
        return a;
    }
    public boolean has(String name) { return name != null && map.containsKey(name); }
    public boolean isNull(String name) { Object v = opt(name); return v == null || v == NULL; }
    public Iterator<String> keys() { return map.keySet().iterator(); }
    public int length() { return map.size(); }
    public Object remove(String name) { return map.remove(name); }
    public String toString() {
        StringBuilder sb = new StringBuilder("{");
        boolean first = true;
        for (Map.Entry<String, Object> e : map.entrySet()) {
            if (!first) sb.append(',');
            first = false;
            sb.append(quote(e.getKey())).append(':').append(valueToJson(e.getValue()));
        }
        return sb.append('}').toString();
    }
    static String quote(String s) {
        StringBuilder sb = new StringBuilder();
        sb.append('"');
        for (int i = 0; i < s.length(); i++) {
            char c = s.charAt(i);
            if (c == '"' || c == '\\') sb.append('\\').append(c);
            else if (c == '\n') sb.append("\\n");
            else if (c == '\r') sb.append("\\r");
            else if (c == '\t') sb.append("\\t");
            else sb.append(c);
        }
        return sb.append('"').toString();
    }
    static String valueToJson(Object v) {
        if (v == null || v == NULL) return "null";
        if (v instanceof String) return quote((String) v);
        return String.valueOf(v);
    }
    static final class MiniJsonParser {
        private final String s;
        private int i;
        MiniJsonParser(String s) { this.s = s; }
        Object parseValue() throws JSONException {
            skipWs();
            if (i >= s.length()) throw new JSONException("EOF");
            char c = s.charAt(i);
            if (c == '{') return parseObject();
            if (c == '[') return parseArray();
            if (c == '"') return parseString();
            if (s.startsWith("true", i)) { i += 4; return Boolean.TRUE; }
            if (s.startsWith("false", i)) { i += 5; return Boolean.FALSE; }
            if (s.startsWith("null", i)) { i += 4; return NULL; }
            return parseNumber();
        }
        private JSONObject parseObject() throws JSONException {
            i++;
            JSONObject obj = new JSONObject();
            skipWs();
            if (i < s.length() && s.charAt(i) == '}') { i++; return obj; }
            while (i < s.length()) {
                skipWs();
                String key = parseString();
                skipWs();
                if (i >= s.length() || s.charAt(i) != ':') throw new JSONException("Expected :");
                i++;
                obj.put(key, parseValue());
                skipWs();
                if (i < s.length() && s.charAt(i) == ',') { i++; continue; }
                if (i < s.length() && s.charAt(i) == '}') { i++; return obj; }
                throw new JSONException("Expected , or }");
            }
            throw new JSONException("Unterminated object");
        }
        private JSONArray parseArray() throws JSONException {
            i++;
            JSONArray arr = new JSONArray();
            skipWs();
            if (i < s.length() && s.charAt(i) == ']') { i++; return arr; }
            while (i < s.length()) {
                arr.put(parseValue());
                skipWs();
                if (i < s.length() && s.charAt(i) == ',') { i++; continue; }
                if (i < s.length() && s.charAt(i) == ']') { i++; return arr; }
                throw new JSONException("Expected , or ]");
            }
            throw new JSONException("Unterminated array");
        }
        private String parseString() throws JSONException {
            if (i >= s.length() || s.charAt(i) != '"') throw new JSONException("Expected string");
            i++;
            StringBuilder sb = new StringBuilder();
            while (i < s.length()) {
                char c = s.charAt(i++);
                if (c == '"') return sb.toString();
                if (c == '\\' && i < s.length()) {
                    char e = s.charAt(i++);
                    if (e == 'n') sb.append('\n');
                    else if (e == 'r') sb.append('\r');
                    else if (e == 't') sb.append('\t');
                    else sb.append(e);
                } else {
                    sb.append(c);
                }
            }
            throw new JSONException("Unterminated string");
        }
        private Number parseNumber() throws JSONException {
            int start = i;
            while (i < s.length()) {
                char c = s.charAt(i);
                if ((c >= '0' && c <= '9') || c == '-' || c == '+' || c == '.' || c == 'e' || c == 'E') i++;
                else break;
            }
            String num = s.substring(start, i);
            try {
                if (num.contains(".") || num.contains("e") || num.contains("E")) return Double.valueOf(num);
                return Long.valueOf(num);
            } catch (Exception e) {
                throw new JSONException("Bad number: " + num);
            }
        }
        private void skipWs() {
            while (i < s.length() && Character.isWhitespace(s.charAt(i))) i++;
        }
    }
}
""",
    "org/json/JSONArray.java": """
package org.json;
import java.util.ArrayList;
import java.util.List;
public class JSONArray {
    private final List<Object> list = new ArrayList<>();
    public JSONArray() {}
    public JSONArray(String json) throws JSONException {
        Object parsed = new JSONObject.MiniJsonParser(json).parseValue();
        if (!(parsed instanceof JSONArray)) throw new JSONException("Expected JSONArray");
        this.list.addAll(((JSONArray) parsed).list);
    }
    public JSONArray put(Object value) { list.add(value); return this; }
    public JSONArray put(int value) { list.add(Integer.valueOf(value)); return this; }
    public JSONArray put(long value) { list.add(Long.valueOf(value)); return this; }
    public int length() { return list.size(); }
    public Object opt(int index) { return (index >= 0 && index < list.size()) ? list.get(index) : null; }
    public String optString(int index) { return optString(index, ""); }
    public String optString(int index, String fallback) {
        Object v = opt(index);
        return (v == null || v == JSONObject.NULL) ? fallback : String.valueOf(v);
    }
    public int optInt(int index) { return optInt(index, 0); }
    public int optInt(int index, int fallback) {
        Object v = opt(index);
        return v instanceof Number ? ((Number) v).intValue() : fallback;
    }
    public long optLong(int index) { return optLong(index, 0L); }
    public long optLong(int index, long fallback) {
        Object v = opt(index);
        return v instanceof Number ? ((Number) v).longValue() : fallback;
    }
    public JSONObject optJSONObject(int index) {
        Object v = opt(index);
        return v instanceof JSONObject ? (JSONObject) v : null;
    }
    public JSONArray optJSONArray(int index) {
        Object v = opt(index);
        return v instanceof JSONArray ? (JSONArray) v : null;
    }
    public String toString() {
        StringBuilder sb = new StringBuilder("[");
        for (int i = 0; i < list.size(); i++) {
            if (i > 0) sb.append(',');
            sb.append(JSONObject.valueToJson(list.get(i)));
        }
        return sb.append(']').toString();
    }
}
""",
}

LIVE_PROXY_TEST_JAVA = r"""
package com.photonvr.douyin;

import android.content.Context;
import android.content.SharedPreferences;
import android.content.pm.PackageManager;
import com.sun.net.httpserver.Headers;
import com.sun.net.httpserver.HttpServer;
import ink.pengfei.douyin.model.LiveRoom;
import ink.pengfei.douyin.net.CookieStore;
import ink.pengfei.douyin.net.Http;

import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.InetSocketAddress;
import java.net.URL;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collections;
import java.util.HashMap;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Random;
import java.util.Set;
import java.util.concurrent.CopyOnWriteArrayList;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.Future;
import java.util.concurrent.TimeUnit;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import org.json.JSONArray;
import org.json.JSONObject;

/** JVM-only loopback test suite for /live/ HLS proxy rewriting, streaming, headers, and room isolation. */
public class LiveStreamProxyTest {

    private static final class MemoryPrefs implements SharedPreferences {
        private final Map<String, Object> data = new HashMap<>();
        @Override public synchronized String getString(String k, String d) { Object v = data.get(k); return v instanceof String ? (String) v : d; }
        @Override public synchronized int getInt(String k, int d) { Object v = data.get(k); return v instanceof Integer ? (Integer) v : d; }
        @Override public synchronized long getLong(String k, long d) { Object v = data.get(k); return v instanceof Long ? (Long) v : d; }
        @Override public synchronized boolean getBoolean(String k, boolean d) { Object v = data.get(k); return v instanceof Boolean ? (Boolean) v : d; }
        @Override public synchronized Set<String> getStringSet(String k, Set<String> d) { return d; }
        @Override public synchronized Map<String, ?> getAll() { return new HashMap<>(data); }
        @Override public synchronized boolean contains(String k) { return data.containsKey(k); }
        @Override public Editor edit() {
            return new Editor() {
                @Override public Editor putString(String k, String v) { synchronized (MemoryPrefs.this) { data.put(k, v); } return this; }
                @Override public Editor putInt(String k, int v) { synchronized (MemoryPrefs.this) { data.put(k, v); } return this; }
                @Override public Editor putLong(String k, long v) { synchronized (MemoryPrefs.this) { data.put(k, v); } return this; }
                @Override public Editor putBoolean(String k, boolean v) { synchronized (MemoryPrefs.this) { data.put(k, v); } return this; }
                @Override public Editor putStringSet(String k, Set<String> v) { return this; }
                @Override public Editor remove(String k) { synchronized (MemoryPrefs.this) { data.remove(k); } return this; }
                @Override public Editor clear() { synchronized (MemoryPrefs.this) { data.clear(); } return this; }
                @Override public void apply() {}
                @Override public boolean commit() { return true; }
            };
        }
    }

    private static final class StubContext extends Context {
        private final SharedPreferences prefs = new MemoryPrefs();
        @Override public Context getApplicationContext() { return this; }
        @Override public SharedPreferences getSharedPreferences(String name, int mode) { return prefs; }
        @Override public Object getSystemService(String name) { return null; }
        @Override public File getExternalFilesDir(String type) { return new File(System.getProperty("java.io.tmpdir")); }
        @Override public File getFilesDir() { return new File(System.getProperty("java.io.tmpdir")); }
        @Override public File getCacheDir() { return new File(System.getProperty("java.io.tmpdir")); }
        @Override public PackageManager getPackageManager() { return null; }
        @Override public String getPackageName() { return "com.photonvr.test"; }
    }

    private static final class HttpResult {
        int code;
        String contentType;
        String cacheControl;
        long contentLength;
        byte[] body;
    }

    static void check(boolean ok, String label) {
        if (!ok) throw new AssertionError("FAILED: " + label);
        System.out.println("PASS [live] " + label);
    }

    static HttpResult fetch(String url, String method, String range) throws IOException {
        HttpURLConnection c = (HttpURLConnection) new URL(url).openConnection();
        c.setInstanceFollowRedirects(false);
        c.setConnectTimeout(3000);
        c.setReadTimeout(5000);
        c.setRequestMethod(method);
        if (range != null) c.setRequestProperty("Range", range);
        try {
            HttpResult r = new HttpResult();
            r.code = c.getResponseCode();
            r.contentType = c.getContentType();
            r.cacheControl = c.getHeaderField("Cache-Control");
            r.contentLength = c.getContentLengthLong();
            InputStream in = r.code >= 400 ? c.getErrorStream() : c.getInputStream();
            ByteArrayOutputStream bos = new ByteArrayOutputStream();
            if (in != null) {
                try (InputStream stream = in) {
                    byte[] buf = new byte[8192];
                    int n;
                    while ((n = stream.read(buf)) != -1) bos.write(buf, 0, n);
                }
            }
            r.body = bos.toByteArray();
            return r;
        } finally {
            c.disconnect();
        }
    }

    static byte[] concat(byte[] a, byte[] b) {
        byte[] out = new byte[a.length + b.length];
        System.arraycopy(a, 0, out, 0, a.length);
        System.arraycopy(b, 0, out, a.length, b.length);
        return out;
    }

    static String extractUriAttr(String line) {
        Matcher m = Pattern.compile("URI=\"([^\"]+)\"").matcher(line);
        return m.find() ? m.group(1) : "";
    }

    public static void main(String[] args) throws Exception {
        byte[] keyBytes = "0123456789ABCDEF".getBytes(StandardCharsets.US_ASCII);
        byte[] initBytes = new byte[64];
        for (int i = 0; i < initBytes.length; i++) initBytes[i] = (byte) (i + 1);
        byte[] seg0Bytes = "TS-SEGMENT-ZERO-DATA".getBytes(StandardCharsets.US_ASCII);
        byte[] seg1Bytes = "TS-SEGMENT-ONE-ROOT-RELATIVE".getBytes(StandardCharsets.US_ASCII);
        byte[] seg2Bytes = "M4S-SEGMENT-TWO-ABSOLUTE".getBytes(StandardCharsets.US_ASCII);
        byte[] audioBytes = "AAC-AUDIO-SEGMENT-0".getBytes(StandardCharsets.US_ASCII);
        byte[] chunkA1 = "ROOM_A_CHUNK_1_".getBytes(StandardCharsets.US_ASCII);
        byte[] chunkA2 = "ROOM_A_CHUNK_2_END".getBytes(StandardCharsets.US_ASCII);
        byte[] fastABytes = "ROOM_A_FAST_SEG".getBytes(StandardCharsets.US_ASCII);
        byte[] chunkB1 = "ROOM_B_CHUNK_1_".getBytes(StandardCharsets.US_ASCII);
        byte[] chunkB2 = "ROOM_B_CHUNK_2_END".getBytes(StandardCharsets.US_ASCII);
        byte[] failoverSegBytes = "FAILOVER_OK_SEG_DATA".getBytes(StandardCharsets.US_ASCII);
        byte[] joinedBody = new byte[StreamPrefix.LIMIT + 32768];
        new Random(77).nextBytes(joinedBody);

        List<String> headerErrors = new CopyOnWriteArrayList<>();
        CountDownLatch roomAInFlight = new CountDownLatch(1);
        CountDownLatch releaseRoomA = new CountDownLatch(1);
        CountDownLatch hangAInFlight = new CountDownLatch(1);
        CountDownLatch roomBInFlight = new CountDownLatch(1);
        CountDownLatch releaseRoomB = new CountDownLatch(1);
        CountDownLatch bridgeInFlight = new CountDownLatch(1);
        CountDownLatch releaseBridge = new CountDownLatch(1);
        CountDownLatch joinedTailRequested = new CountDownLatch(1);
        CountDownLatch joinedPrefixReceived = new CountDownLatch(1);

        ExecutorService serverPool = Executors.newCachedThreadPool();
        ExecutorService clientPool = Executors.newCachedThreadPool();
        HttpServer server = HttpServer.create(new InetSocketAddress("127.0.0.1", 0), 0);
        server.setExecutor(serverPool);
        final int upPort = server.getAddress().getPort();
        final String upOrigin = "http://127.0.0.1:" + upPort;

        server.createContext("/", ex -> {
            try {
                Headers h = ex.getRequestHeaders();
                String p = ex.getRequestURI().getPath();
                if ("/joined/clip".equals(p)) {
                    String range = h.getFirst("Range");
                    int start = 0;
                    int end = joinedBody.length - 1;
                    if (range != null && range.startsWith("bytes=")) {
                        String[] pair = range.substring(6).split("-");
                        start = Integer.parseInt(pair[0]);
                        if (pair.length > 1 && !pair[1].isEmpty()) end = Integer.parseInt(pair[1]);
                    }
                    if (start == StreamPrefix.LIMIT) {
                        joinedTailRequested.countDown();
                        try { joinedPrefixReceived.await(4, TimeUnit.SECONDS); } catch (InterruptedException ignored) {}
                    }
                    ex.getResponseHeaders().set("ETag", "\"v-joined\"");
                    ex.getResponseHeaders().set("Content-Type", "video/mp4");
                    ex.getResponseHeaders().set("Content-Range", "bytes " + start + "-" + end + "/" + joinedBody.length);
                    ex.sendResponseHeaders(206, end - start + 1);
                    ex.getResponseBody().write(joinedBody, start, end - start + 1);
                    return;
                }
                if (!LiveStreamProxy.LIVE_REFERER.equals(h.getFirst("Referer"))) {
                    headerErrors.add("bad Referer on " + ex.getRequestURI() + ": " + h.getFirst("Referer"));
                }
                if (!LiveStreamProxy.LIVE_ORIGIN.equals(h.getFirst("Origin"))) {
                    headerErrors.add("bad Origin on " + ex.getRequestURI() + ": " + h.getFirst("Origin"));
                }
                if (!Http.UA.equals(h.getFirst("User-Agent"))) {
                    headerErrors.add("bad UA on " + ex.getRequestURI() + ": " + h.getFirst("User-Agent"));
                }
                if (h.getFirst("Cookie") != null) {
                    headerErrors.add("leaked Cookie to non-douyin host on " + ex.getRequestURI());
                }

                if ("/failover/503.m3u8".equals(p)) {
                    ex.sendResponseHeaders(503, -1);
                    return;
                }
                if ("/failover/ok.m3u8".equals(p)) {
                    byte[] b = "#EXTM3U\n#EXTINF:4.0,\nok.ts\n".getBytes(StandardCharsets.UTF_8);
                    ex.getResponseHeaders().set("Content-Type", "application/vnd.apple.mpegurl");
                    ex.sendResponseHeaders(200, b.length);
                    ex.getResponseBody().write(b);
                    return;
                }
                if ("/failover/ok.ts".equals(p)) {
                    ex.getResponseHeaders().set("Content-Type", "video/mp2t");
                    ex.sendResponseHeaders(200, failoverSegBytes.length);
                    ex.getResponseBody().write(failoverSegBytes);
                    return;
                }
                if ("/entry/master.m3u8".equals(p)) {
                    ex.getResponseHeaders().set("Location", "/cdn/v1/master.m3u8");
                    ex.sendResponseHeaders(302, -1);
                    return;
                }
                if ("/cdn/v1/master.m3u8".equals(p)) {
                    String m3u8 = "#EXTM3U\n"
                            + "#EXT-X-VERSION:3\n"
                            + "#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID=\"aac\",NAME=\"zh\",URI=\"audio/index.m3u8\"\n"
                            + "#EXT-X-STREAM-INF:BANDWIDTH=2000000,RESOLUTION=1920x1080\n"
                            + "video/media.m3u8?token=abc\n"
                            + "#EXT-X-I-FRAME-STREAM-INF:BANDWIDTH=300000,URI=\"/abs/iframe.m3u8\"\n";
                    byte[] b = m3u8.getBytes(StandardCharsets.UTF_8);
                    ex.getResponseHeaders().set("Content-Type", "application/vnd.apple.mpegurl");
                    ex.sendResponseHeaders(200, b.length);
                    ex.getResponseBody().write(b);
                    return;
                }
                if ("/cdn/v1/video/media.m3u8".equals(p)) {
                    String m3u8 = "#EXTM3U\n"
                            + "#EXT-X-TARGETDURATION:4\n"
                            + "#EXT-X-MEDIA-SEQUENCE:10\n"
                            + "#EXT-X-KEY:METHOD=AES-128,URI=\"keys/enc.key\",IV=0x0001\n"
                            + "#EXT-X-MAP:URI=\"init.mp4\",BYTERANGE=\"16@0\"\n"
                            + "#EXTINF:4.0,\n"
                            + "seg0.ts?seq=10\n"
                            + "#EXTINF:4.0,\n"
                            + "/cdn/v1/video/seg1.ts\n"
                            + "#EXTINF:4.0,\n"
                            + upOrigin + "/abs/seg2.m4s\n";
                    byte[] b = m3u8.getBytes(StandardCharsets.UTF_8);
                    ex.getResponseHeaders().set("Content-Type", "application/vnd.apple.mpegurl");
                    ex.sendResponseHeaders(200, b.length);
                    ex.getResponseBody().write(b);
                    return;
                }
                if ("/cdn/v1/audio/index.m3u8".equals(p)) {
                    byte[] b = "#EXTM3U\n#EXTINF:4.0,\naudio0.aac\n".getBytes(StandardCharsets.UTF_8);
                    ex.getResponseHeaders().set("Content-Type", "application/vnd.apple.mpegurl");
                    ex.sendResponseHeaders(200, b.length);
                    ex.getResponseBody().write(b);
                    return;
                }
                if ("/cdn/v1/video/keys/enc.key".equals(p)) {
                    ex.getResponseHeaders().set("Content-Type", "application/octet-stream");
                    ex.sendResponseHeaders(200, keyBytes.length);
                    ex.getResponseBody().write(keyBytes);
                    return;
                }
                if ("/cdn/v1/video/init.mp4".equals(p)) {
                    String range = h.getFirst("Range");
                    if ("bytes=0-15".equals(range)) {
                        ex.getResponseHeaders().set("Content-Type", "video/mp4");
                        ex.getResponseHeaders().set("Content-Range", "bytes 0-15/" + initBytes.length);
                        ex.sendResponseHeaders(206, 16);
                        ex.getResponseBody().write(initBytes, 0, 16);
                    } else {
                        ex.getResponseHeaders().set("Content-Type", "video/mp4");
                        ex.sendResponseHeaders(200, initBytes.length);
                        ex.getResponseBody().write(initBytes);
                    }
                    return;
                }
                if ("/cdn/v1/video/seg0.ts".equals(p)) {
                    ex.getResponseHeaders().set("Content-Type", "video/mp2t");
                    ex.sendResponseHeaders(200, seg0Bytes.length);
                    ex.getResponseBody().write(seg0Bytes);
                    return;
                }
                if ("/cdn/v1/video/seg1.ts".equals(p)) {
                    ex.getResponseHeaders().set("Content-Type", "video/mp2t");
                    ex.sendResponseHeaders(200, seg1Bytes.length);
                    ex.getResponseBody().write(seg1Bytes);
                    return;
                }
                if ("/abs/seg2.m4s".equals(p)) {
                    ex.getResponseHeaders().set("Content-Type", "video/mp4");
                    ex.sendResponseHeaders(200, seg2Bytes.length);
                    ex.getResponseBody().write(seg2Bytes);
                    return;
                }
                if ("/cdn/v1/audio/audio0.aac".equals(p)) {
                    ex.getResponseHeaders().set("Content-Type", "audio/aac");
                    ex.sendResponseHeaders(200, audioBytes.length);
                    ex.getResponseBody().write(audioBytes);
                    return;
                }
                if ("/roomA/live.m3u8".equals(p)) {
                    byte[] b = "#EXTM3U\n#EXTINF:4.0,\nslowA.ts\n#EXTINF:4.0,\nfastA.ts\n".getBytes(StandardCharsets.UTF_8);
                    ex.getResponseHeaders().set("Content-Type", "application/vnd.apple.mpegurl");
                    ex.sendResponseHeaders(200, b.length);
                    ex.getResponseBody().write(b);
                    return;
                }
                if ("/roomA/slowA.ts".equals(p)) {
                    ex.getResponseHeaders().set("Content-Type", "video/mp2t");
                    ex.sendResponseHeaders(200, 0); // chunked
                    OutputStream os = ex.getResponseBody();
                    os.write(chunkA1);
                    os.flush();
                    roomAInFlight.countDown();
                    try { releaseRoomA.await(5, TimeUnit.SECONDS); } catch (InterruptedException ignored) {}
                    os.write(chunkA2);
                    os.flush();
                    return;
                }
                if ("/roomA/fastA.ts".equals(p)) {
                    ex.getResponseHeaders().set("Content-Type", "video/mp2t");
                    ex.sendResponseHeaders(200, fastABytes.length);
                    ex.getResponseBody().write(fastABytes);
                    return;
                }
                if ("/roomA/hang.m3u8".equals(p)) {
                    byte[] b = "#EXTM3U\n#EXTINF:4.0,\nhangA.ts\n".getBytes(StandardCharsets.UTF_8);
                    ex.getResponseHeaders().set("Content-Type", "application/vnd.apple.mpegurl");
                    ex.sendResponseHeaders(200, b.length);
                    ex.getResponseBody().write(b);
                    return;
                }
                if ("/roomA/hangA.ts".equals(p)) {
                    ex.getResponseHeaders().set("Content-Type", "video/mp2t");
                    ex.sendResponseHeaders(200, 0);
                    OutputStream os = ex.getResponseBody();
                    os.write(chunkA1);
                    os.flush();
                    hangAInFlight.countDown();
                    try {
                        for (int i = 0; i < 60; i++) {
                            Thread.sleep(100);
                            os.write(chunkA1);
                            os.flush();
                        }
                    } catch (IOException | InterruptedException ignored) {
                        // Expected when room switch aborts this upstream socket.
                    }
                    return;
                }
                if ("/roomB/live.m3u8".equals(p)) {
                    byte[] b = "#EXTM3U\n#EXTINF:4.0,\nslowB.ts\n".getBytes(StandardCharsets.UTF_8);
                    ex.getResponseHeaders().set("Content-Type", "application/vnd.apple.mpegurl");
                    ex.sendResponseHeaders(200, b.length);
                    ex.getResponseBody().write(b);
                    return;
                }
                if ("/roomB/slowB.ts".equals(p)) {
                    ex.getResponseHeaders().set("Content-Type", "video/mp2t");
                    ex.sendResponseHeaders(200, 0);
                    OutputStream os = ex.getResponseBody();
                    os.write(chunkB1);
                    os.flush();
                    roomBInFlight.countDown();
                    try { releaseRoomB.await(5, TimeUnit.SECONDS); } catch (InterruptedException ignored) {}
                    os.write(chunkB2);
                    os.flush();
                    return;
                }
                if ("/roomBridge/live.m3u8".equals(p)) {
                    byte[] b = "#EXTM3U\n#EXTINF:4.0,\nslowBridge.ts\n".getBytes(StandardCharsets.UTF_8);
                    ex.getResponseHeaders().set("Content-Type", "application/vnd.apple.mpegurl");
                    ex.sendResponseHeaders(200, b.length);
                    ex.getResponseBody().write(b);
                    return;
                }
                if ("/roomBridge/slowBridge.ts".equals(p)) {
                    ex.getResponseHeaders().set("Content-Type", "video/mp2t");
                    ex.sendResponseHeaders(200, 0);
                    OutputStream os = ex.getResponseBody();
                    os.write(chunkB1);
                    os.flush();
                    bridgeInFlight.countDown();
                    try { releaseBridge.await(5, TimeUnit.SECONDS); } catch (InterruptedException ignored) {}
                    os.write(chunkB2);
                    os.flush();
                    return;
                }
                ex.sendResponseHeaders(404, -1);
            } finally {
                ex.close();
            }
        });
        server.start();

        CookieStore cookies = new CookieStore(new StubContext());
        cookies.put("sessionid", "SECRET_SESSION_VALUE");

        LocalStreamProxy localProxy = new LocalStreamProxy(cookies);
        LiveStreamProxy liveProxy = localProxy.getLiveProxy();
        try {
            // 1. Registration & URL resolution
            Map<String, String> r1Qualities = new LinkedHashMap<>();
            r1Qualities.put("FULL_HD1", upOrigin + "/entry/master.m3u8");
            r1Qualities.put("HD1", upOrigin + "/entry/master.m3u8");
            liveProxy.registerRoom("room1", r1Qualities, "HD1");

            String masterLocal = liveProxy.getLocalPlaylistUrl("room1", "HD1");
            check(masterLocal.startsWith("http://127.0.0.1:") && masterLocal.endsWith("/live/room1/HD1/index.m3u8"),
                    "playlist URL shape ends with .m3u8");
            check(liveProxy.getLocalPlaylistUrl("room1", "auto").endsWith("/live/room1/HD1/index.m3u8"),
                    "auto quality resolves to defaultQuality");
            check(liveProxy.getLocalPlaylistUrl("nonexistent", "HD1").isEmpty(),
                    "unknown room resolves to empty string");

            // 2. HEAD & GET master playlist with redirect + nested playlist URI rewriting
            HttpResult headMaster = fetch(masterLocal, "HEAD", null);
            check(headMaster.code == 200
                    && headMaster.contentType != null && headMaster.contentType.contains("application/vnd.apple.mpegurl")
                    && "no-cache".equalsIgnoreCase(headMaster.cacheControl)
                    && headMaster.contentLength > 0
                    && headMaster.body.length == 0,
                    "HEAD master playlist headers and empty body");

            HttpResult getMaster = fetch(masterLocal, "GET", null);
            String masterText = new String(getMaster.body, StandardCharsets.UTF_8);
            check(getMaster.code == 200 && !masterText.contains(upOrigin),
                    "GET master playlist rewrites all upstream origins");

            String audioSubUrl = "";
            String videoSubUrl = "";
            String iframeSubUrl = "";
            String[] masterLines = masterText.split("\\r?\\n");
            for (int i = 0; i < masterLines.length; i++) {
                String ln = masterLines[i].trim();
                if (ln.startsWith("#EXT-X-MEDIA:")) audioSubUrl = extractUriAttr(ln);
                if (ln.startsWith("#EXT-X-STREAM-INF:") && i + 1 < masterLines.length) videoSubUrl = masterLines[i + 1].trim();
                if (ln.startsWith("#EXT-X-I-FRAME-STREAM-INF:")) iframeSubUrl = extractUriAttr(ln);
            }
            check(audioSubUrl.contains("/live/sub/room1/") && audioSubUrl.endsWith(".m3u8"),
                    "EXT-X-MEDIA URI rewritten to /live/sub/<roomId>/<token>.m3u8");
            check(videoSubUrl.contains("/live/sub/room1/") && videoSubUrl.endsWith(".m3u8"),
                    "EXT-X-STREAM-INF nested playlist rewritten to /live/sub/<roomId>/<token>.m3u8");
            check(iframeSubUrl.contains("/live/sub/room1/") && iframeSubUrl.endsWith(".m3u8"),
                    "EXT-X-I-FRAME-STREAM-INF URI rewritten to /live/sub/<roomId>/<token>.m3u8");

            // 3. Nested media playlist: EXT-X-KEY, EXT-X-MAP, relative/root-relative/absolute segments
            HttpResult getMedia = fetch(videoSubUrl, "GET", null);
            String mediaText = new String(getMedia.body, StandardCharsets.UTF_8);
            check(getMedia.code == 200 && !mediaText.contains(upOrigin),
                    "nested media playlist served and rewritten");

            String keyUrl = "";
            String mapUrl = "";
            List<String> segUrls = new ArrayList<>();
            boolean keyAttrsOk = false;
            boolean mapAttrsOk = false;
            for (String rawLn : mediaText.split("\\r?\\n")) {
                String ln = rawLn.trim();
                if (ln.isEmpty()) continue;
                if (ln.startsWith("#EXT-X-KEY:")) {
                    keyUrl = extractUriAttr(ln);
                    keyAttrsOk = ln.contains("METHOD=AES-128") && ln.contains("IV=0x0001");
                } else if (ln.startsWith("#EXT-X-MAP:")) {
                    mapUrl = extractUriAttr(ln);
                    mapAttrsOk = ln.contains("BYTERANGE=\"16@0\"");
                } else if (!ln.startsWith("#")) {
                    segUrls.add(ln);
                }
            }
            check(keyAttrsOk && keyUrl.contains("/live/seg/room1/"), "EXT-X-KEY rewritten preserving attributes");
            check(mapAttrsOk && mapUrl.contains("/live/seg/room1/"), "EXT-X-MAP rewritten preserving BYTERANGE");
            check(segUrls.size() == 3
                    && segUrls.get(0).contains("/live/seg/room1/") && segUrls.get(0).endsWith(".ts")
                    && segUrls.get(1).contains("/live/seg/room1/") && segUrls.get(1).endsWith(".ts")
                    && segUrls.get(2).contains("/live/seg/room1/") && segUrls.get(2).endsWith(".ts"),
                    "relative, root-relative, and absolute segments rewritten to /live/seg/<roomId>/<token>.ts");
            String seg0NoExt = segUrls.get(0).substring(0, segUrls.get(0).length() - 3);
            check(Arrays.equals(seg0Bytes, fetch(seg0NoExt, "GET", null).body),
                    "segment lookup remains backward-compatible without .ts suffix");

            check(Arrays.equals(keyBytes, fetch(keyUrl, "GET", null).body), "EXT-X-KEY bytes streamed");
            HttpResult rangedMap = fetch(mapUrl, "GET", "bytes=0-15");
            check(rangedMap.code == 206 && Arrays.equals(Arrays.copyOfRange(initBytes, 0, 16), rangedMap.body),
                    "EXT-X-MAP ranged GET returns 206");
            check(Arrays.equals(seg0Bytes, fetch(segUrls.get(0), "GET", null).body), "relative .ts segment streamed");
            check(Arrays.equals(seg1Bytes, fetch(segUrls.get(1), "GET", null).body), "root-relative .ts segment streamed");
            check(Arrays.equals(seg2Bytes, fetch(segUrls.get(2), "GET", null).body), "absolute .m4s segment streamed");

            String audioMedia = new String(fetch(audioSubUrl, "GET", null).body, StandardCharsets.UTF_8);
            String audioSegUrl = "";
            for (String ln : audioMedia.split("\\r?\\n")) {
                if (!ln.trim().isEmpty() && !ln.trim().startsWith("#")) audioSegUrl = ln.trim();
            }
            check(Arrays.equals(audioBytes, fetch(audioSegUrl, "GET", null).body), "nested audio .aac segment streamed");

            // 4. Cross-room token isolation
            String crossSeg = segUrls.get(0).replace("/live/seg/room1/", "/live/seg/room2/");
            String crossSub = videoSubUrl.replace("/live/sub/room1/", "/live/sub/room2/");
            check(fetch(crossSeg, "GET", null).code == 404 && fetch(crossSub, "GET", null).code == 404,
                    "cross-room token access rejected with 404");

            // 5. Concurrent playlist + segment streaming for active room (must NOT self-abort)
            liveProxy.registerRoom("roomA", Collections.singletonMap("HD1", upOrigin + "/roomA/live.m3u8"), "HD1");
            String roomAM3u8Url = liveProxy.getLocalPlaylistUrl("roomA", "HD1");
            String roomAM3u8 = new String(fetch(roomAM3u8Url, "GET", null).body, StandardCharsets.UTF_8);
            List<String> roomASegs = new ArrayList<>();
            for (String ln : roomAM3u8.split("\\r?\\n")) {
                if (!ln.trim().isEmpty() && !ln.trim().startsWith("#")) roomASegs.add(ln.trim());
            }
            check(roomASegs.size() == 2, "roomA playlist has slow + fast segments");

            Future<HttpResult> slowAFuture = clientPool.submit(() -> fetch(roomASegs.get(0), "GET", null));
            check(roomAInFlight.await(3, TimeUnit.SECONDS), "roomA slow segment in flight");
            // Sibling playlist fetch, sibling segment fetch, VOD clear, and same-room setActive must NOT abort slowA
            check(fetch(roomAM3u8Url, "GET", null).code == 200, "concurrent playlist refresh while segment streams");
            check(Arrays.equals(fastABytes, fetch(roomASegs.get(1), "GET", null).body), "concurrent sibling segment while slow segment streams");
            localProxy.abortStreamsExcept("");
            liveProxy.abortRoomsExcept("roomA");
            releaseRoomA.countDown();
            HttpResult slowAResult = slowAFuture.get(4, TimeUnit.SECONDS);
            check(slowAResult.code == 200 && Arrays.equals(concat(chunkA1, chunkA2), slowAResult.body),
                    "active room slow segment survived concurrent playlist, segment, VOD clear, and same-room keep");

            // 6. Room-switch socket isolation: switching roomA -> roomB aborts roomA only
            liveProxy.registerRoom("roomA_old", Collections.singletonMap("HD1", upOrigin + "/roomA/hang.m3u8"), "HD1");
            liveProxy.registerRoom("roomB", Collections.singletonMap("HD1", upOrigin + "/roomB/live.m3u8"), "HD1");
            String hangUrl = "";
            for (String ln : new String(fetch(liveProxy.getLocalPlaylistUrl("roomA_old", "HD1"), "GET", null).body, StandardCharsets.UTF_8).split("\\r?\\n")) {
                if (!ln.trim().isEmpty() && !ln.trim().startsWith("#")) hangUrl = ln.trim();
            }
            String slowBUrl = "";
            for (String ln : new String(fetch(liveProxy.getLocalPlaylistUrl("roomB", "HD1"), "GET", null).body, StandardCharsets.UTF_8).split("\\r?\\n")) {
                if (!ln.trim().isEmpty() && !ln.trim().startsWith("#")) slowBUrl = ln.trim();
            }

            final String finalHangUrl = hangUrl;
            final String finalSlowBUrl = slowBUrl;
            Future<Boolean> oldRoomAborted = clientPool.submit(() -> {
                long t0 = System.currentTimeMillis();
                try {
                    HttpResult res = fetch(finalHangUrl, "GET", null);
                    // Connection cut early: body is much smaller than full 61-chunk stream and ended fast
                    return res.body.length < chunkA1.length * 40 && (System.currentTimeMillis() - t0) < 3500;
                } catch (IOException expectedOnAbort) {
                    return (System.currentTimeMillis() - t0) < 3500;
                }
            });
            Future<HttpResult> slowBFuture = clientPool.submit(() -> fetch(finalSlowBUrl, "GET", null));

            check(hangAInFlight.await(3, TimeUnit.SECONDS) && roomBInFlight.await(3, TimeUnit.SECONDS),
                    "both old roomA_old and new roomB streams in flight");
            liveProxy.abortRoomsExcept("roomB");
            check(oldRoomAborted.get(4, TimeUnit.SECONDS), "stale roomA_old upstream aborted on switch to roomB");
            releaseRoomB.countDown();
            HttpResult slowBResult = slowBFuture.get(4, TimeUnit.SECONDS);
            check(slowBResult.code == 200 && Arrays.equals(concat(chunkB1, chunkB2), slowBResult.body),
                    "new roomB stream completed intact after aborting stale roomA_old");

            // 7. Header & Cookie domain policy verification
            check(headerErrors.isEmpty(), "all upstream requests carried live headers with zero cookie leaks: " + headerErrors);
            check(LiveStreamProxy.shouldSendCookies("https://live.douyin.com/webcast/feed/")
                    && LiveStreamProxy.shouldSendCookies("https://douyin.com/a")
                    && LiveStreamProxy.shouldSendCookies("https://pull.iesdouyin.com/live/a.m3u8")
                    && !LiveStreamProxy.shouldSendCookies("http://127.0.0.1:8080/a.m3u8")
                    && !LiveStreamProxy.shouldSendCookies("https://notdouyin.com/a.m3u8")
                    && !LiveStreamProxy.shouldSendCookies("https://douyin.com.evil.org/a.m3u8")
                    && !LiveStreamProxy.shouldSendCookies("https://cdn.example.com/seg.ts?next=douyin.com"),
                    "cookie host isolation matches douyin domains only");

            // 8. Quality label mapping, ordering, & identical-URL deduplication
            check("4K".equals(DouyinLiveBridge.qualityLabel("4K"))
                    && "4K".equals(DouyinLiveBridge.qualityLabel("4k"))
                    && "4K".equals(DouyinLiveBridge.qualityLabel("uhd_4k"))
                    && "2K".equals(DouyinLiveBridge.qualityLabel("2K"))
                    && "2K".equals(DouyinLiveBridge.qualityLabel("2k"))
                    && "2K".equals(DouyinLiveBridge.qualityLabel("qhd"))
                    && "原画".equals(DouyinLiveBridge.qualityLabel("ORIGIN"))
                    && "原画".equals(DouyinLiveBridge.qualityLabel("ORIGION"))
                    && "原画".equals(DouyinLiveBridge.qualityLabel("origin"))
                    && "原画".equals(DouyinLiveBridge.qualityLabel("origion"))
                    && "蓝光".equals(DouyinLiveBridge.qualityLabel("FULL_HD1"))
                    && "蓝光".equals(DouyinLiveBridge.qualityLabel("FULL_HD"))
                    && "蓝光".equals(DouyinLiveBridge.qualityLabel("uhd"))
                    && "蓝光".equals(DouyinLiveBridge.qualityLabel("fhd"))
                    && "超清".equals(DouyinLiveBridge.qualityLabel("HD1"))
                    && "超清".equals(DouyinLiveBridge.qualityLabel("hd"))
                    && "高清".equals(DouyinLiveBridge.qualityLabel("SD2"))
                    && "标清".equals(DouyinLiveBridge.qualityLabel("SD1"))
                    && "标清".equals(DouyinLiveBridge.qualityLabel("sd"))
                    && "流畅".equals(DouyinLiveBridge.qualityLabel("ld"))
                    && "CUSTOM_Q".equals(DouyinLiveBridge.qualityLabel("CUSTOM_Q")),
                    "quality label mapping matches real Douyin resolution_name contract (4K/2K/ORIGION/SD2=高清/SD1=标清/ld=流畅)");

            LiveRoom sampleRoom = new LiveRoom();
            sampleRoom.id = "73999";
            sampleRoom.hlsMap.put("ld", "https://cdn.example.com/ld.m3u8");
            sampleRoom.hlsMap.put("SD1", "https://cdn.example.com/sd1.m3u8");
            sampleRoom.hlsMap.put("SD2", "https://cdn.example.com/sd2.m3u8");
            sampleRoom.hlsMap.put("ORIGION", "https://cdn.example.com/origin.m3u8");
            sampleRoom.hlsMap.put("HD1", "https://cdn.example.com/hd.m3u8");
            sampleRoom.hlsMap.put("FULL_HD1", "https://cdn.example.com/fhd.m3u8");
            sampleRoom.hlsMap.put("2k", "https://cdn.example.com/2k.m3u8");
            sampleRoom.hlsMap.put("4k", "https://cdn.example.com/4k.m3u8");
            sampleRoom.hlsMap.put("BAD_FLV", "https://cdn.example.com/stream.flv");
            sampleRoom.flvMap.put("ORIGIN", "https://cdn.example.com/origin.flv");
            Map<String, String> ordered = DouyinLiveBridge.extractOrderedHlsQualities(sampleRoom);
            check(new ArrayList<>(ordered.keySet()).equals(Arrays.asList("4k", "2k", "ORIGION", "FULL_HD1", "HD1", "SD2", "SD1", "ld"))
                    && "4k".equals(DouyinLiveBridge.pickDefaultQuality(ordered)),
                    "HLS quality extraction orders 4K->2K->ORIGION->FULL_HD1->HD1->SD2->SD1->ld, excludes FLV, picks highest default");

            // 8a. Identical normalized upstream URL deduplication keeping highest-priority label
            LiveRoom dedupRoom = new LiveRoom();
            dedupRoom.id = "74000";
            dedupRoom.hlsMap.put("origin", "https://CDN.Example.com:443/stage/stream_or4/playlist.m3u8?k=1");
            dedupRoom.hlsMap.put("FULL_HD1", "http://cdn.example.com/stage/stream_or4/playlist.m3u8?k=1"); // duplicate of origin!
            dedupRoom.hlsMap.put("uhd", "https://cdn.example.com/stage/stream_uhd/playlist.m3u8?k=1");      // distinct URL for 蓝光
            dedupRoom.hlsMap.put("HD1", "https://cdn.example.com/stage/stream_hd/playlist.m3u8");
            dedupRoom.hlsMap.put("SD2", "https://cdn.example.com/stage/stream_hd/playlist.m3u8");          // exact duplicate of HD1
            dedupRoom.hlsMap.put("SD1", "https://cdn.example.com/stage/stream_sd1/playlist.m3u8");
            Map<String, String> deduped = DouyinLiveBridge.extractOrderedHlsQualities(dedupRoom);
            check(new ArrayList<>(deduped.keySet()).equals(Arrays.asList("origin", "uhd", "HD1", "SD1")),
                    "extractOrderedHlsQualities deduplicates identical normalized URLs keeping highest-priority label");

            // 8b. LiveRoom SDK stream_data full key iteration (4k/2k/uhd_60/skip ao) + options.qualities
            JSONObject hlsMapJson = new JSONObject()
                    .put("HD1", "https://cdn-a.example.com/hd1.m3u8")
                    .put("SD1", "https://cdn-a.example.com/sd1.m3u8");
            String sdkStreamData = "{\"data\":{"
                    + "\"4k\":{\"main\":{\"hls\":\"https://cdn-b.example.com/4k.m3u8\"}},"
                    + "\"2k\":{\"main\":{\"hls\":\"https://cdn-b.example.com/2k.m3u8\"}},"
                    + "\"origin\":{\"main\":{\"hls\":\"https://cdn-b.example.com/origin.m3u8\",\"flv\":\"https://cdn-b.example.com/origin.flv\"}},"
                    + "\"uhd\":{\"main\":{\"hls\":\"https://cdn-b.example.com/uhd.m3u8\"}},"
                    + "\"uhd_60\":{\"main\":{\"hls\":\"https://cdn-b.example.com/uhd60.m3u8\"}},"
                    + "\"hd\":{\"main\":{\"hls\":\"https://cdn-b.example.com/sdk-hd.m3u8\"}},"
                    + "\"ao\":{\"main\":{\"hls\":\"https://cdn-b.example.com/audio-only.m3u8\"}}"
                    + "}}";
            JSONArray sdkQualities = new JSONArray()
                    .put(new JSONObject().put("sdk_key", "4k").put("name", "4K").put("resolution", "3840x2160"))
                    .put(new JSONObject().put("sdk_key", "2k").put("name", "2K").put("resolution", "2560x1440"))
                    .put(new JSONObject().put("sdk_key", "uhd_60").put("name", "蓝光60帧"))
                    .put(new JSONObject().put("sdk_key", "ao").put("name", "听直播"));
            JSONObject sdkRoomJson = new JSONObject()
                    .put("id_str", "74001")
                    .put("title", "SDK Origin Merge Test")
                    .put("stream_url", new JSONObject()
                            .put("hls_pull_url_map", hlsMapJson)
                            .put("live_core_sdk_data", new JSONObject()
                                    .put("pull_data", new JSONObject()
                                            .put("options", new JSONObject().put("qualities", sdkQualities))
                                            .put("stream_data", sdkStreamData))));
            LiveRoom parsedSdkRoom = LiveRoom.from(sdkRoomJson);
            check("https://cdn-b.example.com/4k.m3u8".equals(parsedSdkRoom.hlsMap.get("4k"))
                    && "https://cdn-b.example.com/2k.m3u8".equals(parsedSdkRoom.hlsMap.get("2k"))
                    && "https://cdn-b.example.com/origin.m3u8".equals(parsedSdkRoom.hlsMap.get("origin"))
                    && "https://cdn-b.example.com/uhd.m3u8".equals(parsedSdkRoom.hlsMap.get("uhd"))
                    && "https://cdn-b.example.com/uhd60.m3u8".equals(parsedSdkRoom.hlsMap.get("uhd_60"))
                    && !parsedSdkRoom.hlsMap.containsKey("ao")
                    && "https://cdn-a.example.com/hd1.m3u8".equals(parsedSdkRoom.hlsMap.get("HD1"))
                    && "https://cdn-b.example.com/4k.m3u8".equals(parsedSdkRoom.hlsUrl)
                    && "蓝光60帧".equals(DouyinLiveBridge.qualityLabel(parsedSdkRoom, "uhd_60")),
                    "LiveRoom.from iterates all SDK stream_data keys (4k/2k/uhd_60), skips ao, preserves existing keys & options names");
            Map<String, String> sdkOrdered = DouyinLiveBridge.extractOrderedHlsQualities(parsedSdkRoom);
            check("4k".equals(DouyinLiveBridge.pickDefaultQuality(sdkOrdered))
                    && new ArrayList<>(sdkOrdered.keySet()).equals(Arrays.asList("4k", "2k", "origin", "uhd", "HD1", "SD1", "uhd_60")),
                    "DouyinLiveBridge orders 4k/2k/origin/uhd/HD1/SD1 plus extra discovered uhd_60 key");

            JSONObject fhdOnlyJson = new JSONObject()
                    .put("id_str", "74002")
                    .put("stream_url", new JSONObject().put("hls_pull_url_map", new JSONObject()
                            .put("HD1", "https://cdn-a.example.com/hd1.m3u8")
                            .put("FULL_HD1", "https://cdn-a.example.com/fhd1.m3u8")
                            .put("SD1", "https://cdn-a.example.com/sd1.m3u8")));
            LiveRoom fhdRoom = LiveRoom.from(fhdOnlyJson);
            check("https://cdn-a.example.com/fhd1.m3u8".equals(fhdRoom.hlsUrl)
                    && "FULL_HD1".equals(DouyinLiveBridge.pickDefaultQuality(DouyinLiveBridge.extractOrderedHlsQualities(fhdRoom))),
                    "LiveRoom and DouyinLiveBridge prefer FULL_HD1 over HD1 when ORIGIN absent");

            // 8c. LiveRoom viewer count parsing priority + string parser + envelope fallback + cover fallback
            LiveRoom vc1 = LiveRoom.from(new JSONObject()
                    .put("id_str", "74010")
                    .put("user_count", 706)
                    .put("room_view_stats", new JSONObject().put("is_hidden", false).put("display_value", 999))
                    .put("stats", new JSONObject().put("user_count", 111).put("user_count_str", "1.2万")));
            LiveRoom vc2 = LiveRoom.from(new JSONObject()
                    .put("id_str", "74011")
                    .put("room_view_stats", new JSONObject().put("is_hidden", false).put("display_value", 2345))
                    .put("stats", new JSONObject().put("user_count", 111)));
            LiveRoom vc2Hidden = LiveRoom.from(new JSONObject()
                    .put("id_str", "74012")
                    .put("room_view_stats", new JSONObject().put("is_hidden", true).put("display_value", 2345).put("display_short", "2.3万"))
                    .put("stats", new JSONObject().put("user_count_str", "1.2万")));
            LiveRoom vc3 = LiveRoom.from(new JSONObject()
                    .put("id_str", "74013")
                    .put("stats", new JSONObject().put("user_count_str", "706+")));
            LiveRoom vc4 = LiveRoom.from(new JSONObject()
                    .put("id_str", "74014")
                    .put("room_view_stats", new JSONObject().put("is_hidden", false).put("display_short", "1,234+")));
            check(vc1.viewers == 706L
                    && vc2.viewers == 2345L
                    && vc2Hidden.viewers == 12000L
                    && vc3.viewers == 706L
                    && vc4.viewers == 1234L
                    && LiveRoom.parseViewerCountStr("1.2万") == 12000L
                    && LiveRoom.parseViewerCountStr("1.2万+") == 12000L
                    && LiveRoom.parseViewerCountStr("2.5亿") == 250000000L
                    && LiveRoom.parseViewerCountStr("706+") == 706L
                    && LiveRoom.parseViewerCountStr("直播中") == 0L,
                    "LiveRoom viewer count priority (room.user_count -> room_view_stats -> stats -> string parser) works");

            JSONArray listArr = new JSONArray()
                    .put(new JSONObject()
                            .put("user_count", 5432)
                            .put("web_rid", "998877")
                            .put("room", new JSONObject()
                                    .put("id_str", "74015")
                                    .put("owner", new JSONObject()
                                            .put("nickname", "HostA")
                                            .put("avatar_large", new JSONObject().put("url_list", new JSONArray().put("https://cdn.example.com/large.webp")))
                                            .put("avatar_thumb", new JSONObject().put("url_list", new JSONArray().put("https://cdn.example.com/thumb.webp"))))
                                    .put("stream_url", new JSONObject().put("hls_pull_url", "https://cdn.example.com/live.m3u8"))))
                    .put(new JSONObject()
                            .put("data", new JSONObject()
                                    .put("user_count", 888)
                                    .put("room", new JSONObject()
                                            .put("id_str", "74016")
                                            .put("owner", new JSONObject()
                                                    .put("nickname", "HostB")
                                                    .put("avatar_thumb", new JSONObject().put("url_list", new JSONArray().put("https://cdn.example.com/thumbB.webp"))))
                                            .put("stream_url", new JSONObject().put("hls_pull_url", "https://cdn.example.com/liveB.m3u8")))));
            List<LiveRoom> listedRooms = LiveRoom.list(listArr);
            check(listedRooms.size() == 2
                    && listedRooms.get(0).viewers == 5432L
                    && "https://cdn.example.com/large.webp".equals(listedRooms.get(0).cover)
                    && listedRooms.get(1).viewers == 888L
                    && "https://cdn.example.com/thumbB.webp".equals(listedRooms.get(1).cover),
                    "LiveRoom.list falls back to wrap/envelope user_count and cover falls back to avatar_large/avatar");

            // 9. Regression check for Defect #1: DouyinUnityBridge.setActiveStreamId("") must not abort active live room
            DouyinUnityBridge bridge = DouyinUnityBridge.init(new StubContext());
            try {
                java.lang.reflect.Field spField = DouyinUnityBridge.class.getDeclaredField("streamProxy");
                spField.setAccessible(true);
                LocalStreamProxy bridgeLocal = (LocalStreamProxy) spField.get(bridge);
                bridgeLocal.getLiveProxy().registerRoom("roomBridge",
                        Collections.singletonMap("HD1", upOrigin + "/roomBridge/live.m3u8"), "HD1");
                String bridgePlaylistUrl = bridge.resolveLiveStreamUrl("roomBridge", "HD1");
                String bridgeSegUrl = "";
                for (String ln : new String(fetch(bridgePlaylistUrl, "GET", null).body, StandardCharsets.UTF_8).split("\\r?\\n")) {
                    if (!ln.trim().isEmpty() && !ln.trim().startsWith("#")) bridgeSegUrl = ln.trim();
                }
                final String finalBridgeSegUrl = bridgeSegUrl;
                Future<HttpResult> bridgeSegFuture = clientPool.submit(() -> fetch(finalBridgeSegUrl, "GET", null));
                check(bridgeInFlight.await(3, TimeUnit.SECONDS), "bridge live segment in flight");
                bridge.setActiveLiveRoomId("roomBridge");
                bridge.setActiveStreamId("");
                releaseBridge.countDown();
                HttpResult bridgeSegResult = bridgeSegFuture.get(4, TimeUnit.SECONDS);
                check(bridgeSegResult.code == 200 && Arrays.equals(concat(chunkB1, chunkB2), bridgeSegResult.body),
                        "DouyinUnityBridge.setActiveStreamId(\"\") preserves active live room upstreams");

                // Synthetic portrait sources, without a network dependency or a real device codec.
                String uhd = "https://sample.invalid/aweme/v1/play/?file_id=uhd";
                String hd = "https://sample.invalid/aweme/v1/play/?file_id=hd";
                JSONObject hdAddr = new JSONObject().put("width", 1080).put("height", 1920)
                        .put("url_list", new JSONArray().put(hd));
                JSONObject uhdAddr = new JSONObject().put("width", 2160).put("height", 3840)
                        .put("url_list", new JSONArray().put(uhd));
                ink.pengfei.douyin.model.Aweme portrait = ink.pengfei.douyin.model.Aweme.from(
                        new JSONObject().put("aweme_id", "42").put("video", new JSONObject()
                                .put("play_addr", hdAddr).put("play_addr_h264", uhdAddr)));
                String priorModel = android.os.Build.MODEL;
                // Initialize the stub decoder cache before overriding only the 4K capability.
                ink.pengfei.douyin.model.Aweme.hasHardwareHevcDecoder();
                java.lang.reflect.Field codec = ink.pengfei.douyin.model.Aweme.class.getDeclaredField("cachedHw4kHevc");
                codec.setAccessible(true);
                Object priorCodec = codec.get(null);
                codec.set(null, Boolean.TRUE);
                for (String headset : new String[]{"Quest 3", "PICO 4 Ultra", "A9210", "PICO A9210",
                        "Quest 3S", "Meta Quest 3S", "Oculus Quest 3S", "panther"}) {
                    android.os.Build.MODEL = headset;
                    check(uhd.equals(portrait.playCandidates("auto").get(0))
                            && uhd.equals(portrait.playCandidates("4k").get(0))
                            && hd.equals(portrait.playCandidates("1080p").get(0))
                            && !portrait.playCandidates("1080p").contains(uhd), headset + " portrait quality selection");
                }
                ink.pengfei.douyin.model.Aweme.markAuto4kCongested();
                check(hd.equals(portrait.playCandidates("auto").get(0)), "Auto 4K congestion fallback");
                ink.pengfei.douyin.model.Aweme.resetAuto4kCap();
                android.os.Build.MODEL = "Generic TV";
                check(hd.equals(portrait.playCandidates("4k").get(0)), "TV portrait protection retained");
                android.os.Build.MODEL = priorModel;
                codec.set(null, priorCodec);

                // 10. AndroidLivePlayer 3840 (2K/4K) clamp + adaptive pacing + stateBuffer + triple-buffer acquire/release contract
                int[] dPortrait = AndroidLivePlayer.computeFrameDimensions(1080, 1920);
                int[] dLandscape = AndroidLivePlayer.computeFrameDimensions(1920, 1080);
                int[] d2k = AndroidLivePlayer.computeFrameDimensions(2560, 1440);
                int[] d4k = AndroidLivePlayer.computeFrameDimensions(3840, 2160);
                int[] d4kPortrait = AndroidLivePlayer.computeFrameDimensions(2160, 3840);
                int[] d8k = AndroidLivePlayer.computeFrameDimensions(7680, 4320);
                int[] dFallback2k = AndroidLivePlayer.computeFrameDimensions(3840, 2160, 2560);
                int[] dFallback1080 = AndroidLivePlayer.computeFrameDimensions(3840, 2160, 1920);
                int[] dSmall = AndroidLivePlayer.computeFrameDimensions(640, 360);
                int[] dOdd = AndroidLivePlayer.computeFrameDimensions(721, 1281);
                check(dPortrait[0] == 1080 && dPortrait[1] == 1920
                        && dLandscape[0] == 1920 && dLandscape[1] == 1080
                        && d2k[0] == 2560 && d2k[1] == 1440
                        && d4k[0] == 3840 && d4k[1] == 2160
                        && d4kPortrait[0] == 2160 && d4kPortrait[1] == 3840
                        && d8k[0] == 3840 && d8k[1] == 2160
                        && dFallback2k[0] == 2560 && dFallback2k[1] == 1440
                        && dFallback1080[0] == 1920 && dFallback1080[1] == 1080
                        && dSmall[0] == 640 && dSmall[1] == 360
                        && (dOdd[0] % 2 == 0) && (dOdd[1] % 2 == 0) && dOdd[1] <= 3840
                        && AndroidLivePlayer.frameIntervalNsFor(1920, 1080) == 16_000_000L
                        && AndroidLivePlayer.frameIntervalNsFor(2560, 1440) == 16_000_000L
                        && AndroidLivePlayer.frameIntervalNsFor(3840, 2160) == 33_000_000L,
                        "AndroidLivePlayer supports 2K/4K up to 3840, clamps >3840, keeps even dims, and uses adaptive 16ms/33ms pacing");

                // 10b. DouyinUnityBridge.transcodeImageToJpeg contract (opaque->JPEG, alpha->PNG, downscale, invalid->null)
                check(DouyinUnityBridge.transcodeImageToJpeg(null, 512) == null
                        && DouyinUnityBridge.transcodeImageToJpeg(new byte[0], 512) == null
                        && DouyinUnityBridge.transcodeImageToJpeg("not-an-image".getBytes(StandardCharsets.US_ASCII), 512) == null,
                        "transcodeImageToJpeg returns null cleanly on null/empty/invalid input");
                byte[] transcodedOpaque = DouyinUnityBridge.transcodeImageToJpeg(
                        "STUB_IMG:OPAQUE:1024:512".getBytes(StandardCharsets.US_ASCII), 512);
                byte[] transcodedAlpha = DouyinUnityBridge.transcodeImageToJpeg(
                        "STUB_IMG:ALPHA:256:128".getBytes(StandardCharsets.US_ASCII), 512);
                check(transcodedOpaque != null
                        && "JPEG:512x256:q90".equals(new String(transcodedOpaque, StandardCharsets.US_ASCII))
                        && transcodedAlpha != null
                        && "PNG:256x128:q100".equals(new String(transcodedAlpha, StandardCharsets.US_ASCII)),
                        "transcodeImageToJpeg downscales >maxDim preserving aspect and picks JPEG(90) vs PNG(100)");
                AndroidLivePlayer lp = new AndroidLivePlayer();
                lp.setVolume(0.5f);
                ByteBuffer sb = lp.getStateBuffer();
                check(AndroidLivePlayer.measuredMilliFps(120, 2002000000L) == 59940
                        && AndroidLivePlayer.measuredMilliFps(60, 2000000000L) == 30000
                        && AndroidLivePlayer.measuredMilliFps(10, 0) == 0, "live output cadence");
                check(sb != null && sb.isDirect() && sb.capacity() == 52 && sb.order() == ByteOrder.nativeOrder()
                        && !lp.isPrepared() && !lp.isPlaying() && !lp.isEnded()
                        && lp.getErrorMessage().isEmpty() && lp.getFrameSeq() == 0
                        && lp.copyLatestFrameRgba() == null
                        && lp.acquireLatestFrameSlot(0) == -1,
                        "AndroidLivePlayer initial stateBuffer & contract state");

                // Empty prepare sets hasError flag and bumps generation in stateBuffer
                lp.prepare("");
                check((sb.getInt(AndroidLivePlayer.STATE_FLAGS * 4) & AndroidLivePlayer.FLAG_HAS_ERROR) != 0
                        && sb.getInt(AndroidLivePlayer.STATE_GENERATION * 4) == 1
                        && !lp.getErrorMessage().isEmpty(),
                        "AndroidLivePlayer empty prepare updates stateBuffer flags and generation");

                // Triple-buffered DirectByteBuffer acquire/publish/pin/release contract
                int genNow = sb.getInt(AndroidLivePlayer.STATE_GENERATION * 4);
                int w0 = lp.acquireWriteSlot(16);
                ByteBuffer b0 = lp.getFrameSlotBuffer(w0);
                check(b0 != null && b0.isDirect() && b0.capacity() >= 16, "slot 0 direct buffer allocated");
                for (int i = 0; i < 16; i++) b0.put(i, (byte) (10 + i));
                int seq1 = lp.publishFrameSlot(w0, genNow, 2, 2, 16);
                check(seq1 == 1
                        && sb.getInt(AndroidLivePlayer.STATE_FRAME_SEQ * 4) == 1
                        && sb.getInt(AndroidLivePlayer.STATE_FRAME_WIDTH * 4) == 2
                        && sb.getInt(AndroidLivePlayer.STATE_FRAME_HEIGHT * 4) == 2
                        && sb.getInt(AndroidLivePlayer.STATE_SLOT_EPOCH * 4) == 1,
                        "publishFrameSlot updates stateBuffer frameSeq/dims/epoch");

                int pin0 = lp.acquireLatestFrameSlot(0);
                check(pin0 == w0
                        && sb.getInt(AndroidLivePlayer.STATE_PINNED_SEQ * 4) == 1
                        && sb.getInt(AndroidLivePlayer.STATE_PINNED_WIDTH * 4) == 2
                        && sb.getInt(AndroidLivePlayer.STATE_PINNED_HEIGHT * 4) == 2
                        && sb.getInt(AndroidLivePlayer.STATE_PINNED_BYTES * 4) == 16
                        && lp.acquireLatestFrameSlot(1) == -1,
                        "acquireLatestFrameSlot pins ready slot and updates pinned metadata");

                // While pin0 is pinned, next two writes MUST choose distinct slots without touching pin0
                int w1 = lp.acquireWriteSlot(16);
                check(w1 != pin0, "second write chooses slot distinct from pinned slot");
                for (int i = 0; i < 16; i++) lp.getFrameSlotBuffer(w1).put(i, (byte) (40 + i));
                int seq2 = lp.publishFrameSlot(w1, genNow, 2, 2, 16);

                int w2 = lp.acquireWriteSlot(16);
                check(w2 != pin0 && w2 != w1, "third write chooses slot distinct from both pinned and ready slots");
                for (int i = 0; i < 16; i++) lp.getFrameSlotBuffer(w2).put(i, (byte) (70 + i));
                int seq3 = lp.publishFrameSlot(w2, genNow, 2, 2, 16);
                check(seq2 == 2 && seq3 == 3 && lp.getFrameSlotBuffer(pin0).get(0) == 10,
                        "triple buffering preserves pinned slot bytes across concurrent writes");

                lp.releaseFrameSlot(pin0);
                int pin2 = lp.acquireLatestFrameSlot(1);
                check(pin2 == w2 && sb.getInt(AndroidLivePlayer.STATE_PINNED_SEQ * 4) == 3
                        && lp.getFrameSlotBuffer(pin2).get(0) == 70,
                        "after release, acquireLatestFrameSlot pins latest frame slot");
                byte[] copiedRgba = lp.copyLatestFrameRgba();
                check(copiedRgba != null && copiedRgba.length == 16 && copiedRgba[0] == 70 && copiedRgba[15] == 85,
                        "copyLatestFrameRgba stays compatible over triple-buffered slots");
                int epochBeforeReuse = sb.getInt(AndroidLivePlayer.STATE_SLOT_EPOCH * 4);
                int wReuse = lp.acquireWriteSlot(16);
                check(wReuse != pin2 && sb.getInt(AndroidLivePlayer.STATE_SLOT_EPOCH * 4) == epochBeforeReuse,
                        "reusing same-capacity slots does not reallocate or bump slotBufferEpoch");
                lp.releaseFrameSlot(pin2);
                lp.stop();
                check(sb.getInt(AndroidLivePlayer.STATE_FRAME_SEQ * 4) == 0 && lp.acquireLatestFrameSlot(0) == -1,
                        "stop clears ready frame in stateBuffer");

                // 10c. Phase C AndroidLivePlayer direct Android Surface bind/unbind/generation/ownership/readback-stop contract
                int genDirect = sb.getInt(AndroidLivePlayer.STATE_GENERATION * 4);
                android.view.Surface invalidSurf = new android.view.Surface(null);
                invalidSurf.release();
                android.view.Surface extSurf1 = new android.view.Surface(null);
                android.view.Surface extSurf2 = new android.view.Surface(null);
                check(!lp.bindExternalSurfaceOnGlThread(null, 1, genDirect)
                        && !lp.bindExternalSurfaceOnGlThread(invalidSurf, 1, genDirect)
                        && !lp.bindExternalSurfaceOnGlThread(extSurf1, 0, genDirect)
                        && !lp.bindExternalSurfaceOnGlThread(extSurf1, 1, genDirect + 99)
                        && !lp.isDirectSurfaceActive(),
                        "direct surface bind rejects null, invalid, non-positive surfaceGen, and stale generation");
                check(lp.bindExternalSurfaceOnGlThread(extSurf1, 10, genDirect)
                        && lp.isDirectSurfaceActive()
                        && !lp.hasDirectFirstFrame()
                        && lp.getDirectSurfaceGeneration() == 10
                        && lp.getDirectBindCount() == 1
                        && (sb.getInt(AndroidLivePlayer.STATE_FLAGS * 4) & AndroidLivePlayer.FLAG_DIRECT_SURFACE_ACTIVE) != 0
                        && (sb.getInt(AndroidLivePlayer.STATE_FLAGS * 4) & AndroidLivePlayer.FLAG_DIRECT_FIRST_FRAME) == 0,
                        "direct surface bind updates flags, surfaceGen, and bind count");
                int blockedSlot = lp.acquireWriteSlot(16);
                check(lp.publishFrameSlot(blockedSlot, genDirect, 2, 2, 16) == 0
                        && lp.acquireLatestFrameSlot(0) == -1
                        && lp.getReadbackFrameCount() == 0,
                        "readback publish and slot acquire are stopped while direct surface is active");
                lp.onDirectRenderingStartOnGlThread(genDirect - 1);
                check(!lp.hasDirectFirstFrame()
                        && (sb.getInt(AndroidLivePlayer.STATE_FLAGS * 4) & AndroidLivePlayer.FLAG_DIRECT_FIRST_FRAME) == 0,
                        "stale generation rendering-start callback is ignored");
                lp.onDirectRenderingStartOnGlThread(genDirect);
                check(lp.hasDirectFirstFrame()
                        && (sb.getInt(AndroidLivePlayer.STATE_FLAGS * 4) & AndroidLivePlayer.FLAG_DIRECT_FIRST_FRAME) != 0,
                        "matching generation rendering-start sets FLAG_DIRECT_FIRST_FRAME");
                // Surface recreation to surfGen=11; stale unbind(10) must not clear surfGen=11
                check(lp.bindExternalSurfaceOnGlThread(extSurf2, 11, genDirect)
                        && lp.getDirectSurfaceGeneration() == 11
                        && lp.getDirectBindCount() == 2,
                        "surface recreation rebinds to new surfaceGen cleanly");
                lp.clearExternalSurfaceOnGlThread(10, true);
                check(lp.isDirectSurfaceActive() && lp.getDirectSurfaceGeneration() == 11,
                        "stale clearExternalSurfaceOnGlThread(oldSurfGen) does not unbind newer surface");
                lp.clearExternalSurfaceOnGlThread(11, true);
                check(!lp.isDirectSurfaceActive()
                        && !lp.hasDirectFirstFrame()
                        && lp.getDirectSurfaceGeneration() == 0
                        && lp.getDirectUnbindCount() == 1
                        && (sb.getInt(AndroidLivePlayer.STATE_FLAGS * 4) & AndroidLivePlayer.FLAG_DIRECT_SURFACE_ACTIVE) == 0
                        && extSurf1.isValid() && extSurf2.isValid(),
                        "clearExternalSurfaceOnGlThread unbinds cleanly and NEVER releases OpenXR-owned surfaces");
                // Fallback readback publish resumes after unbind
                int resumedSeq = lp.publishFrameSlot(blockedSlot, genDirect, 2, 2, 16);
                check(resumedSeq > 0 && lp.acquireLatestFrameSlot(0) == blockedSlot,
                        "fallback readback publish resumes after direct surface unbind");
                lp.releaseFrameSlot(blockedSlot);
                // Binding again then calling release() must still never release external Surface
                check(lp.bindExternalSurfaceOnGlThread(extSurf2, 12, genDirect), "rebind before release succeeds");
                lp.release();
                check(!lp.isDirectSurfaceActive() && extSurf1.isValid() && extSurf2.isValid(),
                        "AndroidLivePlayer.release clears direct state without releasing OpenXR-owned surfaces");

                // 11. Direct live room-ID extraction for live search
                check("80017709309".equals(DouyinLiveBridge.extractDirectLiveWebRid("80017709309"))
                        && "80017709309".equals(DouyinLiveBridge.extractDirectLiveWebRid("https://live.douyin.com/80017709309?enter_from=1"))
                        && DouyinLiveBridge.extractDirectLiveWebRid("三角洲行动").isEmpty()
                        && DouyinLiveBridge.extractDirectLiveWebRid("123").isEmpty(),
                        "DouyinLiveBridge.extractDirectLiveWebRid parses numeric room IDs and live.douyin.com URLs");

                // 12. LiveStreamProxy dead-host & HTTP 5xx distinct-host failover
                Map<String, String> dnsFailoverQuals = new LinkedHashMap<>();
                dnsFailoverQuals.put("ORIGIN", "http://dead-host-photonvr.invalid/live.m3u8");
                dnsFailoverQuals.put("FULL_HD1", "http://dead-host-photonvr.invalid/fhd.m3u8");
                dnsFailoverQuals.put("HD1", upOrigin + "/failover/ok.m3u8");
                liveProxy.registerRoom("roomFailoverDns", dnsFailoverQuals, "ORIGIN");
                HttpResult foDns = fetch(liveProxy.getLocalPlaylistUrl("roomFailoverDns", "ORIGIN"), "GET", null);
                String foDnsSeg = "";
                for (String ln : new String(foDns.body, StandardCharsets.UTF_8).split("\\r?\\n")) {
                    if (!ln.trim().isEmpty() && !ln.trim().startsWith("#")) foDnsSeg = ln.trim();
                }
                check(foDns.code == 200 && !foDnsSeg.isEmpty()
                        && Arrays.equals(failoverSegBytes, fetch(foDnsSeg, "GET", null).body),
                        "LiveStreamProxy fails over from dead DNS host to distinct healthy quality host");

                Map<String, String> http5xxQuals = new LinkedHashMap<>();
                http5xxQuals.put("ORIGIN", "http://localhost:" + upPort + "/failover/503.m3u8");
                http5xxQuals.put("HD1", upOrigin + "/failover/ok.m3u8");
                liveProxy.registerRoom("roomFailover5xx", http5xxQuals, "ORIGIN");
                HttpResult fo5xx = fetch(liveProxy.getLocalPlaylistUrl("roomFailover5xx", "ORIGIN"), "GET", null);
                check(fo5xx.code == 200,
                        "LiveStreamProxy fails over from HTTP 5xx host to distinct healthy quality host");

                // 13. LocalStreamProxy.serveJoined flushes 1MB prefix BEFORE remote tail responds
                String joinedLocalUrl = localProxy.registerAndGetLocalUrl("joinedClip",
                        Collections.singletonList(upOrigin + "/joined/clip"));
                localProxy.warmUpEdgeUrlAsync("joinedClip");
                java.lang.reflect.Field wpField = LocalStreamProxy.class.getDeclaredField("warmUpPool");
                wpField.setAccessible(true);
                ((ExecutorService) wpField.get(localProxy)).submit(() -> {}).get(4, TimeUnit.SECONDS);

                HttpURLConnection joinConn = (HttpURLConnection) new URL(joinedLocalUrl).openConnection();
                joinConn.setConnectTimeout(3000);
                joinConn.setReadTimeout(5000);
                joinConn.setRequestProperty("Range", "bytes=0-");
                try {
                    check(joinConn.getResponseCode() == 206, "serveJoined returns 206 immediately before tail finishes");
                    byte[] received = new byte[joinedBody.length];
                    int offset = 0;
                    try (InputStream jin = joinConn.getInputStream()) {
                        while (offset < StreamPrefix.LIMIT) {
                            int n = jin.read(received, offset, StreamPrefix.LIMIT - offset);
                            if (n < 0) throw new AssertionError("EOF during prefix flush at " + offset);
                            offset += n;
                        }
                        // Prefix fully received while remote tail is STILL blocked on joinedPrefixReceived!
                        check(joinedTailRequested.await(2, TimeUnit.SECONDS),
                                "serveJoined started remote tail request asynchronously in parallel");
                        check(Arrays.equals(Arrays.copyOf(joinedBody, StreamPrefix.LIMIT),
                                Arrays.copyOf(received, StreamPrefix.LIMIT)),
                                "serveJoined flushed exact 1MB prefix bytes before tail response headers");
                        joinedPrefixReceived.countDown();
                        while (offset < joinedBody.length) {
                            int n = jin.read(received, offset, joinedBody.length - offset);
                            if (n < 0) break;
                            offset += n;
                        }
                    }
                    check(offset == joinedBody.length && Arrays.equals(joinedBody, received),
                            "serveJoined piped remote tail cleanly after prefix flush");
                } finally {
                    joinedPrefixReceived.countDown();
                    joinConn.disconnect();
                }
            } finally {
                releaseBridge.countDown();
                bridge.shutdown();
            }
        } finally {
            releaseRoomA.countDown();
            releaseRoomB.countDown();
            releaseBridge.countDown();
            localProxy.stop();
            server.stop(0);
            serverPool.shutdownNow();
            clientPool.shutdownNow();
        }
    }
}
"""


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

            live_fixture = tmp_path / 'live_test' / 'com' / 'photonvr' / 'douyin' / 'LiveStreamProxyTest.java'
            live_fixture.parent.mkdir(parents=True, exist_ok=True)
            live_fixture.write_text(LIVE_PROXY_TEST_JAVA.strip() + '\n', encoding='utf-8')
            subprocess.run(['javac', '--release', '11', '-encoding', 'UTF-8', '-cp', cp,
                            '-d', str(bridge_out), str(live_fixture)], check=True)
            subprocess.run(['java', '-Dsun.net.http.allowRestrictedHeaders=true', '-cp', cp,
                            'com.photonvr.douyin.LiveStreamProxyTest'],
                           check=True, timeout=25)
        return 0


if __name__ == "__main__":
    raise SystemExit(main())
