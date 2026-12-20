package ink.pengfei.douyin.model;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.Serializable;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;

public class LiveRoom implements Serializable {
    private static final long serialVersionUID = 1L;
    public String id = "";
    public String title = "";
    public String cover = "";
    public String nick = "";
    public String avatar = "";
    public String webRid = "";
    public String ownerId = "";
    public String ownerSecUid = "";
    public int ownerFollowStatus;
    public String hlsUrl = "";
    public String flvUrl = "";
    public final Map<String, String> hlsMap = new LinkedHashMap<>();
    public final Map<String, String> flvMap = new LinkedHashMap<>();
    public final Map<String, String> qualityNames = new LinkedHashMap<>();
    public long viewers;

    public static List<LiveRoom> list(JSONArray data) {
        return list(data, false);
    }

    public static List<LiveRoom> list(JSONArray data, boolean allowRoomLookup) {
        List<LiveRoom> out = new ArrayList<>();
        if (data == null) return out;
        for (int i = 0; i < data.length(); i++) {
            JSONObject wrap = data.optJSONObject(i);
            if (wrap == null) continue;
            JSONObject envelope = object(wrap, "data");
            if (envelope == null) envelope = wrap;
            JSONObject payload = object(wrap, "room");
            if (payload == null) payload = object(envelope, "room");
            if (payload == null) payload = envelope;
            if (allowRoomLookup && payload.optInt("status", 2) == 4) continue;
            LiveRoom room = from(payload);
            if (room.viewers <= 0) {
                long v = envelope.optLong("user_count", 0L);
                if (v <= 0) v = wrap.optLong("user_count", 0L);
                if (v <= 0) v = parseViewerCountStr(envelope.optString("user_count_str", ""));
                if (v <= 0) v = parseViewerCountStr(wrap.optString("user_count_str", ""));
                if (v > 0) room.viewers = v;
            }
            String webRid = wrap.optString("web_rid", envelope.optString("web_rid", room.webRid));
            if (!webRid.isEmpty()) room.webRid = webRid;
            if ((!room.id.isEmpty() && room.playable())
                    || (allowRoomLookup && room.webRid.matches("[0-9]{1,22}"))) out.add(room);
        }
        return out;
    }

    private static JSONObject object(JSONObject parent, String key) {
        JSONObject child = parent.optJSONObject(key);
        if (child != null) return child;
        Object value = parent.opt(key);
        if (value instanceof String && ((String) value).trim().startsWith("{")) {
            try {
                return new JSONObject((String) value);
            } catch (org.json.JSONException ignored) {}
        }
        return null;
    }

    public static LiveRoom from(JSONObject o) {
        if (o == null) return null;
        LiveRoom r = new LiveRoom();
        r.id = Aweme.optId(o, "id_str");
        if (r.id.isEmpty()) r.id = Aweme.optId(o, "id");
        if (r.id.isEmpty()) r.id = Aweme.optId(o, "room_id");
        r.title = o.optString("title", "");
        r.cover = Aweme.firstUrl(o.optJSONObject("cover"));
        if (r.cover.isEmpty()) r.cover = Aweme.firstUrl(o.optJSONObject("dynamic_cover"));
        JSONObject owner = o.optJSONObject("owner");
        if (owner != null) {
            r.nick = owner.optString("nickname", "");
            r.webRid = owner.optString("web_rid", "");
            r.ownerId = Aweme.optId(owner, "id_str");
            if (r.ownerId.isEmpty()) r.ownerId = Aweme.optId(owner, "id");
            if (r.ownerId.isEmpty()) r.ownerId = Aweme.optId(owner, "uid");
            r.ownerSecUid = owner.optString("sec_uid", "");
            r.ownerFollowStatus = owner.optInt("follow_status", 0);
            if (r.ownerFollowStatus == 0) {
                JSONObject fi = owner.optJSONObject("follow_info");
                if (fi != null) r.ownerFollowStatus = fi.optInt("follow_status", 0);
            }
            r.avatar = Aweme.firstUrl(owner.optJSONObject("avatar_thumb"));
            if (r.avatar.isEmpty()) r.avatar = Aweme.firstUrl(owner.optJSONObject("avatar_medium"));
            if (r.cover.isEmpty()) r.cover = Aweme.firstUrl(owner.optJSONObject("avatar_large"));
        }
        if (r.cover.isEmpty()) r.cover = r.avatar;
        if (r.webRid.isEmpty()) r.webRid = o.optString("web_rid", "");
        r.viewers = parseViewerCount(o);
        JSONObject su = o.optJSONObject("stream_url");
        if (su != null) {
            fillMap(su.optJSONObject("hls_pull_url_map"), r.hlsMap);
            fillMap(su.optJSONObject("flv_pull_url"), r.flvMap);
            r.readSdkStreams(su);
            r.hlsUrl = pick(r.hlsMap);
            if (r.hlsUrl.isEmpty()) r.hlsUrl = pick(su.optJSONObject("hls_pull_url_map"));
            if (r.hlsUrl.isEmpty()) r.hlsUrl = su.optString("hls_pull_url", "");
            r.flvUrl = pick(r.flvMap);
            if (r.flvUrl.isEmpty()) r.flvUrl = pick(su.optJSONObject("flv_pull_url"));
            if (r.flvUrl.isEmpty()) r.flvUrl = su.optString("rtmp_pull_url", "");
        }
        return r;
    }

    public boolean playable() {
        return hlsUrl.startsWith("http") || flvUrl.startsWith("http")
                || !hlsMap.isEmpty() || !flvMap.isEmpty();
    }

    public static long parseViewerCount(JSONObject o) {
        if (o == null) return 0L;
        long v = o.optLong("user_count", 0L);
        JSONObject rvs = o.optJSONObject("room_view_stats");
        boolean rvsVisible = rvs != null && !rvs.optBoolean("is_hidden", false);
        if (v <= 0 && rvsVisible) {
            v = rvs.optLong("display_value", 0L);
        }
        JSONObject stats = o.optJSONObject("stats");
        if (v <= 0 && stats != null) {
            v = stats.optLong("user_count", 0L);
        }
        if (v <= 0 && stats != null) {
            v = parseViewerCountStr(stats.optString("user_count_str", ""));
        }
        if (v <= 0) {
            v = parseViewerCountStr(o.optString("user_count_str", ""));
        }
        if (v <= 0 && rvsVisible) {
            v = parseViewerCountStr(rvs.optString("display_short", ""));
        }
        return Math.max(0L, v);
    }

    public static long parseViewerCountStr(String raw) {
        if (raw == null) return 0L;
        String s = raw.trim();
        if (s.isEmpty()) return 0L;
        s = s.replace(",", "").replace(" ", "");
        while (s.endsWith("+") || s.endsWith("人")) {
            s = s.substring(0, s.length() - 1).trim();
        }
        if (s.isEmpty()) return 0L;
        double mult = 1.0;
        if (s.endsWith("亿")) {
            mult = 100_000_000.0;
            s = s.substring(0, s.length() - 1).trim();
        } else if (s.endsWith("万") || s.endsWith("w") || s.endsWith("W")) {
            mult = 10_000.0;
            s = s.substring(0, s.length() - 1).trim();
        }
        if (s.isEmpty()) return 0L;
        try {
            double val = Double.parseDouble(s);
            if (Double.isNaN(val) || Double.isInfinite(val) || val <= 0.0) return 0L;
            return Math.round(val * mult);
        } catch (NumberFormatException ignored) {
            return 0L;
        }
    }

    private void readSdkStreams(JSONObject streamUrl) {
        JSONObject sdk = streamUrl.optJSONObject("live_core_sdk_data");
        JSONObject pull = sdk == null ? null : sdk.optJSONObject("pull_data");
        if (pull == null) return;
        try {
            List<String> orderedKeys = new ArrayList<>();
            JSONObject options = pull.optJSONObject("options");
            JSONArray qualities = options == null ? null : options.optJSONArray("qualities");
            if (qualities != null) {
                for (int i = 0; i < qualities.length(); i++) {
                    JSONObject q = qualities.optJSONObject(i);
                    if (q == null) continue;
                    String sdkKey = q.optString("sdk_key", "").trim();
                    if (sdkKey.isEmpty() || "ao".equalsIgnoreCase(sdkKey)) continue;
                    if (!orderedKeys.contains(sdkKey)) {
                        orderedKeys.add(sdkKey);
                    }
                    String qName = q.optString("name", "").trim();
                    String resLabel = resolutionLabelFromString(q.optString("resolution", ""));
                    if (!resLabel.isEmpty() && (qName.isEmpty() || resLabel.equals("4K") || resLabel.equals("2K"))) {
                        qualityNames.put(sdkKey, resLabel);
                    } else if (!qName.isEmpty()) {
                        qualityNames.put(sdkKey, qName);
                    }
                }
            }

            JSONObject sdObj = object(pull, "stream_data");
            JSONObject data = sdObj == null ? null : sdObj.optJSONObject("data");
            if (data == null) return;
            JSONArray dataNames = data.names();
            if (dataNames != null) {
                for (int i = 0; i < dataNames.length(); i++) {
                    String k = dataNames.optString(i, "").trim();
                    if (k.isEmpty() || "ao".equalsIgnoreCase(k)) continue;
                    if (!orderedKeys.contains(k)) {
                        orderedKeys.add(k);
                    }
                }
            }

            for (String quality : orderedKeys) {
                JSONObject entry = data.optJSONObject(quality);
                JSONObject main = entry == null ? null : entry.optJSONObject("main");
                if (main == null) continue;
                String hls = main.optString("hls", "");
                String flv = main.optString("flv", "");
                if (hls.startsWith("http") && !containsKeyIgnoreCase(hlsMap, quality)) {
                    hlsMap.put(quality, hls);
                }
                if (flv.startsWith("http") && !containsKeyIgnoreCase(flvMap, quality)) {
                    flvMap.put(quality, flv);
                }
            }
        } catch (Exception ignored) {}
    }

    private static String resolutionLabelFromString(String res) {
        if (res == null || res.isEmpty()) return "";
        String lower = res.toLowerCase(java.util.Locale.US);
        int xIdx = lower.indexOf('x');
        if (xIdx > 0 && xIdx < lower.length() - 1) {
            try {
                int w = Integer.parseInt(lower.substring(0, xIdx).replaceAll("[^0-9]", ""));
                int h = Integer.parseInt(lower.substring(xIdx + 1).replaceAll("[^0-9]", ""));
                int maxDim = Math.max(w, h);
                if (maxDim >= 3840) return "4K";
                if (maxDim >= 2560) return "2K";
            } catch (NumberFormatException ignored) {}
        }
        return "";
    }

    private static boolean containsKeyIgnoreCase(Map<String, String> map, String key) {
        if (map.containsKey(key)) return true;
        for (String existing : map.keySet()) {
            if (existing != null && existing.equalsIgnoreCase(key)) return true;
        }
        return false;
    }

    private static void fillMap(JSONObject map, Map<String, String> out) {
        if (map == null) return;
        JSONArray names = map.names();
        if (names == null) return;
        for (int i = 0; i < names.length(); i++) {
            String k = names.optString(i, "");
            String v = map.optString(k, "");
            if (!k.isEmpty() && v.startsWith("http")) out.put(k, v);
        }
    }

    public String[] urlList(String qualityKey, boolean preferFlv) {
        List<String> flvs = new ArrayList<>();
        List<String> hlss = new ArrayList<>();
        String qHls = qualityKey != null && !"auto".equals(qualityKey) ? hlsMap.get(qualityKey) : null;
        String qFlv = qualityKey != null && !"auto".equals(qualityKey) ? flvMap.get(qualityKey) : null;
        addUnique(flvs, qFlv);
        addUnique(flvs, flvUrl);
        addUnique(flvs, flvMap.get("HD1"));
        for (String u : flvMap.values()) addUnique(flvs, u);

        addUnique(hlss, qHls);
        addUnique(hlss, hlsUrl);
        addUnique(hlss, hlsMap.get("HD1"));
        for (String u : hlsMap.values()) addUnique(hlss, u);

        // 交替排列首选协议与备用协议（FLV/HLS），避免某条协议域名慢或失效时连续重试多条同协议浪费十几秒
        List<String> primary = preferFlv ? flvs : hlss;
        List<String> secondary = preferFlv ? hlss : flvs;
        List<String> out = new ArrayList<>();
        int max = Math.max(primary.size(), secondary.size());
        for (int i = 0; i < max && out.size() < 4; i++) {
            if (i < primary.size()) addUnique(out, primary.get(i));
            if (out.size() < 4 && i < secondary.size()) addUnique(out, secondary.get(i));
        }
        return out.toArray(new String[0]);
    }

    private static void addUnique(List<String> out, String u) {
        if (u != null && u.startsWith("http") && !out.contains(u)) out.add(u);
    }

    private static final String[] PICK_PREFER = {
            "4K", "4k", "uhd_4k",
            "2K", "2k", "qhd",
            "ORIGIN", "ORIGION", "origin", "origion",
            "FULL_HD1", "FULL_HD", "uhd", "fhd",
            "HD1", "hd",
            "SD2",
            "SD1", "sd",
            "ld"
    };

    private static String pick(Map<String, String> map) {
        if (map == null || map.isEmpty()) return "";
        for (String k : PICK_PREFER) {
            String v = map.get(k);
            if (v != null && v.startsWith("http")) return v;
        }
        for (String v : map.values()) {
            if (v != null && v.startsWith("http")) return v;
        }
        return "";
    }

    private static String pick(JSONObject map) {
        if (map == null) return "";
        for (String k : PICK_PREFER) {
            String v = map.optString(k, "");
            if (v.startsWith("http")) return v;
        }
        JSONArray names = map.names();
        if (names != null) {
            for (int i = 0; i < names.length(); i++) {
                String v = map.optString(names.optString(i), "");
                if (v.startsWith("http")) return v;
            }
        }
        return "";
    }
}
