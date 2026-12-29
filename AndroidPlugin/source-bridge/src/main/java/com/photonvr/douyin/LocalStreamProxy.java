package com.photonvr.douyin;

import ink.pengfei.douyin.net.CookieStore;
import ink.pengfei.douyin.net.Http;
import ink.pengfei.douyin.util.Diag;

import java.io.BufferedReader;
import java.io.File;
import java.io.IOException;
import java.io.InputStream;
import java.io.InputStreamReader;
import java.io.OutputStream;
import java.io.RandomAccessFile;
import java.net.HttpURLConnection;
import java.net.InetAddress;
import java.net.ServerSocket;
import java.net.Socket;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Collections;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.ExecutionException;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.Future;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.TimeoutException;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.concurrent.atomic.AtomicReference;

/**
 * In-process loopback-only (127.0.0.1) hybrid Cache + Progressive HTTP Range proxy for Unity VideoPlayer (Path A).
 * - Serves already-cached MP4s directly from disk (<5ms latency, full Range/seek support).
 * - Streams uncached or large (30-180MB) Douyin videos progressively via HTTP Range so playback starts in ~0.5-1.5s
 *   instead of blocking on a full-file download before VideoPlayer.Prepare().
 * - Caches the winning post-redirect CDN edge URL per itemId (8 min TTL) so follow-up Range/moov seeks skip 302 hops.
 * - Falls back from HEAD -> GET Range:bytes=0-0 if a Douyin CDN node rejects HEAD with 403/405.
 */
public final class LocalStreamProxy {
    private static final int MAX_REGISTERED_ITEMS = 128;
    private static final long RESOLVED_URL_TTL_MS = 8L * 60L * 1000L;
    private static final long TAIL_FAST_VALIDATE_MS = 25L;
    private static final String DOUYIN_REFERER = "https://www.douyin.com/";

    private static final class ResolvedEntry {
        final String finalUrl;
        final long expiresAtMs;

        ResolvedEntry(String finalUrl, long expiresAtMs) {
            this.finalUrl = finalUrl;
            this.expiresAtMs = expiresAtMs;
        }
    }

    private final CookieStore cookies;
    private final VideoCacheManager videoCache;
    private final LiveStreamProxy liveProxy;
    private final Map<String, List<String>> candidateMap = Collections.synchronizedMap(
            new LinkedHashMap<String, List<String>>(64, 0.75f, true) {
                @Override
                protected boolean removeEldestEntry(Map.Entry<String, List<String>> eldest) {
                    return size() > MAX_REGISTERED_ITEMS;
                }
            });
    private final Map<String, ResolvedEntry> resolvedUrlCache = Collections.synchronizedMap(
            new LinkedHashMap<String, ResolvedEntry>(64, 0.75f, true) {
                @Override
                protected boolean removeEldestEntry(Map.Entry<String, ResolvedEntry> eldest) {
                    return size() > 256;
                }
            });
    private final Map<String, Set<HttpURLConnection>> activeUpstreams = new ConcurrentHashMap<String, Set<HttpURLConnection>>();
    private volatile StreamPrefix prefix;
    private volatile WarmRequest warming;

    private static final class WarmRequest {
        final List<String> registration;
        volatile HttpURLConnection connection;
        WarmRequest(List<String> registration) { this.registration = registration; }
    }

    private ServerSocket serverSocket;
    private volatile ExecutorService workerPool;
    private ExecutorService warmUpPool;
    private volatile boolean running;
    private int localPort = -1;

    public LocalStreamProxy(CookieStore cookies) {
        this(cookies, null);
    }

    public LocalStreamProxy(CookieStore cookies, VideoCacheManager videoCache) {
        this.cookies = cookies;
        this.videoCache = videoCache;
        this.liveProxy = new LiveStreamProxy(this, cookies);
    }

    public LiveStreamProxy getLiveProxy() {
        return liveProxy;
    }

    int getLocalPort() {
        return localPort;
    }

    int ensureStartedAndGetPort() throws IOException {
        if (!running || localPort <= 0) {
            start();
        }
        return localPort;
    }

    ExecutorService getWorkerPool() {
        return workerPool;
    }

    public synchronized void start() throws IOException {
        if (running) return;
        // Explicitly bind IPv4 127.0.0.1 (on Android, InetAddress.getLoopbackAddress() can return IPv6 ::1!)
        serverSocket = new ServerSocket(0, 32, InetAddress.getByAddress(new byte[]{127, 0, 0, 1}));
        localPort = serverSocket.getLocalPort();
        running = true;
        workerPool = Executors.newCachedThreadPool(r -> {
            Thread t = new Thread(r, "PhotonVR-StreamProxy");
            t.setDaemon(true);
            return t;
        });
        warmUpPool = Executors.newSingleThreadExecutor(r -> {
            Thread t = new Thread(r, "PhotonVR-EdgeWarmUp");
            t.setDaemon(true);
            return t;
        });
        ServerSocket listener = serverSocket;
        ExecutorService pool = workerPool;
        pool.execute(() -> acceptLoop(listener, pool));
        Diag.i("proxy", "LocalStreamProxy started on 127.0.0.1:" + localPort);
    }

    public synchronized void stop() {
        running = false;
        cancelWarmUp(null);
        if (serverSocket != null) {
            try { serverSocket.close(); } catch (IOException ignored) {}
            serverSocket = null;
        }
        if (workerPool != null) {
            workerPool.shutdownNow();
            workerPool = null;
        }
        if (warmUpPool != null) {
            warmUpPool.shutdownNow();
            warmUpPool = null;
        }
        abortStreamsExcept(null);
        liveProxy.stop();
        resolvedUrlCache.clear();
        localPort = -1;
    }

    /**
     * Immediately disconnects all active upstream CDN sockets not belonging to keepItemId.
     * Prevents abandoned streams from previous rapid swipes from saturating Quest Wi-Fi bandwidth!
     */
    public void abortStreamsExcept(String keepItemId) {
        // Detach only the old sockets before returning to Unity. A queued scan of the map
        // could accidentally close a newer request after a rapid A -> B -> A switch.
        List<HttpURLConnection> stale = null;
        for (Map.Entry<String, Set<HttpURLConnection>> entry : activeUpstreams.entrySet()) {
            String id = entry.getKey();
            if (keepItemId != null && !keepItemId.isEmpty() && keepItemId.equals(id)) {
                continue;
            }
            Set<HttpURLConnection> conns = entry.getValue();
            if (activeUpstreams.remove(id, conns)) {
                if (stale == null) stale = new ArrayList<>();
                stale.addAll(conns);
            }
        }
        if (stale == null || stale.isEmpty()) return;
        final List<HttpURLConnection> detached = stale;
        Runnable close = () -> {
            for (HttpURLConnection conn : detached) {
                try { conn.disconnect(); } catch (Exception ignored) {}
            }
            Diag.i("proxy", "aborted stale upstreams count=" + detached.size());
        };
        ExecutorService pool = workerPool;
        if (pool != null) {
            try {
                pool.execute(close);
                return;
            } catch (java.util.concurrent.RejectedExecutionException shuttingDown) {
                // stop() raced with this request. Finish the detached sockets here.
            }
        }
        close.run();
    }

    // Called at handover, never on a same-video Range/seek. Preserve only a complete hit.
    public synchronized void cancelWarmUp(String keepId) {
        WarmRequest old = warming;
        warming = null;
        if (prefix != null && (keepId == null || !prefix.matches(candidateMap.get(keepId)))) prefix = null;
        HttpURLConnection connection = old == null ? null : old.connection;
        if (connection == null) return;
        if (running && workerPool != null) {
            try {
                workerPool.execute(connection::disconnect);
                return;
            } catch (java.util.concurrent.RejectedExecutionException ignored) {}
        }
        connection.disconnect();
    }

    public synchronized void warmUpEdgeUrlAsync(final String itemId) {
        if (!running || itemId == null || itemId.isEmpty()) return;
        List<String> registration = candidateMap.get(itemId);
        if (registration == null || registration.isEmpty() ||
                (prefix != null && prefix.matches(registration)) ||
                (warming != null && warming.registration == registration)) return;
        cancelWarmUp(null);
        WarmRequest job = new WarmRequest(registration);
        warming = job;
        Runnable warmUp = () -> {
            HttpURLConnection conn = null;
            try {
                if (warming != job) return;
                if (videoCache != null) {
                    String path = videoCache.getCachedFilePathIfReady(itemId);
                    if (path != null && !path.isEmpty()) return;
                }
                ResolvedEntry cached = resolvedUrlCache.get(itemId);
                List<String> attempts = new ArrayList<>(2);
                if (cached != null && cached.expiresAtMs > System.currentTimeMillis() && cached.finalUrl != null && !cached.finalUrl.isEmpty()) {
                    attempts.add(cached.finalUrl);
                }
                for (int i = 0; i < registration.size() && attempts.size() < 2; i++) {
                    String cand = registration.get(i);
                    if (cand != null && !cand.isEmpty() && !attempts.contains(cand)) attempts.add(cand);
                }
                for (String url : attempts) {
                    if (warming != job) return;
                    HttpURLConnection candidateConn = null;
                    try {
                        candidateConn = openFollowingRedirects(url, "GET", StreamPrefix.RANGE, 0, job);
                        if (candidateConn == null || warming != job) {
                            if (candidateConn != null) candidateConn.disconnect();
                            return;
                        }
                        if (candidateConn.getResponseCode() != 206) {
                            candidateConn.disconnect();
                            continue;
                        }
                        conn = candidateConn;
                        StreamPrefix data = StreamPrefix.read(registration, conn);
                        synchronized (this) {
                            if (warming != job || candidateMap.get(itemId) != registration) return;
                            prefix = data;
                            resolvedUrlCache.put(itemId, new ResolvedEntry(conn.getURL().toString(),
                                    System.currentTimeMillis() + RESOLVED_URL_TTL_MS));
                        }
                        return;
                    } catch (IOException | RuntimeException ignored) {
                        if (candidateConn != null) candidateConn.disconnect();
                        if (conn == candidateConn) conn = null;
                    }
                }
            } catch (RuntimeException ignored) {
                // Speculation must never surface as a foreground playback error.
            } finally {
                if (conn != null) conn.disconnect();
                synchronized (this) { if (warming == job) warming = null; }
            }
        };
        try {
            warmUpPool.execute(warmUp);
        } catch (java.util.concurrent.RejectedExecutionException ignored) {
            warming = null;
        }
    }

    private void trackUpstream(String itemId, HttpURLConnection conn) {
        if (itemId == null || conn == null) return;
        activeUpstreams.compute(itemId, (key, set) -> {
            if (set == null) set = Collections.newSetFromMap(new ConcurrentHashMap<HttpURLConnection, Boolean>());
            set.add(conn);
            return set;
        });
    }

    private void untrackUpstream(String itemId, HttpURLConnection conn) {
        if (itemId == null || conn == null) return;
        activeUpstreams.computeIfPresent(itemId, (key, set) -> {
            set.remove(conn);
            return set.isEmpty() ? null : set;
        });
    }

    public String registerAndGetLocalUrl(String itemId, List<String> candidates) {
        if (itemId == null || itemId.isEmpty() || candidates == null || candidates.isEmpty()) {
            return "";
        }
        synchronized (this) {
            List<String> old = candidateMap.put(itemId, new ArrayList<>(candidates));
            if (old != null && !old.equals(candidates)) resolvedUrlCache.remove(itemId);
        }
        if (!running || localPort <= 0) {
            try {
                start();
            } catch (IOException e) {
                return candidates.get(0);
            }
        }
        return "http://127.0.0.1:" + localPort + "/video/" + itemId;
    }

    private void acceptLoop(ServerSocket listener, ExecutorService pool) {
        while (!listener.isClosed()) {
            try {
                Socket client = listener.accept();
                try {
                    pool.execute(() -> handleClient(client));
                } catch (java.util.concurrent.RejectedExecutionException shuttingDown) {
                    client.close();
                    break;
                }
            } catch (IOException e) {
                if (listener.isClosed()) break;
            }
        }
    }

    private void handleClient(Socket client) {
        try (Socket sock = client) {
            sock.setSoTimeout(30000);
            sock.setTcpNoDelay(true);
            BufferedReader reader = new BufferedReader(
                    new InputStreamReader(sock.getInputStream(), StandardCharsets.US_ASCII));
            String requestLine = reader.readLine();
            if (requestLine == null || requestLine.isEmpty()) return;

            String[] parts = requestLine.split(" ");
            if (parts.length < 2) return;
            String method = parts[0].toUpperCase(Locale.US);
            String path = parts[1];

            String rangeHeader = null;
            String line;
            while ((line = reader.readLine()) != null && !line.isEmpty()) {
                int colon = line.indexOf(':');
                if (colon > 0) {
                    String k = line.substring(0, colon).trim();
                    if ("Range".equalsIgnoreCase(k)) {
                        rangeHeader = line.substring(colon + 1).trim();
                    }
                }
            }

            if (path.startsWith("/live/")) {
                liveProxy.handleRequest(sock, method, path, rangeHeader);
                return;
            }

            if (!path.startsWith("/video/")) {
                writeSimpleStatus(sock.getOutputStream(), "404 Not Found");
                return;
            }

            String itemId = path.substring("/video/".length());
            int qIdx = itemId.indexOf('?');
            if (qIdx >= 0) itemId = itemId.substring(0, qIdx);

            // Fast Path A: If background prefetch already finished caching this MP4 locally, serve directly from disk!
            if (videoCache != null) {
                String cachedPath = videoCache.getCachedFilePathIfReady(itemId);
                if (cachedPath != null && !cachedPath.isEmpty()) {
                    File cachedFile = new File(cachedPath);
                    if (cachedFile.isFile() && cachedFile.length() > 8192L) {
                        ink.pengfei.douyin.util.Diag.i("stream", "cache id=" + shortId(itemId) + " " + method + " range=" + rangeHeader);
                        serveLocalFile(sock.getOutputStream(), cachedFile, method, rangeHeader);
                        return;
                    }
                }
            }

            // Fast Path B: Progressive HTTP Range streaming via Douyin CDN with post-redirect edge caching
            List<String> candidates = candidateMap.get(itemId);
            if (candidates == null || candidates.isEmpty()) {
                writeSimpleStatus(sock.getOutputStream(), "404 Not Found");
                return;
            }

            // Kill any stale upstream sockets (both previously swiped videos AND prior Range streams of the same video
            // during timeline Seek!) so the new stream/seek immediately gets 100% of Quest Wi-Fi bandwidth.
            if ("GET".equals(method)) {
                abortStreamsExcept(null);
            } else {
                abortStreamsExcept(itemId);
            }

            StreamPrefix hit = prefix;
            if (hit != null && hit.matches(candidates)) {
                ink.pengfei.douyin.util.Diag.i("stream", "prefix id=" + shortId(itemId) + " " + method + " range=" + rangeHeader
                        + " bytes=" + hit.bytes.length);
                OutputStream out = sock.getOutputStream();
                if (hit.serveCompleteRange(out, method, rangeHeader)) return;
                if ("GET".equals(method) && (rangeHeader == null || "bytes=0-".equals(rangeHeader)) &&
                        hit.canJoin() && serveJoined(out, itemId, hit, rangeHeader != null)) return;
            }
            if ("HEAD".equals(method)) {
                handleHeadUpstream(sock.getOutputStream(), itemId, candidates);
                return;
            }

            final long t0 = android.os.SystemClock.elapsedRealtime();
            long ttfb = -1L;
            long sent = 0L;
            HttpURLConnection upstream = openFirstWorkingUpstream(itemId, candidates, "GET", rangeHeader);
            if (upstream == null) {
                ink.pengfei.douyin.util.Diag.w("stream", "upstream id=" + shortId(itemId) + " FAILED after "
                        + (android.os.SystemClock.elapsedRealtime() - t0) + "ms range=" + rangeHeader);
                writeSimpleStatus(sock.getOutputStream(), "502 Bad Gateway");
                return;
            }

            trackUpstream(itemId, upstream);
            try {
                int code = upstream.getResponseCode();
                ttfb = android.os.SystemClock.elapsedRealtime() - t0;
                String statusMsg = upstream.getResponseMessage();
                if (statusMsg == null || statusMsg.isEmpty()) statusMsg = code == 206 ? "Partial Content" : "OK";

                OutputStream out = sock.getOutputStream();
                StringBuilder hdr = new StringBuilder();
                hdr.append("HTTP/1.1 ").append(code).append(' ').append(statusMsg).append("\r\n");

                String ct = upstream.getContentType();
                hdr.append("Content-Type: ").append(ct != null ? ct : "video/mp4").append("\r\n");

                String cl = upstream.getHeaderField("Content-Length");
                if (cl != null && !cl.isEmpty()) {
                    hdr.append("Content-Length: ").append(cl).append("\r\n");
                }
                String cr = upstream.getHeaderField("Content-Range");
                if (cr != null && !cr.isEmpty()) {
                    hdr.append("Content-Range: ").append(cr).append("\r\n");
                }
                hdr.append("Accept-Ranges: bytes\r\n");
                hdr.append("Connection: close\r\n\r\n");
                out.write(hdr.toString().getBytes(StandardCharsets.US_ASCII));

                try (InputStream in = upstream.getInputStream()) {
                    byte[] buf = new byte[65536];
                    int n;
                    while ((n = in.read(buf)) != -1) {
                        out.write(buf, 0, n);
                        sent += n;
                    }
                }
                out.flush();
            } finally {
                long ms = Math.max(1L, android.os.SystemClock.elapsedRealtime() - t0);
                ink.pengfei.douyin.util.Diag.i("stream", "upstream id=" + shortId(itemId) + " host=" + upstream.getURL().getHost()
                        + " range=" + rangeHeader + " ttfb=" + ttfb + "ms bytes=" + sent + " ms=" + ms
                        + " kbps=" + (sent * 8L / ms));
                untrackUpstream(itemId, upstream);
                upstream.disconnect();
            }
        } catch (IOException ignored) {
            // Client closed connection early during seek/skip (normal for Android MediaPlayer / Unity VideoPlayer)
        }
    }

    private static String shortId(String id) {
        return id == null ? "?" : (id.length() > 6 ? id.substring(id.length() - 6) : id);
    }

    private boolean serveJoined(OutputStream out, final String itemId, final StreamPrefix hit, boolean partial) throws IOException {
        ExecutorService pool = workerPool;
        if (pool == null) {
            return serveJoinedSync(out, itemId, hit, partial);
        }

        final AtomicBoolean abandoned = new AtomicBoolean(false);
        final AtomicReference<HttpURLConnection> tailRef = new AtomicReference<HttpURLConnection>();
        Future<HttpURLConnection> tailFuture;
        try {
            tailFuture = pool.submit(() -> {
                if (abandoned.get()) return null;
                HttpURLConnection c = openFollowingRedirects(
                        hit.edge, "GET", "bytes=" + hit.bytes.length + "-", 0, null, itemId);
                if (c != null) {
                    tailRef.set(c);
                    if (abandoned.get()) {
                        untrackUpstream(itemId, c);
                        c.disconnect();
                        return null;
                    }
                }
                return c;
            });
        } catch (java.util.concurrent.RejectedExecutionException shuttingDown) {
            return false;
        }

        HttpURLConnection tail = null;
        boolean committed = false;
        try {
            // Brief grace check: if edge responds immediately (e.g. loopback / fast local test),
            // validate ETag before committing so a changed representation falls back to bytes=0-.
            // Otherwise flush headers + 1 MB RAM prefix immediately while tail connects in parallel.
            try {
                tail = tailFuture.get(TAIL_FAST_VALIDATE_MS, TimeUnit.MILLISECONDS);
                if (!hit.acceptsTail(tail)) {
                    synchronized (this) { if (prefix == hit) prefix = null; }
                    return false;
                }
            } catch (TimeoutException pending) {
                // Tail still connecting over network: proceed to flush prefix at ~0ms TTFB.
            }

            committed = true;
            hit.writeHeader(out, partial, 0, hit.total - 1);
            out.write(hit.bytes);
            out.flush();

            if (tail == null) {
                tail = tailFuture.get();
                if (!hit.acceptsTail(tail)) {
                    synchronized (this) { if (prefix == hit) prefix = null; }
                    throw new IOException("Tail representation changed after prefix flush");
                }
            }

            try (InputStream in = tail.getInputStream()) {
                byte[] buffer = new byte[65536];
                int count;
                while ((count = in.read(buffer)) != -1) out.write(buffer, 0, count);
                out.flush();
                return true;
            }
        } catch (InterruptedException ie) {
            Thread.currentThread().interrupt();
            if (committed) throw new IOException("Interrupted waiting for joined tail", ie);
            return false;
        } catch (ExecutionException ee) {
            Throwable cause = ee.getCause();
            if (committed) {
                if (cause instanceof IOException) throw (IOException) cause;
                throw new IOException("Joined tail open failed", cause);
            }
            return false;
        } catch (IOException failure) {
            if (committed) throw failure;
            return false;
        } finally {
            abandoned.set(true);
            HttpURLConnection connToClose = tail != null ? tail : tailRef.getAndSet(null);
            if (connToClose != null) {
                untrackUpstream(itemId, connToClose);
                connToClose.disconnect();
            } else if (!tailFuture.isDone()) {
                tailFuture.cancel(false);
            }
        }
    }

    private boolean serveJoinedSync(OutputStream out, String itemId, StreamPrefix hit, boolean partial) throws IOException {
        HttpURLConnection tail = null;
        boolean committed = false;
        try {
            tail = openFollowingRedirects(hit.edge, "GET", "bytes=" + hit.bytes.length + "-", 0, null, itemId);
            if (!hit.acceptsTail(tail)) {
                synchronized (this) { if (prefix == hit) prefix = null; }
                return false;
            }
            try (InputStream in = tail.getInputStream()) {
                committed = true;
                hit.writeHeader(out, partial, 0, hit.total - 1);
                out.write(hit.bytes);
                out.flush();
                byte[] buffer = new byte[65536];
                int count;
                while ((count = in.read(buffer)) != -1) out.write(buffer, 0, count);
                out.flush();
                return true;
            }
        } catch (IOException failure) {
            if (committed) throw failure;
            return false;
        } finally {
            if (tail != null) {
                untrackUpstream(itemId, tail);
                tail.disconnect();
            }
        }
    }

    private void handleHeadUpstream(OutputStream out, String itemId, List<String> candidates) throws IOException {
        // Try HEAD first; if CDN rejects HEAD (403/405), fall back to GET Range: bytes=0-0 to discover total Content-Length!
        HttpURLConnection conn = openFirstWorkingUpstream(itemId, candidates, "HEAD", null);
        boolean usedProbeGet = false;
        if (conn == null) {
            conn = openFirstWorkingUpstream(itemId, candidates, "GET", "bytes=0-0");
            usedProbeGet = true;
        }
        if (conn == null) {
            writeSimpleStatus(out, "502 Bad Gateway");
            return;
        }
        try {
            String ct = conn.getContentType();
            String totalLen = conn.getHeaderField("Content-Length");
            if (usedProbeGet) {
                String cr = conn.getHeaderField("Content-Range");
                if (cr != null) {
                    int slash = cr.lastIndexOf('/');
                    if (slash >= 0 && slash + 1 < cr.length()) {
                        String parsed = cr.substring(slash + 1).trim();
                        if (!parsed.equals("*") && !parsed.isEmpty()) {
                            totalLen = parsed;
                        }
                    }
                }
            }
            StringBuilder hdr = new StringBuilder();
            hdr.append("HTTP/1.1 200 OK\r\n");
            hdr.append("Content-Type: ").append(ct != null ? ct : "video/mp4").append("\r\n");
            if (totalLen != null && !totalLen.isEmpty()) {
                hdr.append("Content-Length: ").append(totalLen).append("\r\n");
            }
            hdr.append("Accept-Ranges: bytes\r\n");
            hdr.append("Connection: close\r\n\r\n");
            out.write(hdr.toString().getBytes(StandardCharsets.US_ASCII));
            out.flush();
        } finally {
            conn.disconnect();
        }
    }

    private static void serveLocalFile(OutputStream out, File file, String method, String rangeHeader) throws IOException {
        long fileLen = file.length();
        long start = 0L;
        long end = fileLen - 1L;
        boolean partial = false;

        if (rangeHeader != null && rangeHeader.toLowerCase(Locale.US).startsWith("bytes=")) {
            String spec = rangeHeader.substring("bytes=".length()).trim();
            int comma = spec.indexOf(',');
            if (comma >= 0) spec = spec.substring(0, comma).trim();
            int dash = spec.indexOf('-');
            if (dash >= 0) {
                String sPart = spec.substring(0, dash).trim();
                String ePart = spec.substring(dash + 1).trim();
                try {
                    if (sPart.isEmpty() && !ePart.isEmpty()) {
                        long suffix = Long.parseLong(ePart);
                        start = Math.max(0L, fileLen - suffix);
                        end = fileLen - 1L;
                        partial = true;
                    } else if (!sPart.isEmpty()) {
                        start = Long.parseLong(sPart);
                        if (!ePart.isEmpty()) {
                            end = Math.min(fileLen - 1L, Long.parseLong(ePart));
                        }
                        partial = true;
                    }
                } catch (NumberFormatException ignored) {
                    partial = false;
                }
            }
        }

        if (start >= fileLen || start > end) {
            String resp = "HTTP/1.1 416 Range Not Satisfiable\r\nContent-Range: bytes */" + fileLen
                    + "\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
            out.write(resp.getBytes(StandardCharsets.US_ASCII));
            out.flush();
            return;
        }

        long contentLen = end - start + 1L;
        StringBuilder hdr = new StringBuilder();
        hdr.append(partial ? "HTTP/1.1 206 Partial Content\r\n" : "HTTP/1.1 200 OK\r\n");
        hdr.append("Content-Type: video/mp4\r\n");
        hdr.append("Accept-Ranges: bytes\r\n");
        if (partial) {
            hdr.append("Content-Range: bytes ").append(start).append('-').append(end).append('/').append(fileLen).append("\r\n");
        }
        hdr.append("Content-Length: ").append(contentLen).append("\r\n");
        hdr.append("Connection: close\r\n\r\n");
        out.write(hdr.toString().getBytes(StandardCharsets.US_ASCII));

        if (!"HEAD".equals(method)) {
            try (RandomAccessFile raf = new RandomAccessFile(file, "r")) {
                raf.seek(start);
                byte[] buf = new byte[65536];
                long remaining = contentLen;
                while (remaining > 0) {
                    int toRead = (int) Math.min(buf.length, remaining);
                    int n = raf.read(buf, 0, toRead);
                    if (n <= 0) break;
                    out.write(buf, 0, n);
                    remaining -= n;
                }
            }
        }
        out.flush();
    }

    private HttpURLConnection openFirstWorkingUpstream(String itemId, List<String> candidates, String method, String rangeHeader) {
        // 1. Try cached post-redirect CDN edge URL first so follow-up Range/moov seeks skip 302 hops!
        long now = System.currentTimeMillis();
        ResolvedEntry cached = resolvedUrlCache.get(itemId);
        if (cached != null && cached.expiresAtMs > now && cached.finalUrl != null && !cached.finalUrl.isEmpty()) {
            HttpURLConnection conn = null;
            try {
                conn = openFollowingRedirects(cached.finalUrl, method, rangeHeader, 0);
                if (conn != null) {
                    int code = conn.getResponseCode();
                    if (code >= 200 && code < 300) {
                        return conn;
                    }
                    conn.disconnect();
                }
            } catch (IOException ignored) {
                if (conn != null) conn.disconnect();
            }
            resolvedUrlCache.remove(itemId);
        }

        // 2. Fall back across all Douyin CDN candidates
        for (String rawUrl : candidates) {
            if (rawUrl == null || rawUrl.isEmpty()) continue;
            HttpURLConnection conn = null;
            try {
                conn = openFollowingRedirects(rawUrl, method, rangeHeader, 0);
                if (conn != null) {
                    int code = conn.getResponseCode();
                    if (code >= 200 && code < 300) {
                        String finalUrl = conn.getURL() != null ? conn.getURL().toString() : rawUrl;
                        if (finalUrl != null && !finalUrl.isEmpty()) {
                            resolvedUrlCache.put(itemId, new ResolvedEntry(finalUrl, now + RESOLVED_URL_TTL_MS));
                        }
                        return conn;
                    }
                    conn.disconnect();
                }
            } catch (IOException e) {
                if (conn != null) conn.disconnect();
            }
        }
        return null;
    }

    private HttpURLConnection openFollowingRedirects(String urlStr, String method, String rangeHeader, int depth)
            throws IOException {
        return openFollowingRedirects(urlStr, method, rangeHeader, depth, null, null);
    }

    private HttpURLConnection openFollowingRedirects(String urlStr, String method, String rangeHeader, int depth, WarmRequest job)
            throws IOException {
        return openFollowingRedirects(urlStr, method, rangeHeader, depth, job, null);
    }

    private HttpURLConnection openFollowingRedirects(String urlStr, String method, String rangeHeader, int depth,
                                                     WarmRequest job, String trackItemId)
            throws IOException {
        if (depth > 5 || !Http.isHttpOrHttps(urlStr)) return null;
        HttpURLConnection conn = (HttpURLConnection) new URL(urlStr).openConnection();
        if (job != null) {
            job.connection = conn;
            if (warming != job) return null;
        }
        conn.setInstanceFollowRedirects(false);
        conn.setConnectTimeout(job == null ? 5500 : 1500);
        conn.setReadTimeout(job == null ? 14000 : 1500);
        conn.setRequestMethod("HEAD".equals(method) ? "HEAD" : "GET");
        conn.setRequestProperty("User-Agent", Http.UA);
        conn.setRequestProperty("Referer", DOUYIN_REFERER);
        conn.setRequestProperty("Origin", "https://www.douyin.com");
        conn.setRequestProperty("Accept", "*/*");
        conn.setRequestProperty("Accept-Encoding", "identity");

        if (rangeHeader != null && !rangeHeader.isEmpty()) {
            conn.setRequestProperty("Range", rangeHeader);
        }
        if (cookies != null && Http.isDouyinHost(urlStr)) {
            String ck = cookies.headerFor(conn.getURL().getHost());
            if (ck != null && !ck.isEmpty()) {
                conn.setRequestProperty("Cookie", ck);
            }
        }

        if (trackItemId != null) {
            trackUpstream(trackItemId, conn);
        }
        int code;
        try { code = conn.getResponseCode(); }
        catch (IOException error) {
            if (trackItemId != null) untrackUpstream(trackItemId, conn);
            conn.disconnect();
            throw error;
        }
        if (code == 301 || code == 302 || code == 303 || code == 307 || code == 308) {
            String loc = conn.getHeaderField("Location");
            if (trackItemId != null) untrackUpstream(trackItemId, conn);
            conn.disconnect();
            if (loc == null || loc.isEmpty()) return null;
            URL next = new URL(new URL(urlStr), loc);
            return openFollowingRedirects(next.toString(), method, rangeHeader, depth + 1, job, trackItemId);
        }
        return conn;
    }

    private static void writeSimpleStatus(OutputStream out, String status) throws IOException {
        String resp = "HTTP/1.1 " + status + "\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
        out.write(resp.getBytes(StandardCharsets.US_ASCII));
        out.flush();
    }
}
