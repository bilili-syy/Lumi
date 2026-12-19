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
        }
        if (r.webRid.isEmpty()) r.webRid = o.optString("web_rid", "");
        JSONObject stats = o.optJSONObject("stats");
        if (stats != null) r.viewers = stats.optLong("user_count");
        JSONObject su = o.optJSONObject("stream_url");
        if (su != null) {
            fillMap(su.optJSONObject("hls_pull_url_map"), r.hlsMap);
            r.hlsUrl = pick(su.optJSONObject("hls_pull_url_map"));
            if (r.hlsUrl.isEmpty()) r.hlsUrl = su.optString("hls_pull_url", "");
            fillMap(su.optJSONObject("flv_pull_url"), r.flvMap);
            r.flvUrl = pick(su.optJSONObject("flv_pull_url"));
            if (r.flvUrl.isEmpty()) r.flvUrl = su.optString("rtmp_pull_url", "");
            if (!r.playable()) r.readSdkStreams(su);
        }
        return r;
    }

    public boolean playable() {
        return hlsUrl.startsWith("http") || flvUrl.startsWith("http")
                || !hlsMap.isEmpty() || !flvMap.isEmpty();
    }

    private void readSdkStreams(JSONObject streamUrl) {
        JSONObject sdk = streamUrl.optJSONObject("live_core_sdk_data");
        JSONObject pull = sdk == null ? null : sdk.optJSONObject("pull_data");
        if (pull == null) return;
        try {
            JSONObject data = new JSONObject(pull.optString("stream_data")).optJSONObject("data");
            if (data == null) return;
            for (String quality : new String[]{"hd", "sd", "origin", "uhd", "ld"}) {
                JSONObject entry = data.optJSONObject(quality);
                JSONObject main = entry == null ? null : entry.optJSONObject("main");
                if (main == null) continue;
                String hls = main.optString("hls", "");
                String flv = main.optString("flv", "");
                if (hls.startsWith("http")) hlsMap.put(quality, hls);
                if (flv.startsWith("http")) flvMap.put(quality, flv);
            }
        } catch (org.json.JSONException ignored) {}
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
        addUnique(flvs, flvMap.get("HD1"));
        addUnique(flvs, flvUrl);
        for (String u : flvMap.values()) addUnique(flvs, u);

        addUnique(hlss, qHls);
        addUnique(hlss, hlsMap.get("HD1"));
        addUnique(hlss, hlsUrl);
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

    private static String pick(JSONObject map) {
        if (map == null) return "";
        String[] prefer = {"HD1", "FULL_HD1", "SD1", "SD2", "FULL_HD"};
        for (String k : prefer) {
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
