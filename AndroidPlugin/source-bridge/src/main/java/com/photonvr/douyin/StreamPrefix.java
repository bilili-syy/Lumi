package com.photonvr.douyin;

import java.io.DataInputStream;
import java.io.IOException;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.nio.charset.StandardCharsets;
import java.util.List;

/** One immutable, complete initial byte range. Never expose a partial MP4 as a file. */
final class StreamPrefix {
    static final int LIMIT = 1024 * 1024; // R18: ~3-5 s of video so a swipe starts from memory
    static final String RANGE = "bytes=0-" + (LIMIT - 1);
    final List<String> registration;
    final byte[] bytes;
    final long total;
    final String etag;
    final String edge;
    final long createdNs = System.nanoTime();

    private StreamPrefix(List<String> registration, byte[] bytes, long total, HttpURLConnection connection) {
        this.registration = registration;
        this.bytes = bytes;
        this.total = total;
        this.etag = connection.getHeaderField("ETag");
        this.edge = connection.getURL().toString();
    }

    static StreamPrefix read(List<String> registration, HttpURLConnection connection) throws IOException {
        if (connection.getResponseCode() != 206 || !identity(connection)) return null;
        String cr = connection.getHeaderField("Content-Range");
        if (cr == null || !cr.startsWith("bytes 0-")) return null;
        long total = Long.parseLong(cr.substring(cr.lastIndexOf('/') + 1));
        int size = (int)Math.min(total, LIMIT);
        if (total <= 0 || !cr.equals("bytes 0-" + (size - 1) + "/" + total) ||
                connection.getContentLengthLong() != size) return null;
        byte[] data = new byte[size];
        try (DataInputStream in = new DataInputStream(connection.getInputStream())) {
            in.readFully(data);
        }
        return new StreamPrefix(registration, data, total, connection);
    }

    private static boolean identity(HttpURLConnection c) {
        return c.getContentEncoding() == null || "identity".equalsIgnoreCase(c.getContentEncoding());
    }

    boolean matches(List<String> candidates) {
        return candidates == registration && System.nanoTime() - createdNs < 60_000_000_000L;
    }

    // Only join a prefix and tail from the same representation, with a strong validator.
    boolean canJoin() {
        return bytes.length < total && etag != null && etag.length() >= 2 && etag.startsWith("\"") && etag.endsWith("\"");
    }

    boolean acceptsTail(HttpURLConnection c) throws IOException {
        return c != null && c.getResponseCode() == 206 && identity(c) && edge.equals(c.getURL().toString()) &&
                etag.equals(c.getHeaderField("ETag")) && c.getContentLengthLong() == total - bytes.length &&
                ("bytes " + bytes.length + "-" + (total - 1) + "/" + total).equals(c.getHeaderField("Content-Range"));
    }

    boolean serveCompleteRange(OutputStream out, String method, String range) throws IOException {
        boolean head = "HEAD".equals(method);
        if (!head && !"GET".equals(method)) return false;
        long start = 0, end = total - 1;
        if (range != null) {
            if (!range.startsWith("bytes=")) return false;
            int dash = range.indexOf('-', 6);
            if (dash <= 6) return false;
            try {
                start = Long.parseLong(range.substring(6, dash));
                if (dash < range.length() - 1) end = Math.min(end, Long.parseLong(range.substring(dash + 1)));
            } catch (NumberFormatException ignored) { return false; }
            if (start < 0 || start > end) return false;
        }
        if (!head && end >= bytes.length) return false;
        writeHeader(out, range != null, start, end);
        if (!head) out.write(bytes, (int)start, (int)(end - start + 1));
        out.flush();
        return true;
    }

    void writeHeader(OutputStream out, boolean partial, long start, long end) throws IOException {
        String status = partial ? "206 Partial Content\r\nContent-Range: bytes " + start + "-" + end + "/" + total : "200 OK";
        String hdr = "HTTP/1.1 " + status + "\r\nContent-Type: video/mp4\r\nContent-Length: " + (end - start + 1)
                + "\r\nAccept-Ranges: bytes\r\nConnection: close\r\n\r\n";
        out.write(hdr.getBytes(StandardCharsets.US_ASCII));
    }
}
