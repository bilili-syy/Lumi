package com.photonvr.douyin;

import android.content.Context;
import ink.pengfei.douyin.App;
import ink.pengfei.douyin.model.Aweme;
import ink.pengfei.douyin.model.CommentItem;
import ink.pengfei.douyin.model.Friend;
import ink.pengfei.douyin.model.UserProfile;
import ink.pengfei.douyin.net.CookieStore;
import ink.pengfei.douyin.net.DouyinApi;
import ink.pengfei.douyin.util.Diag;

import org.json.JSONArray;
import org.json.JSONObject;

import java.util.ArrayList;
import java.util.Collections;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/**
 * Thread-safe Unity Android bridge for personal-use Douyin playback on Meta Quest & PICO.
 * All network calls execute off Unity's main thread and return sanitized JSON payloads.
 * Never logs cookies, tokens, or raw user comments.
 */
public final class DouyinUnityBridge {

    public interface JsonCallback {
        void onResult(String jsonPayload);
    }

    private static final Object INIT_LOCK = new Object();
    private static volatile DouyinUnityBridge instance;

    private final CookieStore cookieStore;
    private final DouyinApi api;
    private final VideoCacheManager videoCache;
    private final LocalStreamProxy streamProxy;
    private final LoginCompanionServer loginCompanion;
    private final ExecutorService executor;
    private final ExecutorService browseExecutor;
    private final ExecutorService resolveExecutor;
    private final Set<String> seenFeedIds = Collections.synchronizedSet(new HashSet<String>());
    private final Map<String, Aweme> awemeCache = new ConcurrentHashMap<String, Aweme>();
    private volatile int feedRefreshIndex = 1;
    private volatile JSONObject pendingMfaData;
    private volatile String pendingMfaToken = "";

    private DouyinUnityBridge(Context context) {
        Context appCtx = context.getApplicationContext();
        App.init(appCtx);
        Diag.init(appCtx);
        this.cookieStore = new CookieStore(appCtx);
        this.api = new DouyinApi(this.cookieStore);
        this.videoCache = new VideoCacheManager(appCtx, this.cookieStore);
        this.streamProxy = new LocalStreamProxy(this.cookieStore, this.videoCache);
        this.loginCompanion = new LoginCompanionServer(this);
        this.executor = Executors.newFixedThreadPool(4, r -> {
            Thread t = new Thread(r, "PhotonVR-DouyinApi");
            t.setDaemon(true);
            return t;
        });
        this.browseExecutor = Executors.newFixedThreadPool(3, r -> {
            Thread t = new Thread(r, "PhotonVR-DouyinBrowse");
            t.setDaemon(true);
            return t;
        });
        this.resolveExecutor = Executors.newFixedThreadPool(2, r -> {
            Thread t = new Thread(r, "PhotonVR-DouyinResolve");
            t.setDaemon(true);
            return t;
        });
        // Round 3 Stage B privacy: NEVER auto-start LAN companion HTTP server at app startup!
        // It starts strictly on-demand via startLoginCompanion() only when user explicitly chooses companion login.
    }

    public static DouyinUnityBridge init(Context context) {
        if (instance == null) {
            synchronized (INIT_LOCK) {
                if (instance == null) {
                    instance = new DouyinUnityBridge(context);
                }
            }
        }
        return instance;
    }

    public static DouyinUnityBridge get() {
        return instance;
    }

    public boolean isLoggedIn() {
        return api.loggedIn();
    }

    public String getAccountSummaryJson() {
        try {
            JSONObject obj = new JSONObject();
            boolean loggedIn = api.loggedIn();
            obj.put("loggedIn", loggedIn);
            String name = App.get() != null && App.get().store() != null
                    ? App.get().store().getAccountName() : "";
            obj.put("nickname", name);
            String idSeed = "";
            if (loggedIn) {
                String secUid = api.selfSecUid();
                if (secUid != null && !secUid.isEmpty()) idSeed = "sec:" + secUid;
                else if (name != null && !name.isEmpty()) idSeed = "name:" + name;
            }
            obj.put("identityHash", idSeed.isEmpty() ? "" : sha256Short("photonvr.id:" + idSeed));
            return obj.toString();
        } catch (Exception e) {
            return "{\"loggedIn\":false,\"nickname\":\"\",\"identityHash\":\"\"}";
        }
    }

    private static String sha256Short(String input) {
        try {
            java.security.MessageDigest md = java.security.MessageDigest.getInstance("SHA-256");
            byte[] hash = md.digest(input.getBytes(java.nio.charset.StandardCharsets.UTF_8));
            StringBuilder sb = new StringBuilder(16);
            for (int i = 0; i < 8 && i < hash.length; i++) {
                sb.append(String.format(java.util.Locale.US, "%02x", hash[i] & 0xff));
            }
            return sb.toString();
        } catch (Exception e) {
            return "";
        }
    }

    public void logout() {
        seenFeedIds.clear();
        awemeCache.clear();
        feedRefreshIndex = 1;
        api.logout();
    }

    public void resetFeedSession() {
        seenFeedIds.clear();
        feedRefreshIndex = 1;
    }

    public void requestQrCodeAsync(final JsonCallback callback) {
        executor.execute(() -> {
            JSONObject out = new JSONObject();
            try {
                api.bootstrapQuick();
                JSONObject qr = api.getQrCode();
                out.put("ok", qr != null && !qr.optString("token", "").isEmpty());
                if (qr != null) {
                    out.put("token", qr.optString("token", ""));
                    out.put("qrcodeUrl", qr.optString("qrcode_index_url", qr.optString("qrcode", "")));
                    out.put("qrcodeBase64", qr.optString("qrcode", ""));
                    out.put("expireTime", qr.optLong("expire_time", 120));
                }
            } catch (Exception e) {
                putError(out, "获取二维码失败: " + safeError(e));
            }
            deliver(callback, out);
        });
    }

    public void startLoginCompanion() {
        loginCompanion.start();
    }

    public void stopLoginCompanion() {
        loginCompanion.stop();
    }

    public boolean isLoginCompanionRunning() {
        return loginCompanion.isRunning();
    }

    public String getLoginCompanionUrl() {
        return loginCompanion.isRunning() ? loginCompanion.getCompanionUrl() : "";
    }

    public void sendSmsLoginCodeAsync(final String mobile, final JsonCallback callback) {
        executor.execute(() -> {
            JSONObject out = new JSONObject();
            try {
                api.bootstrapQuick();
                out = api.sendSmsLoginCode(mobile);
            } catch (Exception e) {
                putError(out, "发送验证码失败，请检查网络或稍后重试");
            }
            deliver(callback, out);
        });
    }

    public void submitSmsLoginAsync(final String mobile, final String code, final JsonCallback callback) {
        executor.execute(() -> {
            JSONObject out = new JSONObject();
            try {
                out = api.submitSmsLogin(mobile, code);
            } catch (Exception e) {
                putError(out, "登录验证失败，请核对验证码后重试");
            }
            deliver(callback, out);
        });
    }

    public void sendPendingMfaCodeAsync(final JsonCallback callback) {
        executor.execute(() -> {
            JSONObject out = new JSONObject();
            try {
                JSONObject mfa = pendingMfaData;
                if (mfa == null) throw new IllegalStateException("当前无待完成的二次验证");
                api.sendMfaCode(mfa);
                out.put("ok", true);
            } catch (Exception e) {
                putError(out, "二次短信发送失败: " + safeError(e));
            }
            deliver(callback, out);
        });
    }

    public void verifyPendingMfaCodeAsync(final String code, final JsonCallback callback) {
        executor.execute(() -> {
            JSONObject out = new JSONObject();
            try {
                JSONObject mfa = pendingMfaData;
                String tok = pendingMfaToken;
                if (mfa == null || tok == null || tok.isEmpty()) throw new IllegalStateException("二次验证会话已失效");
                String ticket = api.validateMfaCode(mfa, code);
                JSONObject resp = api.checkQr(tok, ticket, "mobile_sms_verify");
                String redirectUrl = resp != null ? resp.optString("redirect_url", "") : "";
                boolean ok = !redirectUrl.isEmpty() && api.completeLogin(redirectUrl);
                if (ok || api.loggedIn()) {
                    pendingMfaData = null;
                    pendingMfaToken = "";
                }
                out.put("ok", ok || api.loggedIn());
                out.put("loggedIn", ok || api.loggedIn());
                out.put("nickname", api.selfName());
            } catch (Exception e) {
                putError(out, "二次验证失败: " + safeError(e));
            }
            deliver(callback, out);
        });
    }

    public void pollQrStatusAsync(final String token, final String verifyTicket, final String verifyWay,
                                  final JsonCallback callback) {
        executor.execute(() -> {
            JSONObject out = new JSONObject();
            try {
                JSONObject resp = api.checkQr(token, verifyTicket, verifyWay);
                String status = resp != null ? resp.optString("status", "") : "";
                String redirectUrl = resp != null ? resp.optString("redirect_url", "") : "";
                out.put("ok", true);
                out.put("status", status);
                if (resp != null && DouyinApi.mfaNeedsSms(resp)) {
                    pendingMfaData = resp;
                    pendingMfaToken = token;
                    out.put("mfaRequired", true);
                    out.put("mfaMobile", DouyinApi.mfaMobile(resp));
                }
                if ("confirmed".equals(status) && !redirectUrl.isEmpty()) {
                    boolean completed = api.completeLogin(redirectUrl);
                    pendingMfaData = null;
                    pendingMfaToken = "";
                    out.put("loggedIn", completed || api.loggedIn());
                    out.put("nickname", api.selfName());
                } else {
                    out.put("loggedIn", api.loggedIn());
                }
            } catch (Exception e) {
                putError(out, "轮询扫码状态失败: " + safeError(e));
            }
            deliver(callback, out);
        });
    }

    // No session tokens cross the Unity boundary. Only explicit button presses use the write operation.
    public void browseAsync(String section, String value, String cursor, JsonCallback callback) {
        final String sec = section == null ? "" : section;
        final String val = value == null ? "" : value;
        final String cur = cursor == null ? "" : cursor;
        final int session = api.loginSessionVersion();
        browseExecutor.execute(() -> {
            JSONObject out = new JSONObject();
            try {
                if (session != api.loginSessionVersion()) {
                    putError(out, "登录状态已变化，请重试");
                    out.put("authExpired", !api.loggedIn());
                    deliver(callback, out);
                    return;
                }
                boolean guest = sec.equals("hot") || sec.equals("search") || sec.equals("author") || sec.equals("posts") || sec.equals("detail");
                if (!guest && session == 0) {
                    putError(out, "请先登录抖音");
                    out.put("authExpired", true);
                } else {
                    browse(out, sec, val, cur);
                }
                if (session != api.loginSessionVersion()) {
                    out = new JSONObject();
                    putError(out, "登录状态已变化，请重试");
                    out.put("authExpired", !api.loggedIn());
                }
            } catch (Exception e) {
                out = new JSONObject();
                boolean expired = !api.loggedIn() && !(sec.equals("hot") || sec.equals("search") || sec.equals("author") || sec.equals("posts") || sec.equals("detail"));
                putError(out, expired ? "登录状态已失效，请重新登录" : "暂时无法获取，请检查网络、登录状态或访问权限");
                try { if (expired) out.put("authExpired", true); } catch (Exception ignored) {}
            }
            deliver(callback, out);
        });
    }

    private void browse(JSONObject out, String section, String value, String cursor) throws Exception {
        out.put("ok", true);
        if (section.equals("detail")) {
            Aweme item = api.detail(value);
            if (item == null) { putError(out, "视频已失效或不可见"); return; }
            out.put("items", serializeAwemeList(Collections.singletonList(item), false));
            return;
        }
        if (section.equals("hot")) {
            JSONArray words = new JSONArray();
            for (String word : api.hotSearchWords(16)) words.put(word);
            out.put("words", words);
            return;
        }
        if (section.equals("search")) {
            JSONObject page = cursor.isEmpty() ? new JSONObject() : new JSONObject(cursor);
            int offset = page.optInt("offset", 0);
            DouyinApi.SearchPageResult results = api.searchVideos(value, offset, page.optString("id", ""), page.optString("trace", ""));
            if (results.verificationRequired) {
                long cd = api.searchCooldownRemainingSec();
                putError(out, cd > 0 ? ("搜索触发安全验证，请约 " + cd + " 秒后再试") : "搜索需要平台验证，请稍后再试");
                return;
            }
            if (results.httpStatus < 200 || results.httpStatus >= 300 || results.statusCode != 0) { putError(out, "搜索暂不可用"); return; }
            out.put("items", serializeAwemeList(results.items, false));
            out.put("hasMore", results.hasMore && results.nextOffset > offset);
            out.put("nextCursor", new JSONObject().put("offset", results.nextOffset).put("id", results.searchId).put("trace", results.backtrace).toString());
            return;
        }
        if (section.equals("self") || section.equals("author")) {
            boolean self = section.equals("self");
            UserProfile p = self ? UserProfile.from(api.selfUser()) : api.profile(value);
            if (p == null) {
                boolean expired = self && !api.loggedIn();
                putError(out, expired ? "登录会话已失效，请重新登录" : "暂时无法获取账号资料");
                if (expired) out.put("authExpired", true);
                return;
            }
            if (!self && p.secUid.isEmpty()) p.secUid = value;
            JSONObject profile = new JSONObject();
            profile.put("uid", p.uid).put("secUid", p.secUid).put("name", p.nickname).put("avatar", p.avatar)
                .put("handle", p.uniqueId).put("bio", p.signature).put("followers", p.followers).put("following", p.following)
                .put("posts", p.awemes).put("likes", p.likes).put("followed", api.isFollowed(p.secUid, p.followStatus > 0))
                .put("self", self || (api.loggedIn() && p.secUid.equals(api.selfSecUid())));
            out.put("profile", profile);
            return;
        }
        long at = cursor.isEmpty() ? 0L : Long.parseLong(cursor);
        if (section.equals("followers") || section.equals("following")) {
            DouyinApi.FollowingPage page = api.connectionsPage(at, section.equals("followers"));
            JSONArray people = new JSONArray();
            for (Friend f : page.authors) people.put(new JSONObject().put("uid", f.id).put("name", f.name)
                .put("secUid", f.secUid).put("avatar", f.avatar).put("handle", f.uniqueId));
            out.put("people", people).put("hasMore", page.hasMore).put("nextCursor", String.valueOf(page.nextCursor));
            return;
        }
        DouyinApi.AwemePage page;
        switch (section) {
            case "liked": case "mine":
                String owner = api.selfSecUid();
                if (owner == null) {
                    putError(out, "请重新登录");
                    if (!api.loggedIn()) out.put("authExpired", true);
                    return;
                }
                page = section.equals("liked") ? api.likedPage(owner, at) : api.postPage(owner, at);
                break;
            case "posts": page = api.postPage(value, at); break;
            case "saved": page = api.collectionPage(18, at); break;
            case "history": page = api.historyPage(at); break;
            default: throw new IllegalArgumentException();
        }
        out.put("items", serializeAwemeList(page.items, false));
        out.put("hasMore", page.hasMore && page.nextCursor != at && page.nextCursor > 0);
        out.put("nextCursor", String.valueOf(page.nextCursor));
    }

    public void setFollowAsync(String secUid, String uid, boolean follow, JsonCallback callback) {
        final String cleanSec = secUid == null ? "" : secUid;
        final String cleanUid = uid == null ? "" : uid;
        final int session = api.loginSessionVersion();
        browseExecutor.execute(() -> {
            JSONObject out = new JSONObject();
            try {
                boolean ok = session != 0 && session == api.loginSessionVersion() && !cleanSec.isEmpty()
                    && api.follow(cleanSec, cleanUid, follow) && session == api.loginSessionVersion();
                if (ok) {
                    out.put("ok", true);
                } else {
                    String reason = api.lastFollowError();
                    putError(out, (reason != null && !reason.isEmpty()) ? reason : "操作未完成，请检查登录状态或稍后再试");
                    if (api.lastFollowAuthError() || !api.loggedIn()) out.put("authExpired", true);
                }
            } catch (Exception e) { putError(out, "无法更新关注状态"); }
            deliver(callback, out);
        });
    }

    public void fetchFeedAsync(final int count, final boolean firstPage, final JsonCallback callback) {
        fetchFeedIsolatedAsync(count, firstPage, false, callback);
    }

    /**
     * Round 4 Q2 + Q3: Candidate channel fetch runs with isolated dedup set & refresh cursor
     * so an aborted/superseded candidate never corrupts active seenFeedIds or feedRefreshIndex.
     * Metadata returns immediately without blocking on first-video MP4 download!
     */
    public void fetchFeedIsolatedAsync(final int count, final boolean firstPage, final boolean isCandidate, final JsonCallback callback) {
        fetchFeedPageAsync(count, firstPage, isCandidate, 1, callback);
    }

    public void fetchFeedPageAsync(final int count, final boolean firstPage, final boolean isCandidate,
                                   final int initialIndex, final JsonCallback callback) {
        final int session = api.loginSessionVersion();
        executor.execute(() -> {
            JSONObject out = new JSONObject();
            try {
                final Set<String> dedupTarget = isCandidate ? new HashSet<String>() : seenFeedIds;
                final int[] localIdx = new int[]{ Math.max(1, initialIndex) };
                if (!isCandidate && firstPage) {
                    feedRefreshIndex = 1;
                }
                List<Aweme> items = api.feed(Math.max(4, Math.min(count, 16)), dedupTarget, firstPage, () -> {
                    if (isCandidate) {
                        int n = localIdx[0];
                        localIdx[0] = n >= 9999 ? 1 : n + 1;
                        return n;
                    }
                    int next = feedRefreshIndex;
                    feedRefreshIndex = next >= 9999 ? 1 : next + 1;
                    return next;
                });
                if (session != api.loginSessionVersion()) throw new IllegalStateException();
                JSONArray arr = serializeAwemeList(items, !isCandidate);
                out.put("ok", true);
                out.put("items", arr);
                out.put("hasMore", arr.length() > 0);
                out.put("nextCursor", String.valueOf(isCandidate ? localIdx[0] : feedRefreshIndex));
            } catch (Exception e) {
                putError(out, "推荐流拉取失败: " + safeError(e));
            }
            deliver(callback, out);
        });
    }

    public void fetchFollowFeedAsync(final long cursor, final JsonCallback callback) {
        fetchFollowFeedIsolatedAsync(cursor, false, callback);
    }

    public void fetchFollowFeedIsolatedAsync(final long cursor, final boolean isCandidate, final JsonCallback callback) {
        final int session = api.loginSessionVersion();
        executor.execute(() -> {
            JSONObject out = new JSONObject();
            try {
                DouyinApi.FamiliarPage page = api.followFeedPage(cursor);
                if (session == 0 || session != api.loginSessionVersion()) throw new IllegalStateException();
                JSONArray arr = serializeAwemeList(page != null ? page.items : null, !isCandidate);
                out.put("ok", true);
                out.put("items", arr);
                out.put("hasMore", page != null && page.hasMore);
                out.put("nextCursor", page != null ? String.valueOf(page.nextCursor) : "");
            } catch (Exception e) {
                putError(out, "关注流拉取失败: " + safeError(e));
            }
            deliver(callback, out);
        });
    }

    public void fetchCommentsAsync(final String awemeId, final String authorUid, final String authorSecUid,
                                   final long cursor, final int count, final JsonCallback callback) {
        executor.execute(() -> {
            JSONObject out = new JSONObject();
            try {
                DouyinApi.CommentPage page = api.commentPage(awemeId, authorUid, authorSecUid, cursor, Math.max(5, count));
                JSONArray arr = new JSONArray();
                if (page != null && page.items != null) {
                    for (CommentItem c : page.items) {
                        JSONObject item = new JSONObject();
                        item.put("cid", c.cid);
                        item.put("author", c.userName);
                        item.put("text", c.text);
                        item.put("likeCount", c.diggCount);
                        item.put("ipLabel", c.ipLabel);
                        arr.put(item);
                    }
                }
                out.put("ok", true);
                out.put("items", arr);
                out.put("hasMore", page != null && page.hasMore);
                out.put("nextCursor", page != null ? String.valueOf(page.nextCursor) : "");
                out.put("total", page != null ? page.total : 0);
            } catch (Exception e) {
                putError(out, "评论加载失败: " + safeError(e));
            }
            deliver(callback, out);
        });
    }

    public void fetchDanmakuAsync(final String awemeId, final long durationMs, final long startMs, final long endMs,
                                  final JsonCallback callback) {
        executor.execute(() -> {
            JSONObject out = new JSONObject();
            try {
                DouyinApi.DanmakuSegment seg = api.danmakuSegment(awemeId, durationMs, startMs, endMs);
                JSONArray arr = new JSONArray();
                if (seg == null) {
                    putError(out, "弹幕暂不可用");
                } else {
                    for (DouyinApi.DanmakuEntry e : seg.entries) {
                        if (arr.length() >= 512) break;
                        JSONObject item = new JSONObject();
                        item.put("id", e.id);
                        item.put("offsetMs", e.offsetMs);
                        item.put("text", e.text);
                        arr.put(item);
                    }
                    out.put("ok", true);
                    out.put("items", arr);
                }
            } catch (Exception e) {
                putError(out, "弹幕加载失败: " + safeError(e));
            }
            deliver(callback, out);
        });
    }

    public void setLikeAsync(final String awemeId, final boolean like, final JsonCallback callback) {
        final int session = api.loginSessionVersion();
        executor.execute(() -> {
            JSONObject out = new JSONObject();
            try {
                boolean ok = session != 0 && session == api.loginSessionVersion() && api.like(awemeId, like)
                        && session == api.loginSessionVersion();
                out.put("ok", ok);
                out.put("liked", like);
                if (!ok) {
                    out.put("error", api.lastLikeError());
                    out.put("authError", api.lastLikeAuthError());
                }
            } catch (Exception e) {
                putError(out, "点赞失败: " + safeError(e));
            }
            deliver(callback, out);
        });
    }

    public void setCollectAsync(final String awemeId, final boolean collect, final JsonCallback callback) {
        executor.execute(() -> {
            JSONObject out = new JSONObject();
            try {
                boolean ok = api.collect(awemeId, collect);
                out.put("ok", ok);
                out.put("collected", collect);
                if (!ok) {
                    out.put("error", api.lastCollectError());
                    out.put("authError", api.lastCollectAuthError());
                }
            } catch (Exception e) {
                putError(out, "收藏失败: " + safeError(e));
            }
            deliver(callback, out);
        });
    }

    public void reportWatchAsync(final String awemeId, final long progressMs) {
        final Aweme cached = awemeCache.get(awemeId);
        if (cached == null) return;
        executor.execute(() -> {
            try {
                api.reportWatch(cached, progressMs, "", false);
            } catch (Exception ignored) {
            }
        });
    }

    public void resolveVideoFileAsync(final String awemeId, final JsonCallback callback) {
        resolveExecutor.execute(() -> {
            JSONObject out = new JSONObject();
            try {
                String path = videoCache.ensureDownloadedBlocking(awemeId);
                out.put("ok", path != null && !path.isEmpty());
                out.put("id", awemeId);
                out.put("localPath", path != null ? path : "");
            } catch (Exception e) {
                putError(out, "视频缓存下载失败: " + safeError(e));
            }
            deliver(callback, out);
        });
    }

    public void prefetchVideoAsync(final String awemeId) {
        // One bounded prefix, scheduled only after playback settles.
        streamProxy.warmUpEdgeUrlAsync(awemeId);
    }

    public void cancelVideoPreload() {
        streamProxy.cancelWarmUp(null);
    }

    public void setActiveStreamId(final String awemeId) {
        streamProxy.cancelWarmUp(awemeId);
        videoCache.cancelBackgroundPrefetches();
        streamProxy.abortStreamsExcept(awemeId);
    }

    public void cancelBackgroundPrefetches() {
        cancelVideoPreload();
        videoCache.cancelBackgroundPrefetches();
        streamProxy.abortStreamsExcept("");
    }

    public void cancelForegroundDownload(final String awemeId) {
        videoCache.cancelForegroundDownload(awemeId);
    }

    public void pinPlaybackIds(final String currentId, final String previousId) {
        videoCache.pinPlaybackIds(currentId, previousId);
    }

    public void commitCandidateFeedSession(final String nextCursor) {
        commitCandidateFeedSession(nextCursor, "");
    }

    public void commitCandidateFeedSession(final String nextCursor, final String seenCsv) {
        seenFeedIds.clear();
        if (seenCsv != null && !seenCsv.isEmpty()) {
            for (String part : seenCsv.split(",")) {
                String id = part.trim();
                if (!id.isEmpty()) seenFeedIds.add(id);
            }
        }
        int parsed = 2;
        try {
            if (nextCursor != null && !nextCursor.isEmpty()) parsed = Math.max(1, Integer.parseInt(nextCursor));
        } catch (Exception ignored) {}
        feedRefreshIndex = parsed;
    }

    public void shutdown() {
        loginCompanion.stop();
        streamProxy.stop();
        videoCache.shutdown();
        resolveExecutor.shutdownNow();
        browseExecutor.shutdownNow();
        executor.shutdownNow();
    }

    private JSONArray serializeAwemeList(List<Aweme> items, boolean updateSeenSet) throws Exception {
        JSONArray arr = new JSONArray();
        if (items == null) return arr;

        List<Aweme> valid = new ArrayList<>();
        for (Aweme a : items) {
            if (a == null || a.isAd || a.images || !a.playable()) continue;
            List<String> candidates = a.playCandidates("1080p");
            if (candidates == null || candidates.isEmpty()) continue;
            if (updateSeenSet) {
                seenFeedIds.add(a.id);
            }
            awemeCache.put(a.id, a);
            videoCache.registerCandidates(a.id, candidates);
            valid.add(a);
        }

        // Hybrid fast-start playback:
        // 1. If already cached locally on disk -> return local file path directly (<5ms zero-network start).
        // 2. Otherwise -> return loopback LocalStreamProxy (127.0.0.1) URL for immediate HTTP Range progressive streaming
        //    (starts in ~0.5-1.5s even on 60-180MB 1080p videos, and auto-upgrades to disk serving once background prefetch finishes!).
        for (int i = 0; i < valid.size(); i++) {
            Aweme a = valid.get(i);
            List<String> candidates = a.playCandidates("1080p");
            String proxyUrl = streamProxy.registerAndGetLocalUrl(a.id, candidates);
            String playableUri = videoCache.getCachedFilePathIfReady(a.id);
            if (playableUri.isEmpty()) {
                playableUri = (proxyUrl != null && !proxyUrl.isEmpty()) ? proxyUrl : ("douyincache://" + a.id);
            }

            JSONObject obj = new JSONObject();
            obj.put("id", a.id);
            obj.put("title", a.desc != null && !a.desc.isEmpty() ? a.desc : ("@" + a.authorName));
            obj.put("author", a.authorName);
            obj.put("authorAvatar", a.authorAvatar);
            obj.put("cover", a.cover);
            obj.put("authorUid", a.authorUid);
            obj.put("authorSecUid", a.authorSecUid);
            obj.put("streamUrl", playableUri);
            obj.put("width", a.videoWidth > 0 ? a.videoWidth : 1080);
            obj.put("height", a.videoHeight > 0 ? a.videoHeight : 1920);
            obj.put("durationMs", a.durationMs);
            obj.put("diggCount", a.diggCount);
            obj.put("commentCount", a.commentCount);
            obj.put("userDigged", a.userDigged == 1);
            obj.put("userCollected", a.userCollected == 1);
            arr.put(obj);
        }
        return arr;
    }

    private static void putError(JSONObject out, String msg) {
        try {
            out.put("ok", false);
            out.put("error", msg);
        } catch (Exception ignored) {
        }
    }

    private static String safeError(Throwable t) {
        String m = t.getMessage();
        return (m == null || m.isEmpty()) ? t.getClass().getSimpleName() : m;
    }

    private static void deliver(JsonCallback cb, JSONObject payload) {
        if (cb != null) {
            cb.onResult(payload.toString());
        }
    }
}
