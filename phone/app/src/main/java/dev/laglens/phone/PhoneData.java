package dev.laglens.phone;

import java.util.ArrayList;
import java.util.Arrays;
import java.util.List;

/**
 * What "This phone" has measured: one entry per second for the last hour, DNS lookups, notable events, and the
 * numbers for the screen (worked out the same way as on the PC). Plain Java, so it can be tested off the phone.
 */
final class PhoneData {
    static final int CAP = 3600, DCAP = 720;
    static final byte NONE = 0, WIFI = 1, MOBILE = 2, OTHER = 3, GAP = 9;   // GAP: the screen was closed

    // one entry per second (ring). Ping values: ms; NaN = no answer (lost); -1 = not measured.
    private final long[] seqs = new long[CAP], times = new long[CAP];
    private final float[] gw = new float[CAP], a1 = new float[CAP], a2 = new float[CAP], rssi = new float[CAP],
            link = new float[CAP], rx = new float[CAP], tx = new float[CAP];
    private final byte[] kinds = new byte[CAP];
    private int head, size;
    private long seq;
    // DNS lookups, every 5 s
    private final long[] dTimes = new long[DCAP];
    private final float[] dMs = new float[DCAP];
    private int dHead, dSize;

    static final class Event {
        final long t;
        final String text;
        final int level;   // 0 good news, 1 warning, 2 bad

        Event(long t, String text, int level) { this.t = t; this.text = text; this.level = level; }
    }

    private final ArrayList<Event> events = new ArrayList<>();
    private int eventCount;

    // whole session (also past the one-hour memory)
    private long measured;
    private int a1Probes, a1Lost, a2Probes, a2Lost, drops;
    private float worst = Float.NaN, weakest = Float.NaN;

    private String alert;
    private boolean alertBad;

    private int inetLostRun, gwOkInRun, gwLostRun, weakRun;
    private boolean gwRunInetOk;
    private long offSince, lastSpikeEvent, lastWeakEvent;
    private byte prevKind = -1;

    /** Marks that the screen was closed for a while (a break in the charts). */
    synchronized void gap(long now) {
        if (size > 0) store(now, GAP, -1, -1, -1, Float.NaN, Float.NaN, Float.NaN, Float.NaN);
        inetLostRun = gwOkInRun = gwLostRun = weakRun = 0;
    }

    synchronized void addDns(long t, float ms) {
        dTimes[dHead] = t;
        dMs[dHead] = ms;
        dHead = (dHead + 1) % DCAP;
        if (dSize < DCAP) dSize++;
    }

    private void store(long now, byte kind, float g, float p1, float p2, float r, float l, float drx, float dtx) {
        int i = head;
        seqs[i] = ++seq;
        times[i] = now;
        kinds[i] = kind;
        gw[i] = g;
        a1[i] = p1;
        a2[i] = p2;
        rssi[i] = r;
        link[i] = l;
        rx[i] = drx;
        tx[i] = dtx;
        head = (head + 1) % CAP;
        if (size < CAP) size++;
    }

    /** One second of measurements; also notices drops, disconnects, spikes and a weak signal. */
    synchronized void record(long now, byte kind, float g, float p1, float p2, float r, float l, float drx, float dtx) {
        store(now, kind, g, p1, p2, r, l, drx, dtx);
        measured++;
        if (Float.isNaN(p1)) { a1Probes++; a1Lost++; } else if (p1 >= 0) a1Probes++;
        if (Float.isNaN(p2)) { a2Probes++; a2Lost++; } else if (p2 >= 0) a2Probes++;
        float inet = best(p1, p2);
        if (inet >= 0 && (Float.isNaN(worst) || inet > worst)) worst = inet;
        if (!Float.isNaN(r) && (Float.isNaN(weakest) || r < weakest)) weakest = r;

        // Wi-Fi connects and disconnects
        if (prevKind == WIFI && kind != WIFI) {
            offSince = now;
            event(now, "Wi-Fi disconnected" + (kind == MOBILE ? " (the phone moved to mobile data)" : ""), 2);
            raise("Wi-Fi disconnected", true);
        } else if (prevKind >= 0 && prevKind != WIFI && kind == WIFI && offSince > 0) {
            event(now, "Wi-Fi connected again after " + dur(now - offSince), 0);
            offSince = 0;
        }
        prevKind = kind;

        // internet drops: 3+ seconds with no answer from either internet server
        boolean inetLost = Float.isNaN(inet);
        if (inetLost) {
            inetLostRun++;
            if (g >= 0) gwOkInRun++;
            if (inetLostRun == 3) {
                drops++;
                raise(kind == NONE ? "No connection" : "Internet dropped", true);
            }
        } else {
            if (inetLostRun >= 3) {
                String where = "";
                if (kind == WIFI && g != -1)
                    where = gwOkInRun * 2 >= inetLostRun ? ": the router kept answering, so the problem was beyond your Wi-Fi"
                            : ": the router didn't answer either, so the Wi-Fi link was down";
                event(now - inetLostRun, "Internet dropped for " + inetLostRun + " s" + where, 2);
                raise("Internet is back", false);
            }
            inetLostRun = 0;
            gwOkInRun = 0;
        }

        // the router stopped answering while the internet was fine
        if (kind == WIFI && Float.isNaN(g)) {
            if (gwLostRun == 0) gwRunInetOk = true;
            gwLostRun++;
            if (inetLost) gwRunInetOk = false;
        } else {
            if (gwLostRun >= 3 && gwRunInetOk)
                event(now - gwLostRun, "The router didn't answer pings for " + gwLostRun + " s (the internet kept working: harmless)", 1);
            gwLostRun = 0;
        }

        // big ping spikes
        if (inet >= 0 && now - lastSpikeEvent >= 30) {
            float p50 = median(60);
            if (!Float.isNaN(p50) && inet > Math.max(3 * p50, p50 + 100)) {
                lastSpikeEvent = now;
                event(now, "Ping spiked to " + Math.round(inet) + " ms (usually " + Math.round(p50) + " ms)", 1);
            }
        }

        // weak signal
        if (!Float.isNaN(r) && r < -75) {
            weakRun++;
            if (weakRun == 5 && now - lastWeakEvent >= 60) {
                lastWeakEvent = now;
                event(now, "Wi-Fi signal got weak (" + Math.round(r) + " dBm)", 1);
            }
        } else weakRun = 0;
    }

    private void event(long t, String text, int level) {
        events.add(new Event(t, text, level));
        if (events.size() > 50) events.remove(0);
        eventCount++;
    }

    private void raise(String text, boolean bad) {
        alert = text;
        alertBad = bad;
    }

    /** The newest alert for the screen (text, bad news?), once. */
    synchronized Object[] takeAlert() {
        if (alert == null) return null;
        Object[] a = { alert, alertBad };
        alert = null;
        return a;
    }

    synchronized int eventCount() { return eventCount; }

    synchronized List<Event> recentEvents(int max) {
        ArrayList<Event> out = new ArrayList<>();
        for (int k = events.size() - 1; k >= 0 && out.size() < max; k--) out.add(events.get(k));
        return out;
    }

    private float median(int seconds) {
        int n = Math.min(seconds, size);
        float[] v = new float[n];
        int m = 0;
        for (int k = size - n; k < size; k++) {
            int i = idx(k);
            float x = best(a1[i], a2[i]);
            if (x >= 0) v[m++] = x;
        }
        if (m < 10) return Float.NaN;
        Arrays.sort(v, 0, m);
        return v[m / 2];
    }

    private int idx(int k) { return (head - size + k + 2 * CAP) % CAP; }

    static float best(float x, float y) {
        boolean ox = x >= 0, oy = y >= 0;
        if (ox && oy) return Math.min(x, y);
        if (ox) return x;
        if (oy) return y;
        if (Float.isNaN(x) || Float.isNaN(y)) return Float.NaN;
        return -1;
    }

    // ------------------------------------------------------------------ reading for the screen

    synchronized long lastSeq() { return seq; }

    /** Samples after the given sequence number (at most the arrays' length), for the charts; seqOut[0] = the newest one. */
    synchronized int since(long afterSeq, float[] inet, float[] router, boolean[] lost, float[] signal, long[] seqOut) {
        int n = 0;
        int max = inet.length;
        int from = size;
        while (from > 0 && seqs[idx(from - 1)] > afterSeq && size - from < max) from--;
        for (int k = from; k < size; k++) {
            int i = idx(k);
            inet[n] = best(a1[i], a2[i]);
            router[n] = gw[i];
            lost[n] = (Float.isNaN(a1[i]) && Float.isNaN(a2[i])) || Float.isNaN(gw[i]);
            signal[n] = rssi[i];
            seqOut[0] = seqs[i];
            n++;
        }
        return n;
    }

    static final class Rtt {
        int probes, lost;
        float avg = Float.NaN, p50 = Float.NaN, p95 = Float.NaN, max = Float.NaN, jitter = Float.NaN;

        float lossPct() { return probes > 0 ? 100f * lost / probes : Float.NaN; }
        boolean has() { return !Float.isNaN(avg); }

        static Rtt of(float[] v, int n) {
            Rtt r = new Rtt();
            float[] ok = new float[n];
            int m = 0;
            double jsum = 0;
            int jn = 0;
            float prev = -1;
            for (int k = 0; k < n; k++) {
                float x = v[k];
                if (Float.isNaN(x)) { r.probes++; r.lost++; prev = -1; continue; }
                if (x < 0) continue;
                r.probes++;
                ok[m++] = x;
                if (prev >= 0) { jsum += Math.abs(x - prev); jn++; }
                prev = x;
            }
            if (m == 0) return r;
            double sum = 0;
            for (int k = 0; k < m; k++) sum += ok[k];
            r.avg = (float) (sum / m);
            Arrays.sort(ok, 0, m);
            r.max = ok[m - 1];
            r.p50 = ok[(int) Math.floor((m - 1) * 0.5)];
            r.p95 = ok[(int) Math.floor((m - 1) * 0.95)];
            r.jitter = jn > 0 ? (float) (jsum / jn) : 0;
            return r;
        }
    }

    static final class Stats {
        int seconds;
        byte kind = NONE;
        Rtt inet = new Rtt(), router = new Rtt(), first = new Rtt(), second = new Rtt();
        float loss = Float.NaN;
        float signalNow = Float.NaN, signalAvg = Float.NaN, signalMin = Float.NaN;
        float rxNow = Float.NaN, txNow = Float.NaN;
        float dnsAvg = Float.NaN;
        int dnsN, dnsFail;
        int bad, wifiBad, lineBad, routerOnly;   // laggy seconds and where they started
        boolean offlineNow, routerAnswersNow, routerMeasured;
        // session
        long sessionSeconds;
        int drops;
        float sessionLoss = Float.NaN, worst = Float.NaN, weakest = Float.NaN;
    }

    /** Numbers for the last few minutes (and the whole session), worked out the same way as on the PC. */
    synchronized Stats stats(int window) {
        Stats s = new Stats();
        s.sessionSeconds = measured;
        s.drops = drops;
        s.worst = worst;
        s.weakest = weakest;
        float l1 = a1Probes >= 10 ? 100f * a1Lost / a1Probes : Float.NaN, l2 = a2Probes >= 10 ? 100f * a2Lost / a2Probes : Float.NaN;
        s.sessionLoss = Float.isNaN(l1) ? l2 : Float.isNaN(l2) ? l1 : Math.min(l1, l2);
        if (size == 0) return s;

        int n = Math.min(window, size);
        s.seconds = n;
        float[] in = new float[n], rt = new float[n], f1 = new float[n], f2 = new float[n];
        double sigSum = 0;
        int sigN = 0;
        for (int k = 0; k < n; k++) {
            int i = idx(size - n + k);
            f1[k] = a1[i];
            f2[k] = a2[i];
            in[k] = best(a1[i], a2[i]);
            rt[k] = gw[i];
            float r = rssi[i];
            if (!Float.isNaN(r)) {
                sigSum += r;
                sigN++;
                if (Float.isNaN(s.signalMin) || r < s.signalMin) s.signalMin = r;
                s.signalNow = r;
            }
        }
        for (int k = size - 1; k >= 0; k--) {
            byte kd = kinds[idx(k)];
            if (kd != GAP) { s.kind = kd; break; }
        }
        s.inet = Rtt.of(in, n);
        s.router = Rtt.of(rt, n);
        s.first = Rtt.of(f1, n);
        s.second = Rtt.of(f2, n);
        boolean h1 = s.first.probes >= 10, h2 = s.second.probes >= 10;
        s.loss = h1 && h2 ? Math.min(s.first.lossPct(), s.second.lossPct()) : h1 ? s.first.lossPct() : h2 ? s.second.lossPct() : Float.NaN;
        if (sigN > 0) s.signalAvg = (float) (sigSum / sigN);
        s.routerMeasured = s.router.probes > 0;

        // the last three seconds without any internet answer = offline now
        int lostNow = 0;
        for (int k = Math.max(0, n - 3); k < n; k++) if (Float.isNaN(in[k])) lostNow++;
        s.offlineNow = n >= 3 && lostNow == 3;
        s.routerAnswersNow = rt[n - 1] >= 0;

        // traffic: average of the last 3 seconds
        double sr = 0, st = 0;
        int tn = 0;
        for (int k = Math.max(0, size - 3); k < size; k++) {
            int i = idx(k);
            if (!Float.isNaN(rx[i]) && !Float.isNaN(tx[i])) { sr += rx[i]; st += tx[i]; tn++; }
        }
        if (tn > 0) { s.rxNow = (float) (sr / tn); s.txNow = (float) (st / tn); }

        // DNS lookups in the same window
        long from = times[idx(size - n)];
        double ds = 0;
        int dok = 0;
        for (int k = 0; k < dSize; k++) {
            int i = (dHead - dSize + k + 2 * DCAP) % DCAP;
            if (dTimes[i] < from) continue;
            s.dnsN++;
            if (Float.isNaN(dMs[i])) s.dnsFail++;
            else { ds += dMs[i]; dok++; }
        }
        if (dok > 0) s.dnsAvg = (float) (ds / dok);

        // Each laggy second (internet ping lost or much slower than usual): did the Wi-Fi link to the router suffer too?
        if (s.routerMeasured && s.inet.has()) {
            float iThr = s.inet.p50 + Math.max(10, s.inet.p50 * 0.5f);
            float gThr = s.router.has() ? s.router.p50 + Math.max(10, s.router.p50) : Float.MAX_VALUE;
            for (int k = 0; k < n; k++) {
                float x = in[k], gv = rt[k];
                if (x < 0 && !Float.isNaN(x)) continue;
                boolean gMeasured = gv >= 0 || Float.isNaN(gv);
                if (!gMeasured) continue;
                boolean iBad = Float.isNaN(x) || x > iThr;
                boolean gBad = Float.isNaN(gv) || gv > gThr;
                if (iBad) {
                    s.bad++;
                    if (gBad) s.wifiBad++; else s.lineBad++;
                } else if (gBad) s.routerOnly++;
            }
        }
        return s;
    }

    synchronized long measuredSeconds() { return measured; }

    static long now() { return System.currentTimeMillis() / 1000; }

    static String dur(long s) {
        if (s < 60) return Math.max(0, s) + " s";
        if (s < 3600) return (s / 60) + " min";
        return (s / 3600) + " h " + (s % 3600 / 60) + " min";
    }
}
