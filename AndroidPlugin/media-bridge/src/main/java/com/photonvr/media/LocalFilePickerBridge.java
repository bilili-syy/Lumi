package com.photonvr.media;

import android.app.Activity;
import android.content.Context;
import android.content.Intent;
import android.database.Cursor;
import android.net.Uri;
import android.os.StatFs;
import android.provider.OpenableColumns;

import java.io.File;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;

/**
 * M2 Local File Import helper (Section 5.2):
 * - Launches system document picker (ACTION_OPEN_DOCUMENT) for video/* when supported by the headset OS.
 * - Imports selected content:// URI safely into app-specific UserVideos/ after checking available storage.
 * - Supports clearing imported cache cleanly without storing sensitive paths in logs.
 */
public final class LocalFilePickerBridge {
    public static final int REQUEST_CODE_PICK_VIDEO = 42091;
    private static final long MIN_FREE_HEADROOM_BYTES = 128L * 1024L * 1024L;

    public interface ImportCallback {
        void onImported(boolean ok, String localPath, String message);
    }

    private LocalFilePickerBridge() {}

    public static boolean isDocumentPickerAvailable(Activity activity) {
        if (activity == null) return false;
        Intent intent = buildPickerIntent();
        return intent.resolveActivity(activity.getPackageManager()) != null;
    }

    public static boolean launchVideoPicker(Activity activity) {
        if (!isDocumentPickerAvailable(activity)) return false;
        activity.startActivityForResult(buildPickerIntent(), REQUEST_CODE_PICK_VIDEO);
        return true;
    }

    private static Intent buildPickerIntent() {
        Intent intent = new Intent(Intent.ACTION_OPEN_DOCUMENT);
        intent.addCategory(Intent.CATEGORY_OPENABLE);
        intent.setType("video/*");
        intent.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION | Intent.FLAG_GRANT_PERSISTABLE_URI_PERMISSION);
        return intent;
    }

    /**
     * Copies a content:// video URI into app-specific persistent UserVideos/ directory
     * with storage capacity check so Unity VideoPlayer can play and seek cleanly offline.
     */
    public static void importContentUriAsync(final Context context, final Uri uri, final ImportCallback callback) {
        if (context == null || uri == null) {
            if (callback != null) callback.onImported(false, "", "未选择视频文件");
            return;
        }
        final Context appCtx = context.getApplicationContext();
        Thread t = new Thread(() -> {
            try {
                try {
                    appCtx.getContentResolver().takePersistableUriPermission(
                            uri, Intent.FLAG_GRANT_READ_URI_PERMISSION);
                } catch (SecurityException ignored) {
                    // Provider may not support persistable permissions; controlled import proceeds safely
                }

                String displayName = queryDisplayName(appCtx, uri);
                long fileSize = queryFileSize(appCtx, uri);

                File baseDir = appCtx.getExternalFilesDir(null);
                if (baseDir == null) baseDir = appCtx.getFilesDir();
                File userDir = new File(baseDir, "UserVideos");
                if (!userDir.exists()) userDir.mkdirs();

                long availBytes = getAvailableBytes(userDir);
                if (fileSize > 0 && availBytes > 0 && (fileSize + MIN_FREE_HEADROOM_BYTES) > availBytes) {
                    if (callback != null) callback.onImported(false, "", "头显可用存储空间不足，无法导入该视频");
                    return;
                }

                String safeName = sanitizeFileName(displayName);
                File dst = new File(userDir, safeName);
                try (InputStream in = appCtx.getContentResolver().openInputStream(uri);
                     FileOutputStream out = new FileOutputStream(dst)) {
                    if (in == null) {
                        throw new IOException("无法读取所选视频流");
                    }
                    byte[] buf = new byte[65536];
                    int n;
                    while ((n = in.read(buf)) != -1) {
                        out.write(buf, 0, n);
                    }
                    out.flush();
                }

                if (callback != null) {
                    callback.onImported(true, dst.getAbsolutePath(), "导入成功: " + safeName);
                }
            } catch (Exception e) {
                if (callback != null) {
                    callback.onImported(false, "", "导入失败: " + e.getClass().getSimpleName());
                }
            }
        }, "PhotonVR-VideoImport");
        t.setDaemon(true);
        t.start();
    }

    public static int clearImportedVideos(Context context) {
        if (context == null) return 0;
        File baseDir = context.getExternalFilesDir(null);
        if (baseDir == null) baseDir = context.getFilesDir();
        File userDir = new File(baseDir, "UserVideos");
        if (!userDir.exists() || !userDir.isDirectory()) return 0;
        int deleted = 0;
        File[] files = userDir.listFiles();
        if (files != null) {
            for (File f : files) {
                if (f.isFile() && f.delete()) deleted++;
            }
        }
        return deleted;
    }

    private static String queryDisplayName(Context ctx, Uri uri) {
        try (Cursor c = ctx.getContentResolver().query(uri, new String[]{OpenableColumns.DISPLAY_NAME}, null, null, null)) {
            if (c != null && c.moveToFirst()) {
                String n = c.getString(0);
                if (n != null && !n.trim().isEmpty()) return n.trim();
            }
        } catch (Exception ignored) {}
        return "video_" + System.currentTimeMillis() + ".mp4";
    }

    private static long queryFileSize(Context ctx, Uri uri) {
        try (Cursor c = ctx.getContentResolver().query(uri, new String[]{OpenableColumns.SIZE}, null, null, null)) {
            if (c != null && c.moveToFirst() && !c.isNull(0)) {
                return c.getLong(0);
            }
        } catch (Exception ignored) {}
        return -1L;
    }

    private static long getAvailableBytes(File dir) {
        try {
            StatFs stat = new StatFs(dir.getAbsolutePath());
            return stat.getAvailableBytes();
        } catch (Exception ignored) {
            return -1L;
        }
    }

    private static String sanitizeFileName(String raw) {
        String clean = raw == null ? "" : raw.replaceAll("[^a-zA-Z0-9._\\-\\u4e00-\\u9fa5]", "_");
        if (clean.isEmpty()) clean = "imported_" + System.currentTimeMillis() + ".mp4";
        if (!clean.toLowerCase().endsWith(".mp4") && !clean.toLowerCase().endsWith(".mkv") && !clean.toLowerCase().endsWith(".webm")) {
            clean = clean + ".mp4";
        }
        return clean;
    }
}
