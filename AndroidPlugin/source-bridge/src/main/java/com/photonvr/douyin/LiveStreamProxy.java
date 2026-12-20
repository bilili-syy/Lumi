package com.photonvr.douyin;

import ink.pengfei.douyin.net.CookieStore;
import ink.pengfei.douyin.net.Http;
import ink.pengfei.douyin.util.Diag;

import java.io.BufferedReader;
import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.io.StringReader;
import java.net.HttpURLConnection;
import java.net.Socket;
import java.net.URL;
import java.net.URLDecoder;
import java.net.URLEncoder;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.util.ArrayList;
import java.util.Collections;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.ExecutorService;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import java.util.zip.GZIPInputStream;

/**
 * In-process loopback HLS proxy mounted under /live/* on LocalStreamProxy's port.
 * - Routes:
 *     GET|HEAD /live/<roomId>/<qualityKey>/index.m3u8
 *     GET|HEAD /live/sub/<roomId>/<token>.m3u8
 *     GET|HEAD /live/seg/<roomId>/<token>
 * - Rewrites relative/absolute segment URIs and URI="..." attributes (EXT-X-MAP, EXT-X-KEY,
 *   EXT-X-MEDIA, EXT-X-I-FRAME-STREAM-INF, etc.) to loopback URLs backed by a bounded LRU token table.
 * - Injects Douyin live headers (Referer, Origin, User-Agent) and sends Douyin cookies strictly
 *   to Douyin domains only (never leaking cookies to unrelated CDN hosts).
 * - Tracks active upstream connections per roomId so concurrent playlist + segment fetches for the
 *   active room never abort each other, while room switches abort only stale rooms' connections.
 */
public final class LiveStreamProxy {
    static final String LIVE_REFERER = "https://live.douyin.com/";
    static final String LIVE_ORIGIN = "https://live.douyin.com";

    private static final int MAX_ROOMS = 128;
    private static final int MAX_TOKENS = 2048;
    private static final int MAX_PLAYLIST_BYTES = 2 * 1024 * 1024;
    private static final int MAX_REDIRECTS = 5;
    private static final int PLAYLIST_CONNECT_TIMEOUT_MS = 3000;
    private static final int PLAYLIST_READ_TIMEOUT_MS = 6000;
    private static final int SEGMENT_CONNECT_TIMEOUT_MS = 5500;
    private static final int SEGMENT_READ_TIMEOUT_MS = 12000;

    private static final Pattern URI_ATTR_PATTERN = Pattern.compile("(^|[:,\\s])URI=\"([^\"]+)\"");

    private static final class RoomStreams {
        final Map<String, String> qualityToUrl;
        final String defaultQuality;

        RoomStreams(Map<String, String> qualityToUrl, String defaultQuality) {
            this.qualityToUrl = qualityToUrl;
            this.defaultQuality = defaultQuality;
        }
    }

    private static final class TokenEntry {
        final String roomId;
        final String upstreamUrl;

        TokenEntry(String roomId, String upstreamUrl) {
            this.roomId = roomId;
            this.upstreamUrl = upstreamUrl;
        }
    }

    private final LocalStreamProxy hostProxy;
    private final CookieStore cookies;

    private final Map<String, RoomStreams> rooms = Collections.synchronizedMap(
            new LinkedHashMap<String, RoomStreams>(64, 0.75f, true) {
                @Override
                protected boolean removeEldestEntry(Map.Entry<String, RoomStreams> eldest) {
                    return size() > MAX_ROOMS;
                }
            });

    private final Map<String, TokenEntry> tokenTable = Collections.synchronizedMap(
            new LinkedHashMap<String, TokenEntry>(256, 0.75f, true) {
                @Override
                protected boolean removeEldestEntry(Map.Entry<String, TokenEntry> eldest) {
                    return size() > MAX_TOKENS;
                }
            });

    private final Map<String, Set<HttpURLConnection>> activeUpstreams =
            new ConcurrentHashMap<String, Set<HttpURLConnection>>();
    private final Set<String> loggedPlaylistRooms =
            Collections.newSetFromMap(new ConcurrentHashMap<String, Boolean>());
    private final Set<String> loggedSegmentRooms =
            Collections.newSetFromMap(new ConcurrentHashMap<String, Boolean>());

    public LiveStreamProxy(LocalStreamProxy hostProxy, CookieStore cookies) {
        this.hostProxy = hostProxy;
        this.cookies = cookies;
    }

    /**
     * Registers (or refreshes) the HLS quality -> upstream URL table for a live room.
     */
    public void registerRoom(String roomId, Map<String, String> hlsQualities, String defaultQuality) {
        if (roomId == null || roomId.isEmpty() || hlsQualities == null || hlsQualities.isEmpty()) {
            return;
        }
        Map<String, String> copy = new LinkedHashMap<String, String>();
        for (Map.Entry<String, String> e : hlsQualities.entrySet()) {
            String k = e.getKey();
            String v = e.getValue();
            if (k != null && !k.isEmpty() && v != null && v.startsWith("http")) {
                copy.put(k, v);
            }
        }
        if (copy.isEmpty()) return;

        String defKey = (defaultQuality != null && copy.containsKey(defaultQuality))
                ? defaultQuality
                : copy.keySet().iterator().next();
        rooms.put(roomId, new RoomStreams(Collections.unmodifiableMap(copy), defKey));
    }

    /**
     * Resolves a loopback HLS playlist URL for a registered room & quality key.
     * Falls back to the room's default quality if qualityKey is empty, "auto", or absent.
     * Returns "" if the room is not registered.
     */
    public String getLocalPlaylistUrl(String roomId, String qualityKey) {
        if (roomId == null || roomId.isEmpty()) return "";
        RoomStreams entry = rooms.get(roomId);
        if (entry == null || entry.qualityToUrl.isEmpty()) return "";

        String chosenKey = resolveQualityKey(entry, qualityKey);
        if (chosenKey.isEmpty()) return "";

        int port;
        try {
            port = hostProxy.ensureStartedAndGetPort();
        } catch (IOException e) {
            String fallback = entry.qualityToUrl.get(chosenKey);
            return fallback != null ? fallback : "";
        }
        if (port <= 0) return "";
        return "http://127.0.0.1:" + port + "/live/" + encodeSeg(roomId) + "/" + encodeSeg(chosenKey) + "/index.m3u8";
    }

    /**
     * Aborts all active /live/ upstream connections belonging to rooms other than keepRoomId.
     * If keepRoomId is null or empty, aborts all live upstream connections.
     * Never aborts sibling .m3u8/.ts connections of keepRoomId.
     */
    public void abortRoomsExcept(String keepRoomId) {
        List<HttpURLConnection> stale = null;
        for (Map.Entry<String, Set<HttpURLConnection>> entry : activeUpstreams.entrySet()) {
            String id = entry.getKey();
            if (keepRoomId != null && !keepRoomId.isEmpty() && keepRoomId.equals(id)) {
                continue;
            }
            Set<HttpURLConnection> conns = entry.getValue();
            if (activeUpstreams.remove(id, conns)) {
                if (stale == null) stale = new ArrayList<HttpURLConnection>();
                stale.addAll(conns);
            }
        }
        if (stale == null || stale.isEmpty()) return;
        final List<HttpURLConnection> detached = stale;
        Runnable closeTask = () -> {
            for (HttpURLConnection conn : detached) {
                try { conn.disconnect(); } catch (Exception ignored) {}
            }
            Diag.i("live-proxy", "aborted stale live upstreams count=" + detached.size()
                    + " keep=" + shortId(keepRoomId));
        };
        ExecutorService pool = hostProxy.getWorkerPool();
        if (pool != null) {
            try {
                pool.execute(closeTask);
                return;
            } catch (java.util.concurrent.RejectedExecutionException ignored) {
                // Proxy shutting down; close synchronously below.
            }
        }
        closeTask.run();
    }

    public void stop() {
        abortRoomsExcept(null);
        rooms.clear();
        tokenTable.clear();
        loggedPlaylistRooms.clear();
        loggedSegmentRooms.clear();
    }

    void handleRequest(Socket sock, String method, String rawPath, String rangeHeader) throws IOException {
        OutputStream out = sock.getOutputStream();
        if (!"GET".equals(method) && !"HEAD".equals(method)) {
            writeSimpleStatus(out, "405 Method Not Allowed");
            return;
        }

        String path = rawPath;
        int qIdx = path.indexOf('?');
        if (qIdx >= 0) path = path.substring(0, qIdx);

        if (path.startsWith("/live/sub/")) {
            String rest = path.substring("/live/sub/".length());
            int slash = rest.indexOf('/');
            if (slash <= 0 || slash + 1 >= rest.length()) {
                writeSimpleStatus(out, "404 Not Found");
                return;
            }
            String roomId = decodeSeg(rest.substring(0, slash));
            String file = rest.substring(slash + 1);
            if (!file.endsWith(".m3u8") || file.length() <= 5) {
                writeSimpleStatus(out, "404 Not Found");
                return;
            }
            String token = file.substring(0, file.length() - 5);
            TokenEntry target = lookupToken(roomId, token);
            if (target == null) {
                writeSimpleStatus(out, "404 Not Found");
                return;
            }
            servePlaylist(out, method, roomId, target.upstreamUrl, null);
            return;
        }

        if (path.startsWith("/live/seg/")) {
            String rest = path.substring("/live/seg/".length());
            int slash = rest.indexOf('/');
            if (slash <= 0 || slash + 1 >= rest.length()) {
                writeSimpleStatus(out, "404 Not Found");
                return;
            }
            String roomId = decodeSeg(rest.substring(0, slash));
            String token = rest.substring(slash + 1);
            if (token.endsWith(".ts") && token.length() > 3) {
                token = token.substring(0, token.length() - 3);
            }
            TokenEntry target = lookupToken(roomId, token);
            if (target == null) {
                writeSimpleStatus(out, "404 Not Found");
                return;
            }
            serveSegment(out, method, roomId, target.upstreamUrl, rangeHeader);
            return;
        }

        if (path.startsWith("/live/")) {
            String rest = path.substring("/live/".length());
            String[] segs = rest.split("/");
            if (segs.length != 3 || !"index.m3u8".equals(segs[2])) {
                writeSimpleStatus(out, "404 Not Found");
                return;
            }
            String roomId = decodeSeg(segs[0]);
            String qualityKey = decodeSeg(segs[1]);
            RoomStreams entry = rooms.get(roomId);
            if (entry == null || entry.qualityToUrl.isEmpty()) {
                writeSimpleStatus(out, "404 Not Found");
                return;
            }
            String chosenKey = resolveQualityKey(entry, qualityKey);
            String upstreamUrl = entry.qualityToUrl.get(chosenKey);
            if (upstreamUrl == null || upstreamUrl.isEmpty()) {
                writeSimpleStatus(out, "404 Not Found");
                return;
            }
            servePlaylist(out, method, roomId, upstreamUrl, entry);
            return;
        }

        writeSimpleStatus(out, "404 Not Found");
    }

    private void servePlaylist(OutputStream out, String method, String roomId, String upstreamUrl,
                               RoomStreams roomStreams) throws IOException {
        List<String> candidates = new ArrayList<String>();
        Set<String> triedHosts = new HashSet<String>();
        candidates.add(upstreamUrl);
        String primaryHost = extractHost(upstreamUrl);
        if (!primaryHost.isEmpty()) {
            triedHosts.add(primaryHost);
        }
        if (roomStreams != null && roomStreams.qualityToUrl != null) {
            for (String altUrl : roomStreams.qualityToUrl.values()) {
                if (altUrl == null || altUrl.isEmpty() || altUrl.equals(upstreamUrl)) continue;
                String altHost = extractHost(altUrl);
                if (!altHost.isEmpty() && triedHosts.add(altHost)) {
                    candidates.add(altUrl);
                }
            }
        }

        boolean headersSent = false;
        for (int i = 0; i < candidates.size(); i++) {
            String candidateUrl = candidates.get(i);
            boolean hasMore = (i + 1 < candidates.size());
            if (i > 0) {
                Diag.w("live-proxy", "playlist failover room=" + shortId(roomId)
                        + " attempt=" + (i + 1) + " host=" + Diag.host(candidateUrl));
            }
            HttpURLConnection conn = null;
            try {
                conn = openFollowingRedirects(roomId, candidateUrl, "GET", null, 0,
                        PLAYLIST_CONNECT_TIMEOUT_MS, PLAYLIST_READ_TIMEOUT_MS);
                if (conn == null) {
                    if (hasMore) continue;
                    writeSimpleStatus(out, "502 Bad Gateway");
                    return;
                }
                int code = conn.getResponseCode();
                if (code == 404 || code == 410) {
                    Diag.w("live-proxy", "playlist http=" + code + " room=" + shortId(roomId) + " host=" + Diag.host(candidateUrl));
                    writeSimpleStatus(out, code == 410 ? "410 Gone" : "404 Not Found");
                    return;
                }
                if (code >= 500 && code < 600 && hasMore) {
                    Diag.w("live-proxy", "playlist http=" + code + " room=" + shortId(roomId)
                            + " host=" + Diag.host(candidateUrl) + " retrying alternate host");
                    continue;
                }
                if (code < 200 || code >= 300) {
                    Diag.w("live-proxy", "playlist http=" + code + " room=" + shortId(roomId) + " host=" + Diag.host(candidateUrl));
                    writeSimpleStatus(out, "502 Bad Gateway");
                    return;
                }

                URL finalBaseUrl = conn.getURL() != null ? conn.getURL() : new URL(candidateUrl);
                String rawText = readPlaylistText(conn);
                int port = hostProxy.getLocalPort();
                String rewritten = rewritePlaylist(rawText, finalBaseUrl, roomId, port);
                byte[] payload = rewritten.getBytes(StandardCharsets.UTF_8);

                if (loggedPlaylistRooms.size() > MAX_ROOMS) loggedPlaylistRooms.clear();
                if (loggedPlaylistRooms.add(roomId)) {
                    Diag.i("live-proxy", "playlist ok room=" + shortId(roomId)
                            + " bytes=" + payload.length + " host=" + Diag.host(finalBaseUrl.toString()));
                }

                StringBuilder hdr = new StringBuilder(192);
                hdr.append("HTTP/1.1 200 OK\r\n");
                hdr.append("Content-Type: application/vnd.apple.mpegurl\r\n");
                hdr.append("Cache-Control: no-cache\r\n");
                hdr.append("Content-Length: ").append(payload.length).append("\r\n");
                hdr.append("Connection: close\r\n\r\n");
                headersSent = true;
                out.write(hdr.toString().getBytes(StandardCharsets.US_ASCII));
                if (!"HEAD".equals(method)) {
                    out.write(payload);
                }
                out.flush();
                return;
            } catch (IOException e) {
                if (headersSent) {
                    return;
                }
                Diag.w("live-proxy", "playlist err room=" + shortId(roomId)
                        + " host=" + Diag.host(candidateUrl) + " " + e.getClass().getSimpleName());
                if (hasMore) {
                    continue;
                }
                try {
                    writeSimpleStatus(out, "502 Bad Gateway");
                } catch (IOException ignored) {}
                return;
            } finally {
                if (conn != null) {
                    untrackUpstream(roomId, conn);
                    conn.disconnect();
                }
            }
        }
    }

    private void serveSegment(OutputStream out, String method, String roomId, String upstreamUrl, String rangeHeader)
            throws IOException {
        HttpURLConnection conn = null;
        boolean headersSent = false;
        try {
            conn = openFollowingRedirects(roomId, upstreamUrl, method, rangeHeader, 0,
                    SEGMENT_CONNECT_TIMEOUT_MS, SEGMENT_READ_TIMEOUT_MS);
            if (conn == null) {
                writeSimpleStatus(out, "502 Bad Gateway");
                return;
            }
            int code = conn.getResponseCode();
            if (code == 404 || code == 410) {
                Diag.w("live-proxy", "seg http=" + code + " room=" + shortId(roomId) + " host=" + Diag.host(upstreamUrl));
                writeSimpleStatus(out, code == 410 ? "410 Gone" : "404 Not Found");
                return;
            }
            if (code < 200 || code >= 300) {
                Diag.w("live-proxy", "seg http=" + code + " room=" + shortId(roomId) + " host=" + Diag.host(upstreamUrl));
                writeSimpleStatus(out, "502 Bad Gateway");
                return;
            }

            String statusMsg = conn.getResponseMessage();
            if (statusMsg == null || statusMsg.isEmpty()) {
                statusMsg = code == 206 ? "Partial Content" : "OK";
            }

            String ct = conn.getContentType();
            if (ct == null || ct.isEmpty()) {
                ct = guessSegmentContentType(upstreamUrl);
            }

            if (loggedSegmentRooms.size() > MAX_ROOMS) loggedSegmentRooms.clear();
            if (loggedSegmentRooms.add(roomId)) {
                Diag.i("live-proxy", "seg ok room=" + shortId(roomId)
                        + " code=" + code + " ct=" + ct + " host=" + Diag.host(upstreamUrl));
            }

            StringBuilder hdr = new StringBuilder(256);
            hdr.append("HTTP/1.1 ").append(code).append(' ').append(statusMsg).append("\r\n");
            hdr.append("Content-Type: ").append(ct).append("\r\n");
            String cl = conn.getHeaderField("Content-Length");
            if (cl != null && !cl.isEmpty()) {
                hdr.append("Content-Length: ").append(cl).append("\r\n");
            }
            String cr = conn.getHeaderField("Content-Range");
            if (cr != null && !cr.isEmpty()) {
                hdr.append("Content-Range: ").append(cr).append("\r\n");
            }
            hdr.append("Cache-Control: no-cache\r\n");
            hdr.append("Connection: close\r\n\r\n");
            out.write(hdr.toString().getBytes(StandardCharsets.US_ASCII));
            headersSent = true;

            if (!"HEAD".equals(method)) {
                try (InputStream in = conn.getInputStream()) {
                    byte[] buf = new byte[32768];
                    int n;
                    while ((n = in.read(buf)) != -1) {
                        out.write(buf, 0, n);
                    }
                }
            }
            out.flush();
        } catch (IOException e) {
            if (!headersSent) {
                Diag.w("live-proxy", "seg err room=" + shortId(roomId) + " " + e.getClass().getSimpleName());
                try {
                    writeSimpleStatus(out, "502 Bad Gateway");
                } catch (IOException ignored) {}
            }
        } finally {
            if (conn != null) {
                untrackUpstream(roomId, conn);
                conn.disconnect();
            }
        }
    }

    private HttpURLConnection openFollowingRedirects(String roomId, String urlStr, String method,
                                                     String rangeHeader, int depth,
                                                     int connectTimeoutMs, int readTimeoutMs) throws IOException {
        if (depth > MAX_REDIRECTS) return null;
        HttpURLConnection conn = (HttpURLConnection) new URL(urlStr).openConnection();
        conn.setInstanceFollowRedirects(false);
        conn.setConnectTimeout(connectTimeoutMs);
        conn.setReadTimeout(readTimeoutMs);
        conn.setRequestMethod("HEAD".equals(method) ? "HEAD" : "GET");
        conn.setRequestProperty("User-Agent", Http.UA);
        conn.setRequestProperty("Referer", LIVE_REFERER);
        conn.setRequestProperty("Origin", LIVE_ORIGIN);
        conn.setRequestProperty("Accept", "*/*");
        conn.setRequestProperty("Accept-Encoding", "identity");

        if (rangeHeader != null && !rangeHeader.isEmpty()) {
            conn.setRequestProperty("Range", rangeHeader);
        }
        if (cookies != null && shouldSendCookies(urlStr)) {
            String ck = cookies.headerFor(urlStr);
            if (ck != null && !ck.isEmpty()) {
                conn.setRequestProperty("Cookie", ck);
            }
        }

        trackUpstream(roomId, conn);
        int code;
        try {
            code = conn.getResponseCode();
        } catch (IOException e) {
            untrackUpstream(roomId, conn);
            conn.disconnect();
            throw e;
        }

        if (code == 301 || code == 302 || code == 303 || code == 307 || code == 308) {
            String loc = conn.getHeaderField("Location");
            untrackUpstream(roomId, conn);
            conn.disconnect();
            if (loc == null || loc.isEmpty()) return null;
            URL next = new URL(new URL(urlStr), loc);
            return openFollowingRedirects(roomId, next.toString(), method, rangeHeader, depth + 1,
                    connectTimeoutMs, readTimeoutMs);
        }
        return conn;
    }

    private String rewritePlaylist(String rawText, URL baseUrl, String roomId, int port) {
        StringBuilder sb = new StringBuilder(rawText.length() + 512);
        BufferedReader br = new BufferedReader(new StringReader(rawText));
        boolean nextUriIsSubPlaylist = false;
        boolean firstLine = true;
        String line;
        try {
            while ((line = br.readLine()) != null) {
                if (firstLine) {
                    firstLine = false;
                    if (!line.isEmpty() && line.charAt(0) == '\uFEFF') {
                        line = line.substring(1);
                    }
                }
                String trimmed = line.trim();
                if (trimmed.isEmpty()) {
                    sb.append('\n');
                    continue;
                }
                if (trimmed.startsWith("#")) {
                    if (trimmed.startsWith("#EXT-X-STREAM-INF:")) {
                        nextUriIsSubPlaylist = true;
                    }
                    if (trimmed.indexOf("URI=\"") >= 0) {
                        boolean forceSub = trimmed.startsWith("#EXT-X-MEDIA:")
                                || trimmed.startsWith("#EXT-X-I-FRAME-STREAM-INF:");
                        sb.append(rewriteUriAttributes(line, baseUrl, roomId, port, forceSub));
                    } else {
                        sb.append(line);
                    }
                    sb.append('\n');
                } else {
                    String resolved = resolveAbsoluteUrl(baseUrl, trimmed);
                    if (resolved == null) {
                        sb.append(line).append('\n');
                    } else {
                        boolean isSub = nextUriIsSubPlaylist || isPlaylistUrl(resolved);
                        sb.append(mintLoopbackUrl(roomId, resolved, isSub, port)).append('\n');
                    }
                    nextUriIsSubPlaylist = false;
                }
            }
        } catch (IOException ignored) {
            // StringReader does not throw IOException
        }
        return sb.toString();
    }

    private String rewriteUriAttributes(String line, URL baseUrl, String roomId, int port, boolean forceSub) {
        Matcher m = URI_ATTR_PATTERN.matcher(line);
        StringBuffer out = new StringBuffer(line.length() + 64);
        while (m.find()) {
            String prefix = m.group(1);
            String rawUri = m.group(2);
            if (rawUri == null || rawUri.isEmpty() || rawUri.startsWith("data:")) {
                m.appendReplacement(out, Matcher.quoteReplacement(m.group(0)));
                continue;
            }
            String resolved = resolveAbsoluteUrl(baseUrl, rawUri);
            if (resolved == null) {
                m.appendReplacement(out, Matcher.quoteReplacement(m.group(0)));
                continue;
            }
            boolean isSub = forceSub || isPlaylistUrl(resolved);
            String rewritten = mintLoopbackUrl(roomId, resolved, isSub, port);
            m.appendReplacement(out, Matcher.quoteReplacement(prefix + "URI=\"" + rewritten + "\""));
        }
        m.appendTail(out);
        return out.toString();
    }

    private String mintLoopbackUrl(String roomId, String upstreamUrl, boolean isSubPlaylist, int port) {
        String token = computeToken(roomId, upstreamUrl);
        tokenTable.put(token, new TokenEntry(roomId, upstreamUrl));
        String encodedRoom = encodeSeg(roomId);
        if (isSubPlaylist) {
            return "http://127.0.0.1:" + port + "/live/sub/" + encodedRoom + "/" + token + ".m3u8";
        }
        return "http://127.0.0.1:" + port + "/live/seg/" + encodedRoom + "/" + token + ".ts";
    }

    private TokenEntry lookupToken(String roomId, String token) {
        if (roomId == null || roomId.isEmpty() || token == null || token.isEmpty()) return null;
        TokenEntry entry = tokenTable.get(token);
        if (entry == null || !roomId.equals(entry.roomId)) return null;
        return entry;
    }

    private void trackUpstream(String roomId, HttpURLConnection conn) {
        if (roomId == null || roomId.isEmpty() || conn == null) return;
        activeUpstreams.compute(roomId, (key, set) -> {
            if (set == null) {
                set = Collections.newSetFromMap(new ConcurrentHashMap<HttpURLConnection, Boolean>());
            }
            set.add(conn);
            return set;
        });
    }

    private void untrackUpstream(String roomId, HttpURLConnection conn) {
        if (roomId == null || roomId.isEmpty() || conn == null) return;
        activeUpstreams.computeIfPresent(roomId, (key, set) -> {
            set.remove(conn);
            return set.isEmpty() ? null : set;
        });
    }

    private static String extractHost(String urlStr) {
        if (urlStr == null || urlStr.isEmpty()) return "";
        try {
            String host = new URL(urlStr).getHost();
            return host == null ? "" : host.toLowerCase(Locale.ROOT);
        } catch (Exception ignored) {
            return "";
        }
    }

    static boolean shouldSendCookies(String urlStr) {
        if (urlStr == null || urlStr.isEmpty()) return false;
        try {
            String host = new URL(urlStr).getHost();
            if (host == null || host.isEmpty()) return false;
            String h = host.toLowerCase(Locale.ROOT);
            return h.equals("douyin.com") || h.endsWith(".douyin.com")
                    || h.equals("iesdouyin.com") || h.endsWith(".iesdouyin.com");
        } catch (Exception ignored) {
            return false;
        }
    }

    private static String resolveQualityKey(RoomStreams entry, String qualityKey) {
        if (qualityKey != null && !qualityKey.isEmpty() && !"auto".equalsIgnoreCase(qualityKey)) {
            if (entry.qualityToUrl.containsKey(qualityKey)) {
                return qualityKey;
            }
        }
        if (entry.defaultQuality != null && entry.qualityToUrl.containsKey(entry.defaultQuality)) {
            return entry.defaultQuality;
        }
        return entry.qualityToUrl.isEmpty() ? "" : entry.qualityToUrl.keySet().iterator().next();
    }

    private static String readPlaylistText(HttpURLConnection conn) throws IOException {
        InputStream raw = conn.getInputStream();
        if (raw == null) return "";
        String enc = conn.getContentEncoding();
        InputStream in = (enc != null && enc.toLowerCase(Locale.ROOT).contains("gzip"))
                ? new GZIPInputStream(raw) : raw;
        try (InputStream stream = in) {
            ByteArrayOutputStream bos = new ByteArrayOutputStream(4096);
            byte[] buf = new byte[8192];
            int total = 0;
            int n;
            while ((n = stream.read(buf)) != -1) {
                total += n;
                if (total > MAX_PLAYLIST_BYTES) {
                    throw new IOException("HLS playlist exceeded maximum size");
                }
                bos.write(buf, 0, n);
            }
            return new String(bos.toByteArray(), StandardCharsets.UTF_8);
        }
    }

    private static String resolveAbsoluteUrl(URL baseUrl, String rawUri) {
        try {
            URL resolved = new URL(baseUrl, rawUri);
            String proto = resolved.getProtocol();
            if (!"http".equalsIgnoreCase(proto) && !"https".equalsIgnoreCase(proto)) {
                return null;
            }
            return resolved.toString();
        } catch (Exception ignored) {
            return null;
        }
    }

    private static boolean isPlaylistUrl(String urlStr) {
        try {
            String path = new URL(urlStr).getPath();
            if (path == null) return false;
            String lower = path.toLowerCase(Locale.ROOT);
            return lower.endsWith(".m3u8") || lower.endsWith(".m3u");
        } catch (Exception ignored) {
            return false;
        }
    }

    private static String guessSegmentContentType(String urlStr) {
        try {
            String path = new URL(urlStr).getPath();
            if (path != null) {
                String lower = path.toLowerCase(Locale.ROOT);
                if (lower.endsWith(".ts")) return "video/mp2t";
                if (lower.endsWith(".m4s") || lower.endsWith(".mp4")) return "video/mp4";
                if (lower.endsWith(".aac")) return "audio/aac";
            }
        } catch (Exception ignored) {}
        return "application/octet-stream";
    }

    private static String computeToken(String roomId, String upstreamUrl) {
        try {
            MessageDigest md = MessageDigest.getInstance("SHA-256");
            md.update(roomId.getBytes(StandardCharsets.UTF_8));
            md.update((byte) '\n');
            byte[] digest = md.digest(upstreamUrl.getBytes(StandardCharsets.UTF_8));
            StringBuilder sb = new StringBuilder(24);
            for (int i = 0; i < 12 && i < digest.length; i++) {
                int b = digest[i] & 0xff;
                sb.append(Character.forDigit((b >>> 4) & 0xf, 16));
                sb.append(Character.forDigit(b & 0xf, 16));
            }
            return sb.toString();
        } catch (Exception e) {
            return Integer.toHexString((roomId + "\n" + upstreamUrl).hashCode());
        }
    }

    private static String encodeSeg(String s) {
        try {
            return URLEncoder.encode(s, "UTF-8").replace("+", "%20");
        } catch (Exception e) {
            return s;
        }
    }

    private static String decodeSeg(String s) {
        try {
            return URLDecoder.decode(s, "UTF-8");
        } catch (Exception e) {
            return s;
        }
    }

    private static String shortId(String id) {
        return id == null || id.isEmpty() ? "-" : (id.length() > 6 ? id.substring(id.length() - 6) : id);
    }

    private static void writeSimpleStatus(OutputStream out, String status) throws IOException {
        String resp = "HTTP/1.1 " + status + "\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
        out.write(resp.getBytes(StandardCharsets.US_ASCII));
        out.flush();
    }
}
