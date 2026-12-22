package ink.pengfei.douyin.model;

import android.media.MediaCodecInfo;
import android.media.MediaCodecList;
import android.os.Build;

import org.json.JSONArray;
import org.json.JSONObject;

import java.util.ArrayList;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Locale;
import java.util.Set;

public class Aweme {
    private static volatile Boolean cachedHwHevc;
    private static volatile Boolean cachedHw4kHevc;
    /** 当 auto 模式下检测到网络带宽不足以支撑 4K 频繁重缓冲时，本会话自动平滑降级为 1080p。 */
    private static volatile boolean autoCapAt1080p;

    public static void markAuto4kCongested() {
        autoCapAt1080p = true;
    }

    public static void resetAuto4kCap() {
        autoCapAt1080p = false;
    }

    /** Detect hardware HEVC decoder once so legacy H.264-only boxes never regress. */
    public static boolean hasHardwareHevcDecoder() {
        Boolean cached = cachedHwHevc;
        if (cached != null) return cached;
        boolean supported = false;
        boolean supports4k = false;
        try {
            MediaCodecInfo[] infos = new MediaCodecList(MediaCodecList.REGULAR_CODECS).getCodecInfos();
            for (MediaCodecInfo info : infos) {
                if (info == null || info.isEncoder()) continue;
                String name = info.getName();
                if (name == null) continue;
                String lower = name.toLowerCase(Locale.US);
                if (lower.startsWith("omx.google.") || lower.startsWith("c2.android.")
                        || lower.contains(".sw.") || lower.contains("software")) {
                    continue;
                }
                for (String type : info.getSupportedTypes()) {
                    if ("video/hevc".equalsIgnoreCase(type)) {
                        supported = true;
                        try {
                            MediaCodecInfo.CodecCapabilities caps = info.getCapabilitiesForType(type);
                            MediaCodecInfo.VideoCapabilities vc = caps == null ? null : caps.getVideoCapabilities();
                            if (vc != null && vc.isSizeSupported(3840, 2160)) {
                                supports4k = true;
                            }
                        } catch (Throwable ignored) {}
                        break;
                    }
                }
                if (supported && supports4k) break;
            }
        } catch (Throwable ignored) {}
        cachedHw4kHevc = supports4k;
        cachedHwHevc = supported;
        return supported;
    }

    public static boolean hasHardware4kHevcDecoder() {
        if (cachedHw4kHevc == null) hasHardwareHevcDecoder();
        return Boolean.TRUE.equals(cachedHw4kHevc);
    }

    /** XR 设备镜像分辨率不能代表实际眼缓冲尺寸。 */
    private static boolean isHighResolutionHeadset() {
        String model = Build.MODEL;
        return "Quest 3".equalsIgnoreCase(model) || "Quest_3".equalsIgnoreCase(model)
                || "eureka".equalsIgnoreCase(model) || "PICO 4 Ultra".equalsIgnoreCase(model)
                || "PICO4 Ultra".equalsIgnoreCase(model) || "PICO 4 Ultra Enterprise".equalsIgnoreCase(model)
                || "PICO_4_Ultra".equalsIgnoreCase(model) || "PICO PICO 4 Ultra".equalsIgnoreCase(model)
                || "Meta Quest 3".equalsIgnoreCase(model) || "Oculus Quest 3".equalsIgnoreCase(model)
                || "A9210".equalsIgnoreCase(model) || "PICO A9210".equalsIgnoreCase(model)
                || "Quest 3S".equalsIgnoreCase(model) || "Meta Quest 3S".equalsIgnoreCase(model)
                || "Oculus Quest 3S".equalsIgnoreCase(model) || "panther".equalsIgnoreCase(model);
    }

    private static boolean shouldAutoUse4k() {
        if (autoCapAt1080p || !hasHardware4kHevcDecoder()) return false;
        if (isHighResolutionHeadset()) return true; // Android mirror dimensions do not describe the XR display.
        try {
            ink.pengfei.douyin.App app = ink.pengfei.douyin.App.get();
            if (app == null) return false;
            android.view.WindowManager wm = (android.view.WindowManager) app.getSystemService(android.content.Context.WINDOW_SERVICE);
            if (wm != null && wm.getDefaultDisplay() != null) {
                android.view.Display d = wm.getDefaultDisplay();
                if (Build.VERSION.SDK_INT >= 23) {
                    android.view.Display.Mode mode = d.getMode();
                    if (mode != null) {
                        int maxSide = Math.max(mode.getPhysicalWidth(), mode.getPhysicalHeight());
                        return maxSide > 2048;
                    }
                }
                android.graphics.Point real = new android.graphics.Point();
                d.getRealSize(real);
                return Math.max(real.x, real.y) > 2048;
            }
        } catch (Throwable ignored) {}
        return false;
    }

    public String id = "";
    public String desc = "";
    public long createTime;
    public long durationMs;
    public int videoWidth;
    public int videoHeight;
    public String authorSecUid = "";
    public String authorName = "";
    public String authorUid = "";
    public String authorAvatar = "";
    public int authorFollowStatus;
    public String cover = "";
    public long diggCount;
    public long commentCount;
    public long collectCount;
    public long shareCount;
    public int userDigged;
    public int userCollected;
    public String ipAttribution = "";
    public String musicTitle = "";
    public boolean images;
    public boolean isSpatialVideo;
    public final Set<String> hashtags = new LinkedHashSet<>();
    public boolean isAd;
    public String videoUri = "";
    public final List<String> playUrls = new ArrayList<>();
    private final List<Rendition> compatible = new ArrayList<>();

    private static final class Rendition {
        final int width;
        final int height;
        final int pixels;
        final int bitrate;
        final boolean hevc;
        final boolean hdr10;
        final String gearName;
        final Set<String> urls = new LinkedHashSet<>();

        Rendition(JSONObject address, int bitrate, boolean hevc, boolean hdr10, String gearName) {
            width = address.optInt("width");
            height = address.optInt("height");
            pixels = Math.min(width, height);
            this.bitrate = bitrate;
            this.hevc = hevc;
            this.hdr10 = hdr10;
            this.gearName = gearName == null ? "" : gearName;
            addUrls(urls, address);
        }

        /** Portrait >2160px tall (e.g. 2160x3840) triggers TextureView YUV stride corruption on Android TV SoCs. */
        boolean exceedsTextureHeight() {
            return height > 2160 && !(height <= 3840 && width <= 2160 && isHighResolutionHeadset());
        }

        boolean riskyOnCurrentApi() {
            if (exceedsTextureHeight()) return true;
            return hdr10 && Build.VERSION.SDK_INT < 29;
        }

        long effectiveBitrate() {
            // HEVC/ByteVC1 delivers ~1.4x perceptual quality per bit vs H.264
            long base = Math.max(bitrate, 1);
            return hevc ? (base * 14L) / 10L : base;
        }
    }

    public List<String> playCandidates(String ratio) {
        Set<String> out = new LinkedHashSet<>();
        boolean hwHevc = hasHardwareHevcDecoder();
        boolean force4k = "4k".equals(ratio);
        boolean autoMode = ratio == null || "auto".equals(ratio);
        boolean maxQuality = force4k || (autoMode && shouldAutoUse4k());
        String resolvedRatio = maxQuality || autoMode ? "1080p" : ratio;
        final int target = maxQuality ? 2160
                : "1080p".equals(resolvedRatio) ? 1080
                : "540p".equals(resolvedRatio) ? 540 : 720;
        List<Rendition> sorted = new ArrayList<>();
        for (Rendition r : compatible) {
            if (!r.hevc || hwHevc) sorted.add(r);
        }
        if (sorted.isEmpty()) sorted.addAll(compatible);
        // Never put a known UHD rendition ahead of an available data-saving fallback,
        // including when only the UHD rendition has a signed play URL.
        boolean restrictFallbacks = false;
        if (!maxQuality && target == 1080) {
            for (Rendition r : sorted) {
                if (r.pixels <= 1088) { restrictFallbacks = true; break; }
            }
            if (restrictFallbacks) sorted.removeIf(r -> r.pixels > 1088);
        }
        java.util.Collections.sort(sorted, (a, b) -> {
            // Keep legacy TextureView and HDR decoder safeguards outside the verified XR path.
            if (a.riskyOnCurrentApi() != b.riskyOnCurrentApi()) {
                return Boolean.compare(a.riskyOnCurrentApi(), b.riskyOnCurrentApi());
            }
            if (maxQuality) {
                if (a.pixels != b.pixels) return Integer.compare(b.pixels, a.pixels);
                int cmp = Long.compare(b.effectiveBitrate(), a.effectiveBitrate());
                if (cmp != 0) return cmp;
                return Boolean.compare(b.hevc, a.hevc);
            }
            int da = Math.abs(a.pixels - target);
            int db = Math.abs(b.pixels - target);
            if (da != db) return Integer.compare(da, db);
            int cmp = Long.compare(b.effectiveBitrate(), a.effectiveBitrate());
            if (cmp != 0) return cmp;
            return Boolean.compare(b.hevc, a.hevc);
        });
        // Tier 1: per-rendition signed /aweme/v1/play/?...file_id=... URLs.
        // 若选了 4K，前 3 个槽位给首选 4K 档，同时预留至少 1~2 个 <=1080p 签名回退流，避免 4K 全挂无路可退。
        int tier1Cap = maxQuality ? 3 : 5;
        for (Rendition r : sorted) {
            for (String url : r.urls) {
                if (url != null && url.contains("/aweme/v1/play/") && out.size() < tier1Cap) {
                    out.add(url);
                }
            }
        }
        if (maxQuality) {
            for (Rendition r : sorted) {
                if (r.pixels > 1088) continue;
                for (String url : r.urls) {
                    if (url != null && url.contains("/aweme/v1/play/") && out.size() < 5) {
                        out.add(url);
                    }
                }
            }
            for (Rendition r : sorted) {
                for (String url : r.urls) {
                    if (url != null && url.contains("/aweme/v1/play/") && out.size() < 5) {
                        out.add(url);
                    }
                }
            }
        }
        // Tier 2: direct non-web-prime CDN URLs from top-ranked renditions
        for (Rendition r : sorted) {
            for (String url : r.urls) {
                if (url != null && !url.contains("/aweme/v1/play/") && !url.contains("-web-prime.")
                        && out.size() < 6) {
                    out.add(url);
                }
            }
        }
        // Ensure at least one H.264 fallback URL exists for decoder resilience
        for (Rendition r : sorted) {
            if (r.hevc) continue;
            for (String url : r.urls) {
                if (url != null && !url.contains("-web-prime.") && out.size() < 6) {
                    out.add(url);
                    break;
                }
            }
        }
        // Tier 3: remaining non-web-prime fallback URLs
        if (!restrictFallbacks) {
            for (String url : playUrls) {
                if (url != null && !url.contains("-web-prime.") && out.size() < 6) out.add(url);
            }
        }
        // Tier 4: generic play fallback
        String play = videoUri.isEmpty() ? "" : "https://www.douyin.com/aweme/v1/play/?video_id="
                + videoUri + "&ratio=" + resolvedRatio + "&line=0";
        if (!play.isEmpty() && out.size() < 6) out.add(play);
        // Tier 5: -web-prime. CDN URLs only as last resort
        for (Rendition r : sorted) {
            for (String url : r.urls) {
                if (url != null && url.contains("-web-prime.") && out.size() < 6) out.add(url);
            }
        }
        return new ArrayList<>(out);
    }

    public String resolutionBadge() {
        int shortSide = Math.min(videoWidth, videoHeight);
        int longSide = Math.max(videoWidth, videoHeight);
        if (shortSide >= 2000 || longSide >= 3600) return "4K";
        if (shortSide >= 1060 || longSide >= 1900) return "1080P";
        return "";
    }

    public static String formatPublishDate(long createTimeRaw) {
        if (createTimeRaw <= 0L) return "";
        long ms = createTimeRaw < 10_000_000_000L ? createTimeRaw * 1000L : createTimeRaw;
        java.text.SimpleDateFormat sdf =
                new java.text.SimpleDateFormat("yyyy-MM-dd HH:mm", Locale.CHINA);
        String exact = sdf.format(new java.util.Date(ms));
        long diff = System.currentTimeMillis() - ms;
        if (diff >= 0L && diff < 60_000L) return exact + " · 刚刚";
        if (diff >= 60_000L && diff < 3_600_000L) {
            return exact + " · " + (diff / 60_000L) + "分钟前";
        }
        if (diff >= 3_600_000L && diff < 86_400_000L) {
            return exact + " · " + (diff / 3_600_000L) + "小时前";
        }
        if (diff >= 86_400_000L && diff < 7L * 86_400_000L) {
            return exact + " · " + (diff / 86_400_000L) + "天前";
        }
        return exact;
    }

    private static String parseRegion(JSONObject o) {
        String ip = o.optString("ip_attribution", "").trim();
        if (ip.startsWith("IP属地：")) ip = ip.substring(5).trim();
        else if (ip.startsWith("IP属地:")) ip = ip.substring(5).trim();
        if (!ip.isEmpty()) return ip;
        String city = o.optString("city", "").trim();
        if (!city.isEmpty() && !city.matches("[A-Za-z0-9_]+")) return city;
        return "";
    }

    public String shareUrl() {
        return "https://www.douyin.com/video/" + id;
    }

    public boolean playable() {
        return !videoUri.isEmpty() || !playUrls.isEmpty();
    }

    public void copyStreamsFrom(Aweme fresh) {
        if (fresh == null) return;
        playUrls.clear();
        playUrls.addAll(fresh.playUrls);
        compatible.clear();
        compatible.addAll(fresh.compatible);
        if (!fresh.videoUri.isEmpty()) videoUri = fresh.videoUri;
        if (fresh.videoWidth > 0 && fresh.videoHeight > 0) {
            videoWidth = fresh.videoWidth;
            videoHeight = fresh.videoHeight;
        }
        if (fresh.durationMs > 0) durationMs = fresh.durationMs;
        if (!fresh.cover.isEmpty()) cover = fresh.cover;
    }

    private static boolean spatialVideo(Object meta) {
        try {
            if (meta instanceof String) meta = new JSONObject((String) meta);
            if (!(meta instanceof JSONObject)) return false;
            Object flag = ((JSONObject) meta).opt("is_spatial_video");
            if (flag instanceof Number) return ((Number) flag).doubleValue() == 1;
            String text = String.valueOf(flag).trim();
            return "1".equals(text) || "true".equalsIgnoreCase(text) || "yes".equalsIgnoreCase(text);
        } catch (Exception ignored) {
            return false;
        }
    }

    public static Aweme from(JSONObject o) {
        if (o == null) return null;
        Aweme a = new Aweme();
        a.id = optId(o, "aweme_id");
        a.desc = o.optString("desc", "");
        a.createTime = o.optLong("create_time");
        a.userDigged = o.optBoolean("user_digged", false) || o.optInt("user_digged", 0) == 1 ? 1 : 0;
        a.userCollected = (o.optBoolean("collect_stat", false)
                || o.optInt("collect_stat", 0) == 1
                || o.optInt("is_collects_selected", 0) == 1) ? 1 : 0;
        a.ipAttribution = parseRegion(o);
        a.isAd = looksLikeAd(o);
        JSONObject stats = o.optJSONObject("statistics");
        if (stats != null) {
            a.diggCount = stats.optLong("digg_count");
            a.commentCount = stats.optLong("comment_count");
            a.collectCount = stats.optLong("collect_count");
            a.shareCount = stats.optLong("share_count");
        }
        JSONObject music = o.optJSONObject("music");
        if (music != null) {
            String mt = music.optString("title", "").trim();
            if (!mt.isEmpty()) a.musicTitle = mt;
        }
        JSONObject author = o.optJSONObject("author");
        if (author != null) {
            a.authorUid = optId(author, "uid");
            a.authorSecUid = author.optString("sec_uid", "");
            a.authorName = author.optString("nickname", "");
            a.authorAvatar = firstUrl(author.optJSONObject("avatar_thumb"));
            if (a.authorAvatar.isEmpty()) a.authorAvatar = firstUrl(author.optJSONObject("avatar_medium"));
            a.authorFollowStatus = author.optInt("follow_status", 0);
        }
        JSONObject video = o.optJSONObject("video");
        if (video != null) {
            a.durationMs = video.optLong("duration");
            a.isSpatialVideo = spatialVideo(video.opt("meta"));
            a.videoWidth = video.optInt("width");
            a.videoHeight = video.optInt("height");
            a.cover = firstUrl(video.optJSONObject("cover"));
            if (a.cover.isEmpty()) a.cover = firstUrl(video.optJSONObject("origin_cover"));
            if (a.cover.isEmpty()) a.cover = firstUrl(video.optJSONObject("dynamic_cover"));
            Set<String> urls = new LinkedHashSet<>();
            JSONObject play = video.optJSONObject("play_addr_h264");
            if (play == null) play = video.optJSONObject("play_addr");
            if (play != null) {
                a.videoUri = play.optString("uri", "");
                if (a.videoUri.isEmpty()) a.videoUri = play.optString("url_key", "");
                if (a.videoWidth <= 0) a.videoWidth = play.optInt("width");
                if (a.videoHeight <= 0) a.videoHeight = play.optInt("height");
            }
            JSONObject hevcAddr = video.optJSONObject("play_addr_265");
            if (hevcAddr == null) hevcAddr = video.optJSONObject("play_addr_bytevc1");
            if (hevcAddr != null) {
                a.addCompatible(hevcAddr, 0, true, false, "play_addr_265");
                addUrls(urls, hevcAddr);
            }
            JSONObject playDefault = video.optJSONObject("play_addr");
            if (playDefault != null) {
                a.addCompatible(playDefault, 0, false, false, "play_addr");
                addUrls(urls, playDefault);
            }
            JSONObject avc = video.optJSONObject("play_addr_h264");
            if (avc != null) {
                a.addCompatible(avc, 0, false, false, "play_addr_h264");
                addUrls(urls, avc);
            }
            JSONArray rates = video.optJSONArray("bit_rate");
            if (rates != null) {
                for (int i = 0; i < rates.length(); i++) {
                    JSONObject rate = rates.optJSONObject(i);
                    if (rate == null) continue;
                    String fmt = rate.optString("format", "");
                    if ("dash".equalsIgnoreCase(fmt)) continue;
                    boolean isHevc = rate.optInt("is_h265") != 0 || rate.optInt("is_bytevc1") != 0;
                    String gear = rate.optString("gear_name", "");
                    String hdrBit = rate.optString("HDR_bit", "");
                    String hdrType = rate.optString("HDR_type", "");
                    boolean isHdr10 = "10".equals(hdrBit)
                            || (!hdrType.isEmpty() && !"0".equals(hdrType))
                            || gear.toLowerCase(Locale.US).contains("hdr")
                            || gear.toLowerCase(Locale.US).contains("10bit");
                    JSONObject address = rate.optJSONObject("play_addr");
                    if (address != null) {
                        a.addCompatible(address, rate.optInt("bit_rate"), isHevc, isHdr10, gear);
                        addUrls(urls, address);
                    }
                }
            }
            a.playUrls.addAll(urls);
        }
        JSONArray imgs = o.optJSONArray("images");
        a.images = o.optInt("aweme_type") == 68 || (imgs != null && imgs.length() > 0);
        JSONArray extras = o.optJSONArray("text_extra");
        for (int i = 0; extras != null && i < extras.length() && a.hashtags.size() < 12; i++) {
            JSONObject extra = extras.optJSONObject(i);
            Object name = extra == null ? null : extra.opt("hashtag_name");
            if (!(name instanceof String)) continue;
            String tag = ((String) name).trim();
            if (!tag.isEmpty()) a.hashtags.add(tag);
        }
        return a;
    }

    private void addCompatible(JSONObject address, int bitrate, boolean hevc, boolean hdr10, String gearName) {
        Rendition rendition = new Rendition(address, bitrate, hevc, hdr10, gearName);
        if (rendition.pixels > 0 && !rendition.urls.isEmpty()) compatible.add(rendition);
    }

    private static boolean looksLikeAd(JSONObject o) {
        if (o.optBoolean("is_ad", false) || o.optBoolean("is_ads", false)) return true;
        if (o.optInt("is_ad", 0) == 1 || o.optInt("is_ads", 0) == 1) return true;
        if (o.optJSONObject("raw_ad_data") != null || o.optJSONObject("adv_promotion") != null
                || o.optJSONObject("ad_info") != null) return true;
        if (o.optLong("ad_id", 0) > 0) return true;
        String src = o.optString("ad_aweme_source", "");
        return !src.isEmpty() && !"0".equals(src);
    }

    private static boolean isCleanStreamUrl(String u) {
        if (u == null || !u.startsWith("http")) return false;
        return !u.contains("playwm") && !u.contains("watermark=1");
    }

    private static void addUrls(Set<String> out, JSONObject addr) {
        if (addr == null) return;
        JSONArray list = addr.optJSONArray("url_list");
        if (list == null) return;
        for (int i = 0; i < list.length(); i++) {
            String u = list.optString(i, "");
            if (isCleanStreamUrl(u)) out.add(u);
        }
    }

    public static String firstUrl(JSONObject img) {
        if (img == null) return "";
        JSONArray list = img.optJSONArray("url_list");
        if (list == null) return "";
        for (int i = 0; i < list.length(); i++) {
            String u = list.optString(i, "");
            if (u.startsWith("http")) return u;
        }
        return "";
    }

    public static String optId(JSONObject o, String key) {
        Object v = o.opt(key);
        if (v == null || v == JSONObject.NULL) return "";
        if (v instanceof Double || v instanceof Float) {
            double d = ((Number) v).doubleValue();
            return String.format(java.util.Locale.US, "%.0f", d);
        }
        return String.valueOf(v);
    }

    public static List<Aweme> list(JSONArray arr) {
        List<Aweme> out = new ArrayList<>();
        if (arr == null) return out;
        for (int i = 0; i < arr.length(); i++) {
            Aweme a = from(arr.optJSONObject(i));
            if (a != null && !a.id.isEmpty() && !a.isAd) out.add(a);
        }
        return out;
    }
}
