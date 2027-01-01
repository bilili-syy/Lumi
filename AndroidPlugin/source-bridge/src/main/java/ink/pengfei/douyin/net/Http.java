package ink.pengfei.douyin.net;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;

public final class Http {
    public static final String UA = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    public static final class Resp {
        public int status;
        long authEpoch;
        public String url;
        public String text;
        public byte[] bytes;
        public Map<String, List<String>> headers;
        public String header(String name) {
            if (headers == null) return null;
            for (Map.Entry<String, List<String>> e : headers.entrySet()) {
                if (e.getKey() != null && e.getKey().equalsIgnoreCase(name) && e.getValue() != null && !e.getValue().isEmpty()) {
                    return e.getValue().get(0);
                }
            }
            return null;
        }
    }

    private Http() {}

    public static Resp request(String method, String url, Map<String, String> headers, String body,
                               CookieStore cookies, boolean follow, boolean binary) throws IOException {
        return request(method, url, headers, body == null ? null : body.getBytes(StandardCharsets.UTF_8),
                cookies, follow, binary);
    }

    public static Resp request(String method, String url, Map<String, String> headers, byte[] body,
                               CookieStore cookies, boolean follow, boolean binary) throws IOException {
        // Pin the entire redirect chain to the account that issued the first request.
        final long epoch = cookies == null ? -1 : cookies.authEpoch();
        String currentUrl = url;
        String currentMethod = method;
        byte[] currentBody = body;
        boolean manualFollow = follow && cookies != null;
        int maxHops = manualFollow ? 5 : 0;

        for (int hop = 0; ; hop++) {
            if (!isHttpOrHttps(currentUrl)) throw new IOException("Unsupported HTTP URL");
            HttpURLConnection c = (HttpURLConnection) new URL(currentUrl).openConnection();
            c.setRequestMethod(currentMethod);
            c.setConnectTimeout(7000);
            c.setReadTimeout(12000);
            c.setInstanceFollowRedirects(follow && !manualFollow);
            c.setRequestProperty("User-Agent", UA);
            c.setRequestProperty("Accept-Language", "zh-CN,zh;q=0.9");
            c.setRequestProperty("Accept-Encoding", binary ? "identity" : "gzip");
            if (isDouyinHost(currentUrl)) {
                c.setRequestProperty("sec-ch-ua", "\"Google Chrome\";v=\"131\", \"Chromium\";v=\"131\", \"Not_A Brand\";v=\"24\"");
                c.setRequestProperty("sec-ch-ua-mobile", "?0");
                c.setRequestProperty("sec-ch-ua-platform", "\"Windows\"");
                if (!binary) {
                    c.setRequestProperty("Sec-Fetch-Site", "same-origin");
                    c.setRequestProperty("Sec-Fetch-Mode", "cors");
                    c.setRequestProperty("Sec-Fetch-Dest", "empty");
                }
            }
            if (cookies != null) {
                String ck = cookies.headerFor(currentUrl, epoch);
                if (!ck.isEmpty()) c.setRequestProperty("Cookie", ck);
            }
            if (headers != null) {
                for (Map.Entry<String, String> e : headers.entrySet()) {
                    if (e.getKey() != null && e.getValue() != null) {
                        if (hop > 0 && "Cookie".equalsIgnoreCase(e.getKey())) continue;
                        c.setRequestProperty(e.getKey(), e.getValue());
                    }
                }
            }
            if (currentBody != null) {
                c.setDoOutput(true);
                c.setFixedLengthStreamingMode(currentBody.length);
                try (OutputStream os = c.getOutputStream()) {
                    os.write(currentBody);
                } catch (IOException e) {
                    c.disconnect();
                    throw e;
                }
            }
            Resp r = new Resp();
            try {
                r.status = c.getResponseCode();
            } catch (IOException e) {
                c.disconnect();
                throw e;
            }
            r.url = c.getURL().toString();
            r.headers = c.getHeaderFields();
            r.authEpoch = epoch;
            if (cookies != null && !cookies.mergeResponseHeaders(r.url, r.headers, epoch)) {
                c.disconnect();
                throw new IOException("登录状态已变化");
            }

            if (manualFollow && hop < maxHops
                    && (r.status == 301 || r.status == 302 || r.status == 303 || r.status == 307 || r.status == 308)) {
                String loc = r.header("Location");
                if (loc != null && !loc.isEmpty()) {
                    drainQuietly(c, r.status);
                    currentUrl = new URL(new URL(currentUrl), loc).toString();
                    if (r.status == 303 || ((r.status == 301 || r.status == 302) && "POST".equalsIgnoreCase(currentMethod))) {
                        currentMethod = "GET";
                        currentBody = null;
                    }
                    continue;
                }
            }

            InputStream is = null;
            try {
                try {
                    is = r.status >= 400 ? c.getErrorStream() : c.getInputStream();
                } catch (IOException e) {
                    is = c.getErrorStream();
                }
                if (is != null && !binary) {
                    String enc = c.getContentEncoding();
                    if (enc != null && enc.toLowerCase(java.util.Locale.ROOT).contains("gzip")) {
                        is = new java.util.zip.GZIPInputStream(is);
                    }
                }
                byte[] data = readAll(is);
                r.bytes = data;
                if (!binary) r.text = new String(data, StandardCharsets.UTF_8);
            } catch (IOException e) {
                c.disconnect();
                if (r.status < 400) throw e;
                // A broken error stream must not hide an HTTP rejection already received.
                r.bytes = new byte[0];
                if (!binary) r.text = "";
            }
            return r;
        }
    }

    public static boolean isHttpOrHttps(String url) {
        try {
            URL parsed = new URL(url);
            String protocol = parsed.getProtocol();
            return ("http".equalsIgnoreCase(protocol) || "https".equalsIgnoreCase(protocol))
                    && !parsed.getHost().isEmpty();
        } catch (Exception ignored) {
            return false;
        }
    }

    public static boolean isDouyinHost(String u) {
        if (u == null) return false;
        try {
            String host = new URL(u).getHost();
            if (host == null) return false;
            String h = host.toLowerCase(java.util.Locale.ROOT);
            return h.equals("douyin.com") || h.endsWith(".douyin.com")
                    || h.equals("iesdouyin.com") || h.endsWith(".iesdouyin.com");
        } catch (Exception ignored) {
            return false;
        }
    }

    private static void drainQuietly(HttpURLConnection c, int status) {
        try (InputStream is = status >= 400 ? c.getErrorStream() : c.getInputStream()) {
            if (is != null) {
                byte[] skip = new byte[1024];
                while (is.read(skip) > 0) { /* drain for keep-alive reuse */ }
            }
        } catch (Exception ignored) {
        }
    }

    public static Resp get(String url, Map<String, String> headers, CookieStore cookies) throws IOException {
        return request("GET", url, headers, (String) null, cookies, true, false);
    }

    public static Resp getNoRedirect(String url, Map<String, String> headers, CookieStore cookies) throws IOException {
        return request("GET", url, headers, (String) null, cookies, false, false);
    }

    public static Resp postForm(String url, Map<String, String> headers, String body, CookieStore cookies) throws IOException {
        return request("POST", url, headers, body, cookies, true, false);
    }

    public static Resp postFormNoRedirect(String url, Map<String, String> headers, String body,
                                          CookieStore cookies) throws IOException {
        return request("POST", url, headers, body, cookies, false, false);
    }

    public static Resp getBytes(String url, Map<String, String> headers, CookieStore cookies) throws IOException {
        return request("GET", url, headers, (String) null, cookies, true, true);
    }

    public static Resp postBytes(String url, Map<String, String> headers, byte[] body,
                                 CookieStore cookies) throws IOException {
        return request("POST", url, headers, body, cookies, true, true);
    }

    private static byte[] readAll(InputStream is) throws IOException {
        if (is == null) return new byte[0];
        try (InputStream in = is) {
            ByteArrayOutputStream bos = new ByteArrayOutputStream();
            byte[] buf = new byte[16384];
            int n;
            while ((n = in.read(buf)) > 0) bos.write(buf, 0, n);
            return bos.toByteArray();
        }
    }

    /** JS encodeURIComponent equivalent for ASCII/UTF-8. */
    public static String enc(String s) {
        if (s == null) return "";
        try {
            byte[] bytes = s.getBytes(StandardCharsets.UTF_8);
            StringBuilder sb = new StringBuilder(bytes.length * 3);
            for (byte b : bytes) {
                int c = b & 0xff;
                if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9')
                        || c == '-' || c == '_' || c == '.' || c == '!' || c == '~'
                        || c == '*' || c == '\'' || c == '(' || c == ')') {
                    sb.append((char) c);
                } else {
                    sb.append('%');
                    sb.append(Character.toUpperCase(Character.forDigit((c >> 4) & 0xf, 16)));
                    sb.append(Character.toUpperCase(Character.forDigit(c & 0xf, 16)));
                }
            }
            return sb.toString();
        } catch (Exception e) {
            return s;
        }
    }

    public static String query(Map<String, String> params) {
        StringBuilder sb = new StringBuilder();
        for (Map.Entry<String, String> e : params.entrySet()) {
            if (e.getValue() == null) continue;
            if (sb.length() > 0) sb.append('&');
            sb.append(enc(e.getKey())).append('=').append(enc(e.getValue()));
        }
        return sb.toString();
    }

    public static Map<String, String> map(Object... kv) {
        Map<String, String> m = new LinkedHashMap<>();
        for (int i = 0; i + 1 < kv.length; i += 2) m.put(String.valueOf(kv[i]), String.valueOf(kv[i + 1]));
        return m;
    }
}
