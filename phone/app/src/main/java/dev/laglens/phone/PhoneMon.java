package dev.laglens.phone;

import android.content.Context;
import android.net.ConnectivityManager;
import android.net.LinkProperties;
import android.net.Network;
import android.net.NetworkCapabilities;
import android.net.NetworkRequest;
import android.net.RouteInfo;
import android.net.TrafficStats;
import android.net.wifi.WifiInfo;
import android.net.wifi.WifiManager;
import android.os.Build;
import android.os.Handler;
import android.os.Looper;

import java.net.Inet4Address;
import java.net.InetAddress;
import java.util.List;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.Future;
import java.util.concurrent.ScheduledExecutorService;
import java.util.concurrent.ScheduledFuture;
import java.util.concurrent.TimeUnit;

/**
 * Checks this phone's own connection once a second while the "This phone" tab is open: ping to the router (the
 * Wi-Fi link) and to two internet servers (1.1.1.1, 8.8.8.8), a DNS lookup every 5 s, the Wi-Fi signal and link
 * speed. Keeps the last hour in memory only; nothing is stored or sent anywhere.
 */
final class PhoneMon {
    private static final byte NONE = PhoneData.NONE, WIFI = PhoneData.WIFI, MOBILE = PhoneData.MOBILE, OTHER = PhoneData.OTHER;
    private static final String[] DNS_NAMES = { "www.google.com", "www.cloudflare.com", "www.microsoft.com", "www.wikipedia.org" };

    final PhoneData data = new PhoneData();

    // the connection right now
    volatile String gwAddr = "", dnsAddr = "";
    volatile int freq, std, linkNow, txLink, rxLink;
    volatile boolean lowLatency;

    private final Context app;
    private final ConnectivityManager cm;
    private final WifiManager wm;
    private final Handler ui = new Handler(Looper.getMainLooper());
    private final InetAddress anchor1, anchor2;
    private ScheduledExecutorService clock;
    private ExecutorService pingers, dnsPool;
    private ScheduledFuture<?> job;
    private WifiManager.WifiLock lock;
    private ConnectivityManager.NetworkCallback callback;
    private volatile Network wifiNet;
    private volatile LinkProperties wifiLp;
    private volatile NetworkCapabilities wifiCaps;
    private volatile Runnable listener;
    private volatile boolean running;
    private long ticks, lastRxBytes = -1, lastTxBytes = -1;

    PhoneMon(Context c) {
        app = c.getApplicationContext();
        cm = (ConnectivityManager) app.getSystemService(Context.CONNECTIVITY_SERVICE);
        wm = (WifiManager) app.getSystemService(Context.WIFI_SERVICE);
        InetAddress x = null, y = null;
        try {
            x = InetAddress.getByAddress(new byte[] { 1, 1, 1, 1 });
            y = InetAddress.getByAddress(new byte[] { 8, 8, 8, 8 });
        } catch (Exception ignored) { }
        anchor1 = x;
        anchor2 = y;
    }

    // ------------------------------------------------------------------ start / stop

    synchronized void start(Runnable onTick) {
        listener = onTick;
        if (running) return;
        running = true;
        data.gap(PhoneData.now());   // a break in the charts while the screen was closed
        try {
            callback = new ConnectivityManager.NetworkCallback() {
                @Override public void onAvailable(Network n) { wifiNet = n; }
                @Override public void onLinkPropertiesChanged(Network n, LinkProperties lp) { wifiNet = n; wifiLp = lp; }
                @Override public void onCapabilitiesChanged(Network n, NetworkCapabilities nc) { wifiNet = n; wifiCaps = nc; }
                @Override public void onLost(Network n) {
                    if (n.equals(wifiNet)) { wifiNet = null; wifiLp = null; wifiCaps = null; }
                }
            };
            cm.registerNetworkCallback(new NetworkRequest.Builder().addTransportType(NetworkCapabilities.TRANSPORT_WIFI).build(), callback);
        } catch (Exception e) {
            callback = null;
        }
        try {
            // Without this, the phone's Wi-Fi power saving adds fake delay to the measurements (games and calls do the same).
            @SuppressWarnings("deprecation")
            int mode = Build.VERSION.SDK_INT >= 29 ? WifiManager.WIFI_MODE_FULL_LOW_LATENCY : WifiManager.WIFI_MODE_FULL_HIGH_PERF;
            lock = wm.createWifiLock(mode, "LagLens:measure");
            lock.setReferenceCounted(false);
            lock.acquire();
            lowLatency = true;
        } catch (Exception e) {
            lock = null;
            lowLatency = false;
        }
        pingers = Executors.newFixedThreadPool(3);
        dnsPool = Executors.newSingleThreadExecutor();
        clock = Executors.newSingleThreadScheduledExecutor();
        job = clock.scheduleAtFixedRate(this::tick, 0, 1000, TimeUnit.MILLISECONDS);
    }

    synchronized void stop() {
        if (!running) return;
        running = false;
        if (job != null) job.cancel(false);
        if (clock != null) clock.shutdownNow();
        if (pingers != null) pingers.shutdownNow();
        if (dnsPool != null) dnsPool.shutdownNow();
        clock = null;
        pingers = null;
        dnsPool = null;
        if (callback != null) {
            try { cm.unregisterNetworkCallback(callback); } catch (Exception ignored) { }
            callback = null;
        }
        wifiNet = null;
        wifiLp = null;
        wifiCaps = null;
        if (lock != null) {
            try { lock.release(); } catch (Exception ignored) { }
            lock = null;
        }
        lowLatency = false;
        lastRxBytes = lastTxBytes = -1;
    }

    // ------------------------------------------------------------------ one measurement per second

    private void tick() {
        if (!running) return;
        try {
            measure();
        } catch (Exception ignored) {
            // never let one bad second stop the clock
        }
        Runnable l = listener;
        ui.post(() -> { if (running && l != null) l.run(); });
    }

    private void measure() {
        ticks++;
        long now = PhoneData.now();
        Network net = wifiNet;
        LinkProperties lp = wifiLp;
        byte kind;
        if (net != null) {
            kind = WIFI;
            if (lp == null) lp = cm.getLinkProperties(net);
        } else {
            net = cm.getActiveNetwork();
            NetworkCapabilities nc = net != null ? cm.getNetworkCapabilities(net) : null;
            if (nc == null) {
                net = null;
                kind = NONE;
            } else {
                kind = nc.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) ? WIFI
                        : nc.hasTransport(NetworkCapabilities.TRANSPORT_CELLULAR) ? MOBILE : OTHER;
                lp = cm.getLinkProperties(net);
            }
        }
        InetAddress router = kind == WIFI ? gateway(lp) : null;
        InetAddress dns = dnsServer(lp);
        gwAddr = router != null ? router.getHostAddress() : "";
        dnsAddr = dns != null ? dns.getHostAddress() : "";

        float g = -1, p1 = Float.NaN, p2 = Float.NaN;
        ExecutorService pool = pingers;
        if (net != null && pool != null && anchor1 != null) {
            final Network via = net;
            try {
                Future<Double> fg = router != null ? pool.submit(() -> Probe.ping(router, via, 900, 80)) : null;
                Future<Double> f1 = pool.submit(() -> Probe.ping(anchor1, via, 900, 443));
                Future<Double> f2 = pool.submit(() -> Probe.ping(anchor2, via, 900, 443));
                long end = System.nanoTime() + 980_000_000L;
                if (fg != null) g = result(fg, end);
                p1 = result(f1, end);
                p2 = result(f2, end);
            } catch (Exception e) {
                return;   // stopping
            }
        }

        ExecutorService dp = dnsPool;
        if (dns != null && net != null && dp != null && ticks % 5 == 1) {
            final Network via = net;
            final String name = DNS_NAMES[(int) (ticks / 5 % DNS_NAMES.length)];
            final long at = now;
            try {
                dp.execute(() -> {
                    float v = (float) Probe.dns(dns, via, name, 2000);
                    if (running) data.addDns(at, v);
                });
            } catch (Exception ignored) { }
        }

        float r = Float.NaN, l = Float.NaN;
        if (kind == WIFI) {
            WifiInfo wi = null;
            try {
                @SuppressWarnings("deprecation") WifiInfo w = wm.getConnectionInfo();
                wi = w;
            } catch (Exception ignored) { }
            int rs = wi != null ? wi.getRssi() : -127;
            NetworkCapabilities caps = wifiCaps;
            if ((rs <= -127 || rs >= 0) && caps != null && Build.VERSION.SDK_INT >= 29) rs = caps.getSignalStrength();
            if (rs > -127 && rs < 0) r = rs;
            if (wi != null) {
                freq = wi.getFrequency();
                linkNow = wi.getLinkSpeed();
                if (Build.VERSION.SDK_INT >= 29) {
                    txLink = wi.getTxLinkSpeedMbps();
                    rxLink = wi.getRxLinkSpeedMbps();
                }
                if (Build.VERSION.SDK_INT >= 30) std = wi.getWifiStandard();
                if (linkNow > 0) l = linkNow;
            }
        }

        long trx = TrafficStats.getTotalRxBytes(), ttx = TrafficStats.getTotalTxBytes();
        float drx = lastRxBytes >= 0 && trx >= lastRxBytes ? trx - lastRxBytes : Float.NaN;
        float dtx = lastTxBytes >= 0 && ttx >= lastTxBytes ? ttx - lastTxBytes : Float.NaN;
        lastRxBytes = trx;
        lastTxBytes = ttx;
        if (!running) return;
        data.record(now, kind, g, p1, p2, r, l, drx, dtx);
    }

    private static float result(Future<Double> f, long endNanos) {
        try {
            long left = Math.max(1, (endNanos - System.nanoTime()) / 1_000_000L);
            Double v = f.get(left, TimeUnit.MILLISECONDS);
            return v == null ? Float.NaN : v.floatValue();
        } catch (Exception e) {
            f.cancel(true);
            return Float.NaN;
        }
    }

    private static InetAddress gateway(LinkProperties lp) {
        if (lp == null) return null;
        for (RouteInfo ri : lp.getRoutes())
            if (ri.isDefaultRoute() && ri.hasGateway() && ri.getGateway() instanceof Inet4Address) return ri.getGateway();
        return null;
    }

    private static InetAddress dnsServer(LinkProperties lp) {
        if (lp == null) return null;
        List<InetAddress> list = lp.getDnsServers();
        for (InetAddress a : list) if (a instanceof Inet4Address) return a;
        return list.isEmpty() ? null : list.get(0);
    }

    // ------------------------------------------------------------------ for the screen

    long lastSeq() { return data.lastSeq(); }
    int since(long afterSeq, float[] inet, float[] router, boolean[] lost, float[] signal, long[] seqOut) {
        return data.since(afterSeq, inet, router, lost, signal, seqOut);
    }
    PhoneData.Stats stats(int window) { return data.stats(window); }
    int eventCount() { return data.eventCount(); }
    List<PhoneData.Event> recentEvents(int max) { return data.recentEvents(max); }
    Object[] takeAlert() { return data.takeAlert(); }
}
