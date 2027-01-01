package ink.pengfei.douyin.net;

import ink.pengfei.douyin.model.Aweme;
import ink.pengfei.douyin.model.CommentItem;
import ink.pengfei.douyin.model.Friend;
import ink.pengfei.douyin.model.LiveRoom;
import ink.pengfei.douyin.model.UserProfile;
import ink.pengfei.douyin.util.Diag;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.IOException;
import java.util.ArrayList;
import java.util.Collections;
import java.util.HashMap;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.atomic.AtomicInteger;
import java.util.function.BooleanSupplier;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

public final class DouyinApi {
    private static volatile boolean searchSchemaProbeEnabled = false;

    public static void setSearchSchemaProbeEnabled(boolean enabled) {
        searchSchemaProbeEnabled = enabled;
    }

    // Keep all extra traversal and parsing behind one flag per search response.
    static void probeSearchSchema(JSONObject response) {
        if (!searchSchemaProbeEnabled) return;
        try {
            int count = 0;
            for (String key : new String[]{"data", "search_item_list", "aweme_list"}) {
                JSONArray rows = response.optJSONArray(key);
                if (rows == null) continue;
                for (int i = 0; i < rows.length(); i++) {
                    JSONObject row = rows.optJSONObject(i);
                    if (row == null) continue;
                    JSONObject info = row.optJSONObject("aweme_info");
                    if (info == null && row.has("aweme_id")) info = row;
                    if (info != null) {
                        logSchema(info, ++count);
                        if (count == 3) return;
                    }
                    JSONArray nested = row.optJSONArray("aweme_list");
                    if (nested == null) continue;
                    for (int j = 0; j < nested.length(); j++) {
                        JSONObject item = nested.optJSONObject(j);
                        if (item == null) continue;
                        JSONObject inner = item.optJSONObject("aweme_info");
                        logSchema(inner != null ? inner : item, ++count);
                        if (count == 3) return;
                    }
                }
            }
        } catch (Exception ignored) { /* Diagnostics must not interfere with search or log parser input. */ }
    }

    private static String schemaKeys(JSONObject object) {
        if (object == null) return "absent";
        List<String> names = new ArrayList<>();
        for (java.util.Iterator<String> keys = object.keys(); keys.hasNext();) {
            String key = keys.next();
            if (key.matches("[A-Za-z_][A-Za-z_0-9]{0,79}") && !key.matches(".*[0-9]{8,}.*")) names.add(key);
        }
        Collections.sort(names);
        return names.toString();
    }

    private static String schemaValue(JSONObject object, String key) {
        if (object == null || !object.has(key)) return "absent";
        if (object.isNull(key)) return "null";
        Object value = object.opt(key);
        if (!(value instanceof Number || value instanceof String || value instanceof Boolean)) return "non_scalar";
        String text = value.toString();
        // Never log arbitrary strings from the wire, even under a recognized field name.
        return text.matches("(?i)true|false|-?[0-9]{1,6}([.][0-9]{1,6})?|[0-9]{1,5}([pk]|[:/][0-9]{1,5})|vr(180|360)?|180vr|360vr|sbs|tb|mono|stereo")
                ? text : "redacted";
    }

    private static String schemaMeta(JSONObject video) {
        if (video == null || !video.has("meta")) return "absent";
        Object value = video.opt("meta");
        String text = video.isNull("meta") ? "" : String.valueOf(value);
        if (value instanceof String && text.length() <= 65536 && text.trim().startsWith("{")) {
            try { return "keys=" + schemaKeys(new JSONObject(text)); } catch (Exception ignored) {}
        }
        return "length=" + text.length();
    }

    private static String schemaTags(JSONObject info, String key, String name) {
        JSONArray tags = info.optJSONArray(key);
        if (tags == null) return key + (info.has(key) ? "=non_array" : "=absent");
        JSONObject first = tags.optJSONObject(0);
        return key + "=" + tags.length() + " first=" + schemaKeys(first) + " has_" + name + "=" + (first != null && first.has(name));
    }

    private static void logSchema(JSONObject info, int index) {
        JSONObject video = info.optJSONObject("video");
        StringBuilder line = new StringBuilder();
        for (String key : new String[]{"is_vr", "vr_type", "horizontal_type", "aweme_type"})
            line.append(key).append('=').append(schemaValue(info, key)).append(' ');
        for (String key : new String[]{"ratio", "width", "height"})
            line.append("video.").append(key).append('=').append(schemaValue(video, key)).append(' ');
        line.append("video.meta=").append(schemaMeta(video)).append(' ')
                .append(schemaTags(info, "text_extra", "hashtag_name")).append(' ')
                .append(schemaTags(info, "cha_list", "cha_name")).append(' ')
                .append(schemaTags(info, "video_tag", "tag_name"))
                .append(" aweme_info=").append(schemaKeys(info)).append(" video=").append(schemaKeys(video));
        for (int start = 0; start < line.length(); start += 3500)
            Diag.i("search-schema", "#" + index + " part=" + (start / 3500 + 1) + " "
                    + line.substring(start, Math.min(start + 3500, line.length())));
    }

    private static final String HOST = "https://www.douyin.com";
    /** Passport calls must use the same origin as the web client, or the phone flow will not bind the QR token. */
    private static final String LOGIN_HOST = HOST;
    private static final String LIVE_HOST = "https://live.douyin.com";
    private static final String MOBILE_UA = "Mozilla/5.0 (iPhone; CPU iPhone OS 17_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.0 Mobile/15E148 Safari/604.1";
    private static final Pattern SHARE_PAGE_DATA = Pattern.compile(
            "window\\._ROUTER_DATA\\s*=\\s*(\\{.*?\\})\\s*;?\\s*</script>", Pattern.DOTALL);

    /** Webmssdk environment fingerprint; without it the passport QR poll is risk-blocked (4031). */
    private static final String ACCOUNT_SDK_INFO = decodeXor5("7e276d64776172647760466a6b66707777606b667c273f3437292772606761776c736077273f63646976602927666d776a686061776c736077273f63646976602927766d60696961776c736077273f63646976602927756970626c6b76273f3029276c6b6b60774d606c626d71273f32323529276c6b6b6077526c61716d273f3437323729276a707160774d606c626d71273f3529276a70716077526c61716d273f3529277260676269273f7e2773606b616a77273f27426a6a626960254c6b662b252d486c66776a766a63712c27292777606b6160776077273f27444b424940252d486c66776a766a63712925486c66776a766a6371254764766c662557606b6160772541776c736077252d357d3535353535353d462c25416c77606671364134342573765a305a352575765a305a35292541364134342c277829276470716a6864716c6a6b273f7e2776273f27353535353535353527292766273f273535353427292775273f27353535353535352729277634273f2735353535353535352729276634273f27353535352729277534273f273527782927756077636a7768646b6660273f7e27716c68604a776c626c6b273f34323c31333031313334333d3d2b322927707660614f564d606475566c7f60273f34313c34363333303129276b64736c6264716c6a6b516c686c6b62273f7e276160666a616061476a617c566c7f60273f3c343c3235362927606b71777c517c7560273f276b64736c6264716c6a6b2729276c6b6c716c64716a77517c7560273f276b64736c6264716c6a6b2729276b646860273f276d717175763f2a2a7272722b616a707c6c6b2b666a682a27292777606b61607747696a666e6c6b62567164717076273f276b6a6b2867696a666e6c6b62272927766077736077516c686c6b62273f2766616b286664666d602960616260296a776c626c6b296c6b6b60772971715a646272272927627069605671647771273f3d31362b3029276270696041707764716c6a6b273f34372b307878292767776a72766077273f7e2771273f27373d303c3231313033313c3234272927676c715a75776a716a666a69273f276364697660272927676c715a6d6069756077273f63646976607878");

    private final CookieStore cookies;
    private final TicketGuard ticketGuard;
    private final java.util.concurrent.atomic.AtomicLong likeRevision = new java.util.concurrent.atomic.AtomicLong();
    private final Map<String, Boolean> likedInSession =
            new java.util.concurrent.ConcurrentHashMap<>();
    private final java.util.concurrent.atomic.AtomicLong collectRevision = new java.util.concurrent.atomic.AtomicLong();
    private final Map<String, Boolean> collectedInSession =
            new java.util.concurrent.ConcurrentHashMap<>();
    private volatile String lastLikeError = "";
    private volatile boolean lastLikeAuthError = false;
    private volatile String lastCollectError = "";
    private volatile boolean lastCollectAuthError = false;
    private final java.util.concurrent.atomic.AtomicLong followRevision = new java.util.concurrent.atomic.AtomicLong();
    private final Map<String, Boolean> followedInSession =
            new java.util.concurrent.ConcurrentHashMap<>();
    private volatile String lastFollowError = "";
    private volatile boolean lastFollowAuthError = false;
    private final Object feedPaceLock = new Object();
    private long lastFeedReqAt = 0L;
    private final Set<String> reportedWatchIds = Collections.newSetFromMap(new ConcurrentHashMap<>());
    // Session visibility and watch-report state share loginContextLock.
    private volatile boolean watchReportDisabled = false;
    private final AtomicInteger watchReportFailures = new AtomicInteger();
    private String watchReportSessionId;
    private int watchReportSessionVersion;
    private int refreshIndex = 1;
    private final java.util.LinkedHashSet<String> recentGids = new java.util.LinkedHashSet<>();
    private final Object liveOffsetLock = new Object();
    private int liveFeedOffset = 0;
    private int liveFollowOffset = 0;
    private volatile String cachedCsrfToken = "";
    private volatile long cachedCsrfAt = 0L;
    private volatile int cachedCsrfSession = -1;
    private volatile long cachedCsrfEpoch = -1;
    private volatile long initializedAt;
    private final java.util.concurrent.locks.ReentrantLock bootstrapLock =
            new java.util.concurrent.locks.ReentrantLock();
    private volatile JSONObject cachedSelfUser;
    private volatile long selfUserAt;
    private volatile boolean addingAccount;

    public boolean isAddingAccount() {
        return addingAccount;
    }

    public void setAddingAccount(boolean value) {
        addingAccount = value;
    }

    public DouyinApi(CookieStore cookies) {
        this.cookies = cookies;
        ticketGuard = new TicketGuard(cookies);
        String ms = cookies.get("msToken");
        msTokenCaptured = cookies.isMsCaptured() || (ms != null && ms.length() > 120);
    }

    public CookieStore cookies() {
        return cookies;
    }

    public void bootstrap() throws IOException {
        bootstrap(false);
    }

    public void bootstrap(boolean force) throws IOException {
        bootstrap(force, 8000L, null);
    }

    /**
     * 登录页使用：后台心跳线程可能正在 bootstrap，最多等 2 秒；
     * 拿不到锁就直接继续，二维码请求不能再被别的线程无限期卡住。
     */
    public void bootstrapQuick() throws IOException {
        bootstrap(false, 2000L, null);
    }

    private void bootstrap(boolean force, long maxWaitMs, LoginSessionContext ctx) throws IOException {
        if (!force && isBootstrapFresh()) return;
        boolean locked;
        try {
            locked = bootstrapLock.tryLock(Math.max(0L, maxWaitMs), java.util.concurrent.TimeUnit.MILLISECONDS);
        } catch (InterruptedException e) {
            Thread.currentThread().interrupt();
            return;
        }
        if (!locked) {
            android.util.Log.d("dytvlogin", "bootstrap busy, continue without waiting");
            return;
        }
        try {
            doBootstrap(force, ctx == null ? loginSnapshot() : ctx);
        } finally {
            bootstrapLock.unlock();
        }
    }

    private boolean isBootstrapFresh() {
        return initializedAt != 0
                && android.os.SystemClock.elapsedRealtime() - initializedAt < 60000L
                && cookies.lastWebBootstrapMs() != 0L
                && System.currentTimeMillis() - cookies.lastWebBootstrapMs() <= 30 * 60 * 1000L;
    }

    private void doBootstrap(boolean force, LoginSessionContext ctx) throws IOException {
        if (!currentLogin(ctx)) return;
        long wall = System.currentTimeMillis();
        boolean staleWeb = cookies.lastWebBootstrapMs() == 0L
                || wall - cookies.lastWebBootstrapMs() > 30 * 60 * 1000L;

        if (force || staleWeb || !cookies.has("__ac_nonce") || !msTokenCaptured) {
            try {
                loginHttp(ctx, HOST + "/", Http.map("Accept", "text/html,application/xhtml+xml"), null, true);
                synchronized (loginContextLock) {
                    if (!currentLogin(ctx)) return;
                    cookies.markWebBootstrap();
                }
            } catch (Exception ignored) {
            }
        }
        boolean staleTtwid = cookies.lastTtwidMs() == 0L
                || wall - cookies.lastTtwidMs() > 12 * 3600 * 1000L;
        if (force || !cookies.has("ttwid") || staleTtwid) {
            registerTtwid(ctx);
        }
        synchronized (loginContextLock) {
            if (!currentLogin(ctx)) return;
            if (!cookies.has("msToken")) cookies.put("msToken", rand(107));
            if (!cookies.has("UIFID_TEMP")) cookies.put("UIFID_TEMP", hex(80));
            if (!cookies.has("s_v_web_id")) cookies.put("s_v_web_id", verifyFp());
        }
        if (!cookies.has("webid")) fetchWebId(ctx);
        synchronized (loginContextLock) {
            if (currentLogin(ctx)) initializedAt = android.os.SystemClock.elapsedRealtime();
        }
    }

    /** 网页端每个请求都会带 webid/uifid；写操作（点赞等）缺 webid 会被静默拒绝。 */
    private void fetchWebId(LoginSessionContext ctx) {
        try {
            String body = "{\"app_id\":6383,\"url\":\"" + HOST + "/\",\"user_agent\":\""
                    + Http.UA + "\",\"referer\":\"\",\"user_unique_id\":\"\"}";
            Map<String, String> h = Http.map("Content-Type", "application/json");
            Http.Resp r = Http.postForm("https://mcs.zijieapi.com/webid", h, body, null);
            JSONObject o = json(r);
            String id = o == null ? "" : o.optString("web_id", "");
            synchronized (loginContextLock) {
                if (currentLogin(ctx) && id.matches("[0-9]{6,25}")) cookies.put("webid", id);
            }
        } catch (Exception ignored) {
        }
    }

    private void registerTtwid(LoginSessionContext ctx) {
        try {
            String body = "{\"aid\":10006,\"service\":\"sso.douyin.com\",\"needFid\":false,"
                    + "\"union\":true,\"unionHost\":\"https://ttwid.bytedance.com\",\"migrate_info\":null,\"fid\":\"\"}";
            Map<String, String> h = Http.map("Content-Type", "application/json",
                    "Accept", "application/json, text/plain, */*");
            Http.Resp r = loginHttp(ctx, "https://ttwid.bytedance.com/ttwid/union/register/", h, body, true);
            JSONObject o = json(r);
            String redirect = o == null ? "" : o.optString("redirect_url", "");
            if (redirect.startsWith("https://") && isDouyinHttps(new java.net.URL(redirect))) {
                loginHttp(ctx, redirect, Http.map("Accept", "application/json, text/plain, */*"), null, true);
            }
            synchronized (loginContextLock) {
                if (currentLogin(ctx) && cookies.has("ttwid")) cookies.markTtwid();
            }
        } catch (Exception ignored) {
        }
    }

    public boolean loggedIn() {
        return loginSessionVersion() != 0;
    }

    /** A process-local identifier for the current login, or zero while signed out. */
    public int loginSessionVersion() {
        synchronized (loginContextLock) {
            String sid = sessionId();
            if (sid != null && (sid.isEmpty() || sid.equals(cookies.readInvalidSession()))) sid = null;
            if (!java.util.Objects.equals(watchReportSessionId, sid)) resetWatchReports(sid);
            return sid == null ? 0 : authEpoch.get() + 1;
        }
    }

    private int watchSessionVersion() {
        synchronized (loginContextLock) {
            return loginSessionVersion() == 0 ? 0 : watchReportSessionVersion;
        }
    }

    private String sessionId() {
        String sid = cookies.get("sessionid");
        return sid == null || sid.isEmpty() ? cookies.get("sessionid_ss") : sid;
    }

    private void resetWatchReports(String sessionId) {
        watchReportSessionId = sessionId;
        watchReportSessionVersion++;
        reportedWatchIds.clear();
        watchReportDisabled = false;
        watchReportFailures.set(0);
    }

    private Map<String, String> base() {
        Map<String, String> p = new LinkedHashMap<>();
        p.put("device_platform", "webapp");
        p.put("aid", "6383");
        p.put("channel", "channel_pc_web");
        p.put("pc_client_type", "1");
        p.put("version_code", "190500");
        p.put("version_name", "19.5.0");
        p.put("cookie_enabled", "true");
        p.put("screen_width", "1536");
        p.put("screen_height", "864");
        p.put("browser_language", "zh-CN");
        p.put("browser_platform", "Win32");
        p.put("browser_name", "Chrome");
        p.put("browser_version", "131.0.0.0");
        p.put("browser_online", "true");
        p.put("engine_name", "Blink");
        p.put("engine_version", "131.0.0.0");
        p.put("os_name", "Windows");
        p.put("os_version", "10");
        p.put("cpu_core_num", "16");
        p.put("device_memory", "8");
        p.put("platform", "PC");
        p.put("downlink", "10");
        p.put("effective_type", "4g");
        p.put("round_trip_time", "50");
        String webid = cookies.get("webid");
        if (webid != null && !webid.isEmpty()) p.put("webid", webid);
        String uifid = cookies.get("UIFID");
        if (uifid == null || uifid.isEmpty()) uifid = cookies.get("UIFID_TEMP");
        if (uifid != null && !uifid.isEmpty()) p.put("uifid", uifid);
        return p;
    }

    private Map<String, String> headers(String referer, boolean argus) {
        Map<String, String> h = new LinkedHashMap<>();
        h.put("Accept", "application/json, text/plain, */*");
        h.put("Referer", referer);
        h.put("Origin", referer.startsWith(LIVE_HOST) ? LIVE_HOST : HOST);
        if (argus) {
            h.put("x-tt-argus", "1");
            String uifid = cookies.get("UIFID");
            if (uifid == null) uifid = cookies.get("UIFID_TEMP");
            if (uifid != null && !uifid.isEmpty()) h.put("uifid", uifid);
        }
        return h;
    }

    private Http.Resp getJson(String host, String path, Map<String, String> params, String referer, boolean argus) throws IOException {
        String qs = Http.query(params);
        String full = path + "?" + qs + "&a_bogus=" + Http.enc(Abogus.sign(qs));
        if (loginAttempt.get() != null) return loginHttp(loginSnapshot(), host + full, headers(referer, argus), null, true);
        Http.Resp r = Http.get(host + full, headers(referer, argus), cookies);
        captureResponseMeta(r);
        return r;
    }

    /** GET for protected endpoints: adds ticket-guard signature and session dTrait. */
    private Http.Resp getAuthedJson(String host, String path, Map<String, String> params, String referer) throws IOException {
        String qs = Http.query(params);
        String full = path + "?" + qs + "&a_bogus=" + Http.enc(Abogus.sign(qs));
        Map<String, String> h = authedHeaders(path, referer, loginContext);
        if (loginAttempt.get() != null) return loginHttp(loginSnapshot(), host + full, h, null, true);
        Http.Resp r = Http.get(host + full, h, cookies);
        captureResponseMeta(r);
        return r;
    }

    private Map<String, String> authedHeaders(String path, String referer, LoginSessionContext ctx) {
        Map<String, String> h = headers(referer, true);
        try {
            h.putAll(ticketGuard.headers(path));
        } catch (Exception e) {
            try { h.putAll(ticketGuard.publicHeaders()); } catch (Exception ignored) {}
        }
        h.put("x-tt-session-dtrait", ctx.sessionDtrait);
        return h;
    }

    private JSONObject json(Http.Resp r) {
        if (r == null || r.text == null) return null;
        try {
            return new JSONObject(r.text);
        } catch (Exception e) {
            return null;
        }
    }

    public static final class SearchPageResult {
        public final List<Aweme> items = new ArrayList<>();
        public int nextOffset;
        public boolean hasMore;
        public String searchId = "";
        public String backtrace = "";
        public boolean canceled;
        public long cooldownSec;
        public boolean loginRequired;
        public boolean verificationRequired;
        public int httpStatus;
        public int statusCode;
        public String debugNote = "";
    }

    public static final class LiveSearchPageResult {
        public final List<LiveRoom> rooms = new ArrayList<>();
        public int nextOffset;
        public boolean hasMore;
        public boolean loginRequired;
        public boolean verificationRequired;
        public int httpStatus;
        public int statusCode;
        public String debugNote = "";
    }

    public static int sanitizeSearchSortType(int sortType) {
        return (sortType == 1 || sortType == 2) ? sortType : 0;
    }

    public static int sanitizeSearchPublishTime(int publishTime) {
        return (publishTime == 1 || publishTime == 7 || publishTime == 182) ? publishTime : 0;
    }

    static String buildSearchCacheKey(int sessionVersion, String keyword, int offset, String searchId,
                                      int sortType, int publishTime) {
        int safeSort = sanitizeSearchSortType(sortType);
        int safePublish = sanitizeSearchPublishTime(publishTime);
        return sessionVersion + ":" + keyword + "|" + offset + "|" + (searchId == null ? "" : searchId)
                + "|" + safeSort + "|" + safePublish;
    }

    public SearchPageResult searchVideos(String keyword, int offset, String searchId) throws IOException {
        return searchVideos(keyword, offset, searchId, "");
    }

    private static final Object SEARCH_LOCK = new Object();
    /** 搜索是风控最敏感的接口：3.2~4.4 秒拟人间隔 + 10 分钟本地缓存 + 命中风控立即熔断冷却。 */
    private static final long SEARCH_MIN_GAP_MS = 3200L;
    private static final long SEARCH_JITTER_MS = 1200L;
    private static final long SEARCH_CACHE_MS = 600_000L;
    private static long searchLastAt;
    private static long searchBlockedUntil;
    private static int searchBlockStreak;

    public long searchCooldownRemainingSec() {
        synchronized (SEARCH_LOCK) {
            long rem = searchBlockedUntil - System.currentTimeMillis();
            return rem > 0 ? Math.max(1L, (rem + 999L) / 1000L) : 0L;
        }
    }

    private static final class CachedSearch {
        final SearchPageResult result;
        final long at;

        CachedSearch(SearchPageResult result) {
            this.result = result;
            this.at = System.currentTimeMillis();
        }
    }

    private static final LinkedHashMap<String, CachedSearch> SEARCH_CACHE =
            new LinkedHashMap<String, CachedSearch>(16, 0.75f, true) {
                @Override protected boolean removeEldestEntry(Map.Entry<String, CachedSearch> eldest) {
                    return size() > 24;
                }
            };

    public SearchPageResult searchVideos(String keyword, int offset, String searchId, String backtrace) throws IOException {
        return searchVideos(keyword, offset, searchId, backtrace, 0, 0, () -> false);
    }

    // Video and live share the interval. Recheck after every wait in case the other source took the slot.
    // A null result reserves the slot. All early returns leave searchLastAt unchanged.
    private SearchPageResult awaitSearchSlot(String cacheKey, SearchPageResult res, BooleanSupplier isCanceled) throws IOException {
        long gap = SEARCH_MIN_GAP_MS + (long) (Math.random() * SEARCH_JITTER_MS);
        boolean needsBootstrap = cacheKey != null; // Live already bootstrapped before its login check.
        while (true) {
            long waitMs;
            synchronized (SEARCH_LOCK) {
                long now = System.currentTimeMillis();
                CachedSearch cached = cacheKey == null ? null : SEARCH_CACHE.get(cacheKey);
                if (cached != null && now - cached.at < SEARCH_CACHE_MS) return cached.result;
                if (now < searchBlockedUntil) {
                    res.verificationRequired = true;
                    res.cooldownSec = (searchBlockedUntil - now + 999L) / 1000L;
                    res.debugNote = "风控冷却中，剩余 " + res.cooldownSec + " 秒";
                    return res;
                }
                if (isCanceled.getAsBoolean() || Thread.currentThread().isInterrupted()) {
                    res.canceled = true;
                    return res;
                }
                waitMs = searchLastAt + gap - now;
                if (waitMs <= 0 && !needsBootstrap) {
                    searchLastAt = now;
                    return null;
                }
            }
            if (waitMs > 0) {
                try { Thread.sleep(Math.min(100L, waitMs)); }
                catch (InterruptedException e) {
                    Thread.currentThread().interrupt();
                    res.canceled = true;
                    return res;
                }
            } else {
                bootstrap();
                needsBootstrap = false;
            }
            if (isCanceled.getAsBoolean()) {
                res.canceled = true;
                return res;
            }
        }
    }

    public SearchPageResult searchVideos(String keyword, int offset, String searchId, String backtrace,
                                         BooleanSupplier isCanceled) throws IOException {
        return searchVideos(keyword, offset, searchId, backtrace, 0, 0, isCanceled);
    }

    public SearchPageResult searchVideos(String keyword, int offset, String searchId, String backtrace,
                                         int sortType, int publishTime) throws IOException {
        return searchVideos(keyword, offset, searchId, backtrace, sortType, publishTime, () -> false);
    }

    public SearchPageResult searchVideos(String keyword, int offset, String searchId, String backtrace,
                                         int sortType, int publishTime, BooleanSupplier isCanceled) throws IOException {
        SearchPageResult res = new SearchPageResult();
        res.nextOffset = offset;
        if (keyword == null) return res;
        String kw = keyword.trim();
        if (kw.isEmpty()) return res;
        BooleanSupplier cancelCheck = isCanceled != null ? isCanceled : () -> false;
        int safeSort = sanitizeSearchSortType(sortType);
        int safePublish = sanitizeSearchPublishTime(publishTime);
        final String cacheKey = buildSearchCacheKey(loginSessionVersion(), kw, offset, searchId, safeSort, safePublish);
        SearchPageResult early = awaitSearchSlot(cacheKey, res, cancelCheck);
        if (early != null) return early;

        String encodedKw = Http.enc(kw);

        // 实测确认：登录态携带 bd-ticket-guard + dTrait 走 general/search/single 最稳；
        // search/item 垂类接口极易直接触发 X-Vc-Bdturing-Parameters 滑块，不再混打。
        querySearchEndpoint("/aweme/v1/web/general/search/single/", "aweme_general", "normal_search",
                kw, offset, searchId, backtrace, safeSort, safePublish,
                HOST + "/search/" + encodedKw + "?type=general", true, res, cancelCheck);
        if (cancelCheck.getAsBoolean()) res.canceled = true;
        // Honor a real server cooldown even if the user changed searches during the HTTP call.
        if (!res.canceled || res.verificationRequired) rememberSearchResult(cacheKey, res);
        return res;
    }

    /** 实时抖音热搜榜（免风控，用于搜索页推荐词展示）。 */
    public List<String> hotSearchWords(int limit) {
        List<String> out = new ArrayList<>();
        try {
            bootstrap();
            Map<String, String> p = base();
            p.put("detail_list", "1");
            p.put("source", "6");
            Http.Resp r = getJson(HOST, "/aweme/v1/web/hot/search/list/", p, HOST + "/", false);
            JSONObject o = json(r);
            if (o == null) return out;
            JSONObject data = o.optJSONObject("data");
            JSONArray list = data != null ? data.optJSONArray("word_list") : o.optJSONArray("word_list");
            if (list == null) return out;
            for (int i = 0; i < list.length() && out.size() < limit; i++) {
                JSONObject row = list.optJSONObject(i);
                if (row == null) continue;
                String w = row.optString("word", "").trim();
                if (!w.isEmpty() && w.length() <= 14) out.add(w);
            }
        } catch (Exception ignored) {
        }
        return out;
    }

    private void sleepQuietly(long ms) {
        if (ms <= 0) return;
        try {
            Thread.sleep(ms);
        } catch (InterruptedException ignored) {
            Thread.currentThread().interrupt();
        }
    }

    private void rotateVerifyFp() {
        String freshFp = verifyFp();
        cookies.put("s_v_web_id", freshFp);
    }

    private void rememberSearchResult(String cacheKey, SearchPageResult res) {
        synchronized (SEARCH_LOCK) {
            long now = System.currentTimeMillis();
            if (res.loginRequired) {
                return;
            }
            if (res.verificationRequired) {
                searchBlockStreak = Math.min(searchBlockStreak + 1, 3);
                long cooldown = searchBlockStreak * 60_000L; // 60s -> 120s -> 180s
                searchBlockedUntil = now + cooldown;
                res.cooldownSec = cooldown / 1000L;
                // 登录态保持 s_v_web_id 指纹稳定，避免与 sessionid / ticket-guard 失配；仅游客态轮换
                if (!loggedIn()) rotateVerifyFp();
                Diag.w("search", "risk-control triggered, cooldown " + (cooldown / 1000L) + "s (" + res.debugNote + ")");
            } else if (!res.items.isEmpty()) {
                searchBlockStreak = 0;
                SEARCH_CACHE.put(cacheKey, new CachedSearch(res));
            }
        }
    }

    private void recordSearchRiskBlock(String tag, String debugNote) {
        synchronized (SEARCH_LOCK) {
            long now = System.currentTimeMillis();
            searchBlockStreak = Math.min(searchBlockStreak + 1, 3);
            long cooldown = searchBlockStreak * 60_000L;
            searchBlockedUntil = now + cooldown;
            if (!loggedIn()) rotateVerifyFp();
            Diag.w(tag, "risk-control triggered, cooldown " + (cooldown / 1000L) + "s (" + debugNote + ")");
        }
    }

    /** 直播关键词搜索（/aweme/v1/web/live/search/）；未登录返回 loginRequired=true 且不触发风控冷却。 */
    public LiveSearchPageResult searchLive(String keyword, int offset, int count) throws IOException {
        LiveSearchPageResult res = new LiveSearchPageResult();
        res.nextOffset = Math.max(0, offset);
        if (keyword == null) return res;
        String kw = keyword.trim();
        if (kw.isEmpty()) return res;
        bootstrap();

        if (!loggedIn()) {
            res.loginRequired = true;
            res.statusCode = 2483;
            res.httpStatus = 200;
            res.debugNote = "login-required";
            Diag.i("live-search", res.debugNote);
            return res;
        }

        SearchPageResult early = awaitSearchSlot(null, new SearchPageResult(), () -> false);
        if (early != null) {
            if (early.canceled) throw new java.io.InterruptedIOException("Live search interrupted");
            res.verificationRequired = early.verificationRequired;
            res.debugNote = early.debugNote;
            return res;
        }

        int safeCount = Math.max(6, Math.min(count <= 0 ? 12 : count, 20));
        int safeOffset = Math.max(0, offset);
        String encodedKw = Http.enc(kw);

        Map<String, String> p = base();
        p.put("search_channel", "aweme_live");
        p.put("enable_history", "1");
        p.put("keyword", kw);
        p.put("search_source", "tab_search");
        p.put("query_correct_type", "1");
        p.put("is_filter_search", "0");
        p.put("from_group_id", "");
        p.put("offset", String.valueOf(safeOffset));
        p.put("count", String.valueOf(safeCount));
        p.put("need_filter_settings", safeOffset == 0 ? "1" : "0");
        p.put("list_type", "single");
        String fp = ensureVerifyFp();
        p.put("verifyFp", fp);
        p.put("fp", fp);
        String ms = cookies.get("msToken");
        if (ms != null && !ms.isEmpty()) p.put("msToken", ms);

        String referer = HOST + "/search/" + encodedKw + "?type=live";
        Http.Resp r = getAuthedJson(HOST, "/aweme/v1/web/live/search/", p, referer);
        res.httpStatus = r == null ? -1 : r.status;
        if (r != null) {
            String turing = r.header("X-Vc-Bdturing-Parameters");
            if (r.status == 403 || (turing != null && !turing.isEmpty())) {
                res.verificationRequired = true;
                res.debugNote = "waf status=" + r.status;
                recordSearchRiskBlock("live-search", res.debugNote);
                return res;
            }
            if (r.text == null || r.text.trim().isEmpty()) {
                res.verificationRequired = true;
                res.debugNote = "empty-body status=" + r.status;
                recordSearchRiskBlock("live-search", res.debugNote);
                return res;
            }
        }
        JSONObject o = json(r);
        if (o == null) {
            res.verificationRequired = true;
            res.debugNote = "null-json status=" + res.httpStatus;
            recordSearchRiskBlock("live-search", res.debugNote);
            return res;
        }
        int sc = o.optInt("status_code", 0);
        res.statusCode = sc;
        if (sc == 2483) {
            res.loginRequired = true;
            res.debugNote = "login-required sc=2483";
            Diag.i("live-search", res.debugNote);
            return res;
        }
        JSONObject nilInfo = o.optJSONObject("search_nil_info");
        String nilType = nilInfo == null ? "" : nilInfo.optString("search_nil_type", "");
        if ("verify_check".equals(nilType) || "verify_code".equals(nilType)
                || "risk_control".equals(nilType) || "captcha".equals(nilType)
                || sc == 2154 || sc == 10000 || sc == 8) {
            res.verificationRequired = true;
            res.debugNote = "verify sc=" + sc + " nil=" + nilType;
            recordSearchRiskBlock("live-search", res.debugNote);
            return res;
        }

        int cursor = o.optInt("cursor", safeOffset + safeCount);
        res.nextOffset = cursor > safeOffset ? cursor : safeOffset + safeCount;
        res.hasMore = o.optInt("has_more", 0) != 0 || o.optBoolean("has_more", false);

        Set<String> seen = new HashSet<>();
        int rawCount = 0;
        JSONArray data = o.optJSONArray("data");
        if (data == null) data = o.optJSONArray("live_list");
        if (data != null) {
            rawCount = data.length();
            for (int i = 0; i < data.length(); i++) {
                collectSearchLiveRoom(data.optJSONObject(i), seen, res.rooms);
            }
        }
        if (!res.rooms.isEmpty()) {
            synchronized (SEARCH_LOCK) {
                searchBlockStreak = 0;
            }
        }
        res.debugNote = "sc=" + sc + " raw=" + rawCount + " rooms=" + res.rooms.size();
        Diag.i("live-search", "offset=" + safeOffset + " " + res.debugNote + " more=" + res.hasMore);
        return res;
    }

    private static void collectSearchLiveRoom(JSONObject row, Set<String> seen, List<LiveRoom> dest) {
        if (row == null) return;
        JSONObject lives = row.optJSONObject("lives");
        JSONObject cellRoom = row.optJSONObject("cell_room");
        JSONObject aweme = row.optJSONObject("aweme_info");
        if (cellRoom == null && aweme != null) cellRoom = aweme.optJSONObject("cell_room");

        JSONObject rawRoom = parseEmbeddedObject(lives, "rawdata");
        if (rawRoom == null) rawRoom = parseEmbeddedObject(cellRoom, "rawdata");
        if (rawRoom == null) rawRoom = row.optJSONObject("room");
        if (rawRoom == null) rawRoom = row.optJSONObject("room_info");
        if (rawRoom == null && lives != null) rawRoom = lives.optJSONObject("room");
        if (rawRoom == null && row.has("stream_url")) rawRoom = row;
        if (rawRoom == null) return;
        if (rawRoom.optInt("status", 2) == 4) return;

        LiveRoom room = LiveRoom.from(rawRoom);
        if (room == null) return;

        // Backfill owner/webRid metadata from outer wrapper if rawdata omitted it
        JSONObject author = lives != null ? lives.optJSONObject("author") : null;
        if (author == null && lives != null) author = lives.optJSONObject("user_info");
        if (author == null) author = row.optJSONObject("user_info");
        if (author == null && aweme != null) author = aweme.optJSONObject("author");
        if (author != null) {
            if (room.nick.isEmpty()) room.nick = author.optString("nickname", "");
            if (room.avatar.isEmpty()) room.avatar = Aweme.firstUrl(author.optJSONObject("avatar_thumb"));
            if (room.ownerId.isEmpty()) room.ownerId = Aweme.optId(author, "uid");
            if (room.ownerSecUid.isEmpty()) room.ownerSecUid = author.optString("sec_uid", "");
            if (room.webRid.isEmpty()) room.webRid = author.optString("web_rid", "");
        }
        if (room.webRid.isEmpty() && lives != null) room.webRid = lives.optString("web_rid", "");
        if (room.webRid.isEmpty() && cellRoom != null) room.webRid = cellRoom.optString("web_rid", "");
        if (room.webRid.isEmpty()) room.webRid = row.optString("web_rid", "");

        String key = !room.id.isEmpty() ? room.id : ("rid:" + room.webRid);
        if (key.equals("rid:")) return;
        boolean usable = (!room.id.isEmpty() && room.playable()) || room.webRid.matches("[0-9]{1,22}");
        if (usable && seen.add(key)) {
            dest.add(room);
        }
    }

    private static JSONObject parseEmbeddedObject(JSONObject parent, String key) {
        if (parent == null) return null;
        JSONObject obj = parent.optJSONObject(key);
        if (obj != null) return obj;
        Object raw = parent.opt(key);
        if (raw instanceof String) {
            String s = ((String) raw).trim();
            if (s.startsWith("{")) {
                try {
                    return new JSONObject(s);
                } catch (Exception ignored) {
                }
            }
        }
        return null;
    }

    Map<String, String> buildSearchQueryParams(String channel, String source,
                                               String keyword, int offset, String searchId, String backtrace,
                                               int sortType, int publishTime) {
        int safeSort = sanitizeSearchSortType(sortType);
        int safePublish = sanitizeSearchPublishTime(publishTime);
        Map<String, String> p = base();
        p.put("search_channel", channel);
        p.put("enable_history", "1");
        p.put("keyword", keyword);
        p.put("search_source", source);
        p.put("query_correct_type", "1");
        p.put("is_filter_search", (safeSort != 0 || safePublish != 0) ? "1" : "0");
        p.put("from_group_id", "");
        p.put("offset", String.valueOf(Math.max(0, offset)));
        p.put("count", "12");
        p.put("need_filter_settings", offset == 0 ? "1" : "0");
        p.put("list_type", "single");
        p.put("disable_rs", "0");
        p.put("sort_type", String.valueOf(safeSort));
        p.put("publish_time", String.valueOf(safePublish));
        if ("aweme_general".equals(channel)) {
            p.put("pc_search_top_1_params", "{\"enable_ai_search_top_1\":1}");
        }
        String fp = cookies.get("s_v_web_id");
        if (fp == null || fp.isEmpty()) {
            fp = verifyFp();
            cookies.put("s_v_web_id", fp);
        }
        p.put("verifyFp", fp);
        p.put("fp", fp);
        if (searchId != null && !searchId.isEmpty()) p.put("search_id", searchId);
        if (backtrace != null && !backtrace.isEmpty()) p.put("backtrace", backtrace);
        String ms = cookies.get("msToken");
        if (ms != null && !ms.isEmpty()) p.put("msToken", ms);
        return p;
    }

    private boolean querySearchEndpoint(String path, String channel, String source,
                                        String keyword, int offset, String searchId, String backtrace,
                                        int sortType, int publishTime,
                                        String referer, boolean argus, SearchPageResult out, BooleanSupplier isCanceled) throws IOException {
        Map<String, String> p = buildSearchQueryParams(channel, source, keyword, offset, searchId, backtrace, sortType, publishTime);

        if (isCanceled.getAsBoolean()) {
            out.canceled = true;
            return false;
        }
        Http.Resp r = loggedIn()
                ? getAuthedJson(HOST, path, p, referer)
                : getJson(HOST, path, p, referer, argus);
        out.httpStatus = r == null ? -1 : r.status;
        if (r != null) {
            String turing = r.header("X-Vc-Bdturing-Parameters");
            if (r.status == 403 || (turing != null && !turing.isEmpty())) {
                out.verificationRequired = true;
                out.debugNote = "waf status=" + r.status;
                Diag.w("search", out.debugNote);
                return false;
            }
            if (r.status < 200 || r.status >= 300) return false;
            if (r.text == null || r.text.trim().isEmpty()) {
                // 抖音 Web 搜索静默风控常见返回 HTTP 200 + 空响应体，立刻熔断避免连打触发更长封禁
                out.verificationRequired = true;
                out.debugNote = "empty-body status=" + r.status;
                Diag.w("search", out.debugNote);
                return false;
            }
        }
        JSONObject o = json(r);
        if (o == null) {
            out.verificationRequired = true;
            out.debugNote = "null-json status=" + out.httpStatus;
            Diag.w("search", out.debugNote);
            return false;
        }
        JSONObject nilInfo = o.optJSONObject("search_nil_info");
        String nilType = nilInfo == null ? "" : nilInfo.optString("search_nil_type", "");
        int sc = o.optInt("status_code", 0);
        if (sc == 2483) {
            out.loginRequired = true;
            out.statusCode = sc;
            out.debugNote = "login-required sc=2483";
            Diag.i("search", out.debugNote);
            return false;
        }
        if ("verify_check".equals(nilType) || "verify_code".equals(nilType)
                || "risk_control".equals(nilType) || "captcha".equals(nilType)
                || sc == 2154 || sc == 10000 || sc == 8) {
            out.verificationRequired = true;
        }
        JSONObject biz = o.optJSONObject("business_config");
        JSONObject nextPage = biz != null ? biz.optJSONObject("next_page") : null;
        if (nextPage != null) {
            String sid = nextPage.optString("search_id", "");
            if (!sid.isEmpty()) out.searchId = sid;
            String bt = nextPage.optString("backtrace", "");
            if (!bt.isEmpty()) out.backtrace = bt;
        }
        if (out.searchId.isEmpty()) {
            JSONObject logPb = o.optJSONObject("log_pb");
            if (logPb != null && !logPb.optString("impr_id", "").isEmpty()) {
                out.searchId = logPb.optString("impr_id", "");
            } else {
                JSONObject extra = o.optJSONObject("extra");
                if (extra != null && !extra.optString("logid", "").isEmpty()) {
                    out.searchId = extra.optString("logid", "");
                }
            }
        }
        int cursor = nextPage != null && nextPage.optInt("cursor", 0) > 0 ? nextPage.optInt("cursor")
                : (nextPage != null && nextPage.optInt("offset", 0) > 0 ? nextPage.optInt("offset")
                : o.optInt("cursor", offset + 20));
        out.nextOffset = cursor > offset ? cursor : offset + 20;
        int hasMoreVal = biz != null && biz.has("has_more") ? biz.optInt("has_more", 0) : o.optInt("has_more", 0);
        out.hasMore = hasMoreVal != 0 || o.optBoolean("has_more", false);

        java.util.Set<String> seen = new java.util.HashSet<>();
        for (Aweme existing : out.items) seen.add(existing.id);
        probeSearchSchema(o);
        int rawCount = 0;
        for (String arrKey : new String[]{"data", "search_item_list", "aweme_list"}) {
            JSONArray data = o.optJSONArray(arrKey);
            if (data == null) continue;
            rawCount += data.length();
            for (int i = 0; i < data.length(); i++) {
                JSONObject row = data.optJSONObject(i);
                if (row == null) continue;
                collectSearchAweme(row.optJSONObject("aweme_info"), seen, out.items);
                if (row.has("aweme_id")) collectSearchAweme(row, seen, out.items);
                JSONArray nested = row.optJSONArray("aweme_list");
                if (nested != null) {
                    for (int j = 0; j < nested.length(); j++) {
                        collectSearchAweme(nested.optJSONObject(j), seen, out.items);
                    }
                }
            }
        }
        int statusCode = o.optInt("status_code", 0);
        out.debugNote = "ch=" + channel + " sc=" + statusCode + " raw=" + rawCount
                + " playable=" + out.items.size();
        out.statusCode = statusCode;
        Diag.i("search", "offset=" + offset + " " + out.debugNote + " more=" + out.hasMore);
        return !out.items.isEmpty();
    }

    private void collectSearchAweme(JSONObject info, java.util.Set<String> seen, List<Aweme> dest) {
        if (info == null) return;
        Aweme a = Aweme.from(info);
        if (a != null && !a.id.isEmpty() && !a.isAd && !a.images && a.playable() && seen.add(a.id)) {
            applyKnownInteractions(a);
            dest.add(a);
        }
    }

    public List<Aweme> feed(int count) throws IOException {
        return feed(count, null, true, this::nextRefreshIndex);
    }

    public interface FeedRefreshIndex {
        int next();
    }

    private synchronized int nextRefreshIndex() {
        int next = refreshIndex;
        refreshIndex = next == 9999 ? 1 : next + 1;
        return next;
    }

    public void rememberRecentGid(String awemeId) {
        if (awemeId == null || !awemeId.matches("[0-9]{6,22}")) return;
        synchronized (recentGids) {
            recentGids.remove(awemeId);
            recentGids.add(awemeId);
            while (recentGids.size() > 30) {
                java.util.Iterator<String> it = recentGids.iterator();
                it.next();
                it.remove();
            }
        }
    }

    public void seedRecentGids(java.util.Collection<String> ids) {
        if (ids == null || ids.isEmpty()) return;
        for (String id : ids) rememberRecentGid(id);
    }

    private String formatRecentGids(int maxCount) {
        synchronized (recentGids) {
            if (recentGids.isEmpty() || maxCount <= 0) return "";
            List<String> list = new ArrayList<>(recentGids);
            int from = Math.max(0, list.size() - maxCount);
            StringBuilder sb = new StringBuilder();
            for (int i = from; i < list.size(); i++) {
                if (sb.length() > 0) sb.append(',');
                sb.append(list.get(i));
            }
            return sb.toString();
        }
    }

    private static long normalizeCreateTimeMs(long raw) {
        if (raw <= 0L) return 0L;
        return raw < 10_000_000_000L ? raw * 1000L : raw;
    }

    private static boolean isOlderThanCutoff(Aweme a, long minCreateMs) {
        if (minCreateMs <= 0L || a == null || a.createTime <= 0L) return false;
        return normalizeCreateTimeMs(a.createTime) < minCreateMs;
    }

    public List<Aweme> feed(int count, Set<String> excludeIds, boolean firstPage,
                            FeedRefreshIndex refreshIndices) throws IOException {
        synchronized (feedPaceLock) {
            long now = System.currentTimeMillis();
            long minGap = 650L + (long) (Math.random() * 300L);
            long wait = lastFeedReqAt + minGap - now;
            if (wait > 0 && wait < 2000L) sleepQuietly(wait);
            lastFeedReqAt = System.currentTimeMillis();
        }
        bootstrap();
        List<Aweme> out = new ArrayList<>();
        List<Aweme> unseenOlderFallback = new ArrayList<>();
        List<Aweme> lastPlayableFallback = Collections.emptyList();
        Set<String> batchSeen = new HashSet<>();
        int reqCount = Math.max(count, 18);
        // Fast cold-start on page 1 (6 items), fuller batches on subsequent background pages (10 items)
        // so continuous swiping rarely hits feed pagination stalls!
        int targetMin = firstPage ? Math.min(count, 2) : Math.min(count, 10); // R18: start playing after the first page
        int maxAgeDays = 0;
        if (ink.pengfei.douyin.App.get() != null && ink.pengfei.douyin.App.get().store() != null) {
            maxAgeDays = ink.pengfei.douyin.App.get().store().feedMaxAgeDays();
        }
        long minCreateMs = maxAgeDays > 0
                ? (System.currentTimeMillis() - maxAgeDays * 86_400_000L) : 0L;
        int maxAttempts = minCreateMs > 0L ? 6 : 8;

        for (int attempt = 0; attempt < maxAttempts && out.size() < targetMin; attempt++) {
            if (!firstPage && attempt >= 5 && !out.isEmpty()) break;
            if (minCreateMs > 0L && attempt >= 3 && out.size() >= 3) break;
            if (attempt >= 3) {
                android.os.SystemClock.sleep(100L);
            }
            int refreshIdx = refreshIndices.next();
            String pullType = firstPage && attempt == 0 ? "0" : "2";
            Map<String, String> p = base();
            p.put("count", String.valueOf(reqCount));
            p.put("offset", "0");
            p.put("type", "0");
            p.put("max_cursor", "0");
            p.put("min_cursor", "0");
            p.put("refresh_index", String.valueOf(refreshIdx));
            p.put("video_type_select", "1");
            p.put("aweme_publish_time", "0");
            p.put("pull_type", pullType);
            p.put("tag_id", "");
            p.put("music_id", "");
            p.put("aweme_pc_rec_raw_data",
                    "{\"is_client\":false,\"ff_danmaku_status\":1,\"danmaku_switch_status\":1,\"is_auto_play\":1,\"is_full_screen\":1}");
            String gids = formatRecentGids(20);
            if (!gids.isEmpty()) p.put("recent_gid", gids);
            String svid = ensureVerifyFp();
            p.put("verifyFp", svid);
            p.put("fp", svid);
            p.put("msToken", cookies.get("msToken"));
            String attemptInfo = "attempt=" + (attempt + 1) + " pullType=" + pullType
                    + " refreshIdx=" + refreshIdx;
            JSONObject o = null;
            boolean usedAuthed = false;
            try {
                if (loggedIn()) {
                    o = json(getAuthedJson(HOST, "/aweme/v1/web/tab/feed/", p, HOST + "/?recommend=1"));
                    if (o != null && o.optJSONArray("aweme_list") != null
                            && o.optJSONArray("aweme_list").length() > 0) {
                        usedAuthed = true;
                    } else {
                        o = null;
                    }
                }
                if (o == null) {
                    o = json(getJson(HOST, "/aweme/v1/web/tab/feed/", p, HOST + "/?recommend=1", true));
                }
                if (o == null) {
                    o = json(getJson(HOST, "/aweme/v1/web/tab/feed/", p, HOST + "/", false));
                }
            } catch (IOException e) {
                Diag.i("feed", attemptInfo + " raw=0 filteredDup=0 filteredOld=0 fresh=0 error="
                        + e.getClass().getSimpleName());
                if (out.isEmpty() && unseenOlderFallback.isEmpty()
                        && (!firstPage || lastPlayableFallback.isEmpty())) {
                    throw e;
                }
                break;
            }
            JSONArray arr = o == null ? null : o.optJSONArray("aweme_list");
            int raw = arr == null ? 0 : arr.length();
            int filteredDup = 0;
            int filteredOld = 0;
            int before = out.size();
            List<Aweme> playable = new ArrayList<>();
            Set<String> responseIds = new HashSet<>();
            for (Aweme a : Aweme.list(arr)) {
                if (!a.playable() || a.images) continue;
                if (responseIds.add(a.id)) playable.add(a);
                rememberRecentGid(a.id);
                if (!batchSeen.add(a.id) || (excludeIds != null && excludeIds.contains(a.id))) {
                    filteredDup++;
                } else if (isOlderThanCutoff(a, minCreateMs)) {
                    filteredOld++;
                    unseenOlderFallback.add(a);
                } else {
                    out.add(a);
                }
            }
            if (!playable.isEmpty()) lastPlayableFallback = playable;
            Diag.i("feed", attemptInfo + " authed=" + usedAuthed + " raw=" + raw
                    + " filteredDup=" + filteredDup + " filteredOld=" + filteredOld
                    + " fresh=" + (out.size() - before));
            if (raw == 0) break;
        }
        if (out.isEmpty() && !unseenOlderFallback.isEmpty()) {
            Collections.sort(unseenOlderFallback, (a, b) ->
                    Long.compare(normalizeCreateTimeMs(b.createTime), normalizeCreateTimeMs(a.createTime)));
            int take = Math.min(3, unseenOlderFallback.size());
            Diag.w("feed", "no items within " + maxAgeDays + "d across attempts, taking "
                    + take + " newest unseen fallback items");
            return new ArrayList<>(unseenOlderFallback.subList(0, take));
        }
        if (firstPage && out.isEmpty() && !lastPlayableFallback.isEmpty()) {
            // 极端兜底：全部命中已看时只取 1 条垫底并立刻触发后续续页，绝不再把整批重复旧视频塞进列表
            Diag.w("feed", "all attempts filtered by seen cache, single fallback from raw=" + lastPlayableFallback.size());
            return Collections.singletonList(lastPlayableFallback.get(0));
        }
        return out;
    }

    public List<LiveRoom> liveFeed(int count) throws IOException {
        return liveList("/webcast/feed/", count, true);
    }

    public List<LiveRoom> liveFollowing(int count) throws IOException {
        FollowingLivePage page = followingLivePage(liveFollowOffset, count, false);
        liveFollowOffset = page.nextOffset;
        return page.rooms;
    }

    public void resetLiveOffsets() {
        synchronized (liveOffsetLock) {
            liveFeedOffset = 0;
            liveFollowOffset = 0;
        }
    }

    private List<LiveRoom> liveList(String path, int count, boolean recommend) throws IOException {
        bootstrap();
        int currentOffset;
        synchronized (liveOffsetLock) {
            currentOffset = recommend ? liveFeedOffset : liveFollowOffset;
        }
        Map<String, String> p = new LinkedHashMap<>();
        p.put("aid", "6383");
        p.put("app_name", "douyin_web");
        p.put("live_id", "1");
        p.put("device_platform", "web");
        p.put("language", "zh-CN");
        p.put("enter_from", "web_live");
        p.put("cookie_enabled", "true");
        p.put("screen_width", "1536");
        p.put("screen_height", "864");
        p.put("browser_language", "zh-CN");
        p.put("browser_platform", "Win32");
        p.put("browser_name", "Chrome");
        p.put("browser_version", "131.0.0.0");
        p.put("webcast_sdk_version", "1.0.14");
        p.put("count", String.valueOf(count));
        p.put("offset", String.valueOf(currentOffset));
        p.put("msToken", cookies.get("msToken"));
        Http.Resp r = getJson(LIVE_HOST, path, p, LIVE_HOST + "/", false);
        JSONObject o = json(r);
        if (o == null) {
            Diag.w("live-feed", "http=" + (r == null ? -1 : r.status) + " null-json offset=" + currentOffset);
            return new ArrayList<>();
        }
        List<LiveRoom> list = LiveRoom.list(o.optJSONArray("data"));
        Diag.i("live-feed", "http=" + r.status + " sc=" + o.optInt("status_code", 0)
                + " offset=" + currentOffset + " rooms=" + list.size());
        if (!list.isEmpty()) {
            synchronized (liveOffsetLock) {
                if (recommend) liveFeedOffset += list.size();
                else liveFollowOffset += list.size();
            }
        }
        return list;
    }

    private Map<String, String> liveParams() {
        Map<String, String> p = new LinkedHashMap<>();
        p.put("aid", "6383");
        p.put("app_name", "douyin_web");
        p.put("live_id", "1");
        p.put("device_platform", "web");
        p.put("language", "zh-CN");
        p.put("enter_from", "web_live");
        p.put("cookie_enabled", "true");
        p.put("screen_width", "1536");
        p.put("screen_height", "864");
        p.put("browser_language", "zh-CN");
        p.put("browser_platform", "Win32");
        p.put("browser_name", "Chrome");
        p.put("browser_version", "131.0.0.0");
        p.put("webcast_sdk_version", "1.0.14");
        p.put("msToken", cookies.get("msToken"));
        return p;
    }

    public static final class FollowingLivePage {
        public final List<LiveRoom> rooms;
        public final int nextOffset;
        public final boolean hasMore;
        public final boolean hadUnrecognizedRooms;

        private FollowingLivePage(List<LiveRoom> rooms, int nextOffset, boolean hasMore,
                                  boolean hadUnrecognizedRooms) {
            this.rooms = rooms;
            this.nextOffset = nextOffset;
            this.hasMore = hasMore;
            this.hadUnrecognizedRooms = hadUnrecognizedRooms;
        }
    }

    public static final class FollowingLiveException extends IOException {
        private FollowingLiveException(String message) {
            super(message);
        }
    }

    /** Independent pagination for the room picker and the recommendation feed. */
    public FollowingLivePage followingLivePage(int offset) throws IOException {
        return followingLivePage(offset, 20, true);
    }

    private FollowingLivePage followingLivePage(int offset, int count, boolean allowLookup) throws IOException {
        if (!loggedIn()) throw new FollowingLiveException("请先扫码登录");
        bootstrap();
        Map<String, String> p = base();
        p.put("scene", "aweme_pc_follow_top");
        p.put("version_code", "170400");
        p.put("version_name", "17.4.0");
        p.put("update_version_code", "170400");
        p.put("pc_libra_divert", "Windows");
        p.put("verifyFp", cookies.get("s_v_web_id"));
        p.put("fp", cookies.get("s_v_web_id"));
        p.put("msToken", cookies.get("msToken"));
        p.put("count", String.valueOf(count));
        p.put("offset", String.valueOf(offset));
        Http.Resp response = getJson(HOST, "/webcast/web/feed/follow/", p, HOST + "/?recommend=1", true);
        JSONObject o = json(response);
        int code = o == null ? -1 : o.optInt("status_code", -1);
        if (response.status != 200 || code != 0) {
            Diag.w("follow-live", "http=" + response.status + " code=" + code);
            if (code == 20003) throw new FollowingLiveException("抖音要求登录后查看关注直播");
            String detail = response.status != 200 ? "HTTP " + response.status
                    : (code == -1 ? "响应格式异常" : "接口状态 " + code);
            throw new FollowingLiveException("关注直播加载失败（" + detail + "）");
        }
        JSONArray data = o.optJSONArray("data");
        JSONObject page = o.optJSONObject("data");
        if (page != null) data = page.optJSONArray("data");
        else page = o;
        int received = data == null ? 0 : data.length();
        List<LiveRoom> rooms = LiveRoom.list(data, allowLookup);
        Diag.i("follow-live", "http=200 code=0 offset=" + offset + " received=" + received
                + " rooms=" + rooms.size());
        boolean unrecognized = allowLookup && received > 0 && rooms.isEmpty();
        if (unrecognized) {
            for (int i = 0; i < Math.min(received, 2); i++) {
                JSONObject row = data.optJSONObject(i);
                if (row == null) continue;
                JSONObject room = row.optJSONObject("room");
                JSONObject nested = row.optJSONObject("data");
                Diag.w("follow-live", "entry=" + structuralKeys(row)
                        + " room=" + structuralKeys(room) + " nested=" + structuralKeys(nested)
                        + " roomStatus=" + (room == null ? -1 : room.optInt("status", -1)));
            }
        }
        int next = page.optInt("offset", offset);
        if (next <= offset) next = offset + received;
        JSONObject extra = o.optJSONObject("extra");
        JSONObject pagination = !page.has("has_more") && extra != null && extra.has("has_more") ? extra : page;
        boolean more = pagination.has("has_more")
                ? pagination.optBoolean("has_more") || pagination.optInt("has_more") == 1 : received >= count;
        return new FollowingLivePage(rooms, next, more && received != 0, unrecognized);
    }

    private static String structuralKeys(JSONObject object) {
        if (object == null) return "-";
        List<String> keys = new ArrayList<>();
        java.util.Iterator<String> it = object.keys();
        while (it.hasNext() && keys.size() < 20) {
            String key = it.next();
            if (key.matches("[a-z_]{1,32}")) keys.add(key);
        }
        return keys.toString();
    }

    public LiveRoom liveRoom(String webRid) throws IOException {
        if (webRid == null || !webRid.matches("[0-9]{1,22}")) throw new IOException("直播间号格式有误");
        bootstrap();
        Map<String, String> p = liveParams();
        p.put("web_rid", webRid);
        p.put("is_need_double_stream", "false");
        Http.Resp r = getJson(LIVE_HOST, "/webcast/room/web/enter/", p,
                LIVE_HOST + "/" + webRid, false);
        JSONObject o = json(r);
        int sc = o == null ? -1 : o.optInt("status_code", 0);
        if (o == null || sc != 0) {
            Diag.w("live-room", "rid=" + webRid + " http=" + (r == null ? -1 : r.status) + " sc=" + sc);
            throw new IOException("直播间加载失败");
        }
        JSONObject data = o.optJSONObject("data");
        JSONArray list = data == null ? null : data.optJSONArray("data");
        JSONObject payload = list == null ? null : list.optJSONObject(0);
        int roomStatus = payload == null ? -1 : payload.optInt("status", 2);
        if (payload == null || roomStatus != 2) {
            Diag.i("live-room", "rid=" + webRid + " ended status=" + roomStatus);
            return null;
        }
        LiveRoom room = LiveRoom.from(payload);
        if (room.id.isEmpty() || !room.playable()) {
            Diag.w("live-room", "rid=" + webRid + " unplayable id=" + room.id);
            return null;
        }
        room.webRid = webRid;
        JSONObject owner = data.optJSONObject("user");
        if (owner != null && room.nick.isEmpty()) room.nick = owner.optString("nickname", "");
        Diag.i("live-room", "rid=" + webRid + " ok id=" + room.id + " hls=" + room.hlsMap.size());
        return room;
    }

    public static final class FollowingPage {
        public final List<Friend> authors;
        public final long nextCursor;
        public final boolean hasMore;

        private FollowingPage(List<Friend> authors, long nextCursor, boolean hasMore) {
            this.authors = authors;
            this.nextCursor = nextCursor;
            this.hasMore = hasMore;
        }
    }

    public FollowingPage followingPage(long cursor) throws IOException {
        return connectionsPage(cursor, false);
    }

    public FollowingPage connectionsPage(long cursor, boolean followers) throws IOException {
        if (!loggedIn()) throw new IOException("请先扫码登录");
        String secUid = selfSecUid();
        if (secUid == null) throw new IOException("未取得抖音账号信息");
        long maxTime = cursor == 0L ? System.currentTimeMillis() / 1000L : cursor;
        Map<String, String> p = base();
        p.put("user_id", selfUid());
        p.put("sec_user_id", secUid);
        p.put("max_time", String.valueOf(maxTime));
        p.put("min_time", "0");
        p.put("offset", "0");
        p.put("count", "20");
        p.put("source_type", "1");
        p.put("is_top", "1");
        p.put("verifyFp", cookies.get("s_v_web_id"));
        p.put("fp", cookies.get("s_v_web_id"));
        p.put("msToken", cookies.get("msToken"));
        String path = followers ? "/aweme/v1/web/user/follower/list/" : "/aweme/v1/web/user/following/list/";
        JSONObject o = json(getAuthedJson(HOST, path, p, HOST + "/user/" + Http.enc(secUid)));
        if (o == null || o.optInt("status_code", 0) != 0) throw new IOException("用户列表加载失败");
        String key = followers ? "followers" : "followings";
        if (!o.has(key)) throw new IOException("抖音未返回用户列表");
        JSONArray data = o.optJSONArray(key);
        List<Friend> authors = new ArrayList<>();
        if (data != null) {
            for (int i = 0; i < data.length(); i++) {
                JSONObject u = data.optJSONObject(i);
                if (u == null) continue;
                Friend author = new Friend();
                author.secUid = u.optString("sec_uid", "");
                if (author.secUid.isEmpty()) continue;
                author.id = Aweme.optId(u, "uid");
                author.name = u.optString("nickname", "");
                author.uniqueId = u.optString("unique_id", "");
                if (author.uniqueId.isEmpty()) {
                    String shortId = Aweme.optId(u, "short_id");
                    if (!"0".equals(shortId)) author.uniqueId = shortId;
                }
                author.avatar = Aweme.firstUrl(u.optJSONObject("avatar_thumb"));
                if (author.avatar.isEmpty()) author.avatar = Aweme.firstUrl(u.optJSONObject("avatar_small"));
                authors.add(author);
            }
        }
        long next = o.optLong("min_time");
        boolean more = o.optBoolean("has_more") || o.optInt("has_more") == 1;
        return new FollowingPage(authors, next, more && next > 0L && next != maxTime);
    }


    public UserProfile profile(String secUid) throws IOException {
        Map<String, String> p = base();
        p.put("sec_user_id", secUid);
        p.put("publish_video_strategy_type", "2");
        p.put("personal_center_strategy", "1");
        p.put("msToken", cookies.get("msToken"));
        JSONObject o = json(getJson(HOST, "/aweme/v1/web/user/profile/other/", p, HOST + "/user/" + secUid, false));
        if (o == null) return null;
        return UserProfile.from(o.optJSONObject("user"));
    }

    public List<Aweme> posts(String secUid, long maxCursor) throws IOException {
        return postPage(secUid, maxCursor).items;
    }

    public AwemePage postPage(String secUid, long maxCursor) throws IOException {
        Map<String, String> p = base();
        p.put("sec_user_id", secUid);
        p.put("count", "18");
        p.put("max_cursor", String.valueOf(maxCursor));
        p.put("locate_query", "false");
        p.put("publish_video_strategy_type", "2");
        p.put("msToken", cookies.get("msToken"));
        JSONObject o = json(getJson(HOST, "/aweme/v1/web/aweme/post/", p, HOST + "/user/" + secUid, true));
        return new AwemePage(o, "max_cursor", false);
    }

    public Aweme detail(String awemeId) {
        if (awemeId == null || !awemeId.matches("[0-9]{6,22}")) return null;
        try {
            Map<String, String> p = base();
            p.put("aweme_id", awemeId);
            p.put("msToken", cookies.get("msToken"));
            p.put("verifyFp", cookies.get("s_v_web_id"));
            p.put("fp", cookies.get("s_v_web_id"));
            JSONObject o = json(getJson(HOST, "/aweme/v1/web/aweme/detail/", p, HOST + "/video/" + awemeId, true));
            if (o != null) {
                Aweme a = Aweme.from(o.optJSONObject("aweme_detail"));
                if (a != null && awemeId.equals(a.id) && a.playable() && !a.images) return a;
            }
        } catch (Exception ignored) {
        }
        return resolveSharePage(awemeId);
    }

    public static final class DanmakuEntry implements Comparable<DanmakuEntry> {
        public final String id;
        public final long offsetMs;
        public final String text;

        public DanmakuEntry(String id, long offsetMs, String text) {
            this.id = id == null ? "" : id;
            this.offsetMs = Math.max(0L, offsetMs);
            this.text = text == null ? "" : text;
        }

        @Override
        public int compareTo(DanmakuEntry other) {
            return Long.compare(this.offsetMs, other.offsetMs);
        }
    }

    public static final class DanmakuSegment {
        public final long startMs;
        public final long endMs;
        public final long total;
        public final List<DanmakuEntry> entries = new ArrayList<>();

        public DanmakuSegment(long startMs, long endMs, long total) {
            this.startMs = startMs;
            this.endMs = endMs;
            this.total = total;
        }
    }

    /**
     * 拉取抖音原生时间轴弹幕分段（/aweme/v1/web/danmaku/get_v2/，服务端按 32 秒分片返回 offset_time 毫秒时间戳）。
     * 返回 null 表示请求或解析失败；成功但无弹幕时返回 total=0 的空分段。
     */
    public DanmakuSegment danmakuSegment(String awemeId, long durationMs, long startMs, long endMs) {
        if (awemeId == null || !awemeId.matches("[0-9]{6,22}")) return null;
        try {
            long cleanStart = Math.max(0L, startMs);
            long cleanDur = Math.max(cleanStart + 32000L, durationMs > 0 ? durationMs : 60000L);
            long cleanEnd = Math.max(cleanStart + 1000L, Math.min(cleanDur, endMs));
            Map<String, String> p = base();
            p.put("app_id", "1128");
            p.put("format", "json");
            p.put("group_id", awemeId);
            p.put("item_id", awemeId);
            p.put("duration", String.valueOf(cleanDur));
            p.put("start_time", String.valueOf(cleanStart));
            p.put("end_time", String.valueOf(cleanEnd));
            String ms = cookies.get("msToken");
            if (ms != null && !ms.isEmpty()) p.put("msToken", ms);
            JSONObject o = json(getJson(HOST, "/aweme/v1/web/danmaku/get_v2/", p, HOST + "/video/" + awemeId, false));
            if (o == null || o.optInt("status_code", -1) != 0) return null;
            long respStart = o.optLong("start_time", cleanStart);
            long respEnd = o.optLong("end_time", cleanEnd);
            long total = o.optLong("total", 0L);
            DanmakuSegment seg = new DanmakuSegment(respStart, respEnd, total);
            JSONArray arr = o.optJSONArray("danmaku_list");
            if (arr != null) {
                for (int i = 0; i < arr.length(); i++) {
                    JSONObject item = arr.optJSONObject(i);
                    if (item == null || item.optBoolean("is_ad", false)) continue;
                    String text = item.optString("text", "").trim();
                    if (text.isEmpty()) continue;
                    String id = Aweme.optId(item, "danmaku_id");
                    long offset = item.optLong("offset_time", 0L);
                    seg.entries.add(new DanmakuEntry(id, offset, text));
                }
                Collections.sort(seg.entries);
            }
            return seg;
        } catch (Exception ignored) {
            return null;
        }
    }

    public static final class CommentPage {
        public final List<CommentItem> items = new ArrayList<>();
        public final long nextCursor;
        public final boolean hasMore;
        public final long total;

        public CommentPage(long nextCursor, boolean hasMore, long total) {
            this.nextCursor = nextCursor;
            this.hasMore = hasMore;
            this.total = total;
        }
    }

    /** 分页获取视频一级热门评论列表。 */
    public CommentPage commentPage(String awemeId, String authorUid, String authorSecUid,
                                   long cursor, int count) throws IOException {
        if (awemeId == null || !awemeId.matches("[0-9]{6,22}")) {
            return new CommentPage(0L, false, 0L);
        }
        Map<String, String> p = base();
        p.put("aweme_id", awemeId);
        p.put("cursor", String.valueOf(Math.max(0L, cursor)));
        p.put("count", String.valueOf(Math.max(10, Math.min(30, count))));
        p.put("item_type", "0");
        p.put("insert_ids", "");
        p.put("whale_cut_token", "");
        p.put("cut_version", "1");
        p.put("rcFT", "");
        String svid = ensureVerifyFp();
        p.put("verifyFp", svid);
        p.put("fp", svid);
        String ms = cookies.get("msToken");
        if (ms != null && !ms.isEmpty()) p.put("msToken", ms);

        String referer = HOST + "/video/" + awemeId;
        Http.Resp r = getJson(HOST, "/aweme/v1/web/comment/list/", p, referer, true);
        JSONObject o = json(r);
        if (o == null) {
            r = getJson(HOST, "/aweme/v1/web/comment/list/", p, referer, false);
            o = json(r);
        }
        if (o == null || o.optInt("status_code", -1) != 0) {
            throw new IOException("评论加载失败");
        }
        long next = o.optLong("cursor", 0L);
        boolean more = (o.optInt("has_more", 0) == 1 || o.optBoolean("has_more", false)) && next > cursor;
        long total = Math.max(0L, o.optLong("total", 0L));
        CommentPage page = new CommentPage(next, more, total);
        JSONArray arr = o.optJSONArray("comments");
        if (arr != null) {
            for (int i = 0; i < arr.length(); i++) {
                CommentItem item = CommentItem.from(arr.optJSONObject(i), authorUid, authorSecUid);
                if (item != null) page.items.add(item);
            }
        }
        return page;
    }

    /** 分页获取某条一级评论下的二级回复列表。 */
    public CommentPage commentReplies(String awemeId, String commentId,
                                      String authorUid, String authorSecUid,
                                      long cursor, int count) throws IOException {
        if (awemeId == null || !awemeId.matches("[0-9]{6,22}")
                || commentId == null || !commentId.matches("[0-9]{4,24}")) {
            return new CommentPage(0L, false, 0L);
        }
        Map<String, String> p = base();
        p.put("item_id", awemeId);
        p.put("comment_id", commentId);
        p.put("cut_version", "1");
        p.put("cursor", String.valueOf(Math.max(0L, cursor)));
        p.put("count", String.valueOf(Math.max(5, Math.min(20, count))));
        p.put("item_type", "0");
        String svid = ensureVerifyFp();
        p.put("verifyFp", svid);
        p.put("fp", svid);
        String ms = cookies.get("msToken");
        if (ms != null && !ms.isEmpty()) p.put("msToken", ms);

        String referer = HOST + "/video/" + awemeId;
        Http.Resp r = getJson(HOST, "/aweme/v1/web/comment/list/reply/", p, referer, true);
        JSONObject o = json(r);
        if (o == null) {
            r = getJson(HOST, "/aweme/v1/web/comment/list/reply/", p, referer, false);
            o = json(r);
        }
        if (o == null || o.optInt("status_code", -1) != 0) {
            throw new IOException("回复加载失败");
        }
        long next = o.optLong("cursor", 0L);
        boolean more = (o.optInt("has_more", 0) == 1 || o.optBoolean("has_more", false)) && next > cursor;
        long total = Math.max(0L, o.optLong("total", 0L));
        CommentPage page = new CommentPage(next, more, total);
        JSONArray arr = o.optJSONArray("comments");
        if (arr != null) {
            for (int i = 0; i < arr.length(); i++) {
                CommentItem item = CommentItem.from(arr.optJSONObject(i), authorUid, authorSecUid);
                if (item != null) page.items.add(item);
            }
        }
        return page;
    }

    public List<String> comments(String awemeId, int count) {
        List<String> out = new ArrayList<>();
        if (awemeId == null || awemeId.isEmpty()) return out;
        try {
            Map<String, String> p = base();
            p.put("aweme_id", awemeId);
            p.put("cursor", "0");
            p.put("count", String.valueOf(Math.max(10, Math.min(50, count))));
            p.put("item_type", "0");
            p.put("insert_ids", "");
            p.put("whale_cut_token", "");
            p.put("cut_version", "1");
            p.put("msToken", cookies.get("msToken"));
            JSONObject o = json(getJson(HOST, "/aweme/v1/web/comment/list/", p, HOST + "/video/" + awemeId, false));
            if (o != null) {
                JSONArray arr = o.optJSONArray("comments");
                if (arr != null) {
                    for (int i = 0; i < arr.length(); i++) {
                        JSONObject c = arr.optJSONObject(i);
                        if (c == null) continue;
                        String text = c.optString("text", "");
                        if (!text.isEmpty()) out.add(text);
                    }
                }
            }
        } catch (Exception ignored) {
        }
        return out;
    }

    /** Fallback: public iesdouyin share page, no signature required. */
    private Aweme resolveSharePage(String awemeId) {
        try {
            Map<String, String> h = Http.map("User-Agent", MOBILE_UA,
                    "Accept", "text/html,application/xhtml+xml", "Referer", HOST + "/");
            Http.Resp r = Http.get("https://www.iesdouyin.com/share/video/" + awemeId + "/", h, null);
            if (r.text == null) return null;
            Matcher m = SHARE_PAGE_DATA.matcher(r.text);
            if (!m.find()) return null;
            JSONObject root = new JSONObject(m.group(1));
            JSONObject item = findItem(root.optJSONObject("loaderData"), awemeId);
            if (item == null) return null;
            Aweme a = Aweme.from(item);
            return a != null && a.playable() && !a.images ? a : null;
        } catch (Exception e) {
            return null;
        }
    }

    private JSONObject findItem(Object node, String awemeId) {
        if (node instanceof JSONObject) {
            JSONObject o = (JSONObject) node;
            if (awemeId.equals(Aweme.optId(o, "aweme_id")) && o.optJSONObject("video") != null) {
                return o;
            }
            java.util.Iterator<String> it = o.keys();
            while (it.hasNext()) {
                JSONObject r = findItem(o.opt(it.next()), awemeId);
                if (r != null) return r;
            }
        } else if (node instanceof JSONArray) {
            JSONArray arr = (JSONArray) node;
            for (int i = 0; i < arr.length(); i++) {
                JSONObject r = findItem(arr.opt(i), awemeId);
                if (r != null) return r;
            }
        }
        return null;
    }

    private Map<String, String> minimalWebParams(boolean includeWebId) {
        Map<String, String> p = new LinkedHashMap<>();
        p.put("device_platform", "webapp");
        p.put("aid", "6383");
        p.put("channel", "channel_pc_web");
        p.put("version_code", "170400");
        p.put("version_name", "17.4.0");
        if (includeWebId) {
            String webid = cookies.get("webid");
            if (webid != null && !webid.isEmpty()) p.put("webid", webid);
        }
        String uifid = cookies.get("UIFID");
        if (uifid == null || uifid.isEmpty()) uifid = cookies.get("UIFID_TEMP");
        if (uifid != null && !uifid.isEmpty()) p.put("uifid", uifid);
        return p;
    }

    private String ensureVerifyFp() {
        String svid = cookies.get("s_v_web_id");
        if (svid == null || svid.isEmpty()) {
            svid = verifyFp();
            cookies.put("s_v_web_id", svid);
        }
        return svid;
    }

    /** Immutable identity of an interaction, captured before it is queued or retried. */
    public final class ActionSession {
        private final int session;
        private final long epoch;

        private ActionSession() {
            synchronized (loginContextLock) {
                session = loginSessionVersion();
                epoch = cookies.authEpoch();
            }
        }

        public boolean isCurrent() {
            synchronized (loginContextLock) {
                return session == loginSessionVersion() && epoch == cookies.authEpoch();
            }
        }

        private void requireCurrent() throws IOException {
            if (!isCurrent()) throw new IOException("登录状态已变化，请重试");
        }

        private String fingerprint() throws IOException {
            synchronized (loginContextLock) {
                requireCurrent();
                return ensureVerifyFp();
            }
        }

        private void prepareRetry(boolean rotate) throws IOException {
            LoginSessionContext ctx;
            synchronized (loginContextLock) {
                requireCurrent();
                ctx = loginContext;
                if (rotate) rotateVerifyFp();
            }
            if (rotate) {
                try { Thread.sleep(300); }
                catch (InterruptedException e) {
                    Thread.currentThread().interrupt();
                    throw new IOException(e);
                }
            } else {
                bootstrap(true, 8000L, ctx);
            }
            requireCurrent();
        }

        // Pin the Cookie header before releasing the lock. Never let Http resnapshot a different
        // account between the final check and dispatch. Neither HEAD nor POST follows redirects.
        private Http.Resp request(String method, String url, Map<String, String> headers, String body) throws IOException {
            synchronized (loginContextLock) {
                requireCurrent();
                String cookie = cookies.headerFor(url, epoch);
                if (!cookie.isEmpty()) headers.put("Cookie", cookie);
            }
            Http.Resp response = Http.request(method, url, headers, body, null, false, false);
            synchronized (loginContextLock) {
                requireCurrent();
                if (!cookies.mergeResponseHeaders(response.url, response.headers, epoch))
                    throw new IOException("登录状态已变化，请重试");
                response.authEpoch = epoch;
            }
            return response;
        }
    }

    public ActionSession actionSession() { return new ActionSession(); }

    private Http.Resp postSignedForm(String path, Map<String, String> p, String form, String referer,
                                     ActionSession account) throws IOException {
        String qs = Http.query(p);
        String url = HOST + path + "?" + qs + "&a_bogus=" + Http.enc(Abogus.sign(qs));
        Map<String, String> h;
        synchronized (loginContextLock) {
            account.requireCurrent();
            h = authedHeaders(path, referer, loginContext);
        }
        String csrf = webCsrf(referer, account);
        if (!csrf.isEmpty()) h.put("x-secsdk-csrf-token", csrf);
        h.put("Content-Type", "application/x-www-form-urlencoded; charset=UTF-8");
        Http.Resp r = account.request("POST", url, h, form);
        captureResponseMeta(r);
        return r;
    }

    public String lastLikeError() { return lastLikeError; }
    public boolean lastLikeAuthError() { return lastLikeAuthError; }

    public boolean like(String awemeId, boolean like) {
        return like(awemeId, like, actionSession());
    }

    public boolean like(String awemeId, boolean like, ActionSession account) {
        synchronized (loginContextLock) {
            if (!account.isCurrent()) return false;
            lastLikeError = "";
            lastLikeAuthError = false;
            if (account.session == 0) {
                lastLikeAuthError = true;
                lastLikeError = "请先扫码登录";
                return false;
            }
            if (awemeId == null || !awemeId.matches("[0-9]{6,22}")) return false;
        }
        try {
            boolean ok = like ? commitDigg(awemeId, true, 2, account)
                    : (cancelDiggMulti(awemeId, account) || commitDigg(awemeId, false, 2, account));
            if (!ok) return false;
            synchronized (loginContextLock) {
                if (!account.isCurrent()) return false;
                lastLikeError = "";
                lastLikeAuthError = false;
                likedInSession.put(awemeId, like);
                likeRevision.incrementAndGet();
            }
            return ok;
        } catch (Exception e) {
            android.util.Log.d("dytv-actions", (like ? "like" : "unlike") + " error " + e);
            synchronized (loginContextLock) {
                if (account.isCurrent()) lastLikeError = e.getMessage() == null ? "网络异常" : e.getMessage();
            }
            return false;
        }
    }

    private boolean commitDigg(String awemeId, boolean like, int retriesLeft, ActionSession account) throws IOException {
        Map<String, String> p = base();
        String svid = account.fingerprint();
        p.put("verifyFp", svid);
        p.put("fp", svid);
        p.put("msToken", cookies.get("msToken"));
        String form = Http.query(Http.map("aweme_id", awemeId, "item_type", "0", "type", like ? "1" : "0"));
        Http.Resp r = postSignedForm("/aweme/v1/web/commit/item/digg/", p, form,
                HOST + "/?recommend=1", account);
        JSONObject o = json(r);
        int code = o == null ? -1 : o.optInt("status_code", -1);
        boolean ok = o != null && code == 0;
        String bdt = r.header("X-Vc-Bdturing-Parameters");
        String tgRes = r.header("Bd-Ticket-Guard-Result");
        String tgKey = r.header("Bd-Ticket-Guard-Key-Sign-Result");
        android.util.Log.d("dytv-actions", (like ? "like" : "unlike-commit")
                + " HTTP " + r.status + ", code=" + code
                + ", bdt=" + (bdt != null) + ", tg=" + tgRes + "/" + tgKey
                + ", body=" + (r.text == null ? "null" : r.text.substring(0, Math.min(200, r.text.length()))));
        if (!ok && retriesLeft > 0 && (bdt != null || code == 8)) {
            account.prepareRetry(bdt != null);
            return commitDigg(awemeId, like, retriesLeft - 1, account);
        }
        synchronized (loginContextLock) {
            if (!account.isCurrent()) return false;
            if (ok) return true;
            if (code == 8) {
                lastLikeAuthError = true;
                lastLikeError = "登录会话已失效，请重新扫码";
            } else if (bdt != null) {
                lastLikeError = "触发安全验证，请稍后再试";
            } else if (r.status == 403 || "1104".equals(tgRes)) {
                lastLikeError = "请求签名校验未通过（" + r.status + "）";
            } else if (o != null && !o.optString("status_msg").isEmpty()) {
                lastLikeError = o.optString("status_msg");
            }
        }
        return false;
    }

    private boolean cancelDiggMulti(String awemeId, ActionSession account) throws IOException {
        Map<String, String> p = minimalWebParams(true);
        String svid = account.fingerprint();
        p.put("verifyFp", svid);
        p.put("fp", svid);
        p.put("msToken", cookies.get("msToken"));
        String itemTypeMap = "{\"" + awemeId + "\":0}";
        String form = Http.query(Http.map("aweme_ids", awemeId, "item_type_map", itemTypeMap));
        Http.Resp r = postSignedForm("/aweme/v1/web/cancel/item/digg/multi/", p, form,
                HOST + "/user/self?showTab=like", account);
        JSONObject o = json(r);
        int code = o == null ? -1 : o.optInt("status_code", -1);
        boolean ok = o != null && code == 0;
        String tgRes = r.header("Bd-Ticket-Guard-Result");
        android.util.Log.d("dytv-actions", "unlike-multi HTTP " + r.status
                + ", code=" + code + ", tg=" + tgRes
                + ", body=" + (r.text == null ? "null" : r.text.substring(0, Math.min(200, r.text.length()))));
        synchronized (loginContextLock) {
            if (!account.isCurrent()) return false;
            if (!ok && code == 8) {
                lastLikeAuthError = true;
                lastLikeError = "登录会话已失效，请重新扫码";
            }
        }
        return ok;
    }

    public long likeRevision() { return likeRevision.get(); }

    public long collectRevision() { return collectRevision.get(); }

    public String lastCollectError() { return lastCollectError; }

    public boolean lastCollectAuthError() { return lastCollectAuthError; }

    public boolean collect(String awemeId, boolean collect) {
        return collect(awemeId, collect, actionSession());
    }

    public boolean collect(String awemeId, boolean collect, ActionSession account) {
        synchronized (loginContextLock) {
            if (!account.isCurrent()) return false;
            lastCollectError = "";
            lastCollectAuthError = false;
            if (account.session == 0) {
                lastCollectAuthError = true;
                lastCollectError = "请先扫码登录";
                return false;
            }
            if (awemeId == null || !awemeId.matches("[0-9]{6,22}")) return false;
        }
        try {
            boolean ok = commitCollect(awemeId, collect, 2, account);
            if (!ok) return false;
            synchronized (loginContextLock) {
                if (!account.isCurrent()) return false;
                lastCollectError = "";
                lastCollectAuthError = false;
                collectedInSession.put(awemeId, collect);
                collectRevision.incrementAndGet();
            }
            return ok;
        } catch (Exception e) {
            android.util.Log.d("dytv-actions", (collect ? "collect" : "uncollect") + " error " + e);
            synchronized (loginContextLock) {
                if (account.isCurrent()) lastCollectError = e.getMessage() == null ? "网络异常" : e.getMessage();
            }
            return false;
        }
    }

    private boolean commitCollect(String awemeId, boolean collect, int retriesLeft, ActionSession account) throws IOException {
        Map<String, String> p = base();
        String svid = account.fingerprint();
        p.put("verifyFp", svid);
        p.put("fp", svid);
        p.put("msToken", cookies.get("msToken"));
        String form = Http.query(Http.map(
                "action", collect ? "1" : "0",
                "aweme_id", awemeId,
                "aweme_type", "0"));
        Http.Resp r = postSignedForm("/aweme/v1/web/aweme/collect/", p, form,
                HOST + "/?recommend=1", account);
        JSONObject o = json(r);
        int code = o == null ? -1 : o.optInt("status_code", -1);
        boolean ok = o != null && code == 0;
        String bdt = r.header("X-Vc-Bdturing-Parameters");
        String tgRes = r.header("Bd-Ticket-Guard-Result");
        android.util.Log.d("dytv-actions", (collect ? "collect" : "uncollect")
                + " HTTP " + r.status + ", code=" + code + ", bdt=" + (bdt != null)
                + ", tg=" + tgRes
                + ", body=" + (r.text == null ? "null" : r.text.substring(0, Math.min(200, r.text.length()))));
        if (!ok && retriesLeft > 0 && (bdt != null || code == 8)) {
            account.prepareRetry(bdt != null);
            return commitCollect(awemeId, collect, retriesLeft - 1, account);
        }
        synchronized (loginContextLock) {
            if (!account.isCurrent()) return false;
            if (ok) return true;
            if (code == 8) {
                lastCollectAuthError = true;
                lastCollectError = "登录会话已失效，请重新扫码";
            } else if (bdt != null) {
                lastCollectError = "触发安全验证，请稍后再试";
            } else if (r.status == 403 || "1104".equals(tgRes)) {
                lastCollectError = "请求签名校验未通过（" + r.status + "）";
            } else if (o != null && !o.optString("status_msg").isEmpty()) {
                lastCollectError = o.optString("status_msg");
            }
        }
        return false;
    }

    public void applyKnownLike(Aweme item) {
        applyKnownInteractions(item);
    }

    public void applyKnownInteractions(Aweme item) {
        if (item == null || item.id == null) return;
        Boolean liked = likedInSession.get(item.id);
        if (liked != null) {
            boolean wasLiked = item.userDigged == 1;
            item.userDigged = liked ? 1 : 0;
            if (wasLiked != liked) {
                item.diggCount = Math.max(0L, item.diggCount + (liked ? 1L : -1L));
            }
        }
        Boolean collected = collectedInSession.get(item.id);
        if (collected != null) {
            boolean wasCollected = item.userCollected == 1;
            item.userCollected = collected ? 1 : 0;
            if (wasCollected != collected) {
                item.collectCount = Math.max(0L, item.collectCount + (collected ? 1L : -1L));
            }
        }
    }

    public String lastFollowError() { return lastFollowError; }
    public boolean lastFollowAuthError() { return lastFollowAuthError; }
    public long followRevision() { return followRevision.get(); }

    public boolean isFollowed(String secUid, boolean fallback) {
        if (secUid != null && !secUid.isEmpty()) {
            Boolean cached = followedInSession.get(secUid);
            if (cached != null) return cached;
        }
        return fallback;
    }

    public boolean follow(String secUid, String uid, boolean follow) {
        return follow(secUid, uid, follow, actionSession());
    }

    public boolean follow(String secUid, String uid, boolean follow, ActionSession account) {
        String cleanSec = secUid == null ? "" : secUid.trim();
        String cleanUid = uid == null ? "" : uid.trim();
        synchronized (loginContextLock) {
            if (!account.isCurrent()) return false;
            lastFollowError = "";
            lastFollowAuthError = false;
            if (account.session == 0) {
                lastFollowAuthError = true;
                lastFollowError = "请先扫码登录";
                return false;
            }
            if (cleanSec.isEmpty() && cleanUid.isEmpty()) {
                lastFollowError = "缺少作者标识";
                return false;
            }
        }
        try {
            boolean ok = commitFollow(cleanSec, cleanUid, follow, 2, account);
            if (!ok) return false;
            synchronized (loginContextLock) {
                if (!account.isCurrent()) return false;
                lastFollowError = "";
                lastFollowAuthError = false;
                if (!cleanSec.isEmpty()) followedInSession.put(cleanSec, follow);
                followRevision.incrementAndGet();
            }
            return ok;
        } catch (Exception e) {
            android.util.Log.d("dytv-actions", (follow ? "follow" : "unfollow") + " error " + e);
            synchronized (loginContextLock) {
                if (account.isCurrent()) lastFollowError = e.getMessage() == null ? "网络异常" : e.getMessage();
            }
            return false;
        }
    }

    private boolean commitFollow(String secUid, String uid, boolean follow, int retriesLeft, ActionSession account) throws IOException {
        Map<String, String> p = base();
        String svid = account.fingerprint();
        p.put("verifyFp", svid);
        p.put("fp", svid);
        p.put("msToken", cookies.get("msToken"));
        Map<String, String> bodyMap = new LinkedHashMap<>();
        if (!uid.isEmpty()) bodyMap.put("user_id", uid);
        if (!secUid.isEmpty()) bodyMap.put("sec_user_id", secUid);
        bodyMap.put("type", follow ? "1" : "0");
        bodyMap.put("from", "19");
        bodyMap.put("from_pre", "0");
        bodyMap.put("channel_id", "0");
        String referer = !secUid.isEmpty() ? HOST + "/user/" + Http.enc(secUid) : HOST + "/?recommend=1";
        Http.Resp r = postSignedForm("/aweme/v1/web/commit/follow/user/", p, Http.query(bodyMap), referer, account);
        JSONObject o = json(r);
        int code = o == null ? -1 : o.optInt("status_code", -1);
        boolean ok = o != null && code == 0;
        String bdt = r.header("X-Vc-Bdturing-Parameters");
        String tgRes = r.header("Bd-Ticket-Guard-Result");
        String tgKey = r.header("Bd-Ticket-Guard-Key-Sign-Result");
        android.util.Log.d("dytv-actions", (follow ? "follow" : "unfollow")
                + " HTTP " + r.status + ", code=" + code
                + ", bdt=" + (bdt != null) + ", tg=" + tgRes + "/" + tgKey
                + ", hasTicket=" + ticketGuard.hasTicket()
                + ", body=" + (r.text == null ? "null" : r.text.substring(0, Math.min(200, r.text.length()))));
        if (!ok && r.status == 403) {
            account.requireCurrent();
            Map<String, String> p2 = base();
            p2.putAll(bodyMap);
            p2.put("verifyFp", svid);
            p2.put("fp", svid);
            p2.put("msToken", cookies.get("msToken"));
            Http.Resp r2 = postSignedForm("/aweme/v1/web/commit/follow/user/", p2, "", referer, account);
            JSONObject o2 = json(r2);
            int code2 = o2 == null ? -1 : o2.optInt("status_code", -1);
            boolean ok2 = o2 != null && code2 == 0;
            String bdt2 = r2.header("X-Vc-Bdturing-Parameters");
            String tgRes2 = r2.header("Bd-Ticket-Guard-Result");
            String tgKey2 = r2.header("Bd-Ticket-Guard-Key-Sign-Result");
            android.util.Log.d("dytv-actions", (follow ? "follow-qs" : "unfollow-qs")
                    + " HTTP " + r2.status + ", code=" + code2
                    + ", bdt=" + (bdt2 != null) + ", tg=" + tgRes2 + "/" + tgKey2
                    + ", hasTicket=" + ticketGuard.hasTicket()
                    + ", body=" + (r2.text == null ? "null" : r2.text.substring(0, Math.min(200, r2.text.length()))));
            if (ok2 || r2.status != 403) {
                r = r2;
                o = o2;
                code = code2;
                ok = ok2;
                bdt = bdt2;
                tgRes = tgRes2;
            }
        }
        if (!ok && retriesLeft > 0 && (bdt != null || code == 8)) {
            account.prepareRetry(bdt != null);
            return commitFollow(secUid, uid, follow, retriesLeft - 1, account);
        }
        synchronized (loginContextLock) {
            if (!account.isCurrent()) return false;
            if (ok) return true;
            if (code == 8) {
                lastFollowAuthError = true;
                lastFollowError = "登录会话已失效，请重新扫码";
            } else if (bdt != null) {
                lastFollowError = "触发安全验证，请稍后再试";
            } else if ((r.status == 403 || "1104".equals(tgRes)) && !ticketGuard.hasTicket()) {
                lastFollowAuthError = true;
                lastFollowError = "当前登录凭证不完整，请到「我的」重新扫码登录";
            } else if (r.status == 403 || "1104".equals(tgRes)) {
                lastFollowError = "请求签名校验未通过（" + r.status + "）";
            } else if (o != null && !o.optString("status_msg").isEmpty()) {
                lastFollowError = o.optString("status_msg");
            } else {
                lastFollowError = "操作失败（" + code + "）";
            }
        }
        return false;
    }

    /** 关注页视频流：已关注创作者发布的视频（分页），不可用时回退朋友流。 */
    public FamiliarPage followFeedPage(long cursor) throws IOException {
        if (!loggedIn()) throw new IOException("请先扫码登录");
        Map<String, String> p = base();
        p.put("cursor", String.valueOf(cursor));
        p.put("level", "1");
        p.put("count", "20");
        p.put("pull_type", cursor == 0 ? "1" : "2");
        p.put("refresh_type", cursor == 0 ? "1" : "0");
        p.put("feed_style", "0");
        p.put("filter_warn", "0");
        String svid = ensureVerifyFp();
        p.put("verifyFp", svid);
        p.put("fp", svid);
        p.put("msToken", cookies.get("msToken"));
        try {
            Http.Resp r = getAuthedJson(HOST, "/aweme/v1/web/follow/feed/", p, HOST + "/follow");
            JSONObject o = json(r);
            int sc = o == null ? -1 : o.optInt("status_code", -1);
            if (o != null && sc == 0) {
                FamiliarPage page = new FamiliarPage();
                JSONArray arr = o.optJSONArray("data");
                if (arr == null || arr.length() == 0) arr = o.optJSONArray("aweme_list");
                if (arr != null) {
                    for (int i = 0; i < arr.length(); i++) {
                        JSONObject row = arr.optJSONObject(i);
                        if (row == null) continue;
                        JSONObject aw = row.optJSONObject("aweme");
                        if (aw == null) aw = row;
                        Aweme a = Aweme.from(aw);
                        if (a != null && !a.id.isEmpty() && !a.images) {
                            a.authorFollowStatus = 1;
                            page.items.add(a);
                        }
                    }
                }
                long next = o.optLong("cursor", 0L);
                if (next <= 0L) next = o.optLong("max_cursor", 0L);
                if (next <= 0L) next = o.optLong("min_time", 0L);
                page.nextCursor = next > 0L ? next : cursor;
                boolean moreFlag = o.optInt("has_more", 0) == 1 || o.optBoolean("has_more");
                page.hasMore = moreFlag && !page.items.isEmpty() && (next > 0L && next != cursor);
                Diag.i("follow-feed", "cursor=" + cursor + " items=" + page.items.size()
                        + " next=" + page.nextCursor + " hasMore=" + page.hasMore);
                if (!page.items.isEmpty() || cursor > 0) return page;
            } else {
                Diag.w("follow-feed", "http=" + r.status + " sc=" + sc);
            }
        } catch (Exception e) {
            Diag.w("follow-feed", "err=" + e.getMessage());
        }
        return familiarPage(20, cursor);
    }


    private String webCsrf(String referer, ActionSession account) {
        long now = System.currentTimeMillis();
        synchronized (loginContextLock) {
            if (!account.isCurrent()) return "";
            if (!cachedCsrfToken.isEmpty() && cachedCsrfSession == account.session
                    && cachedCsrfEpoch == account.epoch && now - cachedCsrfAt < 10 * 60 * 1000L) {
                return cachedCsrfToken;
            }
        }
        try {
            Http.Resp response = account.request("HEAD", HOST + "/service/2/abtest_config/",
                    Http.map("Referer", referer, "x-secsdk-csrf-request", "1", "x-secsdk-csrf-version", "1.2.22"), null);
            String raw = response.header("X-Ware-Csrf-Token");
            String[] parts = raw == null ? new String[0] : raw.split(",", -1);
            String token = parts.length > 1 ? parts[1].trim() : "";
            synchronized (loginContextLock) {
                if (token.isEmpty() || !account.isCurrent()) return "";
                cachedCsrfToken = token;
                cachedCsrfAt = now;
                cachedCsrfSession = account.session;
                cachedCsrfEpoch = account.epoch;
                return token;
            }
        } catch (IOException ignored) { return ""; }
    }

    public String cachedSelfSecUid() {
        synchronized (loginContextLock) {
            if (!loggedIn()) return "";
            String secUid = cachedSelfUser == null ? "" : cachedSelfUser.optString("sec_uid", "");
            return secUid.isEmpty() ? cookies.getAccountSecUid() : secUid;
        }
    }

    public String selfSecUid() {
        JSONObject u = selfUser();
        if (u == null) return null;
        String sec = u.optString("sec_uid", "");
        return sec.isEmpty() ? null : sec;
    }

    public AwemePage likedPage(String secUid, long maxCursor) throws IOException {
        // 喜欢列表需要 base() 浏览器参数 + uifid + verifyFp/fp（不能带 webid）且始终保留 x-tt-argus=1。
        Map<String, String> p = base();
        p.put("sec_user_id", secUid);
        p.put("max_cursor", String.valueOf(maxCursor));
        p.put("min_cursor", "0");
        p.put("count", "18");
        p.put("msToken", cookies.get("msToken"));
        String svid = ensureVerifyFp();
        p.put("verifyFp", svid);
        p.put("fp", svid);
        p.remove("webid");
        String path = "/aweme/v1/web/aweme/favorite/";
        String referer = HOST + "/user/" + Http.enc(secUid) + "?showTab=like";
        Http.Resp response = getJson(HOST, path, p, referer, true);
        JSONObject o = json(response);
        int[] waits = {500, 800, 1200, 1500};
        for (int attempt = 0; attempt < waits.length && o == null && response.status == 200; attempt++) {
            // Douyin /aweme/favorite/ 对短时连续请求容易返回 200 空响应(bdt)；保持原 s_v_web_id 退避重试。
            android.os.SystemClock.sleep(waits[attempt]);
            if (attempt % 2 == 0) {
                p.put("msToken", "");
            } else {
                String tok = cookies.get("msToken");
                p.put("msToken", tok == null ? "" : tok);
            }
            response = getJson(HOST, path, p, referer, true);
            o = json(response);
        }
        int status = o == null ? -1 : o.optInt("status_code", -1);
        if (status != 0) {
            android.util.Log.d("dytv-actions", "Liked list HTTP " + response.status + ", status=" + status
                    + ", bdt=" + (response.header("X-Vc-Bdturing-Parameters") != null)
                    + ", body=" + (response.text == null ? "null"
                    : response.text.substring(0, Math.min(200, response.text.length()))));
            throw new IOException("喜欢列表加载失败");
        }
        return new AwemePage(o, "max_cursor", true);
    }

    public List<Aweme> collections(int count) throws IOException {
        return collectionPage(count, 0).items;
    }

    public AwemePage collectionPage(int count, long cursor) throws IOException {
        Map<String, String> p = base();
        p.put("count", String.valueOf(count));
        p.put("cursor", String.valueOf(cursor));
        p.put("publish_video_strategy_type", "2");
        p.put("msToken", cookies.get("msToken"));
        String qs = Http.query(p);
        String url = HOST + "/aweme/v1/web/aweme/listcollection/?" + qs
                + "&a_bogus=" + Http.enc(Abogus.signForm(qs, "{}"));
        Map<String, String> h = headers(HOST + "/user/self", true);
        h.put("Content-Type", "application/json");
        Http.Resp r = Http.postForm(url, h, "{}", cookies);
        JSONObject o = json(r);
        return new AwemePage(o, "cursor", false, true);
    }

    public static final class AwemePage {
        public final List<Aweme> items = new ArrayList<>();
        public final long nextCursor;
        public final boolean hasMore;

        private AwemePage(JSONObject response, String cursorField, boolean liked) throws IOException {
            this(response, cursorField, liked, false);
        }

        private AwemePage(JSONObject response, String cursorField, boolean liked, boolean collected) throws IOException {
            if (response == null || response.optInt("status_code", 0) != 0) {
                throw new IOException("抖音未返回作品列表");
            }
            nextCursor = response.optLong(cursorField);
            hasMore = response.optBoolean("has_more") || response.optInt("has_more") == 1;
            for (Aweme item : Aweme.list(response.optJSONArray("aweme_list"))) {
                if (item.images) continue;
                if (liked) item.userDigged = 1;
                if (collected) item.userCollected = 1;
                items.add(item);
            }
        }
    }

    /** 抖音好友（互关 + 最近私信），按最近互动排序。 */
    public List<Friend> contacts() throws IOException {
        Map<String, String> p = base();
        p.put("count", "50");
        p.put("source", "coldup");
        p.put("max_time", "0");
        p.put("min_time", "0");
        p.put("need_remove_share_panel", "true");
        p.put("need_sorted_info", "true");
        p.put("with_fstatus", "1");
        p.put("msToken", cookies.get("msToken"));
        JSONObject o = json(getJson(HOST, "/aweme/v1/web/im/spotlight/relation/", p, HOST + "/", false));
        List<Friend> out = new ArrayList<>();
        if (o == null) return out;
        Map<String, Long> recent = new HashMap<>();
        JSONArray shares = o.optJSONArray("single_recent_share_users");
        if (shares != null) {
            for (int i = 0; i < shares.length(); i++) {
                JSONObject s = shares.optJSONObject(i);
                if (s == null) continue;
                recent.put(s.optString("uid", ""), s.optLong("timestamp"));
            }
        }
        JSONArray arr = o.optJSONArray("followings");
        if (arr != null) {
            for (int i = 0; i < arr.length(); i++) {
                JSONObject u = arr.optJSONObject(i);
                if (u == null) continue;
                Friend f = new Friend();
                f.id = u.optString("uid", "");
                f.name = u.optString("nickname", "");
                f.secUid = u.optString("sec_uid", "");
                f.uniqueId = u.optString("unique_id", "");
                f.avatar = Aweme.firstUrl(u.optJSONObject("avatar_small"));
                if (f.avatar.isEmpty()) f.avatar = Aweme.firstUrl(u.optJSONObject("avatar_thumb"));
                Long t = recent.get(f.id);
                if (t != null) f.lastActive = t;
                if (f.id.isEmpty()) f.id = f.secUid.isEmpty() ? f.name : f.secUid;
                if (!f.name.isEmpty()) out.add(f);
            }
        }
        Collections.sort(out, (a, b) -> Long.compare(b.lastActive, a.lastActive));
        return out;
    }

    /** 朋友页信息流：好友发布 / 分享的视频（分页）。 */
    public FamiliarPage familiarPage(int count, long cursor) throws IOException {
        Map<String, String> p = base();
        p.put("count", String.valueOf(count));
        p.put("cursor", String.valueOf(cursor));
        p.put("msToken", cookies.get("msToken"));
        JSONObject o = json(getJson(HOST, "/aweme/v1/web/familiar/feed/", p, HOST + "/", true));
        FamiliarPage page = new FamiliarPage();
        if (o == null || o.optInt("status_code", 0) != 0) {
            throw new IOException("朋友分享加载失败");
        }
        JSONArray arr = o.optJSONArray("data");
        if (arr != null) {
            for (int i = 0; i < arr.length(); i++) {
                JSONObject item = arr.optJSONObject(i);
                if (item == null) continue;
                Aweme a = Aweme.from(item.optJSONObject("aweme"));
                if (a != null && !a.id.isEmpty() && !a.images) page.items.add(a);
            }
        }
        page.nextCursor = o.optLong("cursor");
        page.hasMore = !page.items.isEmpty();
        return page;
    }

    public static final class FamiliarPage {
        public final List<Aweme> items = new ArrayList<>();
        public long nextCursor;
        public boolean hasMore;
    }

    /** 朋友页信息流：好友发布 / 分享的视频。 */
    public List<Aweme> familiarFeed(int count) throws IOException {
        Map<String, String> p = base();
        p.put("count", String.valueOf(count));
        p.put("cursor", "0");
        p.put("msToken", cookies.get("msToken"));
        JSONObject o = json(getJson(HOST, "/aweme/v1/web/familiar/feed/", p, HOST + "/", true));
        List<Aweme> out = new ArrayList<>();
        if (o == null) return out;
        JSONArray arr = o.optJSONArray("data");
        if (arr == null) return out;
        for (int i = 0; i < arr.length(); i++) {
            JSONObject item = arr.optJSONObject(i);
            if (item == null) continue;
            Aweme a = Aweme.from(item.optJSONObject("aweme"));
            if (a != null && !a.id.isEmpty() && !a.images) out.add(a);
        }
        return out;
    }

    private JSONObject fetchHistoryPage(long cursor) throws IOException {
        Map<String, String> p = base();
        p.put("max_cursor", String.valueOf(Math.max(0L, cursor)));
        p.put("count", "20");
        p.put("directory", "0");
        p.put("category", "0");
        p.put("status", "-1");
        String svid = ensureVerifyFp();
        p.put("verifyFp", svid);
        p.put("fp", svid);
        p.put("msToken", cookies.get("msToken"));
        String path = "/aweme/v1/web/history/read/";
        String referer = HOST + "/user/self?from_tab_name=main&showTab=record";
        Http.Resp r = getAuthedJson(HOST, path, p, referer);
        JSONObject o = json(r);
        if (o == null || o.optInt("status_code", -1) != 0) {
            r = getJson(HOST, path, p, referer, true);
            JSONObject fallback = json(r);
            if (fallback != null) o = fallback;
        }
        return o;
    }

    public AwemePage historyPage(long cursor) throws IOException {
        return new AwemePage(fetchHistoryPage(cursor), "max_cursor", false);
    }

    public List<Aweme> history() throws IOException {
        JSONObject o = fetchHistoryPage(0L);
        List<Aweme> out = new ArrayList<>();
        if (o != null) {
            for (Aweme a : Aweme.list(o.optJSONArray("aweme_list"))) {
                if (!a.images) out.add(a);
            }
        }
        return out;
    }

    /**
     * 连续分页拉取云端观看历史中的 aweme_id（用于跨端手机/平板/电视去重同步）。
     * 按旧->新顺序返回 LinkedHashSet，写入 LRU 去重表时最新看过的排在队尾最不易被淘汰。
     */
    public java.util.LinkedHashSet<String> historyIds(int maxPages) {
        List<String> newestFirst = new ArrayList<>();
        long cursor = 0L;
        int pages = Math.max(1, Math.min(18, maxPages));
        for (int page = 0; page < pages; page++) {
            try {
                if (page >= 3) {
                    android.os.SystemClock.sleep(110L);
                }
                JSONObject o = fetchHistoryPage(cursor);
                int code = o == null ? -1 : o.optInt("status_code", -1);
                if (o == null || code != 0) {
                    Diag.w("feed", "history/read page=" + page + " status_code=" + code);
                    break;
                }
                int before = newestFirst.size();
                JSONArray arr = o.optJSONArray("aweme_list");
                if (arr != null) {
                    for (int i = 0; i < arr.length(); i++) {
                        JSONObject item = arr.optJSONObject(i);
                        if (item == null) continue;
                        String id = Aweme.optId(item, "aweme_id");
                        if (!id.isEmpty()) newestFirst.add(id);
                    }
                }
                JSONObject dateMap = o.optJSONObject("aweme_date");
                if (dateMap != null) {
                    java.util.Iterator<String> keys = dateMap.keys();
                    while (keys.hasNext()) {
                        String id = keys.next();
                        if (id != null && id.matches("[0-9]{6,22}") && !newestFirst.contains(id)) {
                            newestFirst.add(id);
                        }
                    }
                }
                if (newestFirst.size() == before) break;
                boolean more = o.optInt("has_more", 0) == 1 || o.optBoolean("has_more", false);
                long next = o.optLong("max_cursor", 0L);
                if (!more || next <= 0L || next == cursor) break;
                cursor = next;
            } catch (Exception e) {
                Diag.w("feed", "history/read page=" + page + " err=" + e.getClass().getSimpleName());
                break;
            }
        }
        java.util.LinkedHashSet<String> oldestFirst = new java.util.LinkedHashSet<>();
        for (int i = newestFirst.size() - 1; i >= 0; i--) {
            oldestFirst.add(newestFirst.get(i));
        }
        return oldestFirst;
    }

    public void writeHistory(Aweme a, long progressMs) {
        reportWatch(a, progressMs, null, false);
    }

    public void reportWatch(Aweme a, long progressMs, String prevAwemeId, boolean prevSeen) {
        reportWatch(a, progressMs, prevAwemeId, prevSeen, actionSession());
    }

    public void reportWatch(Aweme a, long progressMs, String prevAwemeId, boolean prevSeen, ActionSession account) {
        if (a == null || a.id == null || !a.id.matches("[0-9]{6,22}")) return;
        try {
            final int session;
            synchronized (loginContextLock) {
                if (!account.isCurrent()) return;
                rememberRecentGid(a.id);
                session = watchSessionVersion();
                if (session == 0 || watchReportDisabled || !reportedWatchIds.add(a.id)) return;
            }
            Map<String, String> p = base();
            String fp = account.fingerprint();
            p.put("verifyFp", fp);
            p.put("fp", fp);
            p.put("msToken", cookies.get("msToken"));

            String authorId = a.authorUid;
            if (authorId == null || authorId.isEmpty()) authorId = a.authorSecUid;
            Map<String, String> history = Http.map("aweme_id", a.id, "item_id", a.id,
                    "author_id", authorId == null ? "" : authorId,
                    "play_progress", Math.max(0, progressMs), "duration", Math.max(0, a.durationMs));
            if (prevAwemeId != null && !prevAwemeId.isEmpty()) {
                history.put("pre_item_id", prevAwemeId);
                history.put("pre_item_seen", String.valueOf(prevSeen));
            }
            String result = "history=" + postWatchForm("/aweme/v1/web/history/write/", p, history,
                    HOST + "/video/" + a.id, session, account);
            // 只上报观看历史；/aweme/v1/web/aweme/stats/ 属于播放埋点，按条上报很容易被判定异常，
            // 对功能又没有收益，这里不再发送，降低整机风控概率。
            Diag.i("watch", "id=" + a.id + " " + result);
        } catch (Exception e) {
            Diag.i("watch", "id=" + a.id + " error=" + e.getClass().getSimpleName());
        }
    }

    private String postWatchForm(String path, Map<String, String> query, Map<String, String> form,
                                 String referer, int session, ActionSession account) {
        if (watchSessionVersion() != session || watchReportDisabled) return "skipped";
        try {
            Http.Resp response = postSignedForm(path, query, Http.query(form), referer, account);
            JSONObject body = json(response);
            int code = body == null ? -1 : body.optInt("status_code", -1);
            boolean blocked = response.header("X-Vc-Bdturing-Parameters") != null;
            synchronized (loginContextLock) {
                if (watchSessionVersion() == session && !watchReportDisabled) {
                    if (blocked) {
                        watchReportDisabled = true;
                        Diag.w("watch", "reporting disabled after risk-control response");
                    } else if (response.status == 403 || code == 8) {
                        if (watchReportFailures.incrementAndGet() >= 3) {
                            watchReportDisabled = true;
                            Diag.w("watch", "reporting disabled after 3 authorization failures");
                        }
                    } else if (code == 0) {
                        watchReportFailures.set(0);
                    }
                }
            }
            return response.status + "/" + code;
        } catch (Exception e) {
            return e.getClass().getSimpleName();
        }
    }

    // ---------- QR login ----------

    private static final String PASSPORT_APP_KEY = "163e7ce78d58971a41f5b969996d85c2";
    public enum PassportOutcome {
        SUCCESS, PENDING_SCAN, SCANNED, MFA_SMS_REQUIRED, UNSUPPORTED_CHALLENGE,
        RISK_BLOCKED, INVALID_INPUT, RATE_LIMITED, EXPIRED, NETWORK_ERROR;

        public String wireName() { return name().toLowerCase(java.util.Locale.ROOT); }
    }

    private static final class LoginSessionContext {
        final String passportTraceId, verifyPortrait, sessionDtrait;
        final int epoch;
        StagedLogin staged;
        String previousSid, previousSecondary;

        LoginSessionContext(int epoch) {
            this.epoch = epoch;
            passportTraceId = hex(4);
            verifyPortrait = java.util.UUID.randomUUID().toString() + ".login";
            sessionDtrait = Dtrait.build();
        }

        // Replace the context without changing the passport headers of the current account.
        LoginSessionContext(LoginSessionContext previous, int epoch) {
            this.epoch = epoch;
            passportTraceId = previous.passportTraceId;
            verifyPortrait = previous.verifyPortrait;
            sessionDtrait = previous.sessionDtrait;
        }
    }

    private final Object loginContextLock = new Object();
    private final AtomicInteger authEpoch = new AtomicInteger();
    private volatile LoginSessionContext loginContext = new LoginSessionContext(0);
    private volatile boolean msTokenCaptured;
    // Only the login worker has a cancellation predicate. Direct API calls still check the auth epoch.
    private final ThreadLocal<BooleanSupplier> loginAttempt = new ThreadLocal<>();

    public void runLoginAttempt(BooleanSupplier current, Runnable action) {
        int epoch = authEpoch.get();
        loginAttempt.set(() -> epoch == authEpoch.get() && current.getAsBoolean());
        try { action.run(); } finally { loginAttempt.remove(); }
    }

    // Order per-request cancellation against the final credential publication, without
    // advancing the generation shared by other requests queued for this challenge.
    public void cancelLoginRequest(java.util.concurrent.atomic.AtomicBoolean cancelled) {
        synchronized (loginContextLock) { cancelled.set(true); }
    }

    private LoginSessionContext loginSnapshot() {
        synchronized (loginContextLock) { return loginContext; }
    }

    private boolean currentLogin(LoginSessionContext ctx) {
        BooleanSupplier current = loginAttempt.get();
        return ctx == loginContext && ctx.epoch == authEpoch.get() && (current == null || current.getAsBoolean());
    }

    private LoginSessionContext startLoginSession() throws Exception {
        LoginSessionContext ctx = new LoginSessionContext(authEpoch.get());
        synchronized (loginContextLock) {
            if (ctx.epoch != authEpoch.get() || !currentLogin(loginContext)) throw new IOException("登录已取消");
            ctx.previousSid = cookies.get("sessionid");
            ctx.previousSecondary = cookies.get("sessionid_ss");
            loginContext = ctx;
            cookies.put("biz_trace_id", ctx.passportTraceId);
            ticketGuard.prepareLogin();
            return ctx;
        }
    }

    // Generation changes and credential publication have one ordering, including normal UI shutdown.
    public long advanceLoginAttempt(java.util.concurrent.atomic.AtomicLong generation) {
        synchronized (loginContextLock) {
            loginContext = new LoginSessionContext(loginContext, authEpoch.get());
            return generation.incrementAndGet();
        }
    }

    private static final Set<String> LOGIN_COOKIES = CookieStore.LOGIN_COOKIES;

    // Only the delta is staged. A session already present in the live jar cannot prove a new login.
    private final class StagedLogin {
        final List<Http.Resp> responses = new ArrayList<>();
        final Map<String, java.net.HttpCookie> changes = new LinkedHashMap<>();
        boolean profileRevoked;
        final String originalSid = cookies.get("sessionid");
        final String originalSecondary = cookies.get("sessionid_ss");
        final LoginSessionContext origin = loginContext;

        boolean validSession(String name) {
            java.net.HttpCookie c = changes.get(name);
            if (c == null || c.hasExpired()) return false;
            String value = c.getValue();
            return !value.isEmpty() && !value.equals(cookies.readInvalidSession())
                    && !value.equals(origin.previousSid) && !value.equals(origin.previousSecondary)
                    && !value.equals(originalSid) && !value.equals(originalSecondary)
                    && !value.equals(cookies.get("sessionid")) && !value.equals(cookies.get("sessionid_ss"));
        }

        boolean hasSession() {
            return validSession("sessionid") || validSession("sessionid_ss");
        }

        String header(String url) {
            if (!Http.isDouyinHost(url)) return "";
            Map<String, String> jar = cookies.loginBase();
            for (java.net.HttpCookie c : changes.values()) {
                if (c.hasExpired()) jar.remove(c.getName());
                else jar.put(c.getName(), c.getValue());
            }
            if (!validSession("sessionid")) jar.remove("sessionid");
            if (!validSession("sessionid_ss")) jar.remove("sessionid_ss");
            return CookieStore.formatHeader(jar);
        }

        void capture(Http.Resp r, boolean profileOnly) {
            if (!Http.isDouyinHost(r.url)) return;
            if (!profileOnly) {
                if (r.status < 200 || r.status >= 400) return;
                responses.add(r);
            }
            if (r.headers == null) return;
            for (Map.Entry<String, List<String>> field : r.headers.entrySet()) {
                if (!"Set-Cookie".equalsIgnoreCase(field.getKey()) || field.getValue() == null) continue;
                for (String value : field.getValue()) {
                    if (value == null) continue;
                    for (String line : value.split("\n")) {
                        try {
                            java.net.HttpCookie c = java.net.HttpCookie.parse(line.trim()).get(0);
                            String domain = c.getDomain();
                            if (domain != null) {
                                if (domain.startsWith(".")) domain = domain.substring(1);
                                String host = new java.net.URL(r.url).getHost();
                                if (!Http.isDouyinHost("https://" + domain) || !(host.equals(domain) || host.endsWith("." + domain))) continue;
                            }
                            if (c.getValue().isEmpty() || "deleted".equalsIgnoreCase(c.getValue())
                                    || line.matches("(?i).*;\\s*max-age\\s*=\\s*-.*")) c.setMaxAge(0);
                            if (profileOnly) {
                                // Profile can revoke the provisional session, never supply or replace it.
                                if (c.hasExpired() && ("sessionid".equals(c.getName()) || "sessionid_ss".equals(c.getName()))) {
                                    profileRevoked = true;
                                }
                            } else {
                                changes.put(c.getName(), c);
                            }
                        } catch (IllegalArgumentException | IOException ignored) { /* malformed cookie */ }
                    }
                }
            }
        }

        boolean apply(boolean authenticated) {
            // Freeze the valid pair before writing. A stale primary must not shadow a fresh secondary.
            String sid = authenticated && validSession("sessionid") ? changes.get("sessionid").getValue() : null;
            String ss = authenticated && validSession("sessionid_ss") ? changes.get("sessionid_ss").getValue() : null;
            if (authenticated && sid == null && ss == null) return false;
            Map<String, String> delta = new LinkedHashMap<>();
            for (java.net.HttpCookie c : changes.values()) {
                String name = c.getName();
                if ("sessionid".equals(name) || "sessionid_ss".equals(name)) continue;
                String value = c.hasExpired() ? null : c.getValue();
                if (authenticated) delta.put(name, value);
                else if (!LOGIN_COOKIES.contains(name)) cookies.put(name, value);
            }
            if (authenticated) {
                delta.put("sessionid", sid);
                delta.put("sessionid_ss", ss);
                cookies.commitStagedLogin(delta);
                ticketGuard.clear();
            }
            for (Http.Resp response : responses) {
                captureMsToken(response);
                // Leave cookie fallback to finishLogin so a headerless hop cannot replace a ticket.
                String ticket = response.header("bd-ticket-guard-server-data");
                if (authenticated && ticket != null && !ticket.isEmpty()) ticketGuard.capture(response);
            }
            return true;
        }
    }

    private Http.Resp loginHttp(LoginSessionContext ctx, String url, Map<String, String> headers,
                                String body, boolean follow) throws IOException {
        return loginHttp(ctx, url, headers, body, follow, null);
    }

    private Http.Resp loginHttp(LoginSessionContext ctx, String url, Map<String, String> headers,
                                String body, boolean follow, StagedLogin stage) throws IOException {
        // Passport setup, SMS send and MFA have no publishable stage. Strip auth on every hop too.
        boolean anonymous = stage == null && (loginAttempt.get() != null || url.startsWith(LOGIN_HOST + "/passport/web/")
                || url.startsWith(LOGIN_HOST + "/passport/general/"));
        for (int hop = 0; ; hop++) {
            Map<String, String> request = new LinkedHashMap<>(headers);
            synchronized (loginContextLock) {
                if (!currentLogin(ctx)) throw new IOException("登录已取消");
                String cookie;
                if (stage != null) cookie = stage.header(url);
                else if (anonymous) cookie = Http.isDouyinHost(url) ? CookieStore.formatHeader(cookies.loginBase()) : "";
                else cookie = cookies.headerFor(url);
                if (!cookie.isEmpty()) request.put("Cookie", cookie);
            }
            Http.Resp r = body == null ? Http.getNoRedirect(url, request, null)
                    : Http.postFormNoRedirect(url, request, body, null);
            synchronized (loginContextLock) {
                if (!currentLogin(ctx)) throw new IOException("登录已取消");
                if (stage != null) {
                    stage.capture(r, url.startsWith(HOST + "/aweme/v1/web/user/profile/self/"));
                } else if (Http.isDouyinHost(r.url)) {
                    StagedLogin auxiliary = new StagedLogin();
                    auxiliary.capture(r, false);
                    auxiliary.apply(false);
                } else if (url.startsWith("https://ttwid.bytedance.com/")) {
                    // CookieStore restricts this registration host to ttwid.
                    cookies.mergeResponseHeaders(r.url, r.headers);
                }
            }
            String location = r.header("Location");
            if (!follow || hop >= 5 || location == null || location.isEmpty()
                    || !(r.status == 301 || r.status == 302 || r.status == 303 || r.status == 307 || r.status == 308)) return r;
            java.net.URL next = new java.net.URL(new java.net.URL(url), location);
            if (!isDouyinHttps(next)) throw new IOException("登录跳转地址无效");
            if (r.status == 301 || r.status == 302 || r.status == 303) body = null;
            url = next.toString();
        }
    }

    private enum PassportRequest { STRATEGY, QR, STATUS }

    /** Common parameters for the three steps of a QR login session. */
    private Map<String, String> passportBase(PassportRequest request, LoginSessionContext ctx) {
        Map<String, String> p = new LinkedHashMap<>();
        p.put("passport_jssdk_version", "3.4.13");
        p.put("passport_jssdk_type", "normal");
        p.put("is_from_ttaccountsdk", "1");
        p.put("aid", "6383");
        p.put("language", "zh");
        p.put("account_app_language", "zh-CN");
        p.put("ts", dayTs());
        if (request == PassportRequest.QR) {
            p.put("next", HOST);
            p.put("need_short_url", "true");
            p.put("need_logo", "false");
            p.put("is_new_login", "1");
        }
        if (request != PassportRequest.STRATEGY) {
            p.put("is_from_iesaccountsaas", "1");
            p.put("p_ui", "2.4.15");
            p.put("p_ca", "4.0.26");
            p.put("p_ca_real", "1.0.0.1013");
            String fp = cookies.get("s_v_web_id");
            if (fp == null || fp.isEmpty()) {
                fp = verifyFp();
                cookies.put("s_v_web_id", fp);
            }
            p.put("fp", fp);
            p.put("verifyFp", fp);
        }
        p.put("account_sdk_source", "web");
        // The hex-encoded value participates in sign as well as in the transmitted query.
        p.put("account_sdk_source_info", x5(dynamicAccountSdkInfo()));
        p.put("p_js_v", "3.4.13");
        p.put("p_js_t", "pro");
        p.put("p_zt", "3.3.34-beta.10");
        p.put("p_ver", "1.1.4-beta.5");
        p.put("p_ver_real", "0");
        // The web client sends request_host already URL-encoded, then encodes it again.
        p.put("request_host", "https%3A%2F%2Fwww.douyin.com");
        p.put("p_bd", "1.0.1.19-fix.01");
        String pTs = String.valueOf(System.currentTimeMillis());
        p.put("p_ts", pTs);
        p.put("p_no", pNo(pTs, p.containsKey("p_ca") ? p.get("p_ca") : "0"));
        p.put("biz_trace_id", ctx.passportTraceId);
        p.put("device_platform", "web_app");
        return p;
    }

    private static String pNo(String pTs, String pCa) {
        String raw = "p_bd=1.0.1.19-fix.01"
                + "&p_ca=" + pCa
                + "&p_ts=" + pTs
                + "&p_ver=1.1.4-beta.5"
                + "&p_zt=3.3.34-beta.10"
                + "&passport_jssdk_version=3.4.13";
        return sha256Hex(raw);
    }

    private static String dayTs() {
        java.util.Calendar c = java.util.Calendar.getInstance(java.util.TimeZone.getTimeZone("UTC"));
        c.set(java.util.Calendar.HOUR_OF_DAY, 0);
        c.set(java.util.Calendar.MINUTE, 0);
        c.set(java.util.Calendar.SECOND, 0);
        c.set(java.util.Calendar.MILLISECOND, 0);
        c.add(java.util.Calendar.HOUR_OF_DAY, 12);
        return String.valueOf(c.getTimeInMillis() / 1000L);
    }

    private static String sha256Hex(String raw) {
        try {
            byte[] d = java.security.MessageDigest.getInstance("SHA-256").digest(raw.getBytes("UTF-8"));
            return toHex(d);
        } catch (Exception e) {
            return hex(32);
        }
    }

    private static String decodeXor5(String h) {
        int n = h.length() / 2;
        byte[] b = new byte[n];
        for (int i = 0; i < n; i++) {
            b[i] = (byte) (Integer.parseInt(h.substring(i * 2, i * 2 + 2), 16) ^ 0x05);
        }
        try {
            return new String(b, "UTF-8");
        } catch (Exception e) {
            return "";
        }
    }

    private static byte[] hmacSha256(byte[] key, byte[] data) throws Exception {
        javax.crypto.Mac mac = javax.crypto.Mac.getInstance("HmacSHA256");
        mac.init(new javax.crypto.spec.SecretKeySpec(key, "HmacSHA256"));
        return mac.doFinal(data);
    }

    private static byte[] hkdf(byte[] prk, int length) throws Exception {
        byte[] out = new byte[length];
        byte[] block = new byte[0];
        int offset = 0;
        int counter = 1;
        while (offset < length) {
            byte[] input = new byte[block.length + 1];
            System.arraycopy(block, 0, input, 0, block.length);
            input[block.length] = (byte) counter;
            block = hmacSha256(prk, input);
            int n = Math.min(block.length, length - offset);
            System.arraycopy(block, 0, out, offset, n);
            offset += n;
            counter++;
        }
        return out;
    }

    /** x-tt-passport-aid-sign: HMAC-SHA256(HKDF(HMAC-SHA256(ts, appKey)), aid&path&ts). */
    private static String aidSign(String path) {
        try {
            String ts = dayTs();
            byte[] prk = hmacSha256(ts.getBytes("UTF-8"), PASSPORT_APP_KEY.getBytes("UTF-8"));
            byte[] okm = hkdf(prk, 32);
            byte[] msg = ("aid=6383&path=" + path + "&ts=" + ts).getBytes("UTF-8");
            return toHex(hmacSha256(okm, msg));
        } catch (Exception e) {
            return "";
        }
    }

    private static String toHex(byte[] data) {
        StringBuilder sb = new StringBuilder(data.length * 2);
        for (byte b : data) sb.append(String.format(java.util.Locale.US, "%02x", b & 0xff));
        return sb.toString();
    }

    /** enc(s) = hex(utf8(s) XOR 0x05), used for qs and body fields. */
    private static String x5(String text) {
        try {
            byte[] b = text.getBytes("UTF-8");
            StringBuilder sb = new StringBuilder(b.length * 2);
            for (byte v : b) sb.append(String.format(java.util.Locale.US, "%02x", (v ^ 0x05) & 0xff));
            return sb.toString();
        } catch (Exception e) {
            return "";
        }
    }

    /** encodeURIComponent-compatible percent encoding (space -> %20). */
    private static String encComponent(String s) {
        try {
            byte[] b = s.getBytes("UTF-8");
            StringBuilder sb = new StringBuilder(b.length);
            for (byte v : b) {
                int c = v & 0xff;
                boolean plain = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9')
                        || c == '-' || c == '_' || c == '.' || c == '!' || c == '~'
                        || c == '*' || c == '\'' || c == '(' || c == ')';
                if (plain) {
                    sb.append((char) c);
                } else {
                    sb.append('%')
                            .append(Character.toUpperCase(Character.forDigit((c >> 4) & 0xf, 16)))
                            .append(Character.toUpperCase(Character.forDigit(c & 0xf, 16)));
                }
            }
            return sb.toString();
        } catch (Exception e) {
            return "";
        }
    }

    private static String joinSorted(Map<String, String> map) {
        List<String> keys = new ArrayList<>(map.keySet());
        Collections.sort(keys);
        StringBuilder sb = new StringBuilder();
        for (String k : keys) {
            if (sb.length() > 0) sb.append('&');
            sb.append(k).append('=').append(map.get(k));
        }
        return sb.toString();
    }

    /**
     * Adds sign/qs (and captured msToken) to the params, serialises the query and
     * appends a_bogus signed over the wire query and form.
     */
    private String signedQuery(Map<String, String> params, Map<String, String> body) {
        List<String> keys = new ArrayList<>(params.keySet());
        Collections.sort(keys);
        List<String> first = keys.subList(0, Math.min(10, keys.size()));
        StringBuilder raw = new StringBuilder();
        for (String k : first) {
            if (raw.length() > 0) raw.append('&');
            raw.append(k).append('=').append(params.get(k));
        }
        raw.append('&').append(joinSorted(body)).append("&app_key=").append(PASSPORT_APP_KEY);
        params.put("sign", sha256Hex(raw.toString()));
        StringBuilder qs = new StringBuilder();
        for (String k : first) {
            if (qs.length() > 0) qs.append(',');
            qs.append(k);
        }
        params.put("qs", x5(qs.toString()));
        if (msTokenCaptured) {
            String ms = cookies.get("msToken");
            if (ms != null && !ms.isEmpty()) params.put("msToken", ms);
        }
        StringBuilder query = new StringBuilder();
        for (Map.Entry<String, String> e : params.entrySet()) {
            if (query.length() > 0) query.append('&');
            query.append(e.getKey()).append('=').append(encComponent(e.getValue() == null ? "" : e.getValue()));
        }
        String rawQuery = query.toString();
        return rawQuery + "&a_bogus=" + encComponent(Abogus.signForm(rawQuery, Http.query(body)));
    }

    private Map<String, String> passportHeaders(String path, boolean post, LoginSessionContext context) {
        Map<String, String> h = new LinkedHashMap<>();
        h.put("Accept", "application/json, text/javascript");
        h.put("Origin", HOST);
        h.put("Referer", HOST + "/");
        h.put("web-sdk-version", "1");
        h.put("x-tt-session-dtrait", context.sessionDtrait);
        h.put("x-tt-passport-aid-sign", aidSign(path));
        String csrf = cookies.get("passport_csrf_token");
        if (csrf == null || csrf.isEmpty()) csrf = cookies.get("passport_csrf_token_default");
        if (csrf != null && !csrf.isEmpty()) h.put("x-tt-passport-csrf-token", csrf);
        h.put("x-tt-passport-trace-id", context.passportTraceId);
        h.put("x-tt-passport-verify-portrait", context.verifyPortrait);
        if (post) {
            h.put("Content-Type", "application/x-www-form-urlencoded");
            h.put("x-secsdk-csrf-token", "DOWNGRADE");
        }
        return h;
    }

    private static String dynamicAccountSdkInfo() {
        String origin = String.format(java.util.Locale.US, "%.1f", System.currentTimeMillis() - 1250.3);
        return ACCOUNT_SDK_INFO.replaceFirst("\"timeOrigin\":[0-9.]+", "\"timeOrigin\":" + origin);
    }

    private void captureResponseMeta(Http.Resp r) {
        synchronized (loginContextLock) {
            if (r == null || r.authEpoch != cookies.authEpoch()) return;
            captureMsToken(r);
            ticketGuard.capture(r);
        }
    }

    private void captureMsToken(Http.Resp r) {
        if (r == null) return;
        String v = r.header("X-Ms-Token");
        if (v != null && !v.isEmpty()) {
            cookies.put("msToken", v);
            cookies.setMsCaptured(true);
            msTokenCaptured = true;
        }
    }

    public JSONObject getQrCode() throws Exception {
        LoginSessionContext ctx = startLoginSession();
        prepareQrLogin(ctx);
        Map<String, String> p = passportBase(PassportRequest.QR, ctx);
        String query = signedQuery(p, new LinkedHashMap<String, String>());
        Http.Resp r = loginHttp(ctx, LOGIN_HOST + "/passport/web/get_qrcode/?" + query,
                passportHeaders("/passport/web/get_qrcode/", false, ctx), null, true);
        JSONObject root = json(r);
        JSONObject data = root == null ? null : root.optJSONObject("data");
        JSONObject qr = data == null ? root : data;
        boolean ready = hasValue(qr, "token");
        loginDiag("qr", r.status, smsErrorCode(root, data), qr,
                ready ? PassportOutcome.PENDING_SCAN : PassportOutcome.NETWORK_ERROR);
        return qr;
    }

    private void prepareQrLogin(LoginSessionContext ctx) {
        String path = "/passport/general/login_guiding_strategy/";
        try {
            String query = signedQuery(passportBase(PassportRequest.STRATEGY, ctx), Collections.emptyMap());
            Map<String, String> headers = passportHeaders(path, false, ctx);
            headers.remove("web-sdk-version");
            headers.remove("x-tt-session-dtrait");
            headers.remove("x-tt-passport-verify-portrait");
            loginHttp(ctx, LOGIN_HOST + path + "?" + query, headers, null, false);
        } catch (IOException e) {
            android.util.Log.d("dytvlogin", "Login strategy request failed");
        }
    }

    public JSONObject checkQr(String token, String verifyTicket, String stdVerifyWay)
            throws Exception {
        LoginSessionContext ctx = loginSnapshot();
        Map<String, String> p = passportBase(PassportRequest.STATUS, ctx);
        Map<String, String> body = new LinkedHashMap<>();
        body.put("need_logo", "false");
        // 原生端通过 HTTP 接收扫码确认，避免等待网页 WebSocket 推送。
        body.put("is_frontier", "false");
        body.put("token", token);
        body.put("is_new_login", "1");
        body.put("next", HOST);
        body.put("need_short_url", "true");
        if (verifyTicket != null && !verifyTicket.isEmpty()) {
            body.put("verify_ticket", verifyTicket);
            body.put("std_verify_way", stdVerifyWay == null ? "mobile_sms_verify" : stdVerifyWay);
        }
        String query = signedQuery(p, body);
        StagedLogin stage = new StagedLogin();
        synchronized (loginContextLock) {
            if (!currentLogin(ctx)) throw new IOException("登录已取消");
            ctx.staged = null;
        }
        Http.Resp r = loginHttp(ctx, LOGIN_HOST + "/passport/web/check_qrconnect/?" + query,
                passportHeaders("/passport/web/check_qrconnect/", true, ctx), Http.query(body), false, stage);
        String location = r.header("Location");
        JSONObject o = json(r);
        JSONObject data = o == null ? null : o.optJSONObject("data");
        int err = o == null ? 0 : smsErrorCode(o, data);
        String failure = passportFailure(o, data);
        boolean shortcut = r.status / 100 == 3 && location != null && !location.isEmpty()
                && err == 0 && failure.isEmpty() && !requiresVerification(o) && !requiresVerification(data);
        if (o == null) {
            o = new JSONObject();
            if (!shortcut && !stage.hasSession()) err = r.status >= 400 ? r.status : -1;
        }
        if (data == null) data = o;
        String[] promoted = {"redirect_url", "redirect_uri", "login_url", "scan_url", "url",
                "status", "status_code", "verify_way", "verify_ways", "verify_ticket", "encrypt_uid", "common_params",
                "biz_params", "account_flow", "verify_center_decision_conf", "verify_decision"};
        for (String k : promoted) {
            if (!hasValue(data, k) && hasValue(o, k)) data.put(k, o.opt(k));
        }
        if (err == 0 && r.status >= 400) err = r.status;
        if ("verify".equals(o.optString("account_flow"))) data.put("account_flow", "verify");
        data.put("error_code", err);
        data.put("description", (Object) null);
        data.put("httpStatus", r.status);
        String status = failure.isEmpty() ? data.optString("status").trim().toLowerCase(java.util.Locale.ROOT) : failure;
        boolean pending = status.matches("waiting|pending|unscanned|new|scanned|[012]");
        boolean rejected = !failure.isEmpty() || err != 0 || requiresVerification(data) || pending;
        if (rejected) data.put("redirect_url", (Object) null);
        else if (shortcut) {
            data.put("redirect_url", location);
            status = "3";
        }
        data.put("status", status);
        synchronized (loginContextLock) {
            if (!currentLogin(ctx)) throw new IOException("登录已取消");
            boolean auth = !rejected && stage.hasSession();
            data.put("_staged_auth", auth);
            if (!rejected && (auth || "confirmed".equals(status) || "3".equals(status) || hasValue(data, "redirect_url"))) {
                ctx.staged = stage;
            } else {
                stage.apply(false);
            }
        }
        return data;
    }

    private static String passportFailure(JSONObject root, JSONObject data) {
        String failure = "";
        for (JSONObject node : new JSONObject[]{root, data}) {
            if (node == null) continue;
            String status = node.optString("status").trim().toLowerCase(java.util.Locale.ROOT);
            if ("expired".equals(status)) return status;
            if ("failed".equals(status) || "error".equals(status)) failure = status;
        }
        return failure;
    }

    public static void logQrOutcome(JSONObject data, PassportOutcome outcome) {
        loginDiag("qr_poll", data.optInt("httpStatus"), data.optInt("error_code"), data, outcome);
    }

    public synchronized void logout() {
        synchronized (loginContextLock) {
            resetLoginContext();
            ticketGuard.clear();
            cookies.clear();
        }
        resetRuntimeSessionState();
        loginSessionVersion();
        if (ink.pengfei.douyin.App.get() != null && ink.pengfei.douyin.App.get().store() != null) {
            ink.pengfei.douyin.App.get().store().clearRecent();
            ink.pengfei.douyin.App.get().store().setAccountName("");
            ink.pengfei.douyin.App.get().store().setAccountAvatar("");
        }
    }

    /** 准备添加新账号的干净扫码环境（不删除旧账号已保存在 AccountVault 中的数据）。 */
    public synchronized void prepareForAddAccount() {
        addingAccount = true;
        synchronized (loginContextLock) {
            resetLoginContext();
            ticketGuard.reloadFromCookies();
            cookies.clearForNewAccount();
        }
        resetRuntimeSessionState();
        loginSessionVersion();
    }

    /** 从 AccountVault 快照无损切换/恢复目标账号运行时会话。 */
    public synchronized void restoreAccountSnapshot(JSONObject snapshot) {
        addingAccount = false;
        synchronized (loginContextLock) {
            resetLoginContext();
            cookies.importSnapshot(snapshot);
            ticketGuard.reloadFromCookies();
            String ms = cookies.get("msToken");
            msTokenCaptured = cookies.isMsCaptured() || (ms != null && ms.length() > 120);
            if (cookies.lastWebBootstrapMs() > 0L
                    && System.currentTimeMillis() - cookies.lastWebBootstrapMs() <= 25 * 60 * 1000L) {
                initializedAt = android.os.SystemClock.elapsedRealtime();
            }
        }
        resetRuntimeSessionState();
        loginSessionVersion();
    }

    private void resetLoginContext() {
        loginContext = new LoginSessionContext(authEpoch.incrementAndGet());
        initializedAt = 0L;
        msTokenCaptured = false;
        cachedSelfUser = null;
        selfUserAt = 0L;
    }

    private void resetInteractionState() {
        likedInSession.clear();
        likeRevision.incrementAndGet();
        collectedInSession.clear();
        followedInSession.clear();
        collectRevision.incrementAndGet();
        followRevision.incrementAndGet();
        synchronized (recentGids) {
            recentGids.clear();
        }
        resetLiveOffsets();
        cachedCsrfToken = "";
        cachedCsrfAt = 0L;
        cachedCsrfSession = -1;
        cachedCsrfEpoch = -1;
    }

    private void resetRuntimeSessionState() {
        resetInteractionState();
        synchronized (SEARCH_LOCK) {
            SEARCH_CACHE.clear();
        }
    }

    // ---------- Direct SMS Login (convenience for VR headsets; may require CAPTCHA on some networks) ----------

    private static final String SMS_RISK_HINT = "触发抖音安全验证（手机抖音不会弹窗），请点击「其他方式」使用伴侣扫码登录";

    private static int smsErrorCode(JSONObject root, JSONObject data) {
        if (root == null) return -1;
        int outer = root.optInt("error_code", 0);
        int inner = data == null ? 0 : data.optInt("error_code", 0);
        if (outer == 7 || outer == 429) return outer;
        if (inner == 7 || inner == 429) return inner;
        if (outer == 2046 || outer == 2032) return outer;
        if (inner != 0) return inner;
        if (outer != 0) return outer;
        int status = data == null ? 0 : data.optInt("status_code", 0);
        return status != 0 ? status : root.optInt("status_code", 0);
    }

    private static boolean hasValue(JSONObject data, String key) {
        if (data == null || data.isNull(key)) return false;
        Object v = data.opt(key);
        if (v instanceof JSONArray) return ((JSONArray) v).length() > 0;
        if (v instanceof JSONObject) return ((JSONObject) v).length() > 0;
        String s = v.toString().trim();
        return !s.isEmpty() && !"null".equals(s) && !"[]".equals(s) && !"{}".equals(s);
    }

    public static boolean requiresVerification(JSONObject data) {
        if (data == null) return false;
        int err = data.optInt("error_code", 0);
        return err == 2046 || err == 2032 || "verify".equals(data.optString("account_flow"))
                || hasValue(data, "verify_ticket") || hasValue(data, "verify_way") || hasValue(data, "verify_ways")
                || hasValue(data, "verify_center_decision_conf") || hasValue(data, "verify_decision");
    }

    private static boolean smsRiskBlocked(int status, int err, String desc, JSONObject data) {
        return smsRiskBlocked(status, err, desc, null, data);
    }

    private static boolean smsRiskBlocked(int status, int err, String desc, JSONObject root, JSONObject data) {
        String text = desc == null ? "" : desc.toLowerCase(java.util.Locale.ROOT);
        boolean blocked = err == 1019 || err == 1023 || err == 1024 || err == 1104
                || err == 1105 || err == 2032 || err == 2046 || err == 4031
                || requiresVerification(root) || requiresVerification(data)
                || text.contains("安全验证") || text.contains("完成验证") || text.contains("抖音app");
        android.util.Log.d("dytvlogin", "HTTP " + status + ", code=" + err + ", riskBlocked=" + blocked);
        return blocked;
    }

    private static PassportOutcome smsOutcome(int status, int err, JSONObject root, JSONObject data) {
        String desc = (root == null ? "" : root.optString("description")) + " "
                + (data == null ? "" : data.optString("description"));
        if (status == 429 || err == 429 || desc.contains("频繁")) return PassportOutcome.RATE_LIMITED;
        if (smsRiskBlocked(status, err, desc, root, data)) {
            return PassportOutcome.RISK_BLOCKED;
        }
        String failure = passportFailure(root, data);
        if ("expired".equals(failure)) return PassportOutcome.EXPIRED;
        if (!failure.isEmpty()) return PassportOutcome.NETWORK_ERROR;
        if (root == null || status / 100 != 2 || (!root.has("error_code") && data == null)) return PassportOutcome.NETWORK_ERROR;
        return err == 0 ? PassportOutcome.SUCCESS : PassportOutcome.INVALID_INPUT;
    }

    private static String smsFailure(PassportOutcome outcome, int err, boolean send) {
        if (outcome == PassportOutcome.EXPIRED) return "登录已过期，请重新开始";
        if (outcome == PassportOutcome.RATE_LIMITED) return "短信请求过于频繁，请稍后再试或点击「其他方式」扫码登录";
        if (outcome == PassportOutcome.RISK_BLOCKED) return SMS_RISK_HINT;
        if (outcome == PassportOutcome.NETWORK_ERROR) return "登录服务暂不可用，请检查网络后重试";
        if (err == 7) return "验证码有误或已过期，请重新输入";
        return (send ? "发送" : "登录") + "失败，请稍后重试 (" + err + ")";
    }

    private static void loginDiag(String endpoint, int http, int err, JSONObject data, PassportOutcome outcome) {
        String status = data == null ? "" : data.optString("status");
        if (!status.matches("waiting|pending|scanned|confirmed|expired|error|[0-4]")) status = "";
        List<String> ways = new ArrayList<>();
        for (String name : verifyWayNames(data)) {
            ways.add(name.matches("mobile_sms_verify|assist_mobile_sms_verify|pwd_verify|face_verify") ? name : "other");
        }
        boolean risk = outcome == PassportOutcome.RISK_BLOCKED || outcome == PassportOutcome.RATE_LIMITED;
        Diag.i("login", "endpoint=" + endpoint + " httpStatus=" + http + " errorCode=" + err
                + " accountFlow=" + (data != null && "verify".equals(data.optString("account_flow")) ? "verify" : "")
                + " verifyWays=" + ways + " status=" + status + " riskBlocked=" + risk + " outcome=" + outcome.wireName());
    }

    private JSONObject smsResponse(Http.Resp r, boolean send, LoginSessionContext ctx, StagedLogin stage) throws Exception {
        JSONObject root = json(r);
        JSONObject data = root == null ? null : root.optJSONObject("data");
        int err = smsErrorCode(root, data);
        PassportOutcome outcome = smsOutcome(r.status, err, root, data);
        String redirect = r.status / 100 == 3 ? r.header("Location") : null;
        if (!send && redirect != null && !redirect.isEmpty() && (root == null || err == 0)
                && passportFailure(root, data).isEmpty() && outcome == PassportOutcome.NETWORK_ERROR) {
            // A clean passport redirect can confirm SMS without a JSON body.
            outcome = PassportOutcome.SUCCESS;
            err = 0;
        }
        if (!send && outcome == PassportOutcome.SUCCESS) {
            if (redirect == null) redirect = data == null ? "" : data.optString("redirect_url");
            if (redirect.isEmpty() && root != null) redirect = root.optString("redirect_url");
            boolean confirmed = stage.hasSession() || !redirect.isEmpty() || hasValue(data, "user_id_str");
            if (!confirmed || !finishLoginSession(ctx, stage, redirect)) {
                outcome = PassportOutcome.NETWORK_ERROR;
            }
        }
        boolean ok = outcome == PassportOutcome.SUCCESS;
        boolean blocked = outcome == PassportOutcome.RISK_BLOCKED || outcome == PassportOutcome.UNSUPPORTED_CHALLENGE;
        loginDiag(send ? "sms_send" : "sms_login", r.status, err, requiresVerification(root) ? root : data, outcome);
        String message = ok ? (send ? "验证码已发送，请查收短信" : "短信登录成功") : smsFailure(outcome, err, send);
        JSONObject result = new JSONObject().put("ok", ok).put("errorCode", err).put("riskBlocked", blocked)
                .put("outcome", outcome.wireName()).put("message", message);
        if (!send) result.put("loggedIn", ok).put("nickname", ok ? cachedLoginName() : "");
        return result;
    }

    private static String chinaMobile(String raw) {
        String digits = raw == null ? "" : raw.replaceAll("[^0-9]", "");
        if (digits.startsWith("86") && digits.length() == 13) digits = digits.substring(2);
        return digits.matches("1[0-9]{10}") ? "+86 " + digits : "";
    }

    private static JSONObject invalidSmsInput(String message) throws Exception {
        return new JSONObject().put("ok", false).put("loggedIn", false).put("riskBlocked", false)
                .put("errorCode", -1).put("outcome", PassportOutcome.INVALID_INPUT.wireName()).put("message", message);
    }

    public JSONObject sendSmsLoginCode(String rawMobile) throws Exception {
        String digits = chinaMobile(rawMobile);
        if (digits.isEmpty()) return invalidSmsInput("手机号格式有误，请核对后重试");

        LoginSessionContext ctx = startLoginSession();
        Map<String, String> p = passportBase(PassportRequest.STATUS, ctx);
        Map<String, String> body = new LinkedHashMap<>();
        body.put("mobile", xor5Hex(digits));
        body.put("type", xor5Hex("24"));
        body.put("mix_mode", "1");
        body.put("auto_read", "0");
        body.put("is6Digits", "1");
        body.put("aid", "6383");

        String path = "/passport/web/send_code/";
        String query = signedQuery(p, body);
        Http.Resp r = loginHttp(ctx, LOGIN_HOST + path + "?" + query,
                passportHeaders(path, true, ctx), Http.query(body), false);
        return smsResponse(r, true, ctx, null);
    }

    /**
     * Completes Douyin web passport SMS login with mobile number + 6-digit SMS code.
     */
    public JSONObject submitSmsLogin(String rawMobile, String rawCode) throws Exception {
        String digits = chinaMobile(rawMobile);
        if (digits.isEmpty()) return invalidSmsInput("手机号格式有误，请核对后重试");
        LoginSessionContext ctx = loginSnapshot();
        String code = rawCode == null ? "" : rawCode.trim();
        if (!code.matches("[0-9]{6}")) return invalidSmsInput("请输入六位短信验证码");

        Map<String, String> p = passportBase(PassportRequest.STATUS, ctx);
        Map<String, String> body = new LinkedHashMap<>();
        body.put("mobile", xor5Hex(digits));
        body.put("code", xor5Hex(code));
        body.put("mix_mode", "1");
        body.put("aid", "6383");

        String path = "/passport/web/sms_login/";
        String query = signedQuery(p, body);
        StagedLogin stage = new StagedLogin();
        try {
            Http.Resp r = loginHttp(ctx, LOGIN_HOST + path + "?" + query,
                    passportHeaders(path, true, ctx), Http.query(body), false, stage);
            JSONObject result = smsResponse(r, false, ctx, stage);
            if (currentLogin(ctx) || (result.optBoolean("loggedIn") && loggedIn())) return result;
        } catch (IOException e) {
            if (currentLogin(ctx)) throw e;
        }
        return new JSONObject().put("ok", false).put("loggedIn", false).put("riskBlocked", false)
                .put("errorCode", -1).put("outcome", PassportOutcome.EXPIRED.wireName()).put("message", "登录已取消");
    }

    // ---------- SMS secondary verification (account_flow=verify) ----------

    public static boolean mfaNeedsSms(JSONObject data) {
        return smsWay(data) != null;
    }

    public static String mfaMobile(JSONObject data) {
        JSONObject way = smsWay(data);
        String mobile = way == null ? "" : way.optString("mobile", "");
        String digits = chinaMobile(mobile);
        if (!digits.isEmpty()) return digits.substring(4, 7) + "****" + digits.substring(11);
        return mobile.matches("[0-9]{3}[*]{4}[0-9]{4}") ? mobile : "";
    }

    private static JSONObject decision(Object value) {
        if (value instanceof JSONObject) return (JSONObject) value;
        if (value instanceof String) {
            try { return new JSONObject((String) value); } catch (Exception ignored) {}
        }
        return null;
    }

    private static void addWay(Map<String, JSONObject> ways, Object value) {
        JSONObject way = decision(value);
        String name = way != null ? way.optString("verify_way") : value instanceof String ? (String) value : "";
        if (name.matches("[a-zA-Z_][a-zA-Z_0-9]{0,63}")) {
            if (way != null || !ways.containsKey(name)) ways.put(name, way == null ? new JSONObject() : way);
        }
    }

    private static void collectWays(Map<String, JSONObject> ways, JSONObject data, int depth) {
        if (data == null || depth > 3) return;
        collectWays(ways, decision(data.opt("verify_center_decision_conf")), depth + 1);
        collectWays(ways, decision(data.opt("verify_decision")), depth + 1);
        if (data.opt("verify_way") instanceof String) addWay(ways, data);
        else addWay(ways, data.opt("verify_way"));
        JSONArray list = data.optJSONArray("verify_ways");
        if (list != null) {
            for (int i = 0; i < list.length(); i++) addWay(ways, list.opt(i));
        } else {
            addWay(ways, data.opt("verify_ways"));
        }
    }

    private static Map<String, JSONObject> verificationWays(JSONObject data) {
        Map<String, JSONObject> ways = new LinkedHashMap<>();
        collectWays(ways, data, 0);
        return ways;
    }

    public static List<String> verifyWayNames(JSONObject data) {
        return new ArrayList<>(verificationWays(data).keySet());
    }

    private static JSONObject smsWay(JSONObject data) {
        return verificationWays(data).get("mobile_sms_verify");
    }

    public void sendMfaCode(JSONObject mfa) throws Exception {
        mfaRequest(loginSnapshot(), "/passport/web/send_code/", mfaForm(mfa, null));
    }

    /** Returns the verify ticket that must accompany the following check_qrconnect calls. */
    public String validateMfaCode(JSONObject mfa, String code) throws Exception {
        JSONObject data = mfaRequest(loginSnapshot(), "/passport/web/validate_code/", mfaForm(mfa, code));
        String ticket = data.optString("ticket", "");
        if (ticket.isEmpty() && data.optJSONObject("data") != null) {
            ticket = data.optJSONObject("data").optString("ticket", "");
        }
        if (ticket.isEmpty()) throw new IOException("验证成功但未返回登录票据");
        return ticket;
    }

    private static Object verificationParam(JSONObject data, String key, int depth) {
        if (data == null || depth > 3) return null;
        if (hasValue(data, key)) return data.opt(key);
        Object value = verificationParam(decision(data.opt("verify_decision")), key, depth + 1);
        return value != null ? value : verificationParam(decision(data.opt("verify_center_decision_conf")), key, depth + 1);
    }

    private Map<String, String> mfaForm(JSONObject data, String code) {
        Map<String, String> f = new LinkedHashMap<>();
        for (String key : new String[]{"encrypt_uid", "verify_ticket"}) {
            Object value = verificationParam(data, key, 0);
            f.put(key, value == null ? "" : value.toString());
        }
        JSONObject common = decision(verificationParam(data, "common_params", 0));
        if (common != null) {
            java.util.Iterator<String> it = common.keys();
            while (it.hasNext()) {
                String k = it.next();
                f.put(k, String.valueOf(common.opt(k)));
            }
        }
        String actType = "22";
        JSONObject way = smsWay(data);
        if (way != null) {
            String at = way.optString("act_type", "");
            if (!at.isEmpty()) actType = at;
        }
        f.put("type", xor5Hex(actType));
        f.put("aid", "6383");
        f.put("std_verify_way", "mobile_sms_verify");
        f.put("new_authn_sdk_version", "1.0.0.413");
        f.put("mix_mode", "1");
        f.put("device_platform", "web_app");
        if (code != null && !code.isEmpty()) f.put("code", xor5Hex(code));
        else f.put("is6Digits", "1");
        return f;
    }

    private JSONObject mfaRequest(LoginSessionContext ctx, String path, Map<String, String> form) throws Exception {
        Map<String, String> q = new LinkedHashMap<>();
        q.put("passport_jssdk_version", "5.1.2");
        q.put("passport_jssdk_type", "lite");
        q.put("is_from_ttaccountsdk", "1");
        q.put("aid", "6383");
        q.put("language", "zh");
        q.put("account_app_language", "zh-CN");
        q.put("new_authn_sdk_version", "1.0.0.413");
        q.put("device_platform", "web_app");
        q.put("biz_trace_id", ctx.passportTraceId);
        String query = signedQuery(q, form);
        Http.Resp r = loginHttp(ctx, LOGIN_HOST + path + "?" + query,
                passportHeaders(path, true, ctx), Http.query(form), true);
        JSONObject root = json(r);
        JSONObject data = root == null ? null : root.optJSONObject("data");
        int err = smsErrorCode(root, data);
        boolean send = !form.containsKey("code");
        PassportOutcome outcome = smsOutcome(r.status, err, root, data);
        loginDiag(send ? "mfa_send" : "mfa_verify", r.status, err, data, outcome);
        if (outcome != PassportOutcome.SUCCESS) throw new PassportException(outcome, err, send);
        return data == null ? root : data;
    }

    public static final class PassportException extends IOException {
        public final PassportOutcome outcome;
        public final int errorCode;

        private PassportException(PassportOutcome outcome, int errorCode, boolean send) {
            super(outcome == PassportOutcome.RISK_BLOCKED ? "二次验证受限，请刷新二维码重试或改用其他账号"
                    : outcome == PassportOutcome.RATE_LIMITED ? "短信请求过于频繁，请稍后重试"
                    : smsFailure(outcome, errorCode, send));
            this.outcome = outcome;
            this.errorCode = errorCode;
        }
    }

    private static String xor5Hex(String value) {
        byte[] raw = value.getBytes(java.nio.charset.StandardCharsets.UTF_8);
        for (int i = 0; i < raw.length; i++) raw[i] ^= 5;
        return toHex(raw);
    }

    /** The QR poll hands its credentials to exactly one completion. */
    public boolean completeLogin(String redirectUrl) {
        LoginSessionContext ctx = loginSnapshot();
        StagedLogin stage;
        synchronized (loginContextLock) {
            if (!currentLogin(ctx)) return false;
            stage = ctx.staged != null ? ctx.staged : new StagedLogin();
            ctx.staged = null;
        }
        return finishLoginSession(ctx, stage, redirectUrl);
    }

    private boolean finishLoginSession(LoginSessionContext ctx, StagedLogin stage, String redirectUrl) {
        if (redirectUrl != null && !redirectUrl.isEmpty()) {
            try {
                java.net.URL url = new java.net.URL(new java.net.URL(HOST), redirectUrl);
                if (isDouyinHttps(url)) {
                    loginHttp(ctx, url.toString(), Http.map("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8",
                            "Referer", HOST + "/"), null, true, stage);
                }
            } catch (IOException ignored) { }
        }
        boolean bootstrapped = false;
        try {
            Http.Resp home = loginHttp(ctx, HOST + "/", Http.map("Accept", "text/html,application/xhtml+xml"), null, false, stage);
            bootstrapped = home.status / 100 == 2;
        } catch (IOException ignored) { }
        if (!currentLogin(ctx) || !stage.hasSession()) return false;
        Http.Resp profileResp = querySelfProfileResp(false, ctx, stage);
        JSONObject profile = json(profileResp);
        if (stage.profileRevoked || (profileResp != null && profileResp.status == 401) || profileRejected(profile)) return false;
        JSONObject user = profileResp != null && profileResp.status / 100 == 2 && profile != null
                && profile.optInt("status_code", 0) == 0 ? extractSelfUser(profile) : null;
        synchronized (loginContextLock) {
            if (!currentLogin(ctx) || !stage.apply(true)) return false;
            resetInteractionState();
            if (bootstrapped) cookies.markWebBootstrap();
            ticketGuard.finishLogin();
            loginContext = new LoginSessionContext(ctx, authEpoch.incrementAndGet());
            cacheSelfUser(user, true);
            resetWatchReports(sessionId());
            return true;
        }
    }

    private static boolean isDouyinHttps(java.net.URL url) {
        String host = url.getHost().toLowerCase(java.util.Locale.ROOT);
        return "https".equals(url.getProtocol())
                && (host.equals("douyin.com") || host.endsWith(".douyin.com")
                || host.equals("snssdk.com") || host.endsWith(".snssdk.com"));
    }

    private static boolean profileRejected(JSONObject profile) {
        return profile != null && (profile.optInt("status_code", 0) == 8 || profile.optString("status_msg", "").contains("未登录"));
    }

    private void cacheSelfUser(JSONObject user, boolean newLogin) {
        cachedSelfUser = user;
        selfUserAt = user == null ? 0 : android.os.SystemClock.elapsedRealtime();
        String secUid = user == null ? "" : user.optString("sec_uid", "");
        if (!secUid.isEmpty() && loggedIn()) cookies.setAccountSecUid(secUid);
        UserProfile up = UserProfile.from(user);
        ink.pengfei.douyin.App app = ink.pengfei.douyin.App.get();
        if (app == null) return;
        if (app.store() != null) {
            String name = up == null ? "" : up.nickname;
            String avatar = up == null ? "" : up.avatar;
            if (newLogin || !name.isEmpty()) app.store().setAccountName(name);
            if (newLogin || !avatar.isEmpty()) app.store().setAccountAvatar(avatar);
        }
        if (up != null && app.accounts() != null) app.accounts().updateActiveProfile(up);
    }

    private String cachedLoginName() {
        JSONObject user = cachedSelfUser;
        return user == null || user.optString("nickname").isEmpty() ? "已登录" : user.optString("nickname");
    }

    public String selfName() {
        if (loginAttempt.get() != null) return cachedLoginName();
        JSONObject u = selfUser();
        if (u != null && !u.optString("nickname", "").isEmpty()) return u.optString("nickname");
        return "已登录";
    }

    public String selfUid() throws IOException {
        JSONObject user = selfUser();
        String uid = user == null ? "" : Aweme.optId(user, "uid");
        if (uid.isEmpty() && user != null) uid = Aweme.optId(user, "user_id");
        if (!uid.matches("[0-9]+")) throw new IOException("未取得抖音账号信息");
        return uid;
    }

    Map<String, String> imIdentity() throws Exception {
        String path = "/passport/safe/get_identity_security_token/";
        String trace = hex(4);
        String query = Http.query(Http.map("passport_jssdk_version", "4.2.3",
                "passport_jssdk_type", "lite", "is_from_ttaccountsdk", "1", "aid", "6383",
                "language", "zh", "scene", "web_im", "auto_retry_req", "0",
                "skip_verify", "false", "identity_token_force_get_tag", "0",
                "biz_trace_id", trace, "id_token_version", "1.2.10",
                "msToken", cookies.get("msToken")));
        Map<String, String> headers = passportHeaders(path, false, loginSnapshot());
        headers.putAll(imSignedHeaders(path));
        headers.put("Referer", HOST + "/chat?isPopup=1");
        headers.put("x-tt-passport-trace-id", trace);
        JSONObject response = json(Http.getNoRedirect(HOST + path + "?" + query
                + "&a_bogus=" + Http.enc(Abogus.sign(query)), headers, cookies));
        JSONObject data = response == null ? null : response.optJSONObject("data");
        String token = data == null ? "" : data.optString("identity_security_token", "");
        String did = data == null ? "" : data.optString("device_id", "");
        android.util.Log.d("dytv-im", "imIdentity tokenLen=" + token.length()
                + " didLen=" + did.length());
        if (token.isEmpty()) throw new IOException("抖音未授权当前会话发送私信");
        return Http.map("identity_security_token", new JSONObject().put("token", token).toString(),
                "identity_security_device_id", did);
    }

    /** 换取 ticket-guard 客户端证书与服务器证书（ECDH 密钥协商材料），结果缓存在 ticket 数据里。 */
    private void ensureTicketCert() {
        try {
            if (!ticketGuard.needsCert() || !loggedIn()) return;
            String csrB64 = ticketGuard.csrBase64();
            String body = "csr=" + Http.enc(csrB64) + "&server_data=1&aid=6383";
            Http.Resp r = Http.postForm(LOGIN_HOST + "/passport/ticket_guard/get_client_cert/"
                    + "?aid=6383&is_from_ttaccountsdk=1",
                    Http.map("Accept", "application/json", "Content-Type", "application/x-www-form-urlencoded",
                            "Referer", HOST + "/", "Origin", HOST), body, cookies);
            JSONObject o = json(r);
            JSONObject data = o == null ? null : o.optJSONObject("data");
            String serverPem = data == null ? "" : data.optString("server_cert", "");
            String clientPem = data == null ? "" : data.optString("cert", "");
            android.util.Log.d("dytv-actions", "ticket cert HTTP " + r.status
                    + ", server=" + serverPem.length() + ", client=" + clientPem.length());
            if (!serverPem.isEmpty() || !clientPem.isEmpty()) {
                synchronized (loginContextLock) {
                    if (r.authEpoch == cookies.authEpoch()) ticketGuard.setCertBundle(serverPem, clientPem);
                }
            }
        } catch (Exception e) {
            android.util.Log.d("dytv-actions", "ticket cert error " + e);
        }
    }

    Map<String, String> imSignedHeaders(String path) throws Exception {
        Map<String, String> headers = ticketGuard.headers(path);
        headers.put("x-tt-session-dtrait", loginContext.sessionDtrait);
        headers.put("x-tt-argus", "1");
        String uifid = cookies.get("UIFID");
        if (uifid == null || uifid.isEmpty()) uifid = cookies.get("UIFID_TEMP");
        if (uifid != null && !uifid.isEmpty()) headers.put("uifid", uifid);
        if ("/v1/message/send".equals(path)) {
            String csrf = webCsrf(HOST + "/", actionSession());
            if (!csrf.isEmpty()) headers.put("x-secsdk-csrf-token", csrf);
        }
        return headers;
    }

    private final Object selfUserLock = new Object();

    public JSONObject selfUser() {
        JSONObject cached = cachedSelfUser;
        if (cached != null && android.os.SystemClock.elapsedRealtime() - selfUserAt < 120000L) {
            return cached;
        }
        synchronized (selfUserLock) {
            final LoginSessionContext ctx;
            final String queriedSid;
            synchronized (loginContextLock) {
                ctx = loginContext;
                if (!currentLogin(ctx)) return null;
                queriedSid = sessionId();
            }
            cached = cachedSelfUser;
            if (cached != null && android.os.SystemClock.elapsedRealtime() - selfUserAt < 120000L) {
                return cached;
            }
            boolean sawNotLogged = false;
            for (int attempt = 0; attempt < 2; attempt++) {
                if (!currentLogin(ctx)) return null;
                try {
                    bootstrap(attempt == 1, 8000L, ctx);
                } catch (Exception ignored) {
                }
                if (!currentLogin(ctx)) return null;
                Http.Resp r = querySelfProfileResp(attempt == 1 && ticketGuard.hasTicket(), ctx, null);
                if (!currentLogin(ctx)) return null;
                if (r == null) continue;
                JSONObject o = json(r);
                if (r.status == 401 || profileRejected(o)) {
                    sawNotLogged = true;
                    continue;
                }
                JSONObject u = extractSelfUser(o);
                if (r.status / 100 == 2 && o != null && o.optInt("status_code", 0) == 0
                        && u != null && !u.optString("nickname", "").isEmpty()) {
                    synchronized (loginContextLock) {
                        if (!currentLogin(ctx)) return null;
                        if (r.status / 100 == 2 && queriedSid != null && !queriedSid.isEmpty()
                                && queriedSid.equals(sessionId()) && !queriedSid.equals(cookies.readInvalidSession())) {
                            rotateProfileCredentials(r, queriedSid);
                        }
                        cacheSelfUser(u, false);
                    }
                    return u;
                }
            }
            if (sawNotLogged && queriedSid != null && !queriedSid.isEmpty() && currentLogin(ctx) && confirmPassportExpired(ctx)) {
                synchronized (loginContextLock) {
                    if (currentLogin(ctx) && queriedSid.equals(sessionId()) && !queriedSid.equals(cookies.readInvalidSession())) {
                        cookies.saveInvalidSession(queriedSid);
                        resetLoginContext();
                        resetWatchReports(null);
                    }
                }
            }
            return null;
        }
    }

    // Called under loginContextLock for a verified existing session. Preserve credentials not reissued.
    private void rotateProfileCredentials(Http.Resp r, String queriedSid) {
        if (!Http.isDouyinHost(r.url)) return;
        StagedLogin rotation = new StagedLogin();
        rotation.capture(r, false);
        for (java.net.HttpCookie c : rotation.changes.values()) {
            String name = c.getName();
            if (!LOGIN_COOKIES.contains(name) || c.hasExpired()) continue;
            // Rotation may promote the current secondary SID. Only interactive logins require a new value.
            if (("sessionid".equals(name) || "sessionid_ss".equals(name))
                    && c.getValue().equals(cookies.readInvalidSession())) continue;
            cookies.put(name, c.getValue());
        }
        String ticket = r.header("bd-ticket-guard-server-data");
        if (ticket != null && !ticket.isEmpty()) {
            ticketGuard.capture(r);
            ticketGuard.finishLogin();
        }
        String sid = sessionId();
        if (!queriedSid.equals(sid)) resetWatchReports(sid);
    }

    private Http.Resp querySelfProfileResp(boolean useAuthed, LoginSessionContext ctx, StagedLogin stage) {
        try {
            String path = "/aweme/v1/web/user/profile/self/";
            String svid;
            Map<String, String> h;
            synchronized (loginContextLock) {
                if (!currentLogin(ctx)) return null;
                // Signing can rebind a saved ticket, so it must use the queried session.
                h = useAuthed ? authedHeaders(path, HOST + "/", ctx) : headers(HOST + "/", true);
                svid = stage == null ? ensureVerifyFp() : cookies.get("s_v_web_id");
            }
            if (svid == null || svid.isEmpty()) svid = verifyFp();
            Map<String, String> p = base();
            p.put("verifyFp", svid);
            p.put("fp", svid);
            p.put("msToken", cookies.get("msToken"));
            String qs = Http.query(p);
            String url = HOST + path + "?" + qs + "&a_bogus=" + Http.enc(Abogus.sign(qs));
            Http.Resp r = loginHttp(ctx, url, h, null, stage == null, stage);
            if (stage == null) android.util.Log.d("dytv-actions", "selfUser profile/self HTTP " + r.status);
            return r;
        } catch (Exception ignored) {
            return null;
        }
    }

    private static JSONObject extractSelfUser(JSONObject o) {
        if (o == null) return null;
        JSONObject u = o.optJSONObject("user");
        if (u == null) u = o.optJSONObject("user_info");
        if (u == null && o.optJSONObject("data") != null) {
            u = o.optJSONObject("data").optJSONObject("user");
            if (u == null) u = o.optJSONObject("data").optJSONObject("user_info");
        }
        return u;
    }

    private boolean confirmPassportExpired(LoginSessionContext ctx) {
        try {
            Http.Resp r = loginHttp(ctx, LOGIN_HOST + "/passport/account/info/v2/?aid=6383",
                    Http.map("Accept", "application/json, text/plain, */*",
                            "Referer", HOST + "/", "Origin", HOST),
                    null, true);
            JSONObject o = json(r);
            JSONObject data = o == null ? null : o.optJSONObject("data");
            int err = data == null ? 0 : data.optInt("error_code", 0);
            android.util.Log.d("dytv-actions", "passport/account/info/v2 HTTP " + r.status + " err=" + err);
            return err == 13 || r.status == 401;
        } catch (Exception ignored) {
            return false;
        }
    }

    public String debugProbeSession() {
        StringBuilder sb = new StringBuilder();
        try {
            String path = "/passport/web/account/info/";
            LoginSessionContext ctx = loginSnapshot();
            Map<String, String> p = passportBase(PassportRequest.STRATEGY, ctx);
            String q = signedQuery(p, Collections.emptyMap());
            Http.Resp r1 = Http.get(LOGIN_HOST + path + "?" + q, passportHeaders(path, false, ctx), cookies);
            sb.append("accInfo=").append(r1.status).append(':').append(r1.text == null ? "null"
                    : r1.text.substring(0, Math.min(200, r1.text.length())));
        } catch (Exception e) {
            sb.append("accInfoErr=").append(e);
        }
        try {
            Map<String, String> p = base();
            String svid = ensureVerifyFp();
            p.put("verifyFp", svid);
            p.put("fp", svid);
            p.put("msToken", cookies.get("msToken"));
            Http.Resp r2 = getAuthedJson(HOST, "/aweme/v1/web/user/profile/self/", p, HOST + "/");
            sb.append(" | authedSelf=").append(r2.status)
                    .append(" tg=").append(r2.header("Bd-Ticket-Guard-Result"))
                    .append('/').append(r2.header("Bd-Ticket-Guard-Key-Sign-Result"))
                    .append(':').append(r2.text == null ? "null"
                            : r2.text.substring(0, Math.min(200, r2.text.length())));
        } catch (Exception e) {
            sb.append(" | authedSelfErr=").append(e);
        }
        return sb.toString();
    }

    public static String rand(int n) {
        String chars = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_-";
        java.security.SecureRandom r = new java.security.SecureRandom();
        StringBuilder sb = new StringBuilder(n);
        for (int i = 0; i < n; i++) sb.append(chars.charAt(r.nextInt(chars.length())));
        return sb.toString();
    }

    public static String hex(int bytes) {
        byte[] b = new byte[bytes];
        new java.security.SecureRandom().nextBytes(b);
        StringBuilder sb = new StringBuilder(bytes * 2);
        for (byte x : b) sb.append(String.format(java.util.Locale.US, "%02x", x));
        return sb.toString();
    }

    public static String verifyFp() {
        String c = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
        java.security.SecureRandom r = new java.security.SecureRandom();
        StringBuilder sb = new StringBuilder("verify_");
        int[] lens = {8, 8, 4, 4, 11};
        for (int k = 0; k < lens.length; k++) {
            if (k > 0) sb.append('_');
            for (int i = 0; i < lens[k]; i++) sb.append(c.charAt(r.nextInt(c.length())));
        }
        return sb.toString();
    }
}
