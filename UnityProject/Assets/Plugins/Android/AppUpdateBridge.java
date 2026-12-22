package com.photonvr.media;

import android.app.Activity;
import android.app.PendingIntent;
import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.content.IntentFilter;
import android.content.pm.PackageInfo;
import android.content.pm.PackageInstaller;
import android.content.pm.PackageManager;
import android.content.pm.Signature;
import android.net.Uri;
import android.os.Build;
import android.os.Handler;
import android.os.Looper;
import android.os.StatFs;
import android.os.SystemClock;
import android.provider.Settings;

import org.json.JSONObject;

import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.URI;
import java.security.MessageDigest;
import java.util.Iterator;
import java.util.Locale;
import java.util.UUID;
import java.util.concurrent.FutureTask;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

/** Shared by all Android flavors. Callbacks may arrive on worker or Android UI threads. */
public final class AppUpdateBridge {
    private AppUpdateBridge() {}
    private static final long HEADROOM = 128L * 1024 * 1024;
    private static final Pattern RANGE = Pattern.compile("bytes ([0-9]+)-([0-9]+)/([0-9]+)");

    public interface DownloadCallback {
        void onProgress(long downloadedBytes, long totalBytes, long bytesPerSec);
        void onComplete(boolean ok, String path, String errorKind, String message);
    }
    public interface InstallCallback {
        void onStatus(String state, int status, String message);
    }
    public interface InspectCallback { void onResult(String json); }

    public static long getVersionCode(Context context) {
        try { return context.getPackageManager().getPackageInfo(context.getPackageName(), 0).getLongVersionCode(); }
        catch (Exception e) { return -1; }
    }

    private static String hex(byte[] bytes) {
        StringBuilder result = new StringBuilder(bytes.length * 2);
        String alphabet = "0123456789abcdef";
        for (byte b : bytes) result.append(alphabet.charAt((b & 255) >>> 4)).append(alphabet.charAt(b & 15));
        return result.toString();
    }

    private static String signer(PackageInfo info) {
        try {
            Signature[] signers = info.signingInfo.getApkContentsSigners();
            if (signers == null || signers.length != 1) return "";
            return hex(MessageDigest.getInstance("SHA-256").digest(signers[0].toByteArray()));
        } catch (Exception e) { return ""; }
    }

    public static String getSigningCertSha256(Context context) {
        try {
            return signer(context.getPackageManager().getPackageInfo(context.getPackageName(),
                    PackageManager.GET_SIGNING_CERTIFICATES));
        } catch (Exception e) { return ""; }
    }

    private static final class Archive {
        String pkg = "", name = "", cert = "", kind = "", error = "";
        long version = -1;
        Archive fail(String k, String message) { kind = k; error = message; return this; }
        String json() {
            try {
                return new JSONObject().put("ok", kind.isEmpty()).put("packageName", pkg)
                        .put("versionCode", version).put("versionName", name).put("signingCertSha256", cert)
                        .put("errorKind", kind).put("error", error).toString();
            } catch (Exception e) { return "{\"ok\":false,\"errorKind\":\"corrupt\",\"error\":\"预检失败\"}"; }
        }
    }

    private static Archive inspectArchive(Context context, String path, String expected) {
        Archive result = new Archive();
        try {
            if (path == null || !new File(path).isFile()) return result.fail("missing", "找不到安装包");
            PackageInfo info = context.getPackageManager().getPackageArchiveInfo(path, PackageManager.GET_SIGNING_CERTIFICATES);
            if (info == null || info.packageName == null || info.packageName.isEmpty())
                return result.fail("corrupt", "安装包无法解析");
            result.pkg = info.packageName;
            result.version = info.getLongVersionCode();
            result.name = info.versionName == null ? "" : info.versionName;
            result.cert = signer(info);
            if (!result.pkg.equals(context.getPackageName())) return result.fail("package_mismatch", "安装包与当前应用包名不符");
            long installed = getVersionCode(context);
            if (installed < 0) return result.fail("corrupt", "无法读取当前应用版本");
            if (result.version <= installed) return result.fail("downgrade", "安装包版本必须高于当前版本");
            if (result.cert.isEmpty() || !result.cert.equals(getSigningCertSha256(context))
                    || (expected != null && !expected.isEmpty() && !result.cert.equalsIgnoreCase(expected)))
                return result.fail("signature_mismatch", "安装包签名与本机或清单不符");
            return result;
        } catch (Exception e) { return result.fail("corrupt", "安装包预检失败"); }
    }

    public static String inspectArchiveJson(Context context, String apkPath, String expectedCertSha256) {
        return inspectArchive(context, apkPath, expectedCertSha256).json();
    }
    public static String inspectArchiveJson(Context context, String apkPath) {
        return inspectArchiveJson(context, apkPath, "");
    }
    public static void inspectArchiveAsync(Context context, String path, InspectCallback callback) {
        new Thread(() -> callback.onResult(inspectArchiveJson(context, path)), "PhotonUpdate-Inspect").start();
    }

    public static boolean canRequestInstalls(Context context) {
        try { return context.getPackageManager().canRequestPackageInstalls(); }
        catch (Exception e) { return false; }
    }
    public static boolean openUnknownSourcesSettings(Activity activity) {
        FutureTask<Boolean> launch = null;
        try {
            Intent intent = new Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES,
                    Uri.parse("package:" + activity.getPackageName()));
            if (intent.resolveActivity(activity.getPackageManager()) == null) return false;
            launch = new FutureTask<>(() -> { activity.startActivity(intent); return true; });
            activity.runOnUiThread(launch);
            return launch.get(2, TimeUnit.SECONDS);
        } catch (Exception e) {
            if (launch != null) launch.cancel(false);
            return false;
        }
    }

    private static File directory(Context context) {
        try {
            File external = context.getExternalFilesDir("updates");
            if (external != null && (external.isDirectory() || external.mkdirs()) && external.canWrite()) return external;
        } catch (Exception ignored) {}
        return new File(context.getFilesDir(), "updates");
    }
    public static String prototypePath(Context context) {
        return new File(directory(context), "prototype-update.apk").getAbsolutePath();
    }
    private static void deleteUpdates(File dir) {
        File[] files = dir == null ? null : dir.listFiles();
        if (files == null) return;
        for (File file : files) {
            String name = file.getName();
            if (file.isFile() && (name.endsWith(".apk") || name.endsWith(".part"))) file.delete();
        }
    }
    public static synchronized void cleanup(Context context) {
        if (active != null || installing.get()) return;
        try { deleteUpdates(context.getExternalFilesDir("updates")); } catch (Exception ignored) {}
        deleteUpdates(new File(context.getFilesDir(), "updates"));
    }

    // Startup maintenance must preserve resumable downloads and the F10 prototype.
    public static void cleanup(Context context, long installedVersion) {
        new Thread(() -> {
            synchronized (AppUpdateBridge.class) {
                if (active != null || installing.get()) return;
                try { prune(context.getExternalFilesDir("updates"), installedVersion); } catch (Exception ignored) {}
                try { prune(new File(context.getFilesDir(), "updates"), installedVersion); } catch (Exception ignored) {}
            }
        }, "PhotonUpdate-Cleanup").start();
    }
    private static void prune(File dir, long installed) {
        File[] files = dir == null ? null : dir.listFiles();
        if (files == null) return;
        Pattern owned = Pattern.compile("PhotonVR-(quest|pico)-(personal|stable)-([0-9]{1,18})\\.apk(\\.part)?");
        long cutoff = System.currentTimeMillis() - TimeUnit.DAYS.toMillis(7);
        for (File file : files) {
            Matcher match = owned.matcher(file.getName());
            if (file.isFile() && match.matches() && (Long.parseLong(match.group(3)) < installed
                    || (match.group(4) != null && file.lastModified() < cutoff))) file.delete();
        }
    }

    private static final class DownloadFailure extends IOException {
        final String kind;
        DownloadFailure(String kind, String message) { super(message); this.kind = kind; }
    }
    private static volatile Download active;
    private static final AtomicBoolean installing = new AtomicBoolean();

    public static void download(Context context, String url, String dstFileName, long expectedSize,
            String expectedSha256, String headersJson, DownloadCallback cb) {
        start(context, url, dstFileName, expectedSize, expectedSha256, headersJson, cb, false);
    }
    // JVM fixtures only. The public JNI entry never opts in to cleartext.
    static void downloadLoopback(Context context, String url, String name, long size,
            String hash, String headers, DownloadCallback cb) {
        start(context, url, name, size, hash, headers, cb, true);
    }
    private static void start(Context context, String url, String name, long size,
            String hash, String headers, DownloadCallback cb, boolean loopback) {
        if (cb == null) return;
        final Download task;
        synchronized (AppUpdateBridge.class) {
            task = active == null ? new Download() : null;
            if (task != null) active = task;
        }
        if (task == null) { cb.onComplete(false, "", "busy", "已有下载任务"); return; }
        new Thread(() -> {
            String path = "", kind = "", message = "";
            try {
                path = task.fetch(context, url, name, size, hash, headers, cb, loopback);
            } catch (DownloadFailure e) {
                kind = e.kind;
                message = e.getMessage();
            } catch (Exception e) {
                kind = "io";
                message = "网络或文件读写失败";
            } finally { active = null; }
            if (path.isEmpty() && task.canceled.get()) { kind = "canceled"; message = "下载已取消"; }
            cb.onComplete(!path.isEmpty(), path, kind, message);
        }, "PhotonUpdate-Download").start();
    }
    public static void cancelDownload() {
        Download job = active;
        if (job == null) return;
        synchronized (job) {
            if (!job.canceled.compareAndSet(false, true)) return;
        }
        HttpURLConnection conn = job.connection;
        if (conn != null) new Thread(conn::disconnect, "PhotonUpdate-Cancel").start();
    }

    private static final class Download {
        final AtomicBoolean canceled = new AtomicBoolean();
        volatile HttpURLConnection connection;
        void checkCanceled() throws DownloadFailure {
            if (canceled.get()) throw new DownloadFailure("canceled", "下载已取消");
        }
        void checkSpace(File dir, long remaining) throws DownloadFailure {
            long free = new StatFs(dir.getAbsolutePath()).getAvailableBytes();
            if (free - HEADROOM < Math.max(0L, remaining)) throw new DownloadFailure("space", "可用空间不足，需预留 128 MiB");
        }
        void addHeaders(HttpURLConnection conn, String json) throws Exception {
            if (json == null || json.isEmpty()) return;
            JSONObject headers = new JSONObject(json);
            for (Iterator<String> it = headers.keys(); it.hasNext();) {
                String key = it.next();
                Object value = headers.opt(key);
                if (!key.matches("[a-zA-Z0-9_-]+") || key.matches("(?i)range|host|content-length|transfer-encoding|accept-encoding")
                        || !(value instanceof String) || !value.toString().matches("[ -~]*"))
                    throw new DownloadFailure("headers", "下载请求头无效");
                conn.setRequestProperty(key, (String) value);
            }
        }
        private int port(URI uri) {
            return uri.getPort() >= 0 ? uri.getPort() : ("https".equalsIgnoreCase(uri.getScheme()) ? 443 : 80);
        }
        private boolean sameOrigin(URI a, URI b) {
            return a.getScheme().equalsIgnoreCase(b.getScheme()) && a.getHost().equalsIgnoreCase(b.getHost()) && port(a) == port(b);
        }
        private URI redirect(URI from, String location, boolean loopback) throws DownloadFailure {
            try {
                if (location == null || location.trim().isEmpty()) throw new IllegalArgumentException();
                URI to = from.resolve(new URI(location));
                String host = to.getHost().toLowerCase(Locale.ROOT);
                boolean local = loopback && "http".equals(from.getScheme()) && "127.0.0.1".equals(host) && "http".equals(to.getScheme());
                boolean github = port(to) == 443 && (host.equals("github.com") || host.endsWith(".githubusercontent.com"));
                if (to.getUserInfo() == null && to.getFragment() == null && (local || "https".equalsIgnoreCase(to.getScheme()))
                        && (sameOrigin(from, to) || github)) return to;
            } catch (Exception ignored) { }
            throw new DownloadFailure("redirect", "下载跳转地址无效或不受信任");
        }
        private HttpURLConnection connect(URI uri, String headers, long offset, boolean loopback) throws Exception {
            for (int hops = 0; ; hops++) {
                checkCanceled();
                HttpURLConnection conn = (HttpURLConnection) uri.toURL().openConnection();
                connection = conn;
                boolean keep = false;
                try {
                    conn.setConnectTimeout(15000);
                    conn.setReadTimeout(15000);
                    conn.setInstanceFollowRedirects(false);
                    conn.setUseCaches(false);
                    addHeaders(conn, headers);
                    conn.setRequestProperty("Accept-Encoding", "identity");
                    if (offset > 0) conn.setRequestProperty("Range", "bytes=" + offset + "-");
                    checkCanceled();
                    int code = conn.getResponseCode();
                    if (code != 301 && code != 302 && code != 303 && code != 307 && code != 308) {
                        keep = true;
                        return conn;
                    }
                    if (hops >= 5) throw new DownloadFailure("redirect", "下载跳转次数过多");
                    URI next = redirect(uri, conn.getHeaderField("Location"), loopback);
                    if (!sameOrigin(uri, next)) headers = null;
                    uri = next;
                } finally {
                    if (!keep) { connection = null; conn.disconnect(); }
                }
            }
        }
        String fetch(Context context, String url, String name, long size, String hash, String headers,
                     DownloadCallback cb, boolean loopback) throws Exception {
            URI uri;
            try { uri = new URI(url); } catch (Exception e) { throw new DownloadFailure("url", "下载地址无效"); }
            boolean local = loopback && "http".equals(uri.getScheme()) && "127.0.0.1".equals(uri.getHost());
            if ((!local && !"https".equalsIgnoreCase(uri.getScheme())) || uri.getHost() == null
                    || uri.getUserInfo() != null || uri.getFragment() != null)
                throw new DownloadFailure("url", "仅允许 HTTPS 下载");
            if (name == null || !name.matches("[A-Za-z0-9._-]+\\.apk")) throw new DownloadFailure("name", "文件名无效");
            if (size <= 0 || hash == null || !hash.matches("[0-9a-fA-F]{64}")) throw new DownloadFailure("metadata", "大小或摘要无效");
            File dir = directory(context);
            if (!dir.isDirectory() && !dir.mkdirs()) throw new DownloadFailure("storage", "无法创建下载目录");
            File part = new File(dir, name + ".part"), target = new File(dir, name);
            if (!part.getCanonicalFile().equals(new File(dir.getCanonicalFile(), part.getName())))
                throw new DownloadFailure("name", "下载路径无效");
            long offset = part.length();
            checkSpace(dir, size - offset);
            checkCanceled();
            if (offset != size) {
                HttpURLConnection conn = connect(uri, headers, offset, loopback);
                try {
                    int code = conn.getResponseCode();
                    checkCanceled();
                    if (code == 416) {
                        part.delete();
                        throw new DownloadFailure("range", "续传位置无效，请重试");
                    } else if (code == 206) {
                        String contentRange = conn.getHeaderField("Content-Range");
                        Matcher range = RANGE.matcher(contentRange == null ? "" : contentRange);
                        if (!range.matches() || Long.parseLong(range.group(1)) != offset
                                || Long.parseLong(range.group(2)) != size - 1 || Long.parseLong(range.group(3)) != size)
                            throw new DownloadFailure("range", "续传范围与预期不一致");
                    } else if (code == 200) {
                        offset = 0;
                    } else throw new DownloadFailure("http", "下载响应异常 HTTP " + code);
                    checkCanceled();
                    try (InputStream in = conn.getInputStream(); FileOutputStream out = new FileOutputStream(part, offset > 0)) {
                        checkSpace(dir, size - offset);
                        long done = offset, lastBytes = offset, last = SystemClock.elapsedRealtime();
                        byte[] buffer = new byte[65536];
                        int n;
                        while ((n = in.read(buffer)) != -1) {
                            checkCanceled();
                            if (n > size - done) throw new DownloadFailure("size", "下载超过预期大小");
                            out.write(buffer, 0, n);
                            done += n;
                            long now = SystemClock.elapsedRealtime();
                            if (now - last >= 250) {
                                cb.onProgress(done, size, (done - lastBytes) * 1000 / (now - last));
                                lastBytes = done;
                                last = now;
                            }
                            checkCanceled();
                        }
                    }
                } finally { connection = null; conn.disconnect(); }
            }
            checkCanceled();
            if (part.length() != size) throw new DownloadFailure("size", "下载文件大小不符");
            MessageDigest digest = MessageDigest.getInstance("SHA-256");
            try (InputStream in = new FileInputStream(part)) {
                byte[] buffer = new byte[65536];
                int n;
                while ((n = in.read(buffer)) != -1) { checkCanceled(); digest.update(buffer, 0, n); }
            }
            checkCanceled();
            if (!hex(digest.digest()).equalsIgnoreCase(hash)) {
                part.delete();
                throw new DownloadFailure("sha256", "安装包 SHA-256 校验失败");
            }
            synchronized (this) {
                checkCanceled();
                if (!part.renameTo(target)) throw new DownloadFailure("storage", "无法保存已校验的安装包");
            }
            return target.getAbsolutePath();
        }
    }

    public static void install(Activity activity, String apkPath, String expectedCertSha256, InstallCallback cb) {
        if (cb == null) return;
        if (!installing.compareAndSet(false, true)) { cb.onStatus("busy", 1, "已有安装任务"); return; }
        new Thread(() -> {
            Archive archive = inspectArchive(activity, apkPath, expectedCertSha256);
            if (!archive.kind.isEmpty() || !canRequestInstalls(activity)) {
                installing.set(false);
                if (!archive.kind.isEmpty()) cb.onStatus(archive.kind, PackageInstaller.STATUS_FAILURE_INVALID, archive.error);
                else cb.onStatus("permission", PackageInstaller.STATUS_FAILURE_BLOCKED, "未允许此应用安装未知来源应用");
                return;
            }
            new InstallResult(activity, cb).submit(new File(apkPath), archive.pkg);
        }, "PhotonUpdate-Install").start();
    }

    private static final class InstallResult extends BroadcastReceiver {
        final Activity activity;
        final InstallCallback cb;
        final AtomicBoolean finished = new AtomicBoolean();
        final Handler handler = new Handler(Looper.getMainLooper());
        final Runnable timeout = () -> finish("timeout", PackageInstaller.STATUS_FAILURE, "等待系统安装结果超时", true);
        PackageInstaller installer;
        PendingIntent pending;
        int id = -1;
        boolean registered;
        String action;
        InstallResult(Activity activity, InstallCallback cb) { this.activity = activity; this.cb = cb; }

        void submit(File file, String pkg) {
            try {
                installer = activity.getPackageManager().getPackageInstaller();
                PackageInstaller.SessionParams params = new PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL);
                params.setAppPackageName(pkg);
                if (Build.VERSION.SDK_INT >= 31) params.setRequireUserAction(PackageInstaller.SessionParams.USER_ACTION_REQUIRED);
                id = installer.createSession(params);
                try (PackageInstaller.Session session = installer.openSession(id)) {
                    try {
                        try (InputStream in = new FileInputStream(file); OutputStream out = session.openWrite("base.apk", 0, file.length())) {
                            byte[] buffer = new byte[65536];
                            int count;
                            while ((count = in.read(buffer)) != -1) out.write(buffer, 0, count);
                            session.fsync(out);
                        }
                        action = pkg + ".UPDATE." + id + "." + UUID.randomUUID();
                        Context app = activity.getApplicationContext();
                        IntentFilter filter = new IntentFilter(action);
                        if (Build.VERSION.SDK_INT >= 33) app.registerReceiver(this, filter, Context.RECEIVER_NOT_EXPORTED);
                        else app.registerReceiver(this, filter);
                        registered = true;
                        int flags = PendingIntent.FLAG_UPDATE_CURRENT;
                        if (Build.VERSION.SDK_INT >= 31) flags |= PendingIntent.FLAG_MUTABLE;
                        pending = PendingIntent.getBroadcast(app, id, new Intent(action).setPackage(pkg), flags);
                        if (!handler.postDelayed(timeout, 10 * 60 * 1000L)) throw new IOException("handler");
                        session.commit(pending.getIntentSender());
                    } catch (Exception e) {
                        try { session.abandon(); } catch (Exception ignored) {}
                        throw e;
                    }
                }
            } catch (Exception e) { finish("failed", PackageInstaller.STATUS_FAILURE, "无法提交安装会话，检查系统策略及空间", true); }
        }

        @SuppressWarnings("deprecation") // API 29–32 lack the typed Parcelable overload.
        @Override public void onReceive(Context context, Intent intent) {
            try {
                if (finished.get() || !action.equals(intent.getAction()) || intent.getIntExtra(PackageInstaller.EXTRA_SESSION_ID, id) != id) return;
                int status = intent.getIntExtra(PackageInstaller.EXTRA_STATUS, PackageInstaller.STATUS_FAILURE);
                if (status == PackageInstaller.STATUS_PENDING_USER_ACTION) {
                    Intent confirm = Build.VERSION.SDK_INT >= 33
                            ? intent.getParcelableExtra(Intent.EXTRA_INTENT, Intent.class)
                            : intent.getParcelableExtra(Intent.EXTRA_INTENT);
                    if (confirm == null) throw new IOException("missing confirmation");
                    activity.runOnUiThread(() -> {
                        if (finished.get()) return;
                        try {
                            activity.startActivity(confirm);
                            cb.onStatus("pending", status, "已请求系统确认，请在系统窗口操作");
                        } catch (Exception e) { finish("failed", status, "无法打开系统安装确认窗口", true); }
                    });
                } else if (status == PackageInstaller.STATUS_SUCCESS) finish("success", status, "安装成功", false);
                else if (status == PackageInstaller.STATUS_FAILURE_ABORTED) finish("canceled", status, "用户取消了安装", false);
                else finish("failed", status, failureMessage(status), false);
            } catch (Exception e) { finish("failed", PackageInstaller.STATUS_FAILURE, "未收到有效的系统确认请求", true); }
        }

        private static String failureMessage(int code) {
            switch (code) {
                case PackageInstaller.STATUS_FAILURE_BLOCKED: return "系统策略阻止了安装";
                case PackageInstaller.STATUS_FAILURE_CONFLICT: return "包名或签名与已安装应用冲突";
                case PackageInstaller.STATUS_FAILURE_INVALID: return "安装包无效或已损坏";
                case PackageInstaller.STATUS_FAILURE_STORAGE: return "系统存储空间不足";
                case PackageInstaller.STATUS_FAILURE_INCOMPATIBLE: return "安装包与设备不兼容";
                case PackageInstaller.STATUS_FAILURE_TIMEOUT: return "系统安装超时";
                default: return "系统安装失败，状态码 " + code;
            }
        }
        private void finish(String state, int code, String msg, boolean abandon) {
            if (!finished.compareAndSet(false, true)) return;
            handler.removeCallbacks(timeout);
            if (registered) try { activity.getApplicationContext().unregisterReceiver(this); } catch (Exception ignored) {}
            if (pending != null) try { pending.cancel(); } catch (Exception ignored) {}
            if (abandon && id >= 0) try { installer.abandonSession(id); } catch (Exception ignored) {}
            installing.set(false);
            cb.onStatus(state, code, msg);
        }
    }
}
