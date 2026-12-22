package dev.laglens.phone;

import android.net.Network;
import android.system.ErrnoException;
import android.system.Os;
import android.system.OsConstants;
import android.system.StructPollfd;

import java.io.BufferedReader;
import java.io.ByteArrayOutputStream;
import java.io.FileDescriptor;
import java.io.IOException;
import java.io.InputStreamReader;
import java.net.ConnectException;
import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.net.Inet6Address;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.Socket;
import java.nio.charset.StandardCharsets;
import java.util.concurrent.ThreadLocalRandom;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicInteger;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

/** Measurements the phone makes by itself: ping (ICMP echo, no root needed) and a timed DNS lookup. */
final class Probe {
    private Probe() { }

    /** How pings are sent: 0 not tried yet, 1 ICMP ping socket, 2 the system ping tool, 3 TCP connect time (last resort). */
    static volatile int method;
    private static final AtomicInteger SEQ = new AtomicInteger(ThreadLocalRandom.current().nextInt(0x10000));
    private static final Pattern TIME = Pattern.compile("time[=<]([0-9.]+)");

    /**
     * Round trip in milliseconds, or NaN when no answer came in time. Uses a Linux "ping socket" (what Android's own
     * ping tool uses, allowed for normal apps); falls back to the ping tool, then to timing a TCP connection.
     */
    static double ping(InetAddress to, Network via, int timeoutMs, int tcpPort) {
        if (method <= 1) {
            boolean v6 = to instanceof Inet6Address;
            FileDescriptor fd = null;
            try {
                fd = Os.socket(v6 ? OsConstants.AF_INET6 : OsConstants.AF_INET, OsConstants.SOCK_DGRAM,
                        v6 ? OsConstants.IPPROTO_ICMPV6 : OsConstants.IPPROTO_ICMP);
            } catch (ErrnoException e) {
                if (method == 1) return Double.NaN;   // worked before: a passing problem, count it as lost
                method = 2;
            }
            if (fd != null) {
                try {
                    double ms = socketPing(fd, to, v6, via, timeoutMs);
                    method = 1;
                    return ms;
                } catch (ErrnoException e) {
                    boolean denied = e.errno == OsConstants.EACCES || e.errno == OsConstants.EPERM;
                    if (method == 1 || !denied) return Double.NaN;   // e.g. network unreachable: a lost ping
                    method = 2;
                } catch (IOException e) {
                    return Double.NaN;
                } finally {
                    try { Os.close(fd); } catch (ErrnoException ignored) { }
                }
            }
        }
        if (method == 2) {
            Double ms = toolPing(to, timeoutMs);
            if (ms != null) return ms;
            method = 3;
        }
        return tcpPing(to, via, tcpPort, timeoutMs);
    }

    private static double socketPing(FileDescriptor fd, InetAddress to, boolean v6, Network via, int timeoutMs)
            throws ErrnoException, IOException {
        bind(via, fd);
        byte[] pkt = new byte[40];
        pkt[0] = (byte) (v6 ? 128 : 8);   // echo request; the kernel fills in the id and checksum
        int seq = SEQ.incrementAndGet() & 0xffff;
        pkt[6] = (byte) (seq >> 8);
        pkt[7] = (byte) seq;
        for (int i = 8; i < pkt.length; i++) pkt[i] = (byte) ('a' + i % 26);
        long t0 = System.nanoTime(), end = t0 + timeoutMs * 1_000_000L;
        Os.sendto(fd, pkt, 0, pkt.length, 0, to, 0);
        StructPollfd p = new StructPollfd();
        p.fd = fd;
        p.events = (short) OsConstants.POLLIN;
        StructPollfd[] ps = { p };
        byte[] buf = new byte[512];
        while (true) {
            int left = (int) ((end - System.nanoTime()) / 1_000_000L);
            if (left <= 0) return Double.NaN;
            p.revents = 0;
            if (Os.poll(ps, left) <= 0) return Double.NaN;
            int n = Os.recvfrom(fd, buf, 0, buf.length, 0, null);
            long t1 = System.nanoTime();
            if (n >= 8 && (buf[0] & 0xff) == (v6 ? 129 : 0) && (((buf[6] & 0xff) << 8) | (buf[7] & 0xff)) == seq)
                return (t1 - t0) / 1e6;
        }
    }

    /** Sends the ping over this network (Wi-Fi even when mobile data is the default); if Android refuses, the default route. */
    private static void bind(Network via, FileDescriptor fd) {
        if (via == null) return;
        try { via.bindSocket(fd); } catch (IOException ignored) { }
    }

    /** The phone's own ping tool. Null when it can't run here. */
    private static Double toolPing(InetAddress to, int timeoutMs) {
        Process pr = null;
        try {
            String w = String.valueOf(Math.max(1, (timeoutMs + 999) / 1000));
            String tool = to instanceof Inet6Address ? "/system/bin/ping6" : "/system/bin/ping";
            pr = new ProcessBuilder(tool, "-c", "1", "-W", w, to.getHostAddress()).redirectErrorStream(true).start();
            StringBuilder out = new StringBuilder();
            try (BufferedReader r = new BufferedReader(new InputStreamReader(pr.getInputStream(), StandardCharsets.US_ASCII))) {
                String line;
                while ((line = r.readLine()) != null) out.append(line).append('\n');
            }
            pr.waitFor(timeoutMs + 1500L, TimeUnit.MILLISECONDS);
            Matcher m = TIME.matcher(out);
            if (m.find()) return Double.parseDouble(m.group(1));
            String s = out.toString();
            if (s.contains("ermission denied") || s.contains("not permitted")) return null;
            return Double.NaN;
        } catch (IOException e) {
            return null;
        } catch (InterruptedException e) {
            Thread.currentThread().interrupt();
            return Double.NaN;
        } catch (NumberFormatException e) {
            return Double.NaN;
        } finally {
            if (pr != null) pr.destroy();
        }
    }

    /** Time to open a TCP connection; a refusal also counts as an answer. */
    private static double tcpPing(InetAddress to, Network via, int port, int timeoutMs) {
        Socket s = null;
        long t0 = System.nanoTime();
        try {
            s = via != null ? via.getSocketFactory().createSocket() : new Socket();
            s.connect(new InetSocketAddress(to, port), timeoutMs);
            return (System.nanoTime() - t0) / 1e6;
        } catch (ConnectException e) {
            double ms = (System.nanoTime() - t0) / 1e6;
            return String.valueOf(e.getMessage()).contains("ECONNREFUSED") && ms < timeoutMs ? ms : Double.NaN;
        } catch (IOException e) {
            return Double.NaN;
        } finally {
            if (s != null) try { s.close(); } catch (IOException ignored) { }
        }
    }

    /** Time for the network's DNS server to answer a lookup; NaN when it failed or didn't answer. */
    static double dns(InetAddress server, Network via, String name, int timeoutMs) {
        try (DatagramSocket s = new DatagramSocket()) {
            if (via != null) {
                try { via.bindSocket(s); } catch (IOException ignored) { }   // else: the phone's default route
            }
            int id = ThreadLocalRandom.current().nextInt(0x10000);
            byte[] q = query(name, id);
            long t0 = System.nanoTime(), end = t0 + timeoutMs * 1_000_000L;
            s.send(new DatagramPacket(q, q.length, server, 53));
            byte[] buf = new byte[1500];
            while (true) {
                int left = (int) ((end - System.nanoTime()) / 1_000_000L);
                if (left <= 0) return Double.NaN;
                s.setSoTimeout(left);
                DatagramPacket p = new DatagramPacket(buf, buf.length);
                s.receive(p);
                if (p.getLength() < 12 || (((buf[0] & 0xff) << 8) | (buf[1] & 0xff)) != id) continue;
                int rcode = buf[3] & 0x0f;
                return rcode == 0 || rcode == 3 ? (System.nanoTime() - t0) / 1e6 : Double.NaN;
            }
        } catch (IOException e) {
            return Double.NaN;
        }
    }

    private static byte[] query(String name, int id) {
        ByteArrayOutputStream b = new ByteArrayOutputStream();
        b.write(id >> 8);
        b.write(id);
        b.write(0x01);   // recursion desired
        b.write(0x00);
        b.write(0);
        b.write(1);      // one question
        for (int i = 0; i < 6; i++) b.write(0);
        for (String label : name.split("\\.")) {
            byte[] l = label.getBytes(StandardCharsets.US_ASCII);
            b.write(l.length);
            b.write(l, 0, l.length);
        }
        b.write(0);
        b.write(0);
        b.write(1);      // type A
        b.write(0);
        b.write(1);      // class IN
        return b.toByteArray();
    }
}
