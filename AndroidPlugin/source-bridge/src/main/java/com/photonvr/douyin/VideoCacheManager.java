package com.photonvr.douyin;

import android.content.Context;
import ink.pengfei.douyin.net.CookieStore;
import ink.pengfei.douyin.net.Http;
import ink.pengfei.douyin.util.Diag;

import java.io.File;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collections;
import java.util.Comparator;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.concurrent.atomic.AtomicLong;
import java.util.concurrent.atomic.AtomicReference;

/**
 * Round 4 Q2 Single-Flight Cancellable MP4 Disk Cache + Bounded Prefetcher for Quest 3 / PICO.
 * - Merges duplicate downloads per mediaId and promotes an in-flight background prefetch to foreground.
 * - Truly cancels superseded foreground & background HTTP streams (disconnects socket + deletes .tmp).
 * - Caps concurrent background prefetch to 1 next-item slot so foreground target keeps full bandwidth.
 * - Pins active playback + handover + immediate previous item against LRU eviction for instant reverse swipe.
 */
public final class VideoCacheManager {
    private static final int MAX_CACHED_FILES = 14;
    private static final long MAX_TOTAL_CACHE_BYTES = 150L * 1024L * 1024L;
    private static final long MAX_PREFETCH_FILE_BYTES = 24L * 1024L * 1024L;
    private static final int MAX_REGISTERED_ITEMS = 128;
    private static final int MAX_CONCURRENT_PREFETCHES = 1;
    private static final String DOUYIN_REFERER = "https://www.douyin.com/";

    private static final class ActiveDownload {
        final String itemId;
        final long taskId;
        final AtomicBoolean isPrefetch;
        final AtomicBoolean canceled = new AtomicBoolean(false);
        final AtomicReference<HttpURLConnection> activeConn = new AtomicReference<HttpURLConnection>(null);

        ActiveDownload(String itemId, long taskId, boolean prefetch) {
            this.itemId = itemId;
            this.taskId = taskId;
            this.isPrefetch = new AtomicBoolean(prefetch);
        }

        void cancelNow() {
            canceled.set(true);
            HttpURLConnection conn = activeConn.getAndSet(null);
            if (conn != null) {
                try { conn.disconnect(); } catch (Exception ignored) {}
            }
        }
    }

    private final File cacheDir;
    private final CookieStore cookies;
    private final ExecutorService downloadPool;
    private final Map<String, List<String>> candidateMap = Collections.synchronizedMap(
            new LinkedHashMap<String, List<String>>(64, 0.75f, true) {
                @Override
                protected boolean removeEldestEntry(Map.Entry<String, List<String>> eldest) {
                    return size() > MAX_REGISTERED_ITEMS;
                }
            });
    private final Map<String, Object> perIdLocks = new ConcurrentHashMap<String, Object>();
    private final Map<String, ActiveDownload> activeDownloads = new ConcurrentHashMap<String, ActiveDownload>();
    private final Map<String, Long> inFlightPrefetches = new ConcurrentHashMap<String, Long>();
    private final AtomicLong taskSeq = new AtomicLong(0L);
    private final AtomicLong prefetchEpoch = new AtomicLong(0L);
    private final AtomicLong foregroundSeq = new AtomicLong(0L);

    private volatile String activeForegroundId = "";
    private volatile String pinnedCurrentId = "";
    private volatile String pinnedPreviousId = "";

    public VideoCacheManager(Context context, CookieStore cookies) {
        this.cookies = cookies;
        File base = context.getCacheDir();
        if (base == null) base = context.getFilesDir();
        this.cacheDir = new File(base, "douyin_mp4_cache");
        if (!this.cacheDir.exists()) this.cacheDir.mkdirs();
        cleanupOrphanedTempFiles();
        this.downloadPool = Executors.newFixedThreadPool(2, r -> {
            Thread t = new Thread(r, "PhotonVR-Mp4Cache");
            t.setDaemon(true);
            return t;
        });
    }

    public void registerCandidates(String itemId, List<String> candidates) {
        if (itemId == null || itemId.isEmpty() || candidates == null || candidates.isEmpty()) return;
        candidateMap.put(itemId, new ArrayList<>(candidates));
    }

    public void pinPlaybackIds(String currentId, String previousId) {
        pinnedCurrentId = currentId != null ? currentId : "";
        pinnedPreviousId = previousId != null ? previousId : "";
    }

    public String getCachedFilePathIfReady(String itemId) {
        if (itemId == null || itemId.isEmpty()) return "";
        File f = targetFile(itemId);
        if (f.exists() && f.length() > 8192L) {
            f.setLastModified(System.currentTimeMillis());
            return f.getAbsolutePath();
        }
        return "";
    }

    public void cancelBackgroundPrefetches() {
        prefetchEpoch.incrementAndGet();
        inFlightPrefetches.clear();
        for (ActiveDownload dl : activeDownloads.values()) {
            if (dl != null && dl.isPrefetch.get()) {
                dl.cancelNow();
            }
        }
    }

    public void cancelForegroundDownload(String supersededId) {
        foregroundSeq.incrementAndGet();
        if (supersededId != null && !supersededId.isEmpty()) {
            ActiveDownload dl = activeDownloads.get(supersededId);
            if (dl != null && !dl.isPrefetch.get()) {
                dl.cancelNow();
            }
        }
    }

    public void prefetchAsync(final String itemId) {
        if (itemId == null || itemId.isEmpty()) return;
        if (!getCachedFilePathIfReady(itemId).isEmpty()) return;
        if (activeDownloads.containsKey(itemId)) return;
        if (inFlightPrefetches.size() >= MAX_CONCURRENT_PREFETCHES) return;
        final long myEpoch = prefetchEpoch.get();
        if (inFlightPrefetches.putIfAbsent(itemId, myEpoch) != null) return;
        downloadPool.execute(() -> {
            try {
                if (myEpoch != prefetchEpoch.get()) return;
                ensureDownloadedInternal(itemId, true, myEpoch, -1L);
            } catch (Exception ignored) {
            } finally {
                inFlightPrefetches.remove(itemId, myEpoch);
            }
        });
    }

    public String ensureDownloadedBlocking(String itemId) throws IOException {
        if (itemId == null || itemId.isEmpty()) {
            throw new IOException("Empty media id");
        }
        String prevFg = activeForegroundId;
        activeForegroundId = itemId;
        long myFgSeq = foregroundSeq.incrementAndGet();

        // Cancel any superseded foreground download for a different mediaId immediately!
        if (prevFg != null && !prevFg.isEmpty() && !prevFg.equals(itemId)) {
            ActiveDownload oldDl = activeDownloads.get(prevFg);
            if (oldDl != null && !oldDl.isPrefetch.get()) {
                oldDl.cancelNow();
            }
        }

        // If the requested item is already being prefetched in background, promote it to foreground!
        ActiveDownload existingDl = activeDownloads.get(itemId);
        if (existingDl != null) {
            existingDl.isPrefetch.set(false);
        }

        return ensureDownloadedInternal(itemId, false, prefetchEpoch.get(), myFgSeq);
    }

    private String ensureDownloadedInternal(String itemId, boolean isPrefetch, long startEpoch, long myFgSeq) throws IOException {
        String existing = getCachedFilePathIfReady(itemId);
        if (!existing.isEmpty()) return existing;

        Object lock = perIdLocks.computeIfAbsent(itemId, k -> new Object());
        synchronized (lock) {
            existing = getCachedFilePathIfReady(itemId);
            if (!existing.isEmpty()) return existing;

            if (!isPrefetch && myFgSeq > 0 && myFgSeq != foregroundSeq.get()) {
                throw new IOException("Foreground request superseded before start");
            }
            if (isPrefetch && startEpoch != prefetchEpoch.get()) {
                return "";
            }

            List<String> candidates = candidateMap.get(itemId);
            if (candidates == null || candidates.isEmpty()) {
                throw new IOException("No candidate URLs registered for " + itemId);
            }

            long myTaskId = taskSeq.incrementAndGet();
            ActiveDownload tracker = new ActiveDownload(itemId, myTaskId, isPrefetch);
            activeDownloads.put(itemId, tracker);

            File dst = targetFile(itemId);
            File tmp = new File(cacheDir, sanitize(itemId) + "_" + myTaskId + ".tmp");
            IOException lastErr = null;

            try {
                for (String rawUrl : candidates) {
                    if (rawUrl == null || rawUrl.isEmpty()) continue;
                    if (isTaskAborted(tracker, startEpoch, myFgSeq)) {
                        throw new IOException("Download canceled");
                    }

                    HttpURLConnection conn = null;
                    try {
                        conn = openFollowingRedirects(rawUrl, 0);
                        if (conn == null) continue;
                        tracker.activeConn.set(conn);
                        if (isTaskAborted(tracker, startEpoch, myFgSeq)) {
                            throw new IOException("Download canceled");
                        }

                        int code = conn.getResponseCode();
                        if (code < 200 || code >= 300) {
                            conn.disconnect();
                            continue;
                        }
                        long contentLen = conn.getContentLengthLong();
                        if (tracker.isPrefetch.get() && contentLen > MAX_PREFETCH_FILE_BYTES) {
                            Diag.i("cache", "skip prefetch huge video bytes=" + contentLen);
                            conn.disconnect();
                            return "";
                        }

                        try (InputStream in = conn.getInputStream();
                             FileOutputStream out = new FileOutputStream(tmp)) {
                            byte[] buf = new byte[65536];
                            long total = 0;
                            int n;
                            while ((n = in.read(buf)) != -1) {
                                if (isTaskAborted(tracker, startEpoch, myFgSeq)) {
                                    throw new IOException("Download canceled by newer priority request");
                                }
                                out.write(buf, 0, n);
                                total += n;
                                if (tracker.isPrefetch.get() && total > MAX_PREFETCH_FILE_BYTES) {
                                    throw new IOException("Prefetch size cap exceeded");
                                }
                            }
                            out.flush();
                            if (total < 8192L || (contentLen > 0 && total < contentLen)) {
                                throw new IOException("Incomplete download bytes=" + total + " expected=" + contentLen);
                            }
                        }

                        if (dst.exists()) dst.delete();
                        if (!tmp.renameTo(dst)) {
                            throw new IOException("Failed finalizing cached mp4");
                        }
                        Diag.i("cache", "cached bytes=" + dst.length());
                        evictOldFilesIfNeeded(dst);
                        return dst.getAbsolutePath();
                    } catch (IOException e) {
                        lastErr = e;
                        if (tmp.exists()) tmp.delete();
                        if (isTaskAborted(tracker, startEpoch, myFgSeq)) {
                            if (tracker.isPrefetch.get()) return "";
                            throw new IOException("Foreground download canceled");
                        }
                        if (tracker.isPrefetch.get() && e.getMessage() != null &&
                                e.getMessage().contains("Prefetch size cap")) {
                            return "";
                        }
                    } finally {
                        tracker.activeConn.set(null);
                        if (conn != null) conn.disconnect();
                    }
                }
                throw (lastErr != null ? lastErr : new IOException("All Douyin CDN URLs failed"));
            } finally {
                activeDownloads.remove(itemId, tracker);
                if (tmp.exists()) tmp.delete();
            }
        }
    }

    private boolean isTaskAborted(ActiveDownload tracker, long startEpoch, long myFgSeq) {
        if (tracker.canceled.get()) return true;
        if (tracker.isPrefetch.get()) {
            return startEpoch != prefetchEpoch.get();
        }
        return myFgSeq > 0 && myFgSeq != foregroundSeq.get();
    }

    public void shutdown() {
        cancelBackgroundPrefetches();
        foregroundSeq.incrementAndGet();
        for (ActiveDownload dl : activeDownloads.values()) {
            if (dl != null) dl.cancelNow();
        }
        downloadPool.shutdownNow();
    }

    private HttpURLConnection openFollowingRedirects(String urlStr, int depth) throws IOException {
        if (depth > 5 || !Http.isHttpOrHttps(urlStr)) return null;
        HttpURLConnection conn = (HttpURLConnection) new URL(urlStr).openConnection();
        conn.setInstanceFollowRedirects(false);
        conn.setConnectTimeout(8000);
        conn.setReadTimeout(15000);
        conn.setRequestMethod("GET");
        conn.setRequestProperty("User-Agent", Http.UA);
        conn.setRequestProperty("Referer", DOUYIN_REFERER);
        conn.setRequestProperty("Origin", "https://www.douyin.com");
        conn.setRequestProperty("Accept", "*/*");
        conn.setRequestProperty("Accept-Encoding", "identity");

        if (cookies != null && Http.isDouyinHost(urlStr)) {
            String ck = cookies.headerFor(conn.getURL().getHost());
            if (ck != null && !ck.isEmpty()) {
                conn.setRequestProperty("Cookie", ck);
            }
        }

        int code = conn.getResponseCode();
        if (code == 301 || code == 302 || code == 303 || code == 307 || code == 308) {
            String loc = conn.getHeaderField("Location");
            conn.disconnect();
            if (loc == null || loc.isEmpty()) return null;
            URL next = new URL(new URL(urlStr), loc);
            return openFollowingRedirects(next.toString(), depth + 1);
        }
        return conn;
    }

    private void evictOldFilesIfNeeded(File keepFile) {
        try {
            File[] files = cacheDir.listFiles((dir, name) -> name.endsWith(".mp4"));
            if (files == null || files.length == 0) return;
            Arrays.sort(files, Comparator.comparingLong(File::lastModified));
            long totalBytes = 0;
            for (File f : files) totalBytes += f.length();
            int remaining = files.length;
            String curName = pinnedCurrentId.isEmpty() ? "" : (sanitize(pinnedCurrentId) + ".mp4");
            String prevName = pinnedPreviousId.isEmpty() ? "" : (sanitize(pinnedPreviousId) + ".mp4");
            String fgName = activeForegroundId.isEmpty() ? "" : (sanitize(activeForegroundId) + ".mp4");

            for (File f : files) {
                if (remaining <= MAX_CACHED_FILES && totalBytes <= MAX_TOTAL_CACHE_BYTES) break;
                if (keepFile != null && f.getAbsolutePath().equals(keepFile.getAbsolutePath())) continue;
                String fn = f.getName();
                if (fn.equals(curName) || fn.equals(prevName) || fn.equals(fgName)) continue;
                long len = f.length();
                if (f.delete()) {
                    remaining--;
                    totalBytes -= len;
                }
            }
        } catch (Exception ignored) {}
    }

    private void cleanupOrphanedTempFiles() {
        try {
            File[] tmps = cacheDir.listFiles((dir, name) -> name.endsWith(".tmp"));
            if (tmps == null) return;
            for (File f : tmps) {
                f.delete();
            }
        } catch (Exception ignored) {}
    }

    private File targetFile(String itemId) {
        return new File(cacheDir, sanitize(itemId) + ".mp4");
    }

    private static String sanitize(String id) {
        return id == null ? "unknown" : id.replaceAll("[^a-zA-Z0-9_\\-]", "_");
    }
}
