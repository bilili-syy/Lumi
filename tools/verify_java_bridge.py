#!/usr/bin/env python3
"""
Compiles AndroidPlugin/source-bridge/, media-bridge/ and the standalone update bridge using local JDK 17 javac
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
    public ContentResolver getContentResolver() { return null; }
    public abstract SharedPreferences getSharedPreferences(String name, int mode);
    public abstract Object getSystemService(String name);
    public abstract File getExternalFilesDir(String type);
    public abstract File getFilesDir();
    public abstract File getCacheDir();
    public abstract PackageManager getPackageManager();
    public abstract String getPackageName();
    public static final int RECEIVER_NOT_EXPORTED = 4;
    public Intent registerReceiver(BroadcastReceiver receiver, IntentFilter filter) { return null; }
    public Intent registerReceiver(BroadcastReceiver receiver, IntentFilter filter, int flags) { return null; }
    public void unregisterReceiver(BroadcastReceiver receiver) {}
}
""",
    "android/content/ContentResolver.java": """
package android.content;
import android.net.Uri;
public abstract class ContentResolver {
    public abstract android.os.ParcelFileDescriptor openFileDescriptor(Uri uri, String mode) throws java.io.FileNotFoundException;
    public abstract String getType(Uri uri);
    public void takePersistableUriPermission(Uri uri, int flags) {}
    public java.io.InputStream openInputStream(Uri uri) { return null; }
    public android.database.Cursor query(Uri uri, String[] cols, String selection, String[] args, String sort) { return null; }
}
""",
    "android/os/ParcelFileDescriptor.java": """
package android.os;
import java.io.*;
public class ParcelFileDescriptor implements Closeable {
    private final FileInputStream stream;
    private final long size;
    public ParcelFileDescriptor(File file, long size) throws FileNotFoundException {
        stream = new FileInputStream(file);
        this.size = size;
    }
    public FileDescriptor getFileDescriptor() throws IOException { return stream.getFD(); }
    public long getStatSize() { return size; }
    public void close() throws IOException { stream.close(); }
}
""",
    "android/database/Cursor.java": """
package android.database;
public interface Cursor extends java.io.Closeable {
    boolean moveToFirst(); String getString(int i); boolean isNull(int i); long getLong(int i);
}
""",
    "android/provider/OpenableColumns.java": """
package android.provider;
public interface OpenableColumns { String DISPLAY_NAME = "_display_name", SIZE = "_size"; }
""",
    "android/system/Os.java": """
package android.system;
public class Os { public static long lseek(java.io.FileDescriptor fd, long pos, int whence) { return pos; } }
""",
    "android/system/OsConstants.java": "package android.system; public class OsConstants { public static final int SEEK_SET = 0; }",
    "android/os/Bundle.java": "package android.os; public class Bundle {}",
    "android/app/Fragment.java": """
package android.app;
public class Fragment {
    public void onCreate(android.os.Bundle state) {}
    public void setRetainInstance(boolean value) {}
    public void onActivityResult(int req, int result, android.content.Intent data) {}
    public Activity getActivity() { return null; }
    public void startActivityForResult(android.content.Intent intent, int request) {}
}
""",
    "android/app/FragmentManager.java": """
package android.app;
public class FragmentManager {
    public Transaction beginTransaction() { return null; }
    public static class Transaction {
        public Transaction add(Fragment f, String tag) { return this; }
        public Transaction remove(Fragment f) { return this; }
        public void commitNow() {}
        public int commitAllowingStateLoss() { return 0; }
    }
}
""",
    "android/content/pm/PackageManager.java": """
package android.content.pm;
public abstract class PackageManager {
    public static final int GET_SIGNING_CERTIFICATES = 0x08000000;
    public abstract PackageInfo getPackageInfo(String pkg, int flags) throws Exception;
    public PackageInfo getPackageArchiveInfo(String apk, int flags) { return null; }
    public boolean canRequestPackageInstalls() { return false; }
    public PackageInstaller getPackageInstaller() { return null; }
}
""",
    "android/content/pm/PackageInfo.java": """
package android.content.pm;
public class PackageInfo {
    public String versionName = "", packageName;
    public SigningInfo signingInfo;
    public long version;
    public long getLongVersionCode() { return version; }
}
""",
    "android/content/pm/SigningInfo.java": """
package android.content.pm;
public class SigningInfo {
    public Signature[] signers;
    public Signature[] getApkContentsSigners() { return signers; }
}
""",
    "android/content/pm/Signature.java": """
package android.content.pm;
public class Signature {
    private final byte[] bytes;
    public Signature(byte[] value) { bytes = value; }
    public byte[] toByteArray() { return bytes; }
}
""",
    "android/content/pm/PackageInstaller.java": """
package android.content.pm;
import java.io.*;
public class PackageInstaller {
    public static final String EXTRA_STATUS = "status", EXTRA_SESSION_ID = "id";
    public static final int STATUS_PENDING_USER_ACTION = -1, STATUS_SUCCESS = 0, STATUS_FAILURE = 1,
        STATUS_FAILURE_BLOCKED = 2, STATUS_FAILURE_ABORTED = 3, STATUS_FAILURE_INVALID = 4,
        STATUS_FAILURE_CONFLICT = 5, STATUS_FAILURE_STORAGE = 6, STATUS_FAILURE_INCOMPATIBLE = 7,
        STATUS_FAILURE_TIMEOUT = 8;
    public static class SessionParams {
        public static final int MODE_FULL_INSTALL = 1, USER_ACTION_REQUIRED = 1;
        public String pkg;
        public int action;
        public SessionParams(int mode) {}
        public void setAppPackageName(String name) { pkg = name; }
        public void setRequireUserAction(int value) { action = value; }
    }
    public static class Session implements AutoCloseable {
        public OutputStream openWrite(String name, long offset, long length) throws IOException { return null; }
        public void fsync(OutputStream stream) throws IOException {}
        public void abandon() {}
        public void close() {}
        public void commit(android.content.IntentSender sender) {}
    }
    public int createSession(SessionParams params) throws IOException { return 1; }
    public Session openSession(int id) throws IOException { return null; }
    public void abandonSession(int id) {}
}
""",
    "android/content/IntentSender.java": "package android.content; public class IntentSender {}",
    "android/content/IntentFilter.java": """
package android.content;
public class IntentFilter {
    public final String action;
    public IntentFilter(String value) { action = value; }
}
""",
    "android/content/BroadcastReceiver.java": """
package android.content;
public abstract class BroadcastReceiver { public abstract void onReceive(Context ctx, Intent intent); }
""",
    "android/content/Intent.java": """
package android.content;
public class Intent {
    public static final String ACTION_OPEN_DOCUMENT = "open", CATEGORY_OPENABLE = "openable";
    public static final int FLAG_GRANT_READ_URI_PERMISSION = 1, FLAG_GRANT_PERSISTABLE_URI_PERMISSION = 64;
    public Intent addCategory(String category) { return this; }
    public Intent addFlags(int flags) { return this; }
    public Intent setType(String type) { return this; }
    public android.net.Uri getData() { return null; }
    public static final String EXTRA_INTENT = "intent";
    public final String action;
    public int status;
    public Intent confirm;
    public Intent(String action) { this.action = action; }
    public Intent(String action, android.net.Uri data) { this(action); }
    public Intent setPackage(String pkg) { return this; }
    public String getAction() { return action; }
    public Object resolveActivity(android.content.pm.PackageManager pm) { return null; }
    public Intent getParcelableExtra(String key) { return confirm; }
    public <T> T getParcelableExtra(String key, Class<T> type) { return type.cast(confirm); }
    public int getIntExtra(String key, int fallback) { return "status".equals(key) ? status : fallback; }
}
""",
    "android/app/Activity.java": """
package android.app;
public abstract class Activity extends android.content.Context {
    public static final int RESULT_OK = -1;
    public FragmentManager getFragmentManager() { return null; }
    public void runOnUiThread(Runnable task) { task.run(); }
    public void startActivity(android.content.Intent intent) {}
    public void startActivityForResult(android.content.Intent intent, int request) {}
}
""",
    "android/app/PendingIntent.java": """
package android.app;
import android.content.*;
public class PendingIntent {
    public static final int FLAG_MUTABLE = 0x02000000, FLAG_UPDATE_CURRENT = 0x08000000;
    public static PendingIntent getBroadcast(Context c, int id, Intent intent, int flags) { return new PendingIntent(); }
    public IntentSender getIntentSender() { return new IntentSender(); }
    public void cancel() {}
}
""",
    "android/provider/Settings.java": """
package android.provider;
public class Settings { public static final String ACTION_MANAGE_UNKNOWN_APP_SOURCES = "settings"; }
""",
    "android/os/StatFs.java": """
package android.os;
public class StatFs {
    public static long available = Long.MAX_VALUE;
    public StatFs(String path) {}
    public long getAvailableBytes() { return available; }
}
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
    public static boolean acceptDelayed;
    public boolean postDelayed(Runnable r, long delayMillis) { return acceptDelayed; }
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
    public static volatile int lastInSampleSize;
    public static class Options {
        public boolean inJustDecodeBounds;
        public int inSampleSize = 1;
        public int outWidth;
        public int outHeight;
    }
    public static Bitmap decodeByteArray(byte[] data, int offset, int length) {
        return decodeByteArray(data, offset, length, null);
    }
    public static Bitmap decodeByteArray(byte[] data, int offset, int length, Options opts) {
        if (opts != null) {
            opts.outWidth = -1;
            opts.outHeight = -1;
        }
        if (data == null || offset < 0 || length <= 0 || offset + length > data.length) return null;
        String s = new String(data, offset, length, StandardCharsets.US_ASCII);
        if (s.startsWith("STUB_IMG:")) {
            String[] parts = s.split(":");
            if (parts.length == 4) {
                try {
                    boolean alpha = "ALPHA".equals(parts[1]);
                    int w = Integer.parseInt(parts[2]);
                    int h = Integer.parseInt(parts[3]);
                    if (w <= 0 || h <= 0) return null;
                    if (opts != null && opts.inJustDecodeBounds) {
                        opts.outWidth = w;
                        opts.outHeight = h;
                        return null;
                    }
                    int requested = (opts != null && opts.inSampleSize > 1) ? opts.inSampleSize : 1;
                    int sample = 1;
                    while (sample * 2 <= requested) {
                        sample *= 2;
                    }
                    lastInSampleSize = sample;
                    int outW = Math.max(1, w / sample);
                    int outH = Math.max(1, h / sample);
                    if (opts != null) {
                        opts.outWidth = outW;
                        opts.outHeight = outH;
                    }
                    return new Bitmap(outW, outH, alpha);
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
    public abstract void removeAllCookies(Object callback);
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
    public static String login;
    public static volatile Runnable afterLoginSuccess;
    public static final java.util.List<String> loginDiag = new java.util.ArrayList<>();
    public static int d(String tag, String msg) {
        if ("dytvlogin".equals(tag)) login = msg;
        return 0;
    }
    public static final java.util.List<String> schema = new java.util.ArrayList<>();
    public static int i(String tag, String msg) {
        if ("dytv-search-schema".equals(tag)) schema.add(msg);
        if ("dytv-login".equals(tag)) {
            loginDiag.add(msg);
            Runnable hook = afterLoginSuccess;
            if (hook != null && msg.contains("outcome=success")) hook.run();
        }
        return 0;
    }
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
    public static byte[] decode(String str, int flags) { return java.util.Base64.getDecoder().decode(str); }
    public static byte[] decode(byte[] input, int flags) { return new byte[0]; }
    public static String encodeToString(byte[] input, int flags) { return java.util.Base64.getEncoder().encodeToString(input); }
    public static byte[] encode(byte[] input, int flags) { return new byte[0]; }
}
""",
    "android/net/Uri.java": """
package android.net;
public class Uri {
    private final java.net.URI value;
    private Uri(String raw) { value = java.net.URI.create(raw); }
    public static Uri parse(String uriString) { return new Uri(uriString); }
    public String getHost() { return value.getHost(); }
    public String getAuthority() { return value.getAuthority(); }
    public String getScheme() { return value.getScheme(); }
    public String getLastPathSegment() { String p = value.getPath(); return p.substring(p.lastIndexOf('/') + 1); }
    @Override public String toString() { return value.toString(); }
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
import ink.pengfei.douyin.net.DouyinApi;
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

    static final class StubContext extends Context {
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
            // Exercise both production HTTP paths without sending credentials or DNS requests.
            URL.setURLStreamHandlerFactory(protocol -> !"https".equals(protocol) ? null : new java.net.URLStreamHandler() {
                protected java.net.URLConnection openConnection(URL url) {
                    return new HttpURLConnection(url) {
                        public void connect() {}
                        public void disconnect() {}
                        public boolean usingProxy() { return false; }
                        public int getResponseCode() { return "/redirect".equals(url.getPath()) ? 302 : 200; }
                        public String getHeaderField(String name) { return "file:///invalid"; }
                    };
                }
            });
            java.lang.reflect.Method streamOpen = LocalStreamProxy.class.getDeclaredMethod(
                    "openFollowingRedirects", String.class, String.class, String.class, int.class);
            java.lang.reflect.Method cacheOpen = VideoCacheManager.class.getDeclaredMethod(
                    "openFollowingRedirects", String.class, int.class);
            streamOpen.setAccessible(true);
            cacheOpen.setAccessible(true);
            VideoCacheManager cache = new VideoCacheManager(new StubContext(), cookies);
            try {
                for (String host : Arrays.asList("evil.com/?douyin.com", "notdouyin.com", "douyin.com.evil.com",
                        "www.douyin.com", "douyin.com", "IESDOUYIN.COM", "pull.iesdouyin.com")) {
                    String url = "https://" + host;
                    boolean trusted = Arrays.asList("www.douyin.com", "douyin.com", "IESDOUYIN.COM", "pull.iesdouyin.com").contains(host);
                    String expected = trusted ? cookies.header() : null;
                    HttpURLConnection stream = (HttpURLConnection) streamOpen.invoke(localProxy, url, "GET", null, 0);
                    HttpURLConnection download = (HttpURLConnection) cacheOpen.invoke(cache, url, 0);
                    check(Http.isDouyinHost(url) == trusted && java.util.Objects.equals(expected, stream.getRequestProperty("Cookie"))
                            && java.util.Objects.equals(expected, download.getRequestProperty("Cookie")), "media cookie policy: " + host);
                }
                String redirect = "https://www.douyin.com/redirect";
                check(streamOpen.invoke(localProxy, redirect, "GET", null, 0) == null && cacheOpen.invoke(cache, redirect, 0) == null,
                        "media redirects reject non-HTTP protocols");
            } finally {
                cache.shutdown();
            }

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
                java.lang.reflect.Method identityHash = DouyinUnityBridge.class.getDeclaredMethod("sha256Short", String.class);
                identityHash.setAccessible(true);
                check("a20d939422922db1".equals(identityHash.invoke(null, "photonvr.id:sec:MS4wLjABAAAA-test_42"))
                        && "713e5a1302edd75d".equals(identityHash.invoke(null, "photonvr.id:sec:测试用户-🍀")),
                        "Java identity hashes match Unity UTF-8 test vectors");
                // Keep this offline. Cancel inside the rate-limit wait, before bootstrap or search HTTP.
                DouyinApi searchApi = new DouyinApi(cookies);
                java.lang.reflect.Field lastSearch = DouyinApi.class.getDeclaredField("searchLastAt");
                lastSearch.setAccessible(true);
                long previousSearch = lastSearch.getLong(null);
                long stamp = System.currentTimeMillis();
                lastSearch.setLong(null, stamp);
                CountDownLatch waiting = new CountDownLatch(1);
                java.util.concurrent.atomic.AtomicBoolean cancel = new java.util.concurrent.atomic.AtomicBoolean();
                Future<DouyinApi.SearchPageResult> request = clientPool.submit(() ->
                        searchApi.searchVideos("offline", 0, "", "", () -> {
                            waiting.countDown();
                            return cancel.get();
                        }));
                try {
                    check(waiting.await(1, TimeUnit.SECONDS), "video search enters rate-limit wait");
                    Future<Long> cooldown = clientPool.submit(searchApi::searchCooldownRemainingSec);
                    check(cooldown.get(500, TimeUnit.MILLISECONDS) == 0 && !request.isDone(),
                            "cooldown readable during video search wait");
                    cancel.set(true);
                    check(request.get(500, TimeUnit.MILLISECONDS).canceled && lastSearch.getLong(null) == stamp,
                            "canceled wait exits early without consuming search interval");
                } finally {
                    cancel.set(true);
                    request.cancel(true);
                    lastSearch.setLong(null, previousSearch);
                }

                java.lang.reflect.Field poolField = DouyinUnityBridge.class.getDeclaredField("searchExecutor");
                poolField.setAccessible(true);
                ExecutorService searchPool = (ExecutorService) poolField.get(bridge);
                CountDownLatch releaseSearch = new CountDownLatch(1);
                searchPool.submit(() -> { releaseSearch.await(); return null; });
                java.util.concurrent.CompletableFuture<String> firstSearch = new java.util.concurrent.CompletableFuture<>();
                java.util.concurrent.CompletableFuture<String> secondSearch = new java.util.concurrent.CompletableFuture<>();
                java.util.concurrent.CompletableFuture<String> latestSearch = new java.util.concurrent.CompletableFuture<>();
                java.lang.reflect.Field blockedUntil = DouyinApi.class.getDeclaredField("searchBlockedUntil");
                blockedUntil.setAccessible(true);
                long previousBlock = blockedUntil.getLong(null);
                blockedUntil.setLong(null, System.currentTimeMillis() + 60000L);
                try {
                    bridge.browseAsync("search", "one", "", firstSearch::complete);
                    bridge.cancelSearch();
                    bridge.browseAsync("search", "two", "", secondSearch::complete);
                    bridge.browseAsync("search", "latest", "", latestSearch::complete);
                    releaseSearch.countDown();
                    for (String payload : Arrays.asList(firstSearch.get(1, TimeUnit.SECONDS), secondSearch.get(1, TimeUnit.SECONDS))) {
                        JSONObject canceled = new JSONObject(payload);
                        check(!canceled.optBoolean("ok", true) && canceled.optBoolean("canceled", false)
                                && "canceled".equals(canceled.optString("errorKind")), "queued search returns canceled JSON");
                    }
                    JSONObject risk = new JSONObject(latestSearch.get(1, TimeUnit.SECONDS));
                    long seconds = risk.optLong("cooldownSec", 0L);
                    check(!risk.optBoolean("ok", true) && "risk".equals(risk.optString("errorKind")) && seconds > 0
                            && ("搜索触发抖音安全验证，请 " + seconds + " 秒后再试").equals(risk.optString("error")),
                            "latest search reports cooldown without duplicate guidance");
                } finally {
                    releaseSearch.countDown();
                    blockedUntil.setLong(null, previousBlock);
                }

                // 9b. Video search filter sanitization, query parameter generation, cache key separation, and searchVideosAsync contract
                check(DouyinApi.sanitizeSearchSortType(0) == 0
                        && DouyinApi.sanitizeSearchSortType(1) == 1
                        && DouyinApi.sanitizeSearchSortType(2) == 2
                        && DouyinApi.sanitizeSearchSortType(-1) == 0
                        && DouyinApi.sanitizeSearchSortType(3) == 0
                        && DouyinApi.sanitizeSearchSortType(99) == 0,
                        "sanitizeSearchSortType clamps allowed values {0,1,2}");
                check(DouyinApi.sanitizeSearchPublishTime(0) == 0
                        && DouyinApi.sanitizeSearchPublishTime(1) == 1
                        && DouyinApi.sanitizeSearchPublishTime(7) == 7
                        && DouyinApi.sanitizeSearchPublishTime(182) == 182
                        && DouyinApi.sanitizeSearchPublishTime(-1) == 0
                        && DouyinApi.sanitizeSearchPublishTime(30) == 0
                        && DouyinApi.sanitizeSearchPublishTime(365) == 0,
                        "sanitizeSearchPublishTime clamps allowed values {0,1,7,182}");

                java.lang.reflect.Method buildParams = DouyinApi.class.getDeclaredMethod(
                        "buildSearchQueryParams", String.class, String.class, String.class,
                        int.class, String.class, String.class, int.class, int.class);
                buildParams.setAccessible(true);
                @SuppressWarnings("unchecked")
                Map<String, String> pDefault = (Map<String, String>) buildParams.invoke(
                        searchApi, "aweme_general", "normal_search", "vr", 0, "", "", 0, 0);
                @SuppressWarnings("unchecked")
                Map<String, String> pInvalid = (Map<String, String>) buildParams.invoke(
                        searchApi, "aweme_general", "normal_search", "vr", 0, "", "", 99, 30);
                @SuppressWarnings("unchecked")
                Map<String, String> pSortOnly = (Map<String, String>) buildParams.invoke(
                        searchApi, "aweme_general", "normal_search", "vr", 0, "", "", 1, 0);
                @SuppressWarnings("unchecked")
                Map<String, String> pTimeOnly = (Map<String, String>) buildParams.invoke(
                        searchApi, "aweme_general", "normal_search", "vr", 0, "", "", 0, 182);
                @SuppressWarnings("unchecked")
                Map<String, String> pBoth = (Map<String, String>) buildParams.invoke(
                        searchApi, "aweme_general", "normal_search", "vr", 12, "sid1", "bt1", 2, 7);
                @SuppressWarnings("unchecked")
                Map<String, String> pMixedInvalid = (Map<String, String>) buildParams.invoke(
                        searchApi, "aweme_general", "normal_search", "vr", 0, "", "", -5, 1);
                check("0".equals(pDefault.get("is_filter_search"))
                        && "0".equals(pDefault.get("sort_type"))
                        && "0".equals(pDefault.get("publish_time"))
                        && "0".equals(pInvalid.get("is_filter_search"))
                        && "0".equals(pInvalid.get("sort_type"))
                        && "0".equals(pInvalid.get("publish_time"))
                        && "1".equals(pSortOnly.get("is_filter_search"))
                        && "1".equals(pSortOnly.get("sort_type"))
                        && "0".equals(pSortOnly.get("publish_time"))
                        && "1".equals(pTimeOnly.get("is_filter_search"))
                        && "0".equals(pTimeOnly.get("sort_type"))
                        && "182".equals(pTimeOnly.get("publish_time"))
                        && "1".equals(pBoth.get("is_filter_search"))
                        && "2".equals(pBoth.get("sort_type"))
                        && "7".equals(pBoth.get("publish_time"))
                        && "1".equals(pMixedInvalid.get("is_filter_search"))
                        && "0".equals(pMixedInvalid.get("sort_type"))
                        && "1".equals(pMixedInvalid.get("publish_time")),
                        "buildSearchQueryParams emits sanitized sort_type, publish_time, and is_filter_search");

                java.lang.reflect.Method buildCacheKey = DouyinApi.class.getDeclaredMethod(
                        "buildSearchCacheKey", int.class, String.class, int.class, String.class, int.class, int.class);
                buildCacheKey.setAccessible(true);
                String kBase = (String) buildCacheKey.invoke(null, 0, "vr", 0, "", 0, 0);
                String kInvalid = (String) buildCacheKey.invoke(null, 0, "vr", 0, "", 99, -7);
                String kSort1 = (String) buildCacheKey.invoke(null, 0, "vr", 0, "", 1, 0);
                String kSort2 = (String) buildCacheKey.invoke(null, 0, "vr", 0, "", 2, 0);
                String kTime1 = (String) buildCacheKey.invoke(null, 0, "vr", 0, "", 0, 1);
                String kTime7 = (String) buildCacheKey.invoke(null, 0, "vr", 0, "", 0, 7);
                String kTime182 = (String) buildCacheKey.invoke(null, 0, "vr", 0, "", 0, 182);
                String kCombo = (String) buildCacheKey.invoke(null, 0, "vr", 0, "", 2, 7);
                java.util.Set<String> distinctKeys = new java.util.HashSet<>(Arrays.asList(
                        kBase, kSort1, kSort2, kTime1, kTime7, kTime182, kCombo));
                check(kBase.equals(kInvalid) && distinctKeys.size() == 7,
                        "buildSearchCacheKey separates all valid sortType/publishTime pairs and canonicalizes invalid values");

                java.lang.reflect.Field cacheField = DouyinApi.class.getDeclaredField("SEARCH_CACHE");
                cacheField.setAccessible(true);
                @SuppressWarnings("unchecked")
                java.util.Map<String, Object> searchCache = (java.util.Map<String, Object>) cacheField.get(null);
                Class<?> cachedSearchCls = Class.forName("ink.pengfei.douyin.net.DouyinApi$CachedSearch");
                java.lang.reflect.Constructor<?> cachedCtor = cachedSearchCls.getDeclaredConstructor(DouyinApi.SearchPageResult.class);
                cachedCtor.setAccessible(true);
                java.lang.reflect.Field bridgeApiField = DouyinUnityBridge.class.getDeclaredField("api");
                bridgeApiField.setAccessible(true);
                DouyinApi bridgeApi = (DouyinApi) bridgeApiField.get(bridge);
                int bridgeSession = bridgeApi.loginSessionVersion();

                ink.pengfei.douyin.model.Aweme cachedUnfilteredItem = ink.pengfei.douyin.model.Aweme.from(
                        new JSONObject().put("aweme_id", "9001").put("desc", "unfiltered").put("create_time", 1700000100L)
                                .put("video", new JSONObject().put("play_addr", new JSONObject().put("url_list",
                                        new JSONArray().put("https://sample.invalid/aweme/v1/play/?file_id=u1")))));
                ink.pengfei.douyin.model.Aweme cachedFilteredItem = ink.pengfei.douyin.model.Aweme.from(
                        new JSONObject().put("aweme_id", "9002").put("desc", "filtered").put("create_time", 1700000200L)
                                .put("video", new JSONObject().put("play_addr", new JSONObject().put("url_list",
                                        new JSONArray().put("https://sample.invalid/aweme/v1/play/?file_id=f1")))));

                DouyinApi.SearchPageResult cachedUnfiltered = new DouyinApi.SearchPageResult();
                cachedUnfiltered.httpStatus = 200;
                cachedUnfiltered.statusCode = 0;
                cachedUnfiltered.nextOffset = 12;
                cachedUnfiltered.hasMore = true;
                cachedUnfiltered.searchId = "sid_default";
                cachedUnfiltered.backtrace = "bt_default";
                cachedUnfiltered.items.add(cachedUnfilteredItem);

                DouyinApi.SearchPageResult cachedFiltered = new DouyinApi.SearchPageResult();
                cachedFiltered.httpStatus = 200;
                cachedFiltered.statusCode = 0;
                cachedFiltered.nextOffset = 12;
                cachedFiltered.hasMore = true;
                cachedFiltered.searchId = "sid_filtered";
                cachedFiltered.backtrace = "bt_filtered";
                cachedFiltered.items.add(cachedFilteredItem);

                DouyinApi.SearchPageResult cachedLoginReq = new DouyinApi.SearchPageResult();
                cachedLoginReq.httpStatus = 200;
                cachedLoginReq.statusCode = 2483;
                cachedLoginReq.loginRequired = true;

                String keyDefault = (String) buildCacheKey.invoke(null, bridgeSession, "filter_cache_kw", 0, "", 0, 0);
                String keyFiltered = (String) buildCacheKey.invoke(null, bridgeSession, "filter_cache_kw", 0, "", 2, 7);
                String keyLoginReq = (String) buildCacheKey.invoke(null, bridgeSession, "login_req_kw", 0, "", 1, 1);

                long prevBlockForFilter = blockedUntil.getLong(null);
                blockedUntil.setLong(null, System.currentTimeMillis() + 60000L);
                CountDownLatch releaseFilterSearch = new CountDownLatch(1);
                CountDownLatch releaseAuthChange = new CountDownLatch(1);
                try {
                    searchCache.put(keyDefault, cachedCtor.newInstance(cachedUnfiltered));
                    searchCache.put(keyFiltered, cachedCtor.newInstance(cachedFiltered));
                    searchCache.put(keyLoginReq, cachedCtor.newInstance(cachedLoginReq));

                    // Direct DouyinApi cache separation check (unfiltered vs filtered vs cache-miss hitting cooldown)
                    DouyinApi.SearchPageResult apiDefault = bridgeApi.searchVideos("filter_cache_kw", 0, "", "");
                    DouyinApi.SearchPageResult apiFiltered = bridgeApi.searchVideos("filter_cache_kw", 0, "", "", 2, 7, () -> false);
                    DouyinApi.SearchPageResult apiMiss = bridgeApi.searchVideos("filter_cache_kw", 0, "", "", 1, 0, () -> false);
                    check("sid_default".equals(apiDefault.searchId)
                            && "sid_filtered".equals(apiFiltered.searchId)
                            && apiMiss.verificationRequired && apiMiss.cooldownSec > 0,
                            "SEARCH_CACHE separates filtered and unfiltered queries without collision");

                    // Bridge searchVideosAsync + browseAsync("search", ...) delegation + searchGen cancellation + structured errors
                    searchPool.submit(() -> { releaseFilterSearch.await(); return null; });
                    java.util.concurrent.CompletableFuture<String> canceledDirect = new java.util.concurrent.CompletableFuture<>();
                    java.util.concurrent.CompletableFuture<String> supersededDirect = new java.util.concurrent.CompletableFuture<>();
                    java.util.concurrent.CompletableFuture<String> riskDirect = new java.util.concurrent.CompletableFuture<>();
                    bridge.searchVideosAsync("filter_cache_kw", "", 1, 182, canceledDirect::complete);
                    bridge.cancelSearch();
                    bridge.searchVideosAsync("filter_cache_kw", "", 2, 1, supersededDirect::complete);
                    bridge.searchVideosAsync("uncached_risk_kw", "", 1, 7, riskDirect::complete);
                    releaseFilterSearch.countDown();
                    for (String payload : Arrays.asList(canceledDirect.get(1, TimeUnit.SECONDS), supersededDirect.get(1, TimeUnit.SECONDS))) {
                        JSONObject c = new JSONObject(payload);
                        check(!c.optBoolean("ok", true) && c.optBoolean("canceled", false)
                                && "canceled".equals(c.optString("errorKind")),
                                "searchVideosAsync respects searchGen cancellation");
                    }
                    JSONObject riskPayload = new JSONObject(riskDirect.get(1, TimeUnit.SECONDS));
                    long riskCd = riskPayload.optLong("cooldownSec", 0L);
                    check(!riskPayload.optBoolean("ok", true) && "risk".equals(riskPayload.optString("errorKind"))
                            && riskCd > 0 && riskPayload.optString("error").contains(String.valueOf(riskCd)),
                            "searchVideosAsync reports structured risk cooldown fields");

                    java.util.concurrent.CompletableFuture<String> filteredOk = new java.util.concurrent.CompletableFuture<>();
                    bridge.searchVideosAsync("filter_cache_kw", "", 2, 7, filteredOk::complete);
                    JSONObject fOk = new JSONObject(filteredOk.get(1, TimeUnit.SECONDS));
                    check(fOk.optBoolean("ok", false) && fOk.optBoolean("hasMore", false)
                            && fOk.optJSONArray("items") != null && fOk.optJSONArray("items").length() == 1
                            && "9002".equals(fOk.optJSONArray("items").optJSONObject(0).optString("id"))
                            && fOk.optJSONArray("items").optJSONObject(0).optLong("createTime", -1L) == 1700000200L
                            && "sid_filtered".equals(new JSONObject(fOk.optString("nextCursor")).optString("id")),
                            "searchVideosAsync returns structured ok/items(with createTime)/hasMore/nextCursor for filtered query");

                    java.util.concurrent.CompletableFuture<String> browseCompat = new java.util.concurrent.CompletableFuture<>();
                    bridge.browseAsync("search", "filter_cache_kw", "", browseCompat::complete);
                    JSONObject bCompat = new JSONObject(browseCompat.get(1, TimeUnit.SECONDS));
                    check(bCompat.optBoolean("ok", false) && bCompat.optJSONArray("items") != null
                            && "9001".equals(bCompat.optJSONArray("items").optJSONObject(0).optString("id"))
                            && bCompat.optJSONArray("items").optJSONObject(0).optLong("createTime", -1L) == 1700000100L
                            && "sid_default".equals(new JSONObject(bCompat.optString("nextCursor")).optString("id")),
                            "browseAsync(\"search\", ...) delegates to searchVideosAsync(..., 0, 0, ...)");

                    java.util.concurrent.CompletableFuture<String> loginReqFut = new java.util.concurrent.CompletableFuture<>();
                    bridge.searchVideosAsync("login_req_kw", "", 1, 1, loginReqFut::complete);
                    JSONObject loginReqJson = new JSONObject(loginReqFut.get(1, TimeUnit.SECONDS));
                    check(!loginReqJson.optBoolean("ok", true) && loginReqJson.optBoolean("loginRequired", false)
                            && !loginReqJson.optBoolean("authExpired", true)
                            && "login".equals(loginReqJson.optString("errorKind"))
                            && !loginReqJson.optString("error").isEmpty(),
                            "searchVideosAsync returns structured loginRequired/authExpired/errorKind fields");

                    java.util.concurrent.CompletableFuture<String> emptyKwFut = new java.util.concurrent.CompletableFuture<>();
                    bridge.searchVideosAsync("", "", 0, 0, emptyKwFut::complete);
                    JSONObject serverErrJson = new JSONObject(emptyKwFut.get(1, TimeUnit.SECONDS));
                    check(!serverErrJson.optBoolean("ok", true) && "server".equals(serverErrJson.optString("errorKind"))
                            && !serverErrJson.optString("error").isEmpty(),
                            "searchVideosAsync returns structured server error fields on empty keyword");

                    java.util.concurrent.CompletableFuture<String> badCursorFut = new java.util.concurrent.CompletableFuture<>();
                    bridge.searchVideosAsync("filter_cache_kw", "{malformed", 0, 0, badCursorFut::complete);
                    JSONObject netErrJson = new JSONObject(badCursorFut.get(1, TimeUnit.SECONDS));
                    check(!netErrJson.optBoolean("ok", true) && "network".equals(netErrJson.optString("errorKind"))
                            && !netErrJson.optString("error").isEmpty(),
                            "searchVideosAsync returns structured network error fields on exception");

                    // Session drop while queued -> authExpired=true
                    bridgeApi.cookies().put("sessionid", "test-session-token");
                    searchPool.submit(() -> { releaseAuthChange.await(); return null; });
                    java.util.concurrent.CompletableFuture<String> authDropFut = new java.util.concurrent.CompletableFuture<>();
                    bridge.searchVideosAsync("filter_cache_kw", "", 1, 7, authDropFut::complete);
                    bridgeApi.cookies().put("sessionid", "");
                    releaseAuthChange.countDown();
                    JSONObject authDropJson = new JSONObject(authDropFut.get(1, TimeUnit.SECONDS));
                    check(!authDropJson.optBoolean("ok", true) && authDropJson.optBoolean("authExpired", false)
                            && !authDropJson.optString("error").isEmpty(),
                            "searchVideosAsync reports authExpired=true when login session drops mid-flight");
                } finally {
                    releaseFilterSearch.countDown();
                    releaseAuthChange.countDown();
                    bridgeApi.cookies().put("sessionid", "");
                    searchCache.remove(keyDefault);
                    searchCache.remove(keyFiltered);
                    searchCache.remove(keyLoginReq);
                    blockedUntil.setLong(null, prevBlockForFilter);
                }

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
                JSONArray extras = new JSONArray().put(new JSONObject().put("hashtag_name", " VR180 "))
                        .put(new JSONObject().put("hashtag_name", "VR180")).put(new JSONObject().put("hashtag_name", " "));
                for (int i=0; i<13; i++) extras.put(new JSONObject().put("hashtag_name", "tag" + i));
                JSONObject video = new JSONObject().put("play_addr", new JSONObject().put("url_list", new JSONArray().put(hd)));
                JSONObject sample = new JSONObject().put("aweme_id", "43").put("create_time", 1734567890L).put("text_extra", extras).put("video", video);
                for (Object truth : new Object[]{true, 1, "1", "TRUE"}) {
                    JSONObject meta = new JSONObject().put("is_spatial_video", truth);
                    for (Object encoded : new Object[]{meta, meta.toString()}) {
                        video.put("meta", encoded);
                        check(ink.pengfei.douyin.model.Aweme.from(sample).isSpatialVideo, "spatial video meta");
                    }
                }
                var clip = ink.pengfei.douyin.model.Aweme.from(sample);
                video.put("meta", "malformed");
                check(!ink.pengfei.douyin.model.Aweme.from(sample).isSpatialVideo, "ignore malformed meta");
                var album = ink.pengfei.douyin.model.Aweme.from(sample.put("aweme_type", 68));
                var images = ink.pengfei.douyin.model.Aweme.from(sample.put("aweme_type", 0).put("images", new JSONArray().put(1)));
                var serialize = DouyinUnityBridge.class.getDeclaredMethod("serializeAwemeList", java.util.List.class, boolean.class);
                serialize.setAccessible(true);
                JSONArray rows = (JSONArray) serialize.invoke(bridge, java.util.Arrays.asList(album, images, clip, portrait), false);
                check(rows.length() == 2 && album.images && images.images, "filter playable albums");
                JSONObject row = rows.optJSONObject(0);
                JSONArray tags = row.optJSONArray("hashtags");
                check(tags.length() == 12 && "VR180".equals(tags.optString(0)) && "tag10".equals(tags.optString(11)), "bounded ordered tags");
                check(row.optBoolean("isSpatialVideo") && row.optInt("width", -1) == 0 && row.optInt("height", -1) == 0,
                        "format DTO unknown geometry");
                check(row.has("createTime") && row.optLong("createTime", -1L) == 1734567890L
                        && rows.optJSONObject(1).has("createTime") && rows.optJSONObject(1).optLong("createTime", -1L) == 0L,
                        "serializeAwemeList includes createTime Unix seconds");
                // This portrait fixture has an explicit 2160x3840 play_addr_h264, preferred over play_addr.
                check(rows.optJSONObject(1).optInt("width") == 2160 && rows.optJSONObject(1).optInt("height") == 3840,
                        "format DTO real H264 geometry");
                var sms = DouyinApi.class.getDeclaredMethod("smsRiskBlocked", int.class, int.class, String.class, JSONObject.class);
                sms.setAccessible(true);
                for (int code : new int[]{1019,1023,1024,1104,1105,4031}) {
                    check((boolean)sms.invoke(null, 200, code, "private", null), "SMS risk code");
                    check(("HTTP 200, code=" + code + ", riskBlocked=true").equals(android.util.Log.login), "SMS log fields");
                }
                check(!(boolean)sms.invoke(null, 200, 7, "请求频繁", null) && !(boolean)sms.invoke(null, 429, -1, "", null)
                        && !(boolean)sms.invoke(null, 200, 7, "验证码错误", null), "SMS throttle and ordinary error");
                System.out.println("[PASS] Aweme tags, spatial meta, album filtering, bridge geometry and SMS risk logs");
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

                // 10b. DouyinUnityBridge.transcodeImageToJpeg contract (inSampleSize + downscale, opaque->JPEG 85, alpha->PNG 100, invalid->null)
                check(DouyinUnityBridge.transcodeImageToJpeg(null, 384) == null
                        && DouyinUnityBridge.transcodeImageToJpeg(new byte[0], 384) == null
                        && DouyinUnityBridge.transcodeImageToJpeg("not-an-image".getBytes(StandardCharsets.US_ASCII), 384) == null,
                        "transcodeImageToJpeg returns null cleanly on null/empty/invalid input");
                android.graphics.BitmapFactory.lastInSampleSize = 0;
                byte[] transcodedOpaque = DouyinUnityBridge.transcodeImageToJpeg(
                        "STUB_IMG:OPAQUE:1024:512".getBytes(StandardCharsets.US_ASCII), 512);
                int sampleFor1024 = android.graphics.BitmapFactory.lastInSampleSize;
                byte[] transcodedAlpha = DouyinUnityBridge.transcodeImageToJpeg(
                        "STUB_IMG:ALPHA:256:128".getBytes(StandardCharsets.US_ASCII), 512);
                byte[] transcodedDefaultMax = DouyinUnityBridge.transcodeImageToJpeg(
                        "STUB_IMG:OPAQUE:1080:1920".getBytes(StandardCharsets.US_ASCII), 0);
                int sampleFor1080p = android.graphics.BitmapFactory.lastInSampleSize;
                check(transcodedOpaque != null
                        && sampleFor1024 == 2
                        && "JPEG:512x256:q85".equals(new String(transcodedOpaque, StandardCharsets.US_ASCII))
                        && transcodedAlpha != null
                        && "PNG:256x128:q100".equals(new String(transcodedAlpha, StandardCharsets.US_ASCII))
                        && transcodedDefaultMax != null
                        && sampleFor1080p == 4
                        && "JPEG:216x384:q85".equals(new String(transcodedDefaultMax, StandardCharsets.US_ASCII)),
                        "transcodeImageToJpeg uses inSampleSize, downscales <=maxDim (default 384), and picks JPEG(85) vs PNG(100)");

                // 10c. DouyinUnityBridge.transcodeImageToJpegAsync runs on PhotonVR-ImageDecode daemon thread, downscales >384px, handles invalid bytes safely
                final String callerThreadName = Thread.currentThread().getName();
                final java.util.concurrent.CountDownLatch asyncDownscaleLatch = new java.util.concurrent.CountDownLatch(1);
                final java.util.concurrent.atomic.AtomicReference<byte[]> asyncOut = new java.util.concurrent.atomic.AtomicReference<>();
                final java.util.concurrent.atomic.AtomicReference<String> asyncThreadName = new java.util.concurrent.atomic.AtomicReference<>();
                final java.util.concurrent.atomic.AtomicBoolean asyncDaemon = new java.util.concurrent.atomic.AtomicBoolean(false);
                DouyinUnityBridge.transcodeImageToJpegAsync(
                        "STUB_IMG:OPAQUE:1080:1920".getBytes(StandardCharsets.US_ASCII),
                        384,
                        data -> {
                            asyncOut.set(data);
                            asyncThreadName.set(Thread.currentThread().getName());
                            asyncDaemon.set(Thread.currentThread().isDaemon());
                            asyncDownscaleLatch.countDown();
                        });
                check(asyncDownscaleLatch.await(3, java.util.concurrent.TimeUnit.SECONDS)
                        && asyncOut.get() != null
                        && "JPEG:216x384:q85".equals(new String(asyncOut.get(), StandardCharsets.US_ASCII))
                        && asyncThreadName.get() != null
                        && asyncThreadName.get().startsWith("PhotonVR-ImageDecode")
                        && !asyncThreadName.get().equals(callerThreadName)
                        && asyncDaemon.get(),
                        "transcodeImageToJpegAsync runs on PhotonVR-ImageDecode daemon thread and downscales >384px to <=384px");

                final java.util.concurrent.CountDownLatch asyncInvalidLatch = new java.util.concurrent.CountDownLatch(3);
                final java.util.concurrent.atomic.AtomicInteger asyncNullCount = new java.util.concurrent.atomic.AtomicInteger(0);
                DouyinUnityBridge.BytesCallback nullRecorder = data -> {
                    if (data == null && Thread.currentThread().getName().startsWith("PhotonVR-ImageDecode")) {
                        asyncNullCount.incrementAndGet();
                    }
                    asyncInvalidLatch.countDown();
                };
                DouyinUnityBridge.transcodeImageToJpegAsync(null, 384, nullRecorder);
                DouyinUnityBridge.transcodeImageToJpegAsync(new byte[0], 384, nullRecorder);
                DouyinUnityBridge.transcodeImageToJpegAsync("not-an-image".getBytes(StandardCharsets.US_ASCII), 384, nullRecorder);
                DouyinUnityBridge.transcodeImageToJpegAsync("STUB_IMG:OPAQUE:800:600".getBytes(StandardCharsets.US_ASCII), 384, null);
                check(asyncInvalidLatch.await(3, java.util.concurrent.TimeUnit.SECONDS)
                        && asyncNullCount.get() == 3,
                        "transcodeImageToJpegAsync delivers null safely on null/empty/invalid bytes and ignores null callback");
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
            DouyinUnityBridge rebuilt = DouyinUnityBridge.init(new StubContext());
            try {
                check(rebuilt != bridge && DouyinUnityBridge.get() == rebuilt, "bridge recreated after shutdown");
            } finally {
                rebuilt.shutdown();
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


COMPANION_TEST_JAVA = r"""
package com.photonvr.douyin;

import java.lang.reflect.Field;
import java.lang.reflect.Method;
import java.net.InetAddress;
import java.net.Socket;
import java.net.URI;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.ThreadPoolExecutor;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicInteger;
import java.util.concurrent.atomic.AtomicLong;
import java.util.function.BooleanSupplier;
import org.json.JSONObject;
import com.photonvr.douyin.DouyinUnityBridge.JsonCallback;

public final class LoginCompanionTest implements LoginCompanionServer.Bridge {
    private static final String SUCCESS = "{\"ok\":true,\"loggedIn\":true,\"nickname\":\"测试用户\"}";
    private static final String WAIT = "{\"ok\":true,\"loggedIn\":false,\"identityHash\":\"private\"}";
    private static final String DENIED = "{\"ok\":false,\"error\":\"forbidden\"}";
    private final AtomicInteger calls = new AtomicInteger(), sms = new AtomicInteger(), mfa = new AtomicInteger();
    private final AtomicLong now = new AtomicLong();
    private final InetAddress loop = InetAddress.getByAddress(new byte[]{127,0,0,1});
    private final LoginCompanionServer server = new LoginCompanionServer(this, now::get, 600_000, loop);
    private final DouyinUnityBridge unity = DouyinUnityBridge.init(new LiveStreamProxyTest.StubContext());
    private final Method deliver = DouyinUnityBridge.class.getDeclaredMethod("deliverLogin", JsonCallback.class, JSONObject.class);
    private volatile boolean success;
    private volatile String qrToken, mobile, code;
    private volatile CompletableFuture<JsonCallback> delayed;
    private int port;
    private String host, prefix;

    LoginCompanionTest() throws Exception {
        // Exercise the actual bridge completion hook without contacting a login provider or binding a LAN port.
        Field field = DouyinUnityBridge.class.getDeclaredField("loginCompanion");
        field.setAccessible(true);
        field.set(unity, server);
        deliver.setAccessible(true);
    }

    public String getAccountSummaryJson() { calls.incrementAndGet(); return success ? SUCCESS : WAIT; }
    public void requestQrCodeAsync(JsonCallback cb) { calls.incrementAndGet(); cb.onResult(WAIT); }
    public void sendSmsLoginCodeAsync(String m, JsonCallback cb) {
        calls.incrementAndGet(); sms.incrementAndGet(); mobile = m; cb.onResult(WAIT);
    }
    public void sendPendingMfaCodeAsync(JsonCallback cb) {
        calls.incrementAndGet(); mfa.incrementAndGet(); cb.onResult(WAIT);
    }
    public void submitSmsLoginAsync(String m, String c, JsonCallback cb) { mobile = m; code = c; login(cb); }
    public void verifyPendingMfaCodeAsync(String c, JsonCallback cb) { code = c; login(cb); }
    public void pollQrStatusAsync(String t, String ticket, String way, JsonCallback cb) { qrToken = t; login(cb); }
    private void login(JsonCallback cb) {
        calls.incrementAndGet();
        if (delayed != null) { delayed.complete(cb); return; }
        try { deliver.invoke(unity, cb, new JSONObject(success ? SUCCESS : WAIT)); }
        catch (Exception e) { throw new AssertionError(e); }
        // This fixture completes inline, before the worker can write or flush the HTTP response.
        if (cb instanceof LoginCompanionServer.HttpReply) require(server.isRunning(), "bridge stopped before HTTP flush");
    }

    private static void require(boolean value, String what) {
        if (!value) throw new AssertionError(what);
    }
    private static void pass(String what) { System.out.println("PASS [companion] " + what); }
    private static void await(BooleanSupplier condition, String what) throws Exception {
        long start = System.nanoTime();
        while (!condition.getAsBoolean() && System.nanoTime() - start < 2_000_000_000L) Thread.sleep(5);
        require(condition.getAsBoolean(), what);
    }
    private void start(LoginCompanionServer target) {
        target.start();
        URI uri = URI.create(target.getCompanionUrl());
        require(target.isRunning() && "http".equals(uri.getScheme()) && "127.0.0.1".equals(uri.getHost())
                && uri.getPath().matches("/[a-z2-7]{20}/"), "invalid session URL");
        port = uri.getPort();
        host = "Host: " + uri.getAuthority() + "\r\n";
        prefix = uri.getPath();
    }
    private static String response(Socket socket, int status, boolean html) throws Exception {
        socket.setSoTimeout(3000);
        String raw = new String(socket.getInputStream().readAllBytes(), StandardCharsets.UTF_8);
        int split = raw.indexOf("\r\n\r\n");
        require(split > 0 && raw.startsWith("HTTP/1.1 " + status + " "), "expected HTTP " + status);
        String head = raw.substring(0, split + 2), body = raw.substring(split + 4);
        for (String header : new String[]{"Cache-Control: no-store", "Referrer-Policy: no-referrer",
                "X-Content-Type-Options: nosniff", "X-Frame-Options: DENY", "Connection: close",
                "Content-Type: " + (html ? "text/html" : "application/json") + "; charset=utf-8",
                "Content-Length: " + body.getBytes(StandardCharsets.UTF_8).length}) {
            require(head.contains("\r\n" + header + "\r\n"), "missing or invalid " + header);
        }
        if (status == 403) require(DENIED.equals(body), "403 must not disclose identity or HTML");
        return body;
    }
    private String request(String method, String path, String headers, String body, int status, boolean html) throws Exception {
        try (Socket socket = new Socket(loop, port)) {
            String length = body.isEmpty() ? "" : "Content-Length: " + body.getBytes(StandardCharsets.UTF_8).length + "\r\n";
            String wire = method + " " + path + " HTTP/1.1\r\n" + headers + length + "\r\n" + body;
            socket.getOutputStream().write(wire.getBytes(StandardCharsets.UTF_8));
            return response(socket, status, html);
        }
    }
    private String api(String method, String name, int status) throws Exception {
        return request(method, prefix + "api/" + name, host, "", status, false);
    }
    private void access() throws Exception {
        require(!server.isRunning() && server.getCompanionUrl().isEmpty(), "must start closed");
        start(server);
        String wrong = "/" + (prefix.charAt(1) == 'a' ? 'b' : 'a') + prefix.substring(2);
        for (String path : new String[]{"/", "/login", "/api/status", wrong, wrong + "api/status"})
            request("GET", path, host, "", 403, false);
        String[] changes = {"qr", "sms_send", "sms_login", "mfa_send", "mfa_verify"};
        for (String name : changes) {
            request("POST", "/api/" + name, host, "", 403, false);
            request("POST", wrong + "api/" + name, host, "", 403, false);
            api("GET", name, 405);
        }
        request("GET", "/api/qr_poll", host, "", 403, false);
        request("POST", "/api/sms_send", host + "Content-Length: 16384\r\n", "", 403, false);
        api("POST", "status", 405);
        api("POST", "qr_poll", 405);
        request("POST", prefix, host, "", 405, false);
        pass("missing/wrong token 403, all seven API methods and page methods enforced");
        for (String headers : new String[]{"", host + host, "Host: evil.com:" + port + "\r\n", "Host: 127.0.0.1\r\n",
                "Host: 127.0.0.1:1\r\n", "Host: 127.0.0.1@localhost:" + port + "\r\n",
                "Host: 192.168.1.2:" + port + "\r\n", host + "Origin: http://evil.com\r\n",
                host + ("Origin: http://127.0.0.1:" + port + "\r\n").repeat(2),
                host + "Origin: null\r\n", host + "Origin: http://localhost:" + port + "\r\n"})
            request("POST", prefix + "api/sms_send", headers, "", 403, false);
        pass("Host required, unique, local and port-bound, cross-origin POST rejected");
        String send = prefix + "api/sms_send";
        for (String size : new String[]{"-1", "+2", "1x", "0\r\nContent-Length: 0"})
            request("POST", send, host + "Content-Length: " + size + "\r\n", "", 400, false);
        for (String size : new String[]{"16384", "99999999999999999999"})
            request("POST", send, host + "Content-Length: " + size + "\r\n", "", 413, false);
        request("POST", send, host + "Transfer-Encoding: chunked\r\n", "", 400, false);
        request("POST", send, host + "X: 1\r\n".repeat(64), "", 431, false);
        request("POST", send, host + "X: " + "a".repeat(4094) + "\r\n", "", 431, false);
        require(calls.get() == 0, "rejected request reached bridge");
        pass("header count/line, framing and byte limits, zero bridge calls on rejection");
        for (String path : new String[]{prefix, prefix.substring(0, prefix.length()-1), prefix + "login"}) {
            String html = request("GET", path, host, "", 200, true);
            require(html.startsWith("<!doctype html>") && !html.contains("fetch('/api/") && !html.contains("__SESSION__"), "HTML");
            for (String name : changes) require(html.contains("fetch('" + prefix + "api/" + name + "',{method:'POST'"), "POST " + name);
            require(html.contains(prefix + "api/qr_poll?token="), "QR poll URL");
            require(html.contains("class='tab active' id='tQr'") && html.contains("id='paneSms' class='hide'")
                    && html.contains("loadQr();</script>"), "companion starts in QR mode");
        }
        require(WAIT.equals(api("GET", "status", 200)), "status JSON");
        request("POST", prefix + "api/qr", "Host: localhost:" + port + "\r\nOrigin: http://localhost:" + port + "\r\n", "", 200, false);
        api("GET", "qr_poll?token=q%2Br", 200);
        require("q+r".equals(qrToken), "QR token forwarding");
        pass("three page aliases, scoped JS, same-origin QR POST, status JSON and security headers");
        String old = prefix;
        start(server);
        require(!old.equals(prefix), "token reused");
        request("GET", old + "api/status", host, "", 403, false);
        pass("100-bit Base32 session rotation revokes prior token");
    }

    private void limits() throws Exception {
        request("POST", prefix + "api/sms_send", host, "mobile=测试", 200, false);
        require("测试".equals(mobile), "UTF-8 byte framing");
        JSONObject retry = new JSONObject(api("POST", "sms_send", 429));
        require(!retry.optBoolean("ok", true) && retry.optInt("retryAfterSec") == 60 && sms.get() == 1
                && "发送过于频繁，请 60 秒后再试".equals(retry.optString("error")), "SMS throttle");
        api("POST", "mfa_send", 200);
        api("POST", "mfa_send", 429);
        server.stop();
        start(server);
        now.set(TimeUnit.SECONDS.toNanos(60) - 1);
        for (String name : new String[]{"sms_send", "mfa_send"})
            require(new JSONObject(api("POST", name, 429)).optInt("retryAfterSec") == 1, "round up");
        require(sms.get() == 1 && mfa.get() == 1, "blocked send reached bridge");
        now.incrementAndGet();
        api("POST", "sms_send", 200);
        api("POST", "mfa_send", 200);
        require(sms.get() == 2 && mfa.get() == 2, "60s boundary");
        pass("SMS/MFA 429, retryAfterSec 60/1, restart persistence and exact 60s recovery");
        now.addAndGet(TimeUnit.SECONDS.toNanos(61));
        CountDownLatch gate = new CountDownLatch(1);
        List<CompletableFuture<Void>> sends = new ArrayList<>();
        for (int i = 0; i < 4; i++) sends.add(CompletableFuture.runAsync(() -> {
            try {
                gate.await();
                try (Socket socket = new Socket(loop, port)) {
                    socket.setSoTimeout(3000);
                    socket.getOutputStream().write(("POST " + prefix + "api/sms_send HTTP/1.1\r\n" + host + "\r\n").getBytes(StandardCharsets.US_ASCII));
                    String reply = new String(socket.getInputStream().readAllBytes(), StandardCharsets.UTF_8);
                    require(reply.startsWith("HTTP/1.1 200 ") || reply.startsWith("HTTP/1.1 429 "), "concurrent send");
                }
            } catch (Exception e) { throw new AssertionError(e); }
        }));
        gate.countDown();
        CompletableFuture.allOf(sends.toArray(new CompletableFuture<?>[0])).get(5, TimeUnit.SECONDS);
        require(sms.get() == 3, "duplicate concurrent send");
        pass("four concurrent SMS requests reserve exactly one bridge send");
    }

    private void saturation() throws Exception {
        Field field = LoginCompanionServer.class.getDeclaredField("workers");
        field.setAccessible(true);
        ThreadPoolExecutor pool = (ThreadPoolExecutor) field.get(server);
        require(pool.getMaximumPoolSize() <= 4, "worker cap");
        List<Socket> held = new ArrayList<>();
        try {
            for (int i = 0; i < 12; i++) held.add(new Socket(loop, port));
            await(() -> pool.getActiveCount() == 4 && pool.getQueue().size() == 8, "saturation");
            try (Socket extra = new Socket(loop, port)) { response(extra, 503, false); }
            require(pool.getLargestPoolSize() == 4, "worker overflow");
        } finally {
            server.stop();
            for (Socket socket : held) socket.close();
        }
        await(() -> pool.getActiveCount() == 0 && pool.getQueue().isEmpty(), "connections not cleared");
        pass("4 workers + 8 queued sockets, 13th gets 503 and stop clears pending clients");
    }

    private void idle() throws Exception {
        LoginCompanionServer shortLived = new LoginCompanionServer(this, now::get, 250, loop);
        try {
            start(shortLived);
            now.addAndGet(200_000_000L);
            request("GET", "/", host, "", 403, false);
            now.addAndGet(50_000_000L);
            await(() -> !shortLived.isRunning(), "403 extended lifetime");
            require(shortLived.getCompanionUrl().isEmpty(), "expired URL");
            start(shortLived);
            now.addAndGet(200_000_000L);
            api("GET", "status", 200);
            now.addAndGet(200_000_000L);
            api("GET", "status", 200);
            now.addAndGet(250_000_000L);
            await(() -> !shortLived.isRunning(), "idle shutdown");
            pass("250ms idle expiry ignores 403 and resets on authenticated activity");
        } finally { shortLived.stop(); }
    }

    private void completion() throws Exception {
        success = true;
        for (String name : new String[]{"sms_login", "qr_poll", "mfa_verify", "status"}) {
            start(server);
            boolean post = name.equals("sms_login") || name.equals("mfa_verify");
            String json = request(post ? "POST" : "GET", prefix + "api/" + name, host,
                    post ? "mobile=test&code=123456" : "", 200, false);
            require(new JSONObject(json).optBoolean("loggedIn") && "测试用户".equals(new JSONObject(json).optString("nickname")), "missing success JSON");
            if (post) require("123456".equals(code), "code forwarding");
            await(() -> !server.isRunning(), "login did not revoke URL");
            require(server.getCompanionUrl().isEmpty(), "success URL");
            pass(name + " complete UTF-8 HTTP 200 then closed");
        }
        start(server);
        delayed = new CompletableFuture<>();
        CompletableFuture<String> prior = CompletableFuture.supplyAsync(() -> {
            try { return api("POST", "sms_login", 200); }
            catch (Exception e) { throw new AssertionError(e); }
        });
        JsonCallback old = delayed.get(3, TimeUnit.SECONDS);
        start(server);
        old.onResult(SUCCESS);
        require(SUCCESS.equals(prior.get(3, TimeUnit.SECONDS)) && server.isRunning(), "stale completion revoked new session");
        pass("late HTTP completion cannot close a new session");
        delayed = null;
        login(json -> require(!server.isRunning(), "headset callback before stop"));
        require(!server.isRunning(), "headset login");
        start(server);
        unity.shutdown();
        require(!server.isRunning(), "bridge shutdown");
        pass("headset login and bridge shutdown revoke companion");
    }

    public static void main(String[] args) throws Exception {
        LoginCompanionTest test = new LoginCompanionTest();
        try {
            test.access();
            test.limits();
            test.saturation();
            test.idle();
            test.completion();
        } finally { test.server.stop(); }
    }
}
"""


def test_companion_js() -> None:
    """Run the actual inline code in Node with controlled DOM, timers and deferred HTTP replies."""
    import json
    source = (SRC_DIR / 'com/photonvr/douyin/LoginCompanionServer.java').read_text(encoding='utf-8')
    inline = source.split('+ "<script>"', 1)[1].split('+ "</script>', 1)[0]
    script = ''.join(json.loads(line.strip()[1:].strip()) for line in inline.splitlines() if line.strip())
    harness = r"""
const vm = require('node:vm');
const failed = [];
function check(value, label) { if (!value) failed.push(label); }
const flush = () => new Promise(resolve => setImmediate(resolve));
async function page() {
    const nodes = {}, calls = [];
    let timer;
    const el = id => nodes[id] ??= { value: '123456', removeAttribute() {} };
    const ctx = vm.createContext({
        document: { getElementById: el },
        clearInterval: () => { timer = null; }, setInterval: fn => (timer = fn),
        fetch: url => new Promise(resolve => calls.push({url, reply: r => resolve({json: () => r})}))
    });
    vm.runInContext(source, ctx);
    calls.shift().reply({ok:true,token:'test',qrcodeBase64:'AA=='});
    await flush();
    check(!!timer, 'initial poll missing');
    return {ctx, calls, el, timer: () => timer};
}
(async () => {
    for (const method of ['sendSms','doSmsLogin','sendMfa','verifyMfa']) {
        const {ctx,calls,el,timer} = await page();
        if (method.includes('Sms')) ctx.showTab(0);
        else {
            const poll = timer()();
            calls.shift().reply({ok:true,mfaRequired:true}); await poll;
            check(!timer(), 'MFA poll still running'); el('mfaCode').value = '123456';
        }
        const first = ctx[method](), second = ctx[method]();
        check(calls.length === 1, method + ' duplicate');
        const success = method === 'verifyMfa' || method === 'doSmsLogin';
        calls.shift().reply({ok:true,loggedIn:success}); await first;
        const message = el('msg').innerText;
        if (calls.length) calls.shift().reply({ok:false,error:'late'});
        await second;
        if (success) {
            ctx.showQrResult({ok:false,error:'late'}); ctx.showTab(0); ctx.loadQr(); ctx[method]();
            check(message.includes('登录成功') && el('msg').innerText === message && !timer() && !calls.length,
                method + ' success overwritten');
        } else {
            ctx[method](); check(calls.length === 1, method + ' stayed busy');
        }
    }
    for (const click of ['tab', 'refresh']) {
        for (const success of [false, true]) {
            const {ctx,calls,el,timer} = await page();
            const pending = timer()(), poll = calls.shift();
            if (click === 'tab') ctx.showTab(0);
            else ctx.loadQr();
            const before = el('msg').innerText;
            poll.reply(success ? {ok:true,loggedIn:true} : {ok:false,error:'late poll'});
            await pending;
            if (!success) {
                check(el('msg').innerText === before, click + ' stale poll failure overwrote current UI');
                continue;
            }
            if (calls.length) calls.shift().reply({ok:true,token:'replacement'});
            await flush();
            ctx.showTab(0); ctx.loadQr();
            check(el('msg').innerText.includes('登录成功') && !timer() && calls.length === 0,
                click + ' discarded committed QR poll');
        }
    }
    for (const [method, click] of [['sendSms','same'],['doSmsLogin','same'],
            ['doSmsLogin','other'],['doSmsLogin','refresh'],['verifyMfa','other'],['verifyMfa','refresh']]) {
        const {ctx,calls,el} = await page();
        const tab = method === 'verifyMfa' ? 1 : 0;
        if (tab === 0) ctx.showTab(0);
        else ctx.showQrResult({ok:true,mfaRequired:true});
        const label = method + '/' + click;
        const first = ctx[method](), id = vm.runInContext('generation', ctx);
        if (click === 'refresh') ctx.loadQr();
        else ctx.showTab(click === 'same' ? tab : 1 - tab);
        check(vm.runInContext('busy && generation === ' + id, ctx), label + ' reset');
        ctx[method]();
        check(calls.length === 1, label + ' submitted twice');
        const terminal = method !== 'sendSms';
        calls.shift().reply({ok:true,loggedIn:terminal}); await first;
        check(el('msg').innerText.includes(terminal ? '登录成功' : '验证码已发送'), label + ' dropped reply');
    }
    {
        const {ctx,calls,el,timer} = await page();
        const poll = timer()();
        calls.shift().reply({ok:true,mfaRequired:true}); await poll;
        el('mfaCode').value = '123456';
        const submit = ctx.verifyMfa();
        calls.shift().reply({ok:false,mfaVerified:true,outcome:'network_error',error:'验证已通过，正在继续确认登录…'});
        await submit;
        check(!!timer() && el('mfaBox').className === 'hide' && !el('mfaCode').value, 'MFA retry missing');
        for (const result of [{ok:false,outcome:'network_error'}, {ok:true,loggedIn:true}]) {
            const retry = timer()(), request = calls.shift();
            check(request.url.endsWith('/qr_poll?token=test'), 'MFA retry lost token');
            request.reply(result); await retry;
        }
        check(!timer() && el('msg').innerText.includes('登录成功'), 'verified MFA did not recover');
        console.log('[PASS] Companion DOM: verified MFA retries failed polls with the original token');
    }
    {
        const {ctx,calls,el,timer} = await page();
        ctx.showQrResult({ok:true,mfaRequired:true});
        const verify = ctx.verifyMfa();
        calls.shift().reply({ok:false,error:'timeout'}); await verify;
        check(!timer() && el('mfaBox').className !== 'hide', 'unverified timeout resumed polling');
    }
    // Bridge response to status=error with data.error_code=2046 (LoginProtocolContractTest).
    for (const [method, endpoint] of [['sendSms','sms_send'], ['doSmsLogin','sms_login']]) {
        const {ctx,calls,el,timer} = await page();
        ctx.showTab(0);
        const pending = ctx[method](), sms = calls.shift();
        check(sms.url.endsWith('/' + endpoint), endpoint + ' route');
        sms.reply({ok:false, errorCode:2046, riskBlocked:true, outcome:'risk_blocked',
            message:'点击「其他方式」扫码登录', ...(method === 'doSmsLogin' && {loggedIn:false})});
        await pending;
        const qr = calls.shift();
        check(el('paneSms').className === 'hide' && el('paneQr').className === '' && qr?.url.endsWith('/qr'),
            endpoint + ' did not switch to QR');
        if (qr) qr.reply({ok:true,token:'fallback',qrcodeBase64:'AA=='});
        await flush();
        check(!!timer() && el('msg').innerText.includes('二维码'), endpoint + ' fallback poll missing');
    }
    const {ctx,calls,el} = await page();
    ctx.showTab(0);
    const old = ctx.sendSms(); ctx.showTab(1); ctx.showTab(0);
    const staleQr = calls.pop();
    check(staleQr?.url.endsWith('/qr'), 'real switch did not request QR');
    const current = ctx.doSmsLogin();
    staleQr.reply({ok:true,token:'old'}); await flush();
    check(calls.length === 2, 'reset did not release busy');
    calls.shift().reply({ok:false,error:'late'}); await old;
    check(!el('msg').innerText.includes('late'), 'stale SMS overwrote login');
    ctx.doSmsLogin(); check(calls.length === 1, 'stale finally released new submission');
    calls.shift().reply({riskBlocked:true,message:'点击「其他方式」扫码登录'}); await current;
    const qr = calls.find(c => c.url.endsWith('/qr'));
    check(!!qr, 'no risk fallback');
    if (qr) qr.reply({ok:true,token:'new',qrcodeBase64:'AA=='});
    await flush();
    check(!el('msg').innerText.includes('其他方式') && el('msg').innerText.includes('二维码'), 'headset hint on web');
    if (failed.length) throw new Error(failed.join(' | '));
    console.log('[PASS] Companion DOM: 4 duplicate submissions, terminal success, late QR success, stale callbacks, sms_send/sms_login risk fallback');
})().catch(e => { console.error(e.message); process.exitCode = 1; });
"""
    subprocess.run(['node', '-'], input='const source = ' + json.dumps(script) + ';\n' + harness,
                   encoding='utf-8', check=True, timeout=10)


def main() -> int:
    if '--companion-js-test' in sys.argv:
        test_companion_js()
        return 0
    java_files = sorted(SRC_DIR.rglob("*.java"))
    if not java_files:
        print("[FAIL] No Java files found in", SRC_DIR)
        return 1

    plugins = ROOT / 'UnityProject/Assets/Plugins/Android'
    media = ROOT / 'AndroidPlugin/media-bridge/src/main/java'
    for name in ('LocalContentHttpProxy.java', 'LocalFilePickerBridge.java'):
        source = media / 'com/photonvr/media' / name
        if not source.is_file() or not (plugins / name).is_file() or source.read_bytes() != (plugins / name).read_bytes():
            print('[FAIL] Missing or mismatched Android plugin:', name)
            return 1
        print('[PASS] Byte-identical Android plugin:', name)
    java_files.extend(sorted(media.rglob('*.java')))
    java_files.append(plugins / 'AppUpdateBridge.java')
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
            test_companion_js()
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
            companion_fixture = live_fixture.with_name('LoginCompanionTest.java')
            companion_fixture.write_text(COMPANION_TEST_JAVA.strip() + '\n', encoding='utf-8')
            subprocess.run(['javac', '--release', '11', '-encoding', 'UTF-8', '-cp', cp,
                            '-d', str(bridge_out), str(live_fixture), str(companion_fixture)], check=True)
            subprocess.run(['java', '-Dsun.net.http.allowRestrictedHeaders=true', '-cp', cp,
                            'com.photonvr.douyin.LiveStreamProxyTest'],
                           check=True, timeout=25)
            subprocess.run(['java', '-cp', cp, 'com.photonvr.douyin.LoginCompanionTest'],
                           check=True, timeout=25)
            for test in ('com.photonvr.douyin.LoginProtocolContractTest',
                         'com.photonvr.media.LocalContentHttpProxyTest', 'com.photonvr.media.AppUpdateBridgeTest',
                         'ink.pengfei.douyin.net.SearchSchemaTest'):
                source = ROOT / 'docs/qa' / (test.split('.')[-1] + '.java')
                subprocess.run(['javac', '--release', '11', '-encoding', 'UTF-8', '-cp', cp,
                                '-d', str(bridge_out), str(source)], check=True)
                # Login replay exercises the actual 15-second companion HTTP deadline.
                timeout = 45 if test.endswith('.LoginProtocolContractTest') else 25
                subprocess.run(['java', '-cp', cp, test, str(tmp_path)], check=True, timeout=timeout)
        return 0


if __name__ == "__main__":
    raise SystemExit(main())
