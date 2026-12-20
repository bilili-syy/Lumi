package com.photonvr.douyin;

import ink.pengfei.douyin.model.LiveRoom;
import ink.pengfei.douyin.net.CookieStore;
import ink.pengfei.douyin.net.DouyinApi;
import ink.pengfei.douyin.net.LiveDanmakuClient;
import ink.pengfei.douyin.util.Diag;

import org.json.JSONArray;
import org.json.JSONObject;

import java.net.URL;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.atomic.AtomicInteger;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

/**
 * Live-streaming JNI implementation backing DouyinUnityBridge's live methods.
 * - Produces strictly UnityEngine.JsonUtility-compatible JSON (arrays only, no dynamic maps).
 * - Prefers HLS streams exclusively (never exposes FLV to Unity VideoPlayer).
 * - Manages LiveDanmakuClient lifecycle cleanly across room switches, logout, and shutdown.
 */
final class DouyinLiveBridge {

    private static final String[] QUALITY_DISPLAY_ORDER = {
            "4K", "4k", "uhd_4k",
            "2K", "2k", "qhd",
            "ORIGIN", "ORIGION", "origin", "origion",
            "FULL_HD1", "FULL_HD", "uhd", "fhd",
            "HD1", "hd",
            "SD2",
            "SD1", "sd",
            "ld"
    };

    private static final String[] DEFAULT_QUALITY_PREFER = {
            "4K", "4k", "uhd_4k",
            "2K", "2k", "qhd",
            "ORIGIN", "ORIGION", "origin", "origion",
            "FULL_HD1", "FULL_HD", "uhd", "fhd",
            "HD1", "hd",
            "SD2",
            "SD1", "sd",
            "ld"
    };

    private static final Pattern LIVE_URL_RID_PATTERN =
            Pattern.compile("live\\.douyin\\.com/([0-9]{4,22})");

    private final DouyinApi api;
    private final CookieStore cookieStore;
    private final LiveStreamProxy liveProxy;
    private final Runnable beforeSearchHook;
    private final ExecutorService liveExecutor;
    private final AtomicInteger liveFeedCursor = new AtomicInteger(0);

    private final Object danmakuLock = new Object();
    private volatile LiveDanmakuClient activeDanmaku;
    private volatile String activeDanmakuRoomId = "";

    DouyinLiveBridge(DouyinApi api, CookieStore cookieStore, LiveStreamProxy liveProxy) {
        this(api, cookieStore, liveProxy, null);
    }

    DouyinLiveBridge(DouyinApi api, CookieStore cookieStore, LiveStreamProxy liveProxy, Runnable beforeSearchHook) {
        this.api = api;
        this.cookieStore = cookieStore;
        this.liveProxy = liveProxy;
        this.beforeSearchHook = beforeSearchHook;
        this.liveExecutor = Executors.newFixedThreadPool(2, r -> {
            Thread t = new Thread(r, "PhotonVR-DouyinLive");
            t.setDaemon(true);
            return t;
        });
    }

    void fetchLiveFeedAsync(final int count, final boolean reset, final DouyinUnityBridge.JsonCallback callback) {
        liveExecutor.execute(() -> {
            JSONObject out = newBaseResponse();
            try {
                int safeCount = Math.max(4, Math.min(count <= 0 ? 12 : count, 30));
                if (reset) {
                    api.resetLiveOffsets();
                    liveFeedCursor.set(0);
                }
                List<LiveRoom> rooms = api.liveFeed(safeCount);
                JSONArray serialized = serializeRooms(rooms, false);
                int next = liveFeedCursor.addAndGet(rooms == null ? 0 : rooms.size());
                out.put("ok", true);
                out.put("rooms", serialized);
                out.put("hasMore", serialized.length() > 0);
                out.put("nextCursor", serialized.length() > 0 ? String.valueOf(next) : "");
            } catch (Exception e) {
                putError(out, "推荐直播加载失败: " + safeError(e), false, false);
            }
            deliver(callback, out);
        });
    }

    void fetchFollowingLiveAsync(final int offset, final int count, final DouyinUnityBridge.JsonCallback callback) {
        final int safeOffset = Math.max(0, offset);
        final int session = api.loginSessionVersion();
        liveExecutor.execute(() -> {
            JSONObject out = newBaseResponse();
            try {
                if (session == 0 || !api.loggedIn()) {
                    putError(out, "请先登录抖音", true, false);
                    deliver(callback, out);
                    return;
                }
                DouyinApi.FollowingLivePage page = api.followingLivePage(safeOffset);
                if (session != api.loginSessionVersion()) {
                    putError(out, "登录状态已变化，请重试", !api.loggedIn(), false);
                    deliver(callback, out);
                    return;
                }
                JSONArray serialized = serializeRooms(page != null ? page.rooms : null, true);
                out.put("ok", true);
                out.put("rooms", serialized);
                out.put("hasMore", page != null && page.hasMore);
                out.put("nextCursor", page != null ? String.valueOf(page.nextOffset) : "");
            } catch (DouyinApi.FollowingLiveException e) {
                String msg = safeError(e);
                boolean authExpired = !api.loggedIn() || msg.contains("登录");
                putError(out, msg, authExpired, false);
            } catch (Exception e) {
                boolean authExpired = !api.loggedIn();
                putError(out, "关注直播加载失败: " + safeError(e), authExpired, false);
            }
            deliver(callback, out);
        });
    }

    void enterLiveRoomAsync(final String webRid, final DouyinUnityBridge.JsonCallback callback) {
        final String cleanRid = webRid == null ? "" : webRid.trim();
        liveExecutor.execute(() -> {
            JSONObject out = newBaseResponse();
            try {
                LiveRoom room = api.liveRoom(cleanRid);
                if (room == null) {
                    putError(out, "主播已下播或直播间暂不可用", false, true);
                    deliver(callback, out);
                    return;
                }
                JSONObject roomObj = serializeSingleRoom(room, false);
                if (roomObj == null) {
                    putError(out, "当前直播间暂无可用的 HLS 播放流", false, false);
                    deliver(callback, out);
                    return;
                }
                JSONArray arr = new JSONArray();
                arr.put(roomObj);
                out.put("ok", true);
                out.put("rooms", arr);
                out.put("hasMore", false);
                out.put("nextCursor", "");
            } catch (Exception e) {
                putError(out, "进入直播间失败: " + safeError(e), false, false);
            }
            deliver(callback, out);
        });
    }

    void searchLiveAsync(final String keyword, final int offset, final int count,
                         final DouyinUnityBridge.JsonCallback callback) {
        final String cleanKw = keyword == null ? "" : keyword.trim();
        final int safeOffset = Math.max(0, offset);
        final int safeCount = Math.max(6, Math.min(count <= 0 ? 12 : count, 20));
        final int session = api.loginSessionVersion();
        liveExecutor.execute(() -> {
            JSONObject out = newBaseResponse();
            try {
                if (cleanKw.isEmpty()) {
                    out.put("ok", true);
                    deliver(callback, out);
                    return;
                }

                // Direct room-ID / live.douyin.com/<rid> lookup bypasses keyword search WAF cleanly.
                String directRid = extractDirectLiveWebRid(cleanKw);
                boolean explicitUrl = cleanKw.contains("live.douyin.com/");
                if (safeOffset == 0 && !directRid.isEmpty()) {
                    try {
                        LiveRoom directRoom = api.liveRoom(directRid);
                        if (directRoom != null) {
                            JSONObject roomObj = serializeSingleRoom(directRoom, true);
                            if (roomObj != null) {
                                JSONArray arr = new JSONArray();
                                arr.put(roomObj);
                                out.put("ok", true);
                                out.put("rooms", arr);
                                out.put("hasMore", false);
                                out.put("nextCursor", "");
                                deliver(callback, out);
                                return;
                            }
                        } else if (explicitUrl) {
                            putError(out, "主播已下播或直播间暂不可用", false, true, false);
                            deliver(callback, out);
                            return;
                        }
                    } catch (Exception directErr) {
                        if (explicitUrl) {
                            putError(out, "进入直播间失败: " + safeError(directErr), false, false, false);
                            deliver(callback, out);
                            return;
                        }
                    }
                }

                if (beforeSearchHook != null) {
                    try {
                        beforeSearchHook.run();
                    } catch (Throwable ignored) {
                    }
                }

                DouyinApi.LiveSearchPageResult res = api.searchLive(cleanKw, safeOffset, safeCount);
                if (session != api.loginSessionVersion()) {
                    putError(out, "登录状态已变化，请重试", !api.loggedIn(), false, false);
                    deliver(callback, out);
                    return;
                }
                if (res.loginRequired) {
                    putError(out, "请先登录抖音后再搜索直播", !api.loggedIn(), false, false);
                    deliver(callback, out);
                    return;
                }
                if (res.verificationRequired) {
                    long cd = api.searchCooldownRemainingSec();
                    String msg = cd > 0
                            ? ("搜索触发抖音安全验证，请约 " + cd + " 秒后再试，或输入直播间号直达")
                            : "搜索触发抖音安全验证，请稍后再试或输入直播间号直达";
                    putError(out, msg, false, false, true);
                    deliver(callback, out);
                    return;
                }
                if (res.httpStatus < 200 || res.httpStatus >= 300 || res.statusCode != 0) {
                    putError(out, "直播搜索暂不可用，请稍后重试", false, false, false);
                    deliver(callback, out);
                    return;
                }
                JSONArray serialized = serializeRooms(res.rooms, true);
                out.put("ok", true);
                out.put("rooms", serialized);
                out.put("hasMore", res.hasMore && res.nextOffset > safeOffset);
                out.put("nextCursor", res.hasMore ? String.valueOf(res.nextOffset) : "");
            } catch (Exception e) {
                putError(out, "直播搜索失败: " + safeError(e), false, false, false);
            }
            deliver(callback, out);
        });
    }

    static String extractDirectLiveWebRid(String query) {
        if (query == null) return "";
        String q = query.trim();
        if (q.isEmpty()) return "";
        if (q.matches("[0-9]{4,22}")) return q;
        Matcher m = LIVE_URL_RID_PATTERN.matcher(q);
        if (m.find()) return m.group(1);
        return "";
    }

    String resolveLiveStreamUrl(String roomId, String qualityKey) {
        if (roomId == null || roomId.isEmpty()) return "";
        return liveProxy.getLocalPlaylistUrl(roomId, qualityKey);
    }

    void startLiveDanmaku(String roomId, String webRid, final DouyinUnityBridge.JsonCallback onChatMessage) {
        final String cleanRoomId = roomId == null ? "" : roomId.trim();
        final String cleanWebRid = webRid == null ? "" : webRid.trim();
        synchronized (danmakuLock) {
            stopDanmakuLocked();
            if (cleanRoomId.isEmpty() || onChatMessage == null) {
                return;
            }
            final LiveDanmakuClient[] holder = new LiveDanmakuClient[1];
            LiveDanmakuClient client = new LiveDanmakuClient(cleanRoomId, cleanWebRid, cookieStore,
                    (nick, content) -> {
                        if (activeDanmaku != holder[0]) return;
                        if (content == null || content.trim().isEmpty()) return;
                        try {
                            JSONObject msg = new JSONObject();
                            msg.put("roomId", cleanRoomId);
                            msg.put("nick", nick != null ? nick : "");
                            msg.put("text", content);
                            msg.put("tsMs", System.currentTimeMillis());
                            onChatMessage.onResult(msg.toString());
                        } catch (Exception ignored) {
                        }
                    });
            holder[0] = client;
            activeDanmaku = client;
            activeDanmakuRoomId = cleanRoomId;
            client.start();
        }
    }

    void stopLiveDanmaku() {
        synchronized (danmakuLock) {
            stopDanmakuLocked();
        }
    }

    void setActiveLiveRoomId(String roomId) {
        String keep = roomId == null ? "" : roomId.trim();
        liveProxy.abortRoomsExcept(keep.isEmpty() ? null : keep);
        synchronized (danmakuLock) {
            if (activeDanmaku != null && (keep.isEmpty() || !keep.equals(activeDanmakuRoomId))) {
                stopDanmakuLocked();
            }
        }
    }

    void onLogout() {
        stopLiveDanmaku();
        liveProxy.abortRoomsExcept(null);
        liveFeedCursor.set(0);
    }

    void shutdown() {
        stopLiveDanmaku();
        liveProxy.stop();
        liveExecutor.shutdownNow();
    }

    private void stopDanmakuLocked() {
        LiveDanmakuClient prev = activeDanmaku;
        activeDanmaku = null;
        activeDanmakuRoomId = "";
        if (prev != null) {
            try {
                prev.stop();
            } catch (Exception ignored) {
            }
        }
    }

    private JSONArray serializeRooms(List<LiveRoom> rooms, boolean allowNeedsResolve) throws Exception {
        JSONArray arr = new JSONArray();
        if (rooms == null) return arr;
        for (LiveRoom room : rooms) {
            JSONObject obj = serializeSingleRoom(room, allowNeedsResolve);
            if (obj != null) arr.put(obj);
        }
        return arr;
    }

    private JSONObject serializeSingleRoom(LiveRoom room, boolean allowNeedsResolve) throws Exception {
        if (room == null) return null;
        String roomId = nonNull(room.id);
        String webRid = nonNull(room.webRid);
        Map<String, String> hlsQualities = extractOrderedHlsQualities(room);

        boolean hasHls = !roomId.isEmpty() && !hlsQualities.isEmpty();
        boolean needsResolve = !hasHls;
        if (needsResolve) {
            if (!allowNeedsResolve || webRid.isEmpty()) {
                return null;
            }
        }

        String defaultQuality = "";
        String streamUrl = "";
        JSONArray qualitiesArr = new JSONArray();

        if (hasHls) {
            defaultQuality = pickDefaultQuality(hlsQualities);
            liveProxy.registerRoom(roomId, hlsQualities, defaultQuality);
            for (Map.Entry<String, String> e : hlsQualities.entrySet()) {
                String key = e.getKey();
                String localUrl = liveProxy.getLocalPlaylistUrl(roomId, key);
                if (localUrl.isEmpty()) continue;
                JSONObject q = new JSONObject();
                q.put("key", key);
                q.put("label", qualityLabel(room, key));
                q.put("url", localUrl);
                qualitiesArr.put(q);
                if (key.equals(defaultQuality)) {
                    streamUrl = localUrl;
                }
            }
            if (streamUrl.isEmpty() && qualitiesArr.length() > 0) {
                JSONObject first = qualitiesArr.optJSONObject(0);
                if (first != null) {
                    defaultQuality = first.optString("key", defaultQuality);
                    streamUrl = first.optString("url", "");
                }
            }
            Diag.i("live-feed", "room=" + shortId(roomId)
                    + " defaultQuality=" + defaultQuality
                    + " qualities=" + hlsQualities.keySet());
        }

        String author = nonNull(room.nick);
        String title = nonNull(room.title);
        if (title.isEmpty()) title = author;

        JSONObject obj = new JSONObject();
        obj.put("roomId", roomId);
        obj.put("webRid", webRid);
        obj.put("title", title);
        obj.put("author", author);
        obj.put("authorUid", nonNull(room.ownerId));
        obj.put("authorSecUid", nonNull(room.ownerSecUid));
        obj.put("avatar", nonNull(room.avatar));
        obj.put("cover", nonNull(room.cover));
        obj.put("viewers", Math.max(0L, room.viewers));
        obj.put("needsResolve", needsResolve);
        obj.put("defaultQuality", defaultQuality);
        obj.put("streamUrl", streamUrl);
        obj.put("qualities", qualitiesArr);
        return obj;
    }

    static Map<String, String> extractOrderedHlsQualities(LiveRoom room) {
        Map<String, String> ordered = new LinkedHashMap<String, String>();
        if (room == null) return ordered;

        if (room.hlsMap != null && !room.hlsMap.isEmpty()) {
            Set<String> seenLabels = new HashSet<String>();
            Set<String> seenUrls = new HashSet<String>();
            for (String preferred : QUALITY_DISPLAY_ORDER) {
                String actualKey = findMapKey(room.hlsMap, preferred);
                if (actualKey == null || ordered.containsKey(actualKey)) continue;
                String url = room.hlsMap.get(actualKey);
                if (!isUsableHlsUrl(url)) continue;
                String label = qualityLabel(room, actualKey);
                String normUrl = normalizeHlsUrlForDedup(url);
                if (!seenLabels.contains(label) && !seenUrls.contains(normUrl)) {
                    seenLabels.add(label);
                    seenUrls.add(normUrl);
                    ordered.put(actualKey, url);
                }
            }
            for (Map.Entry<String, String> e : room.hlsMap.entrySet()) {
                String k = e.getKey();
                String v = e.getValue();
                if (k == null || k.isEmpty() || "ao".equalsIgnoreCase(k)
                        || ordered.containsKey(k) || !isUsableHlsUrl(v)) {
                    continue;
                }
                String label = qualityLabel(room, k);
                String normUrl = normalizeHlsUrlForDedup(v);
                if (!seenLabels.contains(label) && !seenUrls.contains(normUrl)) {
                    seenLabels.add(label);
                    seenUrls.add(normUrl);
                    ordered.put(k, v);
                }
            }
        }

        if (ordered.isEmpty() && isUsableHlsUrl(room.hlsUrl)) {
            ordered.put("HD1", room.hlsUrl);
        }
        return ordered;
    }

    private static String findMapKey(Map<String, String> map, String target) {
        if (map.containsKey(target)) return target;
        for (String k : map.keySet()) {
            if (k != null && k.equalsIgnoreCase(target)) return k;
        }
        return null;
    }

    static String normalizeHlsUrlForDedup(String url) {
        if (url == null) return "";
        String trimmed = url.trim();
        if (trimmed.isEmpty()) return "";
        try {
            URL u = new URL(trimmed);
            String host = u.getHost();
            if (host == null || host.isEmpty()) return trimmed;
            host = host.toLowerCase(Locale.ROOT);
            int port = u.getPort();
            String proto = u.getProtocol() == null ? "" : u.getProtocol().toLowerCase(Locale.ROOT);
            boolean defaultPort = port < 0
                    || ("http".equals(proto) && port == 80)
                    || ("https".equals(proto) && port == 443);
            StringBuilder sb = new StringBuilder();
            sb.append(host);
            if (!defaultPort) {
                sb.append(':').append(port);
            }
            String path = u.getPath();
            sb.append(path == null || path.isEmpty() ? "/" : path);
            String query = u.getQuery();
            if (query != null && !query.isEmpty()) {
                sb.append('?').append(query);
            }
            return sb.toString();
        } catch (Exception ignored) {
            return trimmed;
        }
    }

    static String pickDefaultQuality(Map<String, String> orderedHls) {
        if (orderedHls == null || orderedHls.isEmpty()) return "";
        for (String key : DEFAULT_QUALITY_PREFER) {
            if (orderedHls.containsKey(key)) return key;
        }
        for (String key : DEFAULT_QUALITY_PREFER) {
            for (String existing : orderedHls.keySet()) {
                if (existing != null && existing.equalsIgnoreCase(key)) return existing;
            }
        }
        return orderedHls.keySet().iterator().next();
    }

    static String qualityLabel(LiveRoom room, String key) {
        String base = qualityLabel(key);
        if (room != null && key != null && base.equals(key) && room.qualityNames != null) {
            String mapped = room.qualityNames.get(key);
            if (mapped != null && !mapped.isEmpty()) {
                return mapped;
            }
        }
        return base;
    }

    static String qualityLabel(String key) {
        if (key == null || key.isEmpty()) return "";
        String upper = key.toUpperCase(Locale.US);
        switch (upper) {
            case "4K":
            case "UHD_4K":
                return "4K";
            case "2K":
            case "QHD":
                return "2K";
            case "ORIGIN":
            case "ORIGION":
                return "原画";
            case "FULL_HD1":
            case "FULL_HD":
            case "UHD":
            case "FHD":
                return "蓝光";
            case "HD1":
            case "HD":
                return "超清";
            case "SD2":
                return "高清";
            case "SD1":
            case "SD":
                return "标清";
            case "LD":
                return "流畅";
            default:
                return key;
        }
    }

    private static boolean isUsableHlsUrl(String url) {
        if (url == null || !url.startsWith("http")) return false;
        try {
            String path = new URL(url).getPath();
            if (path != null && path.toLowerCase(Locale.ROOT).endsWith(".flv")) {
                return false;
            }
        } catch (Exception ignored) {
            return false;
        }
        return true;
    }

    private static JSONObject newBaseResponse() {
        JSONObject out = new JSONObject();
        try {
            out.put("ok", false);
            out.put("error", "");
            out.put("authExpired", false);
            out.put("verificationRequired", false);
            out.put("ended", false);
            out.put("hasMore", false);
            out.put("nextCursor", "");
            out.put("rooms", new JSONArray());
        } catch (Exception ignored) {
        }
        return out;
    }

    private static void putError(JSONObject out, String msg, boolean authExpired, boolean ended) {
        putError(out, msg, authExpired, ended, false);
    }

    private static void putError(JSONObject out, String msg, boolean authExpired, boolean ended,
                                 boolean verificationRequired) {
        try {
            out.put("ok", false);
            out.put("error", msg != null ? msg : "");
            out.put("authExpired", authExpired);
            out.put("verificationRequired", verificationRequired);
            out.put("ended", ended);
            out.put("hasMore", false);
            out.put("nextCursor", "");
            if (!out.has("rooms")) out.put("rooms", new JSONArray());
        } catch (Exception ignored) {
        }
    }

    private static String nonNull(String s) {
        return s == null ? "" : s;
    }

    private static String shortId(String id) {
        return id == null || id.isEmpty() ? "-" : (id.length() > 6 ? id.substring(id.length() - 6) : id);
    }

    private static String safeError(Throwable t) {
        String m = t.getMessage();
        return (m == null || m.isEmpty()) ? t.getClass().getSimpleName() : m;
    }

    private static void deliver(DouyinUnityBridge.JsonCallback cb, JSONObject payload) {
        if (cb != null) {
            cb.onResult(payload.toString());
        }
    }
}
