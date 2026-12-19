package ink.pengfei.douyin.util;

import android.content.Context;
import android.os.Build;

import java.io.File;
import java.io.FileWriter;
import java.io.PrintWriter;
import java.text.SimpleDateFormat;
import java.util.Date;
import java.util.Locale;

/**
 * 轻量诊断日志：写入应用外部文件目录，供用户通过 ADB 导出。
 * 只记录播放器状态、host、错误码等排障信息，不记录 URL 参数、Cookie 或令牌。
 */
public final class Diag {
    private static final Object LOCK = new Object();
    private static final long MAX_BYTES = 1024L * 1024L;
    private static final SimpleDateFormat TIME =
            new SimpleDateFormat("MM-dd HH:mm:ss.SSS", Locale.US);

    private static File file;

    private Diag() {}

    public static void init(Context c) {
        synchronized (LOCK) {
            if (file != null) return;
            try {
                File dir = c.getExternalFilesDir("logs");
                if (dir == null) dir = new File(c.getFilesDir(), "logs");
                if (!dir.exists()) dir.mkdirs();
                file = new File(dir, "dytv.log");
                rotateIfNeeded();
            } catch (Throwable ignored) {
            }
        }
        String version = "";
        try {
            version = c.getPackageManager().getPackageInfo(c.getPackageName(), 0).versionName;
        } catch (Throwable ignored) {
        }
        i("app", "start version=" + version + " sdk=" + Build.VERSION.SDK_INT
                + " brand=" + Build.BRAND + " model=" + Build.MODEL);
        String abi = Build.SUPPORTED_ABIS != null && Build.SUPPORTED_ABIS.length > 0
                ? Build.SUPPORTED_ABIS[0] : "?";
        i("app", "abi=" + abi + " heap=" + (Runtime.getRuntime().maxMemory() / 1024L / 1024L) + "MB"
                + " preload=" + safePreload(c));
    }

    private static String safePreload(Context c) {
        try {
            return String.valueOf(c.getSharedPreferences("data", Context.MODE_PRIVATE)
                    .getBoolean("preload", true));
        } catch (Throwable t) {
            return "?";
        }
    }

    public static String path() {
        synchronized (LOCK) {
            return file == null ? "" : file.getAbsolutePath();
        }
    }

    public static String host(String url) {
        if (url == null || url.isEmpty()) return "?";
        try {
            String h = android.net.Uri.parse(url).getHost();
            return h == null || h.isEmpty() ? "?" : h;
        } catch (Throwable t) {
            return "?";
        }
    }

    public static void i(String tag, String msg) {
        write("I", tag, msg, null);
    }

    public static void w(String tag, String msg) {
        write("W", tag, msg, null);
    }

    public static void e(String tag, String msg) {
        write("E", tag, msg, null);
    }

    public static void e(String tag, String msg, Throwable error) {
        write("E", tag, msg, error);
    }

    private static void write(String level, String tag, String msg, Throwable error) {
        synchronized (LOCK) {
            if (file != null) {
                String line = TIME.format(new Date()) + " " + level + "/" + tag + ": " + msg;
                try {
                    rotateIfNeeded();
                    try (FileWriter fw = new FileWriter(file, true);
                         PrintWriter pw = new PrintWriter(fw)) {
                        pw.println(line);
                        if (error != null) error.printStackTrace(pw);
                    }
                } catch (Throwable ignored) {
                }
            }
        }
        String logTag = tag.startsWith("dytv-") ? tag : "dytv-" + tag;
        try {
            if (error == null) {
                if ("W".equals(level)) android.util.Log.w(logTag, msg);
                else if ("E".equals(level)) android.util.Log.e(logTag, msg);
                else android.util.Log.i(logTag, msg);
            } else {
                android.util.Log.e(logTag, msg, error);
            }
        } catch (Throwable ignored) {
        }
    }

    private static void rotateIfNeeded() {
        if (file == null || file.length() <= MAX_BYTES) return;
        try {
            File old = new File(file.getParentFile(), "dytv.log.1");
            if (old.exists()) old.delete();
            file.renameTo(old);
        } catch (Throwable ignored) {
        }
    }
}
