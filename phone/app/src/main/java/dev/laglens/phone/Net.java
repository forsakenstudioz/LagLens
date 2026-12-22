package dev.laglens.phone;

import android.content.Context;
import android.content.SharedPreferences;
import android.net.wifi.WifiManager;
import android.os.SystemClock;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.net.HttpURLConnection;
import java.net.InetAddress;
import java.net.InterfaceAddress;
import java.net.NetworkInterface;
import java.net.SocketTimeoutException;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;

/** Saved pairing with one PC, and the app's own settings. */
final class Prefs {
    private final SharedPreferences p;

    Prefs(Context c) { p = c.getSharedPreferences("laglens", Context.MODE_PRIVATE); }

    String host() { return p.getString("host", null); }
    int port() { return p.getInt("port", 47620); }
    String token() { return p.getString("token", null); }
    String pc() { return p.getString("pc", ""); }
    boolean paired() { return host() != null && token() != null; }

    void save(String host, int port, String token, String pc) {
        p.edit().putString("host", host).putInt("port", port).putString("token", token).putString("pc", pc).apply();
    }

    void host(String host) { p.edit().putString("host", host).apply(); }
    void forget() { p.edit().remove("host").remove("token").remove("pc").apply(); }

    boolean keepOn() { return p.getBoolean("keepOn", true); }
    void keepOn(boolean v) { p.edit().putBoolean("keepOn", v).apply(); }
    boolean alerts() { return p.getBoolean("alerts", true); }
    void alerts(boolean v) { p.edit().putBoolean("alerts", v).apply(); }
    /** "pc" (the LagLens PC) or "phone" (this phone's own Wi-Fi). */
    String tab() { return "phone".equals(p.getString("tab", "pc")) ? "phone" : "pc"; }
    void tab(String v) { p.edit().putString("tab", v).apply(); }
}

/** Tiny HTTP client for the LagLens PC (JSON over the home network). */
final class Api {
    static final class Result {
        int code;
        String body = "";
        long ms;
    }

    static Result get(String host, int port, String path, String token, int timeoutMs) throws IOException {
        long t0 = SystemClock.elapsedRealtime();
        HttpURLConnection c = (HttpURLConnection) new URL("http", host, port, path).openConnection();
        c.setConnectTimeout(timeoutMs);
        c.setReadTimeout(timeoutMs);
        c.setUseCaches(false);
        if (token != null) c.setRequestProperty("Authorization", "Bearer " + token);
        try {
            Result r = new Result();
            r.code = c.getResponseCode();
            r.body = read(r.code >= 400 ? c.getErrorStream() : c.getInputStream());
            r.ms = SystemClock.elapsedRealtime() - t0;
            return r;
        } finally {
            c.disconnect();
        }
    }

    static Result post(String host, int port, String path, String json, int timeoutMs) throws IOException {
        long t0 = SystemClock.elapsedRealtime();
        HttpURLConnection c = (HttpURLConnection) new URL("http", host, port, path).openConnection();
        c.setConnectTimeout(timeoutMs);
        c.setReadTimeout(timeoutMs);
        c.setRequestMethod("POST");
        c.setDoOutput(true);
        byte[] body = json.getBytes(StandardCharsets.UTF_8);
        c.setRequestProperty("Content-Type", "application/json");
        c.setFixedLengthStreamingMode(body.length);
        try {
            try (OutputStream o = c.getOutputStream()) { o.write(body); }
            Result r = new Result();
            r.code = c.getResponseCode();
            r.body = read(r.code >= 400 ? c.getErrorStream() : c.getInputStream());
            r.ms = SystemClock.elapsedRealtime() - t0;
            return r;
        } finally {
            c.disconnect();
        }
    }

    private static String read(InputStream in) throws IOException {
        if (in == null) return "";
        try (InputStream s = in; ByteArrayOutputStream b = new ByteArrayOutputStream()) {
            byte[] buf = new byte[8192];
            int n;
            while ((n = s.read(buf)) > 0) b.write(buf, 0, n);
            return b.toString(StandardCharsets.UTF_8.name());
        }
    }
}

/** Finds LagLens PCs on the same network: broadcasts "LAGLENS?" to UDP 47621 and collects the answers. */
final class Discovery {
    static final class Pc {
        String name, host, version;
        int port;
    }

    static List<Pc> find(Context ctx, int timeoutMs) {
        List<Pc> out = new ArrayList<>();
        WifiManager.MulticastLock lock = null;
        try {
            WifiManager wm = (WifiManager) ctx.getApplicationContext().getSystemService(Context.WIFI_SERVICE);
            lock = wm.createMulticastLock("laglens-discovery");
            lock.setReferenceCounted(false);
            lock.acquire();
        } catch (Exception ignored) { }
        try (DatagramSocket s = new DatagramSocket()) {
            s.setBroadcast(true);
            s.setSoTimeout(300);
            byte[] q = "LAGLENS?".getBytes(StandardCharsets.US_ASCII);
            List<InetAddress> targets = broadcastAddresses();
            long end = SystemClock.elapsedRealtime() + timeoutMs, nextSend = 0;
            byte[] buf = new byte[512];
            while (SystemClock.elapsedRealtime() < end) {
                if (SystemClock.elapsedRealtime() >= nextSend) {
                    for (InetAddress a : targets) {
                        try { s.send(new DatagramPacket(q, q.length, a, 47621)); } catch (IOException ignored) { }
                    }
                    nextSend = SystemClock.elapsedRealtime() + 800;
                }
                try {
                    DatagramPacket p = new DatagramPacket(buf, buf.length);
                    s.receive(p);
                    String r = new String(p.getData(), 0, p.getLength(), StandardCharsets.UTF_8);
                    if (!r.startsWith("LAGLENS|")) continue;
                    String[] parts = r.split("\\|");
                    Pc pc = new Pc();
                    pc.host = p.getAddress().getHostAddress();
                    pc.port = parts.length > 1 ? Integer.parseInt(parts[1].trim()) : 47620;
                    pc.name = parts.length > 2 ? parts[2] : pc.host;
                    pc.version = parts.length > 3 ? parts[3] : "";
                    boolean dup = false;
                    for (Pc o : out) if (o.host.equals(pc.host)) dup = true;
                    if (!dup) out.add(pc);
                } catch (SocketTimeoutException ignored) {
                } catch (NumberFormatException ignored) { }
            }
        } catch (IOException ignored) {
        } finally {
            if (lock != null) try { lock.release(); } catch (Exception ignored) { }
        }
        return out;
    }

    private static List<InetAddress> broadcastAddresses() {
        List<InetAddress> list = new ArrayList<>();
        try {
            for (NetworkInterface ni : Collections.list(NetworkInterface.getNetworkInterfaces())) {
                if (!ni.isUp() || ni.isLoopback()) continue;
                for (InterfaceAddress ia : ni.getInterfaceAddresses()) {
                    InetAddress b = ia.getBroadcast();
                    if (b != null && !list.contains(b)) list.add(b);
                }
            }
        } catch (Exception ignored) { }
        try { list.add(InetAddress.getByName("255.255.255.255")); } catch (Exception ignored) { }
        return list;
    }
}
