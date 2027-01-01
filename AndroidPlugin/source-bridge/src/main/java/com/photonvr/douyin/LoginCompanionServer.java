package com.photonvr.douyin;

import org.json.JSONObject;

import java.io.BufferedInputStream;
import java.io.DataInputStream;
import java.io.IOException;
import java.io.OutputStream;
import java.net.Inet4Address;
import java.net.InetAddress;
import java.net.NetworkInterface;
import java.net.ServerSocket;
import java.net.Socket;
import java.net.SocketTimeoutException;
import java.net.URLDecoder;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.security.SecureRandom;
import java.util.Enumeration;
import java.util.HashMap;
import java.util.HashSet;
import java.util.Map;
import java.util.Set;
import java.util.concurrent.ArrayBlockingQueue;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.ThreadPoolExecutor;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.TimeoutException;
import java.util.concurrent.atomic.AtomicInteger;
import java.util.function.LongSupplier;

/**
 * Lightweight LAN Companion Login Server running on Quest 3 / PICO (default port 8899).
 * Lets the user log in comfortably from their phone or PC browser on the same Wi-Fi:
 *  - Tab 1: SMS Verification Code Login (type phone + 6-digit SMS code on phone keyboard)
 *  - Tab 2: Companion QR Login (display live Douyin QR on PC/phone screen — no aiming camera at VR headset!)
 *  - Automatic MFA SMS input if Douyin triggers secondary verification after QR scan.
 */
public final class LoginCompanionServer {
    private static final int DEFAULT_PORT = 8899;

    private static final String JSON = "application/json; charset=utf-8";
    private static final String ALPHABET = "abcdefghijklmnopqrstuvwxyz234567";
    private static final long COOLDOWN = TimeUnit.SECONDS.toNanos(60);
    private static final SecureRandom RANDOM = new SecureRandom();

    interface Bridge {
        default void onCompanionSessionRotated() {}
        default boolean hasVerifiedMfa() { return false; }
        String getAccountSummaryJson();
        void requestQrCodeAsync(DouyinUnityBridge.JsonCallback cb);
        void pollQrStatusAsync(String token, String ticket, String way, DouyinUnityBridge.JsonCallback cb);
        void sendSmsLoginCodeAsync(String mobile, DouyinUnityBridge.JsonCallback cb);
        void submitSmsLoginAsync(String mobile, String code, DouyinUnityBridge.JsonCallback cb);
        void sendPendingMfaCodeAsync(DouyinUnityBridge.JsonCallback cb);
        void verifyPendingMfaCodeAsync(String code, DouyinUnityBridge.JsonCallback cb);
    }

    private static final class Session {
        final ServerSocket listener;
        final String token;
        final String url;
        long lastActivityNanos;

        Session(ServerSocket listener, String ip, long now) {
            this.listener = listener;
            StringBuilder key = new StringBuilder(20);
            for (int i = 0; i < 20; i++) key.append(ALPHABET.charAt(RANDOM.nextInt(32)));
            token = key.toString();
            url = "http://" + ip + ":" + listener.getLocalPort() + "/" + token + "/";
            lastActivityNanos = now;
        }
    }

    private final Bridge bridge;
    private final LongSupplier clock;
    private final long idleNanos;
    private final InetAddress bindAddress;
    private final Set<Socket> reading = new HashSet<>();
    private final ThreadPoolExecutor workers;
    private volatile Session current;
    private Long lastSms, lastMfa;

    public LoginCompanionServer(DouyinUnityBridge bridge) {
        this(bridge, System::nanoTime, 600_000, null);
    }

    LoginCompanionServer(Bridge bridge, LongSupplier clock, long idleMillis, InetAddress bindAddress) {
        this.bridge = bridge;
        this.clock = clock;
        this.idleNanos = TimeUnit.MILLISECONDS.toNanos(idleMillis);
        this.bindAddress = bindAddress;
        AtomicInteger ids = new AtomicInteger();
        workers = new ThreadPoolExecutor(4, 4, 5, TimeUnit.SECONDS, new ArrayBlockingQueue<>(8),
                task -> daemon(task, "Worker-" + ids.incrementAndGet()),
                (task, pool) -> ((Client) task).reject());
        // Reuse the same four slots across restarts, even while a previous response drains.
        workers.allowCoreThreadTimeOut(true);
    }

    private static Thread daemon(Runnable task, String name) {
        Thread t = new Thread(task, "PhotonVR-LoginCompanion-" + name);
        t.setDaemon(true);
        return t;
    }

    public synchronized void start() {
        stop();
        bridge.onCompanionSessionRotated();
        ServerSocket listener = null;
        try {
            try {
                listener = new ServerSocket(bindAddress == null ? DEFAULT_PORT : 0, 16, bindAddress);
            } catch (IOException busy) {
                listener = new ServerSocket(0, 16, bindAddress);
            }
            listener.setSoTimeout((int) Math.max(1, Math.min(1000, TimeUnit.NANOSECONDS.toMillis(idleNanos) / 4)));
            String ip = bindAddress == null ? detectLanIp() : bindAddress.getHostAddress();
            Session session = new Session(listener, ip, clock.getAsLong());
            current = session;
            daemon(() -> acceptLoop(session), "Accept").start();
        } catch (IOException e) {
            if (listener != null) try { listener.close(); } catch (IOException ignored) {}
        }
    }

    public synchronized void stop() {
        Session session = current;
        if (session == null) return;
        current = null;
        try { session.listener.close(); } catch (IOException ignored) {}
        workers.getQueue().clear();
        // Only incomplete requests are aborted. Unity can observe login before the HTTP reply is flushed.
        for (Socket socket : reading) close(socket);
        reading.clear();
    }

    private synchronized void stop(Session session) {
        if (current == session) stop();
    }

    private static void close(Socket socket) {
        try { socket.close(); } catch (IOException ignored) {}
    }

    public boolean isRunning() { return current != null; }

    public String getCompanionUrl() {
        Session session = current;
        return session == null ? "" : session.url;
    }

    private synchronized boolean active(Session session) {
        if (current != session) return false;
        if (clock.getAsLong() - session.lastActivityNanos < idleNanos) return true;
        stop();
        return false;
    }

    private void acceptLoop(Session session) {
        try {
            while (active(session)) {
                Socket socket;
                try { socket = session.listener.accept(); }
                catch (SocketTimeoutException idle) { continue; }
                synchronized (this) {
                    if (!active(session)) { close(socket); break; }
                    reading.add(socket);
                    workers.execute(new Client(session, socket));
                }
            }
        } catch (IOException closed) {
            // Closing the listener unblocks accept().
        } finally {
            stop(session);
        }
    }

    private final class Client implements Runnable {
        final Session session;
        final Socket socket;

        Client(Session session, Socket socket) {
            this.session = session;
            this.socket = socket;
        }

        void reject() {
            reading.remove(socket);
            try { error(socket, "503 Service Unavailable", "busy"); }
            catch (IOException ignored) {}
            finally { close(socket); }
        }

        public void run() {
            try {
                if (!active(session)) return;
                socket.setSoTimeout(15000);
                try {
                    handleClient(session, socket);
                } catch (RequestError e) {
                    error(socket, e.status, e.getMessage());
                }
            } catch (IOException ignored) {
                // Timed out, malformed or disconnected client.
            } finally {
                synchronized (LoginCompanionServer.this) { reading.remove(socket); }
                close(socket);
            }
        }
    }

    private static final class RequestError extends IOException {
        final String status;
        RequestError(String status, String message) {
            super(message);
            this.status = status;
        }
    }

    private static RequestError forbidden() { return new RequestError("403 Forbidden", "forbidden"); }
    private static RequestError badRequest() { return new RequestError("400 Bad Request", "bad request"); }

    private static String line(DataInputStream in) throws IOException {
        StringBuilder text = new StringBuilder();
        for (;;) {
            int b = in.readUnsignedByte();
            if (b == '\r' && in.readUnsignedByte() == '\n') return text.toString();
            if (b != '\t' && (b < 32 || b > 126)) throw forbidden();
            if (text.length() >= 4096) throw new RequestError("431 Request Header Fields Too Large", "line too long");
            text.append((char) b);
        }
    }

    private static boolean validHost(Socket socket, String host) {
        if (host == null) return false;
        int port = socket.getLocalPort();
        String suffix = ":" + port;
        if (host.endsWith(suffix)) host = host.substring(0, host.length() - suffix.length());
        else if (port != 80) return false;
        InetAddress local = socket.getLocalAddress();
        if (local instanceof Inet4Address && local.getHostAddress().equals(host)) return true;
        return local.isLoopbackAddress() && socket.getInetAddress().isLoopbackAddress()
                && ("127.0.0.1".equals(host) || "localhost".equalsIgnoreCase(host));
    }

    private static int readHeaders(DataInputStream in, Socket socket) throws IOException {
        String host = null, origin = null, length = null;
        for (int count = 0; ; count++) {
            String header = line(in);
            if (header.isEmpty()) break;
            if (count >= 64) throw new RequestError("431 Request Header Fields Too Large", "too many headers");
            int colon = header.indexOf(':');
            if (colon <= 0) throw badRequest();
            String name = header.substring(0, colon);
            if (!name.matches("[a-zA-Z0-9!#$%&'*+.^_`|~-]+")) throw forbidden();
            String value = header.substring(colon + 1).trim();
            if ("Host".equalsIgnoreCase(name)) {
                if (host != null) throw forbidden();
                host = value;
            } else if ("Origin".equalsIgnoreCase(name)) {
                if (origin != null) throw forbidden();
                origin = value;
            } else if ("Content-Length".equalsIgnoreCase(name)) {
                if (length != null) throw badRequest();
                length = value;
            } else if ("Transfer-Encoding".equalsIgnoreCase(name)) {
                throw badRequest();
            }
        }
        if (!validHost(socket, host) || (origin != null && !origin.equals("http://" + host))) throw forbidden();
        if (length == null) return 0;
        if (!length.matches("[0-9]+")) throw badRequest();
        int size = 0;
        for (int i = 0; i < length.length(); i++) {
            size = size * 10 + (length.charAt(i) - '0');
            if (size >= 16384) throw new RequestError("413 Payload Too Large", "payload too large");
        }
        return size;
    }

    private static String authenticatedPath(Session session, String path) throws RequestError {
        if (!path.startsWith("/")) throw forbidden();
        int slash = path.indexOf('/', 1);
        String token = path.substring(1, slash < 0 ? path.length() : slash);
        if (!MessageDigest.isEqual(session.token.getBytes(StandardCharsets.US_ASCII),
                token.getBytes(StandardCharsets.US_ASCII))) throw forbidden();
        return slash < 0 ? "/" : path.substring(slash);
    }

    private static void checkMethod(String method, String route) throws RequestError {
        String allowed;
        switch (route) {
            case "/": case "/login": case "/api/status": case "/api/qr_poll":
                allowed = "GET";
                break;
            case "/api/qr": case "/api/sms_send": case "/api/sms_login":
            case "/api/mfa_send": case "/api/mfa_verify":
                allowed = "POST";
                break;
            default: throw new RequestError("404 Not Found", "not found");
        }
        if (!allowed.equals(method)) throw new RequestError("405 Method Not Allowed", "method not allowed");
    }

    // Reserve the send slot atomically before invoking the bridge, including when it later fails.
    private synchronized int admit(Session session, Socket socket, String route) throws IOException {
        if (!active(session)) throw new IOException("expired");
        reading.remove(socket);
        long now = clock.getAsLong();
        boolean sms = "/api/sms_send".equals(route);
        if (sms || "/api/mfa_send".equals(route)) {
            Long last = sms ? lastSms : lastMfa;
            if (last != null) {
                long remaining = COOLDOWN - (now - last);
                if (remaining > 0) return (int) TimeUnit.NANOSECONDS.toSeconds(remaining - 1) + 1;
            }
            if (sms) lastSms = now; else lastMfa = now;
        }
        session.lastActivityNanos = now;
        return 0;
    }

    private void handleClient(Session session, Socket socket) throws IOException {
        DataInputStream in = new DataInputStream(new BufferedInputStream(socket.getInputStream()));
        String[] request = line(in).split(" ", -1);
        if (request.length != 3 || !("HTTP/1.1".equals(request[2]) || "HTTP/1.0".equals(request[2]))) throw badRequest();
        String[] target = request[1].split("\\?", 2);
        String route = authenticatedPath(session, target[0]);
        int length = readHeaders(in, socket);
        checkMethod(request[0], route);
        if (length > 0 && !"POST".equals(request[0])) throw badRequest();
        byte[] body = new byte[length];
        in.readFully(body);
        int retry = admit(session, socket, route);
        OutputStream out = socket.getOutputStream();
        if (retry > 0) {
            writeResponse(out, "429 Too Many Requests", JSON, "{\"ok\":false,\"error\":\"发送过于频繁，请 "
                    + retry + " 秒后再试\",\"retryAfterSec\":" + retry + "}");
            return;
        }
        if ("/".equals(route) || "/login".equals(route)) {
            writeResponse(out, "200 OK", "text/html; charset=utf-8", LOGIN_HTML.replace("__SESSION__", session.token));
            return;
        }
        String query = target.length > 1 ? target[1] : "";
        Map<String, String> form = parseForm("GET".equals(request[0]) ? query : new String(body, StandardCharsets.UTF_8));
        String mobile = form.getOrDefault("mobile", ""), code = form.getOrDefault("code", "");
        String json;
        switch (route) {
            case "/api/status": json = bridge.getAccountSummaryJson(); break;
            case "/api/qr": json = awaitBridge(session, bridge::requestQrCodeAsync); break;
            case "/api/qr_poll":
                json = awaitBridge(session, true, cb -> bridge.pollQrStatusAsync(form.getOrDefault("token", ""), "", "", cb));
                break;
            case "/api/sms_send": json = awaitBridge(session, cb -> bridge.sendSmsLoginCodeAsync(mobile, cb)); break;
            case "/api/sms_login": json = awaitBridge(session, cb -> bridge.submitSmsLoginAsync(mobile, code, cb)); break;
            case "/api/mfa_send": json = awaitBridge(session, bridge::sendPendingMfaCodeAsync); break;
            case "/api/mfa_verify": json = awaitBridge(session, true, cb -> bridge.verifyPendingMfaCodeAsync(code, cb)); break;
            default: throw badRequest();
        }
        try {
            writeResponse(out, "200 OK", JSON, json);
        } finally {
            if (!"/api/qr".equals(route) && loggedIn(json)) stop(session);
        }
    }

    private interface AsyncBridgeCall {
        void invoke(DouyinUnityBridge.JsonCallback cb);
    }

    private static boolean loggedIn(String json) {
        try { return new JSONObject(json).optBoolean("loggedIn", false); }
        catch (Exception ignored) { return false; }
    }

    // The HTTP handler owns successful login shutdown until its response has been flushed.
    final class HttpReply implements DouyinUnityBridge.JsonCallback {
        final Session session;
        final CompletableFuture<String> response = new CompletableFuture<>();

        HttpReply(Session session) { this.session = session; }

        public void onResult(String json) {
            // A late success after an HTTP timeout still revokes the original session.
            if (!response.complete(json == null ? "{}" : json) && loggedIn(json)) stop(session);
        }
    }

    private String awaitBridge(Session session, AsyncBridgeCall call) throws IOException {
        return awaitBridge(session, false, call);
    }

    private String awaitBridge(Session session, boolean canResumeMfa, AsyncBridgeCall call) throws IOException {
        HttpReply reply = new HttpReply(session);
        synchronized (this) {
            if (current != session) throw new IOException("expired");
            call.invoke(reply);
        }
        try {
            return reply.response.get(15, TimeUnit.SECONDS);
        } catch (TimeoutException e) {
            // Validation and the first QR poll share a worker. The ticket can be ready long
            // before that poll replies. Never expose the ticket itself to the browser.
            boolean verified = canResumeMfa && current == session && bridge.hasVerifiedMfa();
            reply.response.complete(verified
                    ? "{\"ok\":false,\"mfaVerified\":true,\"outcome\":\"network_error\",\"error\":\"验证已通过，正在继续确认登录…\"}"
                    : "{\"ok\":false,\"error\":\"timeout\"}");
            return reply.response.join();
        } catch (InterruptedException e) {
            Thread.currentThread().interrupt();
            throw new IOException(e);
        } catch (java.util.concurrent.ExecutionException e) {
            throw new IOException(e);
        }
    }

    private static Map<String, String> parseForm(String raw) {
        Map<String, String> map = new HashMap<>();
        if (raw == null || raw.isEmpty()) return map;
        for (String pair : raw.split("&")) {
            int eq = pair.indexOf('=');
            if (eq > 0) {
                try {
                    String k = URLDecoder.decode(pair.substring(0, eq), "UTF-8");
                    String v = URLDecoder.decode(pair.substring(eq + 1), "UTF-8");
                    map.put(k, v);
                } catch (Exception ignored) {}
            }
        }
        return map;
    }

    private static void error(Socket socket, String status, String message) throws IOException {
        writeResponse(socket.getOutputStream(), status, JSON, "{\"ok\":false,\"error\":\"" + message + "\"}");
    }

    private static void writeResponse(OutputStream out, String status, String contentType, String body) throws IOException {
        byte[] bytes = body.getBytes(StandardCharsets.UTF_8);
        String header = "HTTP/1.1 " + status + "\r\n"
                + "Content-Type: " + contentType + "\r\n"
                + "Content-Length: " + bytes.length + "\r\n"
                + "Cache-Control: no-store\r\n"
                + "Referrer-Policy: no-referrer\r\n"
                + "X-Content-Type-Options: nosniff\r\n"
                + "X-Frame-Options: DENY\r\n"
                + "Connection: close\r\n\r\n";
        out.write(header.getBytes(StandardCharsets.US_ASCII));
        out.write(bytes);
        out.flush();
    }

    private static String detectLanIp() {
        try {
            Enumeration<NetworkInterface> ifaces = NetworkInterface.getNetworkInterfaces();
            while (ifaces != null && ifaces.hasMoreElements()) {
                NetworkInterface ni = ifaces.nextElement();
                if (!ni.isUp() || ni.isLoopback() || ni.isVirtual()) continue;
                Enumeration<InetAddress> addrs = ni.getInetAddresses();
                while (addrs.hasMoreElements()) {
                    InetAddress addr = addrs.nextElement();
                    if (addr instanceof Inet4Address && addr.isSiteLocalAddress()) {
                        return addr.getHostAddress();
                    }
                }
            }
        } catch (Exception ignored) {}
        return "127.0.0.1";
    }

    private static final String LOGIN_HTML = "<!doctype html><html lang='zh-CN'><head><meta charset='utf-8'/>"
            + "<meta name='viewport' content='width=device-width,initial-scale=1'/>"
            + "<title>PhotonVR 抖音伴侣登录</title>"
            + "<style>"
            + "body{margin:0;background:#0b0d14;color:#f3f6ff;font-family:-apple-system,BlinkMacSystemFont,sans-serif;display:flex;justify-content:center;padding:24px;}"
            + ".card{width:100%;max-width:420px;background:rgba(255,255,255,0.06);border:1px solid rgba(255,255,255,0.14);border-radius:20px;padding:22px;backdrop-filter:blur(16px);}"
            + "h2{margin:0 0 6px;font-size:20px;}p.sub{margin:0 0 16px;color:#9aa4bd;font-size:13px;}"
            + ".tabs{display:flex;gap:8px;margin-bottom:16px;}.tab{flex:1;padding:10px;border-radius:12px;border:1px solid rgba(255,255,255,0.14);background:transparent;color:#cbd5f5;cursor:pointer;font-size:14px;}"
            + ".tab.active{background:#fe2c55;border-color:#fe2c55;color:#fff;font-weight:600;}"
            + "input{width:100%;box-sizing:border-box;padding:12px 14px;border-radius:12px;border:1px solid rgba(255,255,255,0.18);background:rgba(0,0,0,0.35);color:#fff;font-size:15px;margin-bottom:10px;}"
            + ".row{display:flex;gap:8px;}.btn{padding:12px 14px;border-radius:12px;border:none;background:#fe2c55;color:#fff;font-size:15px;font-weight:600;cursor:pointer;width:100%;}"
            + ".btn.sec{background:rgba(255,255,255,0.14);width:auto;white-space:nowrap;}"
            + ".qrbox{text-align:center;padding:14px;background:#fff;border-radius:16px;margin:10px auto;width:220px;height:220px;display:flex;align-items:center;justify-content:center;}"
            + ".qrbox img{width:208px;height:208px;}"
            + ".msg{margin-top:12px;font-size:13px;color:#ffd166;min-height:20px;line-height:1.5;}"
            + ".hide{display:none;}"
            + "</style></head><body><div class='card'>"
            + "<h2>PhotonVR 头显伴侣登录</h2>"
            + "<p class='sub'>登录凭据仅保存在你的 Quest / PICO 本机，无需摘头显扫码。</p>"
            + "<div class='tabs'>"
            + "<button class='tab' id='tSms' onclick='showTab(0)'>短信验证码</button>"
            + "<button class='tab active' id='tQr' onclick='showTab(1)'>伴侣二维码（最稳）</button>"
            + "</div>"
            + "<div id='paneSms' class='hide'>"
            + "<input id='mobile' type='tel' placeholder='请输入 11 位中国大陆手机号'/>"
            + "<div class='row'><input id='code' type='text' placeholder='6 位短信验证码'/><button class='btn sec' onclick='sendSms()'>发验证码</button></div>"
            + "<button class='btn' onclick='doSmsLogin()'>验证码登录</button>"
            + "</div>"
            + "<div id='paneQr'>"
            + "<div class='qrbox'><img id='qrImg' alt='二维码加载中'/></div>"
            + "<button class='btn sec' style='width:100%' onclick='loadQr()'>刷新二维码</button>"
            + "<div id='mfaBox' class='hide' style='margin-top:12px'>"
            + "<p class='sub' id='mfaHint'>触发二次短信验证，请发送并输入验证码：</p>"
            + "<div class='row'><input id='mfaCode' placeholder='6 位二次验证码'/><button class='btn sec' onclick='sendMfa()'>发短信</button></div>"
            + "<button class='btn' onclick='verifyMfa()'>提交二次验证</button>"
            + "</div></div>"
            + "<div class='msg' id='msg'>就绪</div></div>"
            + "<script>"
            + "let qrToken='',mfaVerified=false,pollTimer=null,generation=0,polling=false,qrHint='',busy=false,loggedInDone=false,activeTab=1,terminalBusy=false;"
            + "const el=id=>document.getElementById(id);"
            + "function setMsg(s){el('msg').innerText=s;}"
            + "function networkError(){return {ok:false,outcome:'network_error',error:'连接中断，请检查网络后重试'};}"
            + "function stopPoll(){clearInterval(pollTimer);pollTimer=null;}"
            + "function finishLogin(){"
            + "  loggedInDone=true;stopPoll();el('mfaBox').className='hide';el('mfaCode').value='';el('code').value='';"
            + "  setMsg('登录成功！头显自动同步中');"
            + "}"
            + "async function submitOnce(action){"
            + "  if(busy||loggedInDone)return;"
            + "  const id=generation;busy=true;"
            + "  try{await action(id);}finally{if(id===generation){busy=false;terminalBusy=false;}}"
            + "}"
            + "function resetQr(){"
            + "  if(loggedInDone)return;"
            + "  busy=false;"
            + "  stopPoll();generation++;qrToken='';mfaVerified=false;polling=false;"
            + "  el('mfaBox').className='hide';el('mfaCode').value='';el('qrImg').removeAttribute('src');"
            + "}"
            + "function showTab(i){"
            + "  if(loggedInDone||i===activeTab||terminalBusy)return;"
            + "  activeTab=i;"
            + "  el('tSms').className='tab'+(i===0?' active':'');"
            + "  el('tQr').className='tab'+(i===1?' active':'');"
            + "  el('paneSms').className=i===0?'':'hide';el('paneQr').className=i===1?'':'hide';"
            + "  if(i===0){resetQr();qrHint='';setMsg('请输入手机号获取验证码');}"
            + "  else if(!qrToken||busy)loadQr();"
            + "}"
            + "function smsResult(r,success){"
            + "  if(loggedInDone)return;"
            + "  if(r.loggedIn){finishLogin();return;}"
            + "  if(r.riskBlocked){"
            + "    qrHint=!r.message||r.message.includes('其他方式')?'短信登录触发抖音安全验证，请直接扫描下方二维码登录':r.message;"
            + "    if(r.outcome==='rate_limited')qrHint='短信请求过于频繁，请稍后再试或直接扫描下方二维码登录';"
            + "    showTab(1);"
            + "  }"
            + "  else setMsg(r.ok?success:(r.message||r.error||'操作失败，请稍后重试'));"
            + "}"
            + "function sendSms(){"
            + "  return submitOnce(async id=>{"
            + "    const m=el('mobile').value.trim();if(!m){setMsg('请输入手机号');return;}"
            + "    setMsg('正在发送验证码...');"
            + "    const r=await fetch('/__SESSION__/api/sms_send',{method:'POST',body:'mobile='+encodeURIComponent(m)}).then(x=>x.json()).catch(networkError);"
            + "    if(id===generation)smsResult(r,'验证码已发送，请查看手机短信');"
            + "  });"
            + "}"
            + "function doSmsLogin(){"
            + "  return submitOnce(async id=>{"
            + "    const m=el('mobile').value.trim(),c=el('code').value.trim();"
            + "    if(!m||!c){setMsg('请填写手机号和验证码');return;}"
            + "    terminalBusy=true;setMsg('正在登录...');"
            + "    const r=await fetch('/__SESSION__/api/sms_login',{method:'POST',body:'mobile='+encodeURIComponent(m)+'&code='+encodeURIComponent(c)}).then(x=>x.json()).catch(networkError);"
            + "    if(id===generation){terminalBusy=false;smsResult(r,'登录成功！头显将自动加载你的个人推荐流');}"
            + "  });"
            + "}"
            + "async function loadQr(){"
            + "  if(loggedInDone||terminalBusy)return;"
            + "  resetQr();const id=generation,hint=qrHint;qrHint='';setMsg(hint||'正在获取二维码...');"
            + "  const r=await fetch('/__SESSION__/api/qr',{method:'POST'}).then(x=>x.json()).catch(networkError);"
            + "  if(id!==generation||loggedInDone)return;"
            + "  if(!r.ok||!r.token){setMsg(r.message||r.error||'获取二维码失败');return;}"
            + "  qrToken=r.token;"
            + "  const b64=r.qrcodeBase64||'';"
            + "  el('qrImg').src=b64.startsWith('data:')?b64:('data:image/png;base64,'+b64);"
            + "  setMsg(hint||'用手机抖音扫此二维码（或在电脑打开本页扫码），头显自动登录');"
            + "  pollTimer=setInterval(pollQr,2000);"
            + "}"
            + "async function pollQr(){"
            + "  if(loggedInDone||!qrToken||polling||pollTimer===null)return;"
            + "  const id=generation;polling=true;"
            + "  const r=await fetch('/__SESSION__/api/qr_poll?token='+encodeURIComponent(qrToken)).then(x=>x.json()).catch(networkError);"
            + "  if(loggedInDone)return;"
            + "  if(r.loggedIn){finishLogin();return;}"
            + "  if(id!==generation)return;"
            + "  polling=false;showQrResult(r);"
            + "}"
            + "function showQrResult(r){"
            + "  if(loggedInDone)return;"
            + "  if(r.loggedIn){finishLogin();}"
            + "  else if(r.mfaRequired){"
            + "    stopPoll();mfaVerified=false;el('mfaBox').className='';"
            + "    el('mfaHint').innerText='二次短信验证 '+(r.mfaMobile||'');setMsg(r.message||'请完成二次短信验证');"
            + "  }else if(r.verificationRequired&&!r.mfaRequired){"
            + "    stopPoll();el('mfaBox').className='hide';setMsg(r.message||r.error||'暂不支持此验证方式，请刷新二维码重试');"
            + "  }else if(r.status==='expired'||r.outcome==='expired'){stopPoll();setMsg(r.message||'二维码已过期，请点击刷新');}"
            + "  else if(r.errorCode===7){stopPoll();setMsg(r.message||'扫码请求暂时受限，请稍后刷新二维码');}"
            + "  else if(mfaVerified&&r.outcome==='network_error'){setMsg('验证已通过，正在重试登录确认');}"
            + "  else if(!r.ok||r.error){stopPoll();setMsg(r.message||r.error||'扫码失败，请刷新二维码重试');}"
            + "  else if(r.status==='scanned'||r.outcome==='scanned'){setMsg('已扫码，请在手机抖音点击确认登录');}"
            + "}"
            + "function sendMfa(){"
            + "  return submitOnce(async id=>{"
            + "    const r=await fetch('/__SESSION__/api/mfa_send',{method:'POST'}).then(x=>x.json()).catch(networkError);"
            + "    if(id!==generation||loggedInDone)return;"
            + "    if(r.loggedIn){finishLogin();return;}"
            + "    setMsg(r.ok?'二次短信已发送':(r.message||r.error||'发送失败'));"
            + "  });"
            + "}"
            + "function verifyMfa(){"
            + "  return submitOnce(async id=>{"
            + "    terminalBusy=true;const c=el('mfaCode').value.trim();"
            + "    const r=await fetch('/__SESSION__/api/mfa_verify',{method:'POST',body:'code='+encodeURIComponent(c)}).then(x=>x.json()).catch(networkError);"
            + "    if(id!==generation||loggedInDone)return;"
            + "    mfaVerified=!!r.mfaVerified;"
            + "    if(mfaVerified){el('mfaCode').value='';el('mfaBox').className='hide';}"
            + "    if(!r.loggedIn&&!r.verificationRequired&&(r.ok||(mfaVerified&&r.outcome==='network_error'))){"
            + "      el('mfaBox').className='hide';setMsg(r.message||'等待登录确认');stopPoll();pollTimer=setInterval(pollQr,2000);"
            + "    }"
            + "    showQrResult(r);"
            + "  });"
            + "}"
            + "loadQr();"
            + "</script></body></html>";
}
