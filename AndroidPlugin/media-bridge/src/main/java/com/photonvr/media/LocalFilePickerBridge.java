package com.photonvr.media;

import android.app.Activity;
import android.app.Fragment;
import android.os.ParcelFileDescriptor;
import java.nio.charset.StandardCharsets;
import java.util.Locale;
import java.util.concurrent.atomic.AtomicBoolean;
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
        default void onProgress(long completed, long total) {}
    }

    private LocalFilePickerBridge() {}

    private static volatile Job active;
    private static final class Job {
        final ImportCallback callback;
        final AtomicBoolean cancelled = new AtomicBoolean();
        Job(ImportCallback cb) { callback = cb; }
        synchronized void finish(boolean ok, String path, String message) {
            if (active != this) return;
            active = null;
            callback.onImported(ok, path, message);
        }
    }

    public static void cancel() {
        Job job = active;
        if (job != null) job.cancelled.set(true);
    }

    public static synchronized void pick(Activity activity, ImportCallback cb) {
        if (active != null) { cb.onImported(false, "", "已有导入任务"); return; }
        Job job = new Job(cb);
        active = job;
        activity.runOnUiThread(() -> {
            try {
                Picker picker = new Picker();
                picker.job = job;
                activity.getFragmentManager().beginTransaction().add(picker, "PhotonVideoPicker").commitNow();
                picker.startActivityForResult(buildPickerIntent(), REQUEST_CODE_PICK_VIDEO);
            } catch (Exception e) { job.finish(false, "", "系统没有可用的文件选择器"); }
        });
    }

    // A headless platform Fragment receives the result without replacing either vendor's Activity.
    public static final class Picker extends Fragment {
        private Job job;
        @Override public void onCreate(android.os.Bundle state) { super.onCreate(state); setRetainInstance(true); }
        @Override public void onActivityResult(int request, int result, Intent data) {
            if (request != REQUEST_CODE_PICK_VIDEO) return;
            Activity host = getActivity();
            if (host != null) host.getFragmentManager().beginTransaction().remove(this).commitAllowingStateLoss();
            if (job == null || job != active) return;
            if (host == null || result != Activity.RESULT_OK || data == null || data.getData() == null || job.cancelled.get()) {
                job.finish(false, "", "已取消导入"); return;
            }
            startImport(host.getApplicationContext(), data.getData(), job);
        }
    }

    public static ParcelFileDescriptor openMetadata(Context context, String uri) {
        try { return context.getContentResolver().openFileDescriptor(Uri.parse(uri), "r"); }
        catch (Exception ignored) { return null; }
    }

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
        if (callback == null) return;
        synchronized (LocalFilePickerBridge.class) {
            if (active != null) { callback.onImported(false, "", "已有导入任务"); return; }
            active = new Job(callback);
            startImport(context.getApplicationContext(), uri, active);
        }
    }

    private static boolean canReference(Context ctx, Uri uri) {
        if (!"content".equals(uri.getScheme())) return false;
        try (ParcelFileDescriptor fd = ctx.getContentResolver().openFileDescriptor(uri, "r")) {
            if (fd == null || fd.getStatSize() <= 0) return false;
            android.system.Os.lseek(fd.getFileDescriptor(), 0, android.system.OsConstants.SEEK_SET);
            ctx.getContentResolver().takePersistableUriPermission(uri, Intent.FLAG_GRANT_READ_URI_PERMISSION);
            return true;
        } catch (Exception ignored) { return false; }
    }

    private static void startImport(Context ctx, Uri uri, Job job) {
        Thread t = new Thread(() -> {
            File temp = null;
            try {
                File base = ctx.getExternalFilesDir(null);
                File dir = new File(base != null ? base : ctx.getFilesDir(), "UserVideos");
                if (!dir.isDirectory() && !dir.mkdirs()) throw new IOException();
                String name = sanitizeFileName(queryDisplayName(ctx, uri));
                long size = queryFileSize(ctx, uri);
                boolean direct = canReference(ctx, uri);
                long free = getAvailableBytes(dir);
                if (!direct && free >= 0 && size > free - MIN_FREE_HEADROOM_BYTES) {
                    job.finish(false, "", "可用空间不足"); return;
                }
                temp = File.createTempFile("video-", ".part", dir);
                try (FileOutputStream out = new FileOutputStream(temp)) {
                    if (direct) out.write(uri.toString().getBytes(StandardCharsets.UTF_8));
                    else try (InputStream in = ctx.getContentResolver().openInputStream(uri)) {
                        if (in == null) throw new IOException();
                        byte[] buf = new byte[262144];
                        long done = 0, reportAt = 0;
                        int n;
                        while (!job.cancelled.get() && (n = in.read(buf)) > 0) {
                            out.write(buf, 0, n); done += n;
                            long now = android.os.SystemClock.elapsedRealtime();
                            if (now >= reportAt) {
                                if (getAvailableBytes(dir) < MIN_FREE_HEADROOM_BYTES) throw new IOException();
                                job.callback.onProgress(done, size); reportAt = now + 1000;
                            }
                        }
                        if (!job.cancelled.get() && (done == 0 || (size > 0 && done != size))) throw new IOException();
                    }
                }
                if (job.cancelled.get()) { job.finish(false, "", "已取消导入"); return; }
                int dot = name.lastIndexOf('.');
                for (int i = 0; i < 10000; ++i) {
                    String candidate = i == 0 ? name : name.substring(0, dot) + "_" + i + name.substring(dot);
                    File dst = new File(dir, candidate + (direct ? ".vrref" : ""));
                    if (new File(dir, candidate).exists() || new File(dir, candidate + ".vrref").exists()) continue;
                    try { java.nio.file.Files.move(temp.toPath(), dst.toPath()); }
                    catch (java.nio.file.FileAlreadyExistsException duplicate) { continue; }
                    temp = null;
                    job.finish(true, dst.getAbsolutePath(), direct ? "已关联本地视频" : "导入完成"); return;
                }
                throw new IOException();
            } catch (Exception e) { job.finish(false, "", "导入失败，请检查文件和可用空间"); }
            finally { if (temp != null) temp.delete(); }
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
        if (clean.length() > 72) clean = clean.substring(clean.length() - 72);
        String lower = clean.toLowerCase(Locale.ROOT);
        if (!lower.endsWith(".mp4") && !lower.endsWith(".mkv") && !lower.endsWith(".webm") && !lower.endsWith(".mov")) {
            clean = clean + ".mp4";
        }
        return clean;
    }
}
