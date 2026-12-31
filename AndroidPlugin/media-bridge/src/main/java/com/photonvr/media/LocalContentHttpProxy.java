package com.photonvr.media;

import android.content.ContentResolver;
import android.content.Context;
import android.net.Uri;
import android.os.ParcelFileDescriptor;

import java.io.BufferedInputStream;
import java.io.FileInputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.ServerSocket;
import java.net.Socket;
import java.net.URLConnection;
import java.nio.channels.FileChannel;
import java.nio.channels.ServerSocketChannel;
import java.nio.channels.SocketChannel;
import java.nio.charset.StandardCharsets;
import java.security.SecureRandom;
import java.util.LinkedHashMap;
import java.util.Map;
import java.util.Set;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.RejectedExecutionException;
import java.util.concurrent.SynchronousQueue;
import java.util.concurrent.ThreadPoolExecutor;
import java.util.concurrent.TimeUnit;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

/** Loopback-only, seekable access to registered SAF documents. No file copies or URI in URLs. */
public final class LocalContentHttpProxy {
    private static final SecureRandom RANDOM = new SecureRandom();
    private static final String PREFIX = "/media/" + randomKey() + "/";
    private static final Pattern RANGE = Pattern.compile("bytes=([0-9]*)-([0-9]*)", Pattern.CASE_INSENSITIVE);
    private static LocalContentHttpProxy instance;
    private final ContentResolver resolver;
    private final ServerSocket server;
    private final String host;
    private final Set<Socket> clients = ConcurrentHashMap.newKeySet();
    private final ThreadPoolExecutor workers = new ThreadPoolExecutor(0, 12, 20, TimeUnit.SECONDS,
            new SynchronousQueue<>(), task -> daemon(task, "PhotonVR-LocalStream"));
    private final Map<String, Uri> documents = new LinkedHashMap<String, Uri>(64, .75f, true) {
        @Override protected boolean removeEldestEntry(Map.Entry<String, Uri> entry) { return size() > 64; }
    };

    private static String randomKey() {
        byte[] bytes = new byte[16];
        RANDOM.nextBytes(bytes);
        StringBuilder key = new StringBuilder(32);
        for (byte b : bytes) key.append(Integer.toHexString(256 + (b & 255)), 1, 3);
        return key.toString();
    }

    private static Thread daemon(Runnable task, String name) {
        Thread thread = new Thread(task, name);
        thread.setDaemon(true);
        return thread;
    }

    private LocalContentHttpProxy(Context appContext) throws IOException {
        resolver = appContext.getContentResolver();
        server = ServerSocketChannel.open().socket();
        try { server.bind(new InetSocketAddress(InetAddress.getByName("127.0.0.1"), 0), 8); }
        catch (IOException | RuntimeException failure) { server.close(); throw failure; }
        host = "127.0.0.1:" + server.getLocalPort();
        daemon(this::acceptLoop, "PhotonVR-LocalProxy").start();
    }

    public static String getPlaybackUrl(Context context, String contentUri) {
        try { return registerAndGetUrl(context, contentUri); }
        catch (IOException | RuntimeException ignored) { return ""; }
    }

    private static synchronized String registerAndGetUrl(Context ctx, String contentUri) throws IOException {
        if (ctx == null || contentUri == null || !contentUri.startsWith("content://")) return "";
        Uri uri = Uri.parse(contentUri);
        if (uri.getAuthority() == null || uri.getAuthority().isEmpty()) return "";
        if (instance == null) instance = new LocalContentHttpProxy(ctx.getApplicationContext());
        String id = randomKey();
        synchronized (instance.documents) { instance.documents.put(id, uri); }
        return "http://" + instance.host + PREFIX + id;
    }

    public static synchronized void shutdown() {
        if (instance == null) return;
        try { instance.server.close(); } catch (IOException ignored) {}
        instance.workers.shutdownNow();
        for (Socket client : instance.clients) close(client);
        instance = null;
    }

    private static void close(Socket socket) {
        try { socket.close(); } catch (IOException ignored) {}
    }

    private void acceptLoop() {
        while (!server.isClosed()) {
            Socket socket;
            try { socket = server.accept(); }
            catch (IOException stopped) { return; }
            clients.add(socket);
            try { workers.execute(() -> serve(socket)); }
            catch (RejectedExecutionException busy) {
                // No worker is available: do not block the accept loop reading request headers.
                try { respond(socket.getOutputStream(), "503 Service Unavailable", 0, "Retry-After: 1\r\n"); }
                catch (IOException ignored) { }
                finally { clients.remove(socket); close(socket); }
            }
        }
    }

    private void serve(Socket socket) {
        try (Socket client = socket) {
            client.setSoTimeout(5000);
            InputStream in = new BufferedInputStream(client.getInputStream());
            OutputStream out = client.getOutputStream();
            String[] request = line(in).split(" ", -1);
            if (request.length != 3 || !("HTTP/1.1".equals(request[2]) || "HTTP/1.0".equals(request[2]))) {
                respond(out, "400 Bad Request", 0, ""); return;
            }
            boolean head = "HEAD".equals(request[0]);
            if (!head && !"GET".equals(request[0])) {
                respond(out, "405 Method Not Allowed", 0, "Allow: GET, HEAD\r\n"); return;
            }
            String authority = null, range = null;
            int remaining = 16384;
            while (true) {
                String header = line(in);
                if (header.isEmpty()) break;
                int colon = header.indexOf(':');
                remaining -= header.length() + 2;
                if (remaining < 0 || colon <= 0 || !header.substring(0, colon).matches("[a-zA-Z0-9_-]+")) {
                    respond(out, "400 Bad Request", 0, ""); return;
                }
                String key = header.substring(0, colon), value = header.substring(colon + 1).trim();
                if ("Host".equalsIgnoreCase(key)) {
                    if (authority != null) { respond(out, "400 Bad Request", 0, ""); return; }
                    authority = value;
                } else if (!head && "Range".equalsIgnoreCase(key)) {
                    // RFC 9110 section 14.2 limits Range processing to GET.
                    range = range == null ? value : "invalid";
                }
            }
            if (!host.equals(authority) && !("localhost:" + server.getLocalPort()).equalsIgnoreCase(authority)) {
                respond(out, "403 Forbidden", 0, ""); return;
            }
            String path = request[1];
            Uri uri = null;
            if (path.startsWith(PREFIX) && path.length() == PREFIX.length() + 32) {
                synchronized (documents) { uri = documents.get(path.substring(PREFIX.length())); }
            }
            if (uri == null) { respond(out, "404 Not Found", 0, ""); return; }
            stream(client.getChannel(), out, uri, range, head);
        } catch (IOException ignored) {
            // Seeking cancels the old connection. Do not log capability URLs or document paths.
        } finally { clients.remove(socket); }
    }

    private static String line(InputStream in) throws IOException {
        StringBuilder result = new StringBuilder();
        while (result.length() < 4096) {
            int c = in.read();
            if (c == '\r' && in.read() == '\n') return result.toString();
            if ((c < 32 && c != '\t') || c > 126) throw new IOException();
            result.append((char)c);
        }
        throw new IOException();
    }

    private static void respond(OutputStream out, String status, long length, String extra) throws IOException {
        String headers = "HTTP/1.1 " + status + "\r\nConnection: close\r\nCache-Control: no-store\r\n"
                + "Accept-Ranges: bytes\r\nContent-Length: " + length + "\r\n" + extra + "\r\n";
        out.write(headers.getBytes(StandardCharsets.US_ASCII));
    }

    private String mimeType(Uri uri) {
        String type = null;
        try { type = resolver.getType(uri); } catch (RuntimeException ignored) {}
        if (type != null && type.matches("video/[a-zA-Z0-9.+_-]+")) return type;
        String name = uri.getLastPathSegment();
        type = name == null ? null : URLConnection.guessContentTypeFromName(name);
        return type != null && type.startsWith("video/") ? type : "video/mp4";
    }

    private void stream(SocketChannel socket, OutputStream out, Uri uri, String range, boolean head) throws IOException {
        boolean committed = false;
        try (ParcelFileDescriptor pfd = resolver.openFileDescriptor(uri, "r")) {
            if (pfd == null) throw new IOException();
            try (FileInputStream file = new FileInputStream(pfd.getFileDescriptor())) {
                FileChannel channel = file.getChannel();
                long size = pfd.getStatSize();
                if (size < 0) size = channel.size();
                long start = 0, end = size - 1;
                String extra = "Content-Type: " + mimeType(uri) + "\r\n";
                if (range != null) {
                    Matcher m = RANGE.matcher(range);
                    try {
                        if (!m.matches() || size == 0) throw new IllegalArgumentException();
                        if (m.group(1).isEmpty()) {
                            long suffix = Long.parseLong(m.group(2));
                            if (suffix == 0) throw new IllegalArgumentException();
                            start = Math.max(0, size - suffix);
                        } else {
                            start = Long.parseLong(m.group(1));
                            if (!m.group(2).isEmpty()) end = Math.min(end, Long.parseLong(m.group(2)));
                            if (start > end) throw new IllegalArgumentException();
                        }
                    } catch (IllegalArgumentException invalid) {
                        committed = true;
                        respond(out, "416 Range Not Satisfiable", 0, "Content-Range: bytes */" + size + "\r\n");
                        return;
                    }
                    extra += "Content-Range: bytes " + start + "-" + end + "/" + size + "\r\n";
                }
                long remaining = end - start + 1;
                if (!head) channel.position(start);
                committed = true;
                respond(out, range == null ? "200 OK" : "206 Partial Content", remaining, extra);
                if (head) return;
                // Allow sendfile on compatible providers. Some SAF descriptors only support read/seek.
                final int bufferSize = 64 * 1024;
                while (socket != null && remaining >= bufferSize) {
                    if (server.isClosed() || Thread.currentThread().isInterrupted()) return;
                    long sent;
                    try { sent = channel.transferTo(start, Math.min(remaining, 4L * 1024 * 1024), socket); }
                    catch (IOException | UnsupportedOperationException unsupported) { break; }
                    if (sent <= 0) break;
                    start += sent;
                    remaining -= sent;
                }
                if (remaining == 0 || server.isClosed() || Thread.currentThread().isInterrupted()) return;
                channel.position(start);
                byte[] buffer = new byte[bufferSize];
                while (remaining > 0 && !server.isClosed() && !Thread.currentThread().isInterrupted()) {
                    int n = file.read(buffer, 0, (int)Math.min(remaining, buffer.length));
                    if (n <= 0) break;
                    out.write(buffer, 0, n);
                    remaining -= n;
                }
            }
        } catch (IOException | RuntimeException unavailable) {
            if (!committed) respond(out, "404 Not Found", 0, "");
        }
    }
}
