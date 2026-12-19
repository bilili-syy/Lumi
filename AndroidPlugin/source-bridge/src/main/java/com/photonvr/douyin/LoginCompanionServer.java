package com.photonvr.douyin;

import org.json.JSONObject;

import java.io.BufferedReader;
import java.io.IOException;
import java.io.InputStreamReader;
import java.io.OutputStream;
import java.net.Inet4Address;
import java.net.InetAddress;
import java.net.NetworkInterface;
import java.net.ServerSocket;
import java.net.Socket;
import java.net.URLDecoder;
import java.nio.charset.StandardCharsets;
import java.util.Enumeration;
import java.util.HashMap;
import java.util.Map;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicReference;

/**
 * Lightweight LAN Companion Login Server running on Quest 3 / PICO (default port 8899).
 * Lets the user log in comfortably from their phone or PC browser on the same Wi-Fi:
 *  - Tab 1: SMS Verification Code Login (type phone + 6-digit SMS code on phone keyboard)
 *  - Tab 2: Companion QR Login (display live Douyin QR on PC/phone screen — no aiming camera at VR headset!)
 *  - Automatic MFA SMS input if Douyin triggers secondary verification after QR scan.
 */
public final class LoginCompanionServer {
    private static final int DEFAULT_PORT = 8899;

    private final DouyinUnityBridge bridge;
    private ServerSocket serverSocket;
    private ExecutorService pool;
    private volatile boolean running;
    private int boundPort = -1;

    public LoginCompanionServer(DouyinUnityBridge bridge) {
        this.bridge = bridge;
    }

    public synchronized void start() {
        if (running) return;
        try {
            try {
                serverSocket = new ServerSocket(DEFAULT_PORT);
            } catch (IOException busy) {
                serverSocket = new ServerSocket(0);
            }
            boundPort = serverSocket.getLocalPort();
            running = true;
            pool = Executors.newCachedThreadPool(r -> {
                Thread t = new Thread(r, "PhotonVR-LoginCompanion");
                t.setDaemon(true);
                return t;
            });
            pool.execute(this::acceptLoop);
        } catch (IOException ignored) {
            running = false;
        }
    }

    public synchronized void stop() {
        running = false;
        if (serverSocket != null) {
            try { serverSocket.close(); } catch (IOException ignored) {}
            serverSocket = null;
        }
        if (pool != null) {
            pool.shutdownNow();
            pool = null;
        }
        boundPort = -1;
    }

    public boolean isRunning() {
        return running && boundPort > 0;
    }

    public String getCompanionUrl() {
        if (!running || boundPort <= 0) return "";
        String ip = detectLanIp();
        return "http://" + ip + ":" + boundPort;
    }

    private void acceptLoop() {
        while (running) {
            try {
                Socket sock = serverSocket.accept();
                if (!running) {
                    sock.close();
                    break;
                }
                pool.execute(() -> handleClient(sock));
            } catch (IOException e) {
                if (!running) break;
            }
        }
    }

    private void handleClient(Socket sock) {
        try (Socket s = sock) {
            s.setSoTimeout(15000);
            BufferedReader br = new BufferedReader(new InputStreamReader(s.getInputStream(), StandardCharsets.UTF_8));
            String reqLine = br.readLine();
            if (reqLine == null || reqLine.isEmpty()) return;
            String[] parts = reqLine.split(" ");
            if (parts.length < 2) return;
            String method = parts[0];
            String fullPath = parts[1];

            int contentLength = 0;
            String line;
            while ((line = br.readLine()) != null && !line.isEmpty()) {
                int idx = line.indexOf(':');
                if (idx > 0 && "Content-Length".equalsIgnoreCase(line.substring(0, idx).trim())) {
                    try { contentLength = Integer.parseInt(line.substring(idx + 1).trim()); } catch (NumberFormatException ignored) {}
                }
            }

            String body = "";
            if ("POST".equalsIgnoreCase(method) && contentLength > 0 && contentLength < 16384) {
                char[] buf = new char[contentLength];
                int read = 0;
                while (read < contentLength) {
                    int n = br.read(buf, read, contentLength - read);
                    if (n <= 0) break;
                    read += n;
                }
                body = new String(buf, 0, read);
            }

            String path = fullPath;
            String query = "";
            int qIdx = fullPath.indexOf('?');
            if (qIdx >= 0) {
                path = fullPath.substring(0, qIdx);
                query = fullPath.substring(qIdx + 1);
            }

            OutputStream out = s.getOutputStream();
            if ("/".equals(path) || "/login".equals(path)) {
                writeResponse(out, "200 OK", "text/html; charset=utf-8", LOGIN_HTML);
                return;
            }
            if ("/api/status".equals(path)) {
                writeResponse(out, "200 OK", "application/json; charset=utf-8", bridge.getAccountSummaryJson());
                return;
            }
            if ("/api/qr".equals(path)) {
                String json = awaitBridge(cb -> bridge.requestQrCodeAsync(cb));
                writeResponse(out, "200 OK", "application/json; charset=utf-8", json);
                return;
            }
            if ("/api/qr_poll".equals(path)) {
                Map<String, String> p = parseForm(query);
                String token = p.getOrDefault("token", "");
                String json = awaitBridge(cb -> bridge.pollQrStatusAsync(token, "", "", cb));
                writeResponse(out, "200 OK", "application/json; charset=utf-8", json);
                return;
            }
            if ("/api/sms_send".equals(path)) {
                Map<String, String> p = parseForm(body);
                String mobile = p.getOrDefault("mobile", "");
                String json = awaitBridge(cb -> bridge.sendSmsLoginCodeAsync(mobile, cb));
                writeResponse(out, "200 OK", "application/json; charset=utf-8", json);
                return;
            }
            if ("/api/sms_login".equals(path)) {
                Map<String, String> p = parseForm(body);
                String mobile = p.getOrDefault("mobile", "");
                String code = p.getOrDefault("code", "");
                String json = awaitBridge(cb -> bridge.submitSmsLoginAsync(mobile, code, cb));
                writeResponse(out, "200 OK", "application/json; charset=utf-8", json);
                return;
            }
            if ("/api/mfa_send".equals(path)) {
                String json = awaitBridge(cb -> bridge.sendPendingMfaCodeAsync(cb));
                writeResponse(out, "200 OK", "application/json; charset=utf-8", json);
                return;
            }
            if ("/api/mfa_verify".equals(path)) {
                Map<String, String> p = parseForm(body);
                String code = p.getOrDefault("code", "");
                String json = awaitBridge(cb -> bridge.verifyPendingMfaCodeAsync(code, cb));
                writeResponse(out, "200 OK", "application/json; charset=utf-8", json);
                return;
            }

            writeResponse(out, "404 Not Found", "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"not found\"}");
        } catch (Exception ignored) {
        }
    }

    private interface AsyncBridgeCall {
        void invoke(DouyinUnityBridge.JsonCallback cb);
    }

    private static String awaitBridge(AsyncBridgeCall call) {
        CountDownLatch latch = new CountDownLatch(1);
        AtomicReference<String> ref = new AtomicReference<>("{\"ok\":false,\"error\":\"timeout\"}");
        call.invoke(json -> {
            ref.set(json != null ? json : "{}");
            latch.countDown();
        });
        try {
            latch.await(15, TimeUnit.SECONDS);
        } catch (InterruptedException ignored) {
            Thread.currentThread().interrupt();
        }
        return ref.get();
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

    private static void writeResponse(OutputStream out, String status, String contentType, String body) throws IOException {
        byte[] bytes = body.getBytes(StandardCharsets.UTF_8);
        String header = "HTTP/1.1 " + status + "\r\n"
                + "Content-Type: " + contentType + "\r\n"
                + "Content-Length: " + bytes.length + "\r\n"
                + "Cache-Control: no-store\r\n"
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
            + "<button class='tab active' id='tSms' onclick='showTab(0)'>短信验证码</button>"
            + "<button class='tab' id='tQr' onclick='showTab(1)'>伴侣二维码（最稳）</button>"
            + "</div>"
            + "<div id='paneSms'>"
            + "<input id='mobile' type='tel' placeholder='请输入 11 位中国大陆手机号'/>"
            + "<div class='row'><input id='code' type='text' placeholder='6 位短信验证码'/><button class='btn sec' onclick='sendSms()'>发验证码</button></div>"
            + "<button class='btn' onclick='doSmsLogin()'>验证码登录</button>"
            + "</div>"
            + "<div id='paneQr' class='hide'>"
            + "<div class='qrbox'><img id='qrImg' alt='二维码加载中'/></div>"
            + "<button class='btn sec' style='width:100%' onclick='loadQr()'>刷新二维码</button>"
            + "<div id='mfaBox' class='hide' style='margin-top:12px'>"
            + "<p class='sub' id='mfaHint'>触发二次短信验证，请发送并输入验证码：</p>"
            + "<div class='row'><input id='mfaCode' placeholder='6 位二次验证码'/><button class='btn sec' onclick='sendMfa()'>发短信</button></div>"
            + "<button class='btn' onclick='verifyMfa()'>提交二次验证</button>"
            + "</div></div>"
            + "<div class='msg' id='msg'>就绪</div></div>"
            + "<script>"
            + "let qrToken='',pollTimer=null;"
            + "function setMsg(s){document.getElementById('msg').innerText=s;}"
            + "function showTab(i){"
            + "document.getElementById('tSms').className='tab'+(i===0?' active':'');"
            + "document.getElementById('tQr').className='tab'+(i===1?' active':'');"
            + "document.getElementById('paneSms').className=i===0?'':'hide';"
            + "document.getElementById('paneQr').className=i===1?'':'hide';"
            + "if(i===1&&!qrToken)loadQr();"
            + "}"
            + "async function sendSms(){"
            + "const m=document.getElementById('mobile').value.trim();if(!m){setMsg('请输入手机号');return;}"
            + "setMsg('正在发送验证码...');"
            + "const r=await fetch('/api/sms_send',{method:'POST',body:'mobile='+encodeURIComponent(m)}).then(x=>x.json());"
            + "if(r.ok){setMsg('验证码已发送，请查看手机短信');}"
            + "else if(r.riskBlocked){setMsg('抖音对短信接口触发了图形风控，请点击上方「伴侣二维码（最稳）」免摘头显登录');showTab(1);}"
            + "else{setMsg(r.message||r.error||'发送失败');}"
            + "}"
            + "async function doSmsLogin(){"
            + "const m=document.getElementById('mobile').value.trim(),c=document.getElementById('code').value.trim();"
            + "if(!m||!c){setMsg('请填写手机号和验证码');return;}"
            + "setMsg('正在登录...');"
            + "const r=await fetch('/api/sms_login',{method:'POST',body:'mobile='+encodeURIComponent(m)+'&code='+encodeURIComponent(c)}).then(x=>x.json());"
            + "if(r.loggedIn||r.ok){setMsg('登录成功！头显将自动加载你的个人推荐流');}"
            + "else if(r.riskBlocked){setMsg('触发滑块风控，请切到「伴侣二维码（最稳）」登录');showTab(1);}"
            + "else{setMsg(r.message||r.error||'登录失败');}"
            + "}"
            + "async function loadQr(){"
            + "if(pollTimer)clearInterval(pollTimer);setMsg('正在获取二维码...');"
            + "const r=await fetch('/api/qr').then(x=>x.json());"
            + "if(!r.ok||!r.token){setMsg(r.error||'获取二维码失败');return;}"
            + "qrToken=r.token;"
            + "const b64=r.qrcodeBase64||'';"
            + "document.getElementById('qrImg').src=b64.startsWith('data:')?b64:('data:image/png;base64,'+b64);"
            + "setMsg('用手机抖音扫此二维码（或在电脑打开本页扫码），头显自动登录');"
            + "pollTimer=setInterval(pollQr,2000);"
            + "}"
            + "async function pollQr(){"
            + "if(!qrToken)return;"
            + "const r=await fetch('/api/qr_poll?token='+encodeURIComponent(qrToken)).then(x=>x.json());"
            + "if(r.loggedIn||r.status==='confirmed'){clearInterval(pollTimer);setMsg('登录成功！'+(r.nickname?('欢迎 '+r.nickname):'')+' 头显自动同步中');}"
            + "else if(r.status==='scanned'){setMsg('已扫码，请在手机抖音点击确认登录');}"
            + "else if(r.mfaRequired){document.getElementById('mfaBox').className='';document.getElementById('mfaHint').innerText='二次短信验证 ('+(r.mfaMobile||'')+')：';setMsg('请在下方完成二次短信验证');}"
            + "else if(r.status==='expired'){clearInterval(pollTimer);setMsg('二维码已过期，请点击刷新');}"
            + "}"
            + "async function sendMfa(){const r=await fetch('/api/mfa_send',{method:'POST'}).then(x=>x.json());setMsg(r.ok?'二次短信已发送':(r.error||'发送失败'));}"
            + "async function verifyMfa(){const c=document.getElementById('mfaCode').value.trim();const r=await fetch('/api/mfa_verify',{method:'POST',body:'code='+encodeURIComponent(c)}).then(x=>x.json());setMsg(r.loggedIn?'二次验证通过，登录成功！':(r.error||'验证失败'));}"
            + "</script></body></html>";
}
