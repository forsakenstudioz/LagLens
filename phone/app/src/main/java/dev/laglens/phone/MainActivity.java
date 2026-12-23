package dev.laglens.phone;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.Context;
import android.graphics.Insets;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.net.wifi.WifiInfo;
import android.net.wifi.WifiManager;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.os.VibrationEffect;
import android.os.Vibrator;
import android.provider.Settings;
import android.text.InputFilter;
import android.text.InputType;
import android.util.TypedValue;
import android.view.Gravity;
import android.view.Menu;
import android.view.View;
import android.view.ViewGroup;
import android.view.Window;
import android.view.WindowInsets;
import android.view.WindowManager;
import android.widget.EditText;
import android.widget.FrameLayout;
import android.widget.GridLayout;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.PopupMenu;
import android.widget.ScrollView;
import android.widget.TextView;
import android.widget.Toast;

import org.json.JSONArray;
import org.json.JSONObject;

import java.text.SimpleDateFormat;
import java.util.Date;
import java.util.HashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/**
 * LagLens on the phone. Two tabs, switched at the top:
 * "My PC" finds the LagLens PC on the same network, pairs with a PIN and shows its live verdict, ping chart, game
 * server and PC load (polled once a second while visible);
 * "This phone" checks this phone's own Wi-Fi by itself (no PC needed): signal, router ping, internet ping, jitter,
 * packet loss and DNS, with the same plain verdicts, and says whether lag comes from the Wi-Fi or the internet line.
 */
public final class MainActivity extends Activity {
    static final int BG = 0xFF0E1015, SURFACE = 0xFF151821, SURFACE2 = 0xFF1B1F2A, LINE = 0x1FFFFFFF;
    static final int INK = 0xFFECEEF3, INK2 = 0xFF9AA1B1, INK3 = 0xFF6E7586, ACCENT = 0xFF38D0FF;
    static final int GOOD = 0xFF0AAC23, WARN = 0xFFFBB315, SERIOUS = 0xFFF18A59, CRITICAL = 0xFFDC3C3D, NA = 0xFF6E7586;
    static final String[] GRADES = { "Excellent", "Good", "Okay", "Poor", "Very bad" };
    static final int MATCH = ViewGroup.LayoutParams.MATCH_PARENT, WRAP = ViewGroup.LayoutParams.WRAP_CONTENT;

    private final Handler ui = new Handler(Looper.getMainLooper());
    private final ExecutorService io = Executors.newSingleThreadExecutor();
    private Prefs prefs;
    private FrameLayout root, body;
    private TextView tabPc, tabPhone;
    private String tab = "";
    private PhoneMon mon;
    private PhoneTab phoneTab;
    private float d;
    private boolean polling, seeded, liveShown;
    private int failures;
    private Live screen;
    private final Runnable poll = this::pollOnce;

    // ------------------------------------------------------------------ lifecycle

    @Override
    protected void onCreate(Bundle b) {
        super.onCreate(b);
        d = getResources().getDisplayMetrics().density;
        prefs = new Prefs(this);
        Window w = getWindow();
        if (Build.VERSION.SDK_INT >= 30) w.setDecorFitsSystemWindows(false);
        else w.getDecorView().setSystemUiVisibility(View.SYSTEM_UI_FLAG_LAYOUT_STABLE | View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN
                | View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION);
        root = new FrameLayout(this);
        root.setBackgroundColor(BG);
        root.setOnApplyWindowInsetsListener((v, insets) -> {
            int l, t, r, bo;
            if (Build.VERSION.SDK_INT >= 30) {
                Insets i = insets.getInsets(WindowInsets.Type.systemBars() | WindowInsets.Type.displayCutout());
                l = i.left; t = i.top; r = i.right; bo = i.bottom;
            } else {
                l = insets.getSystemWindowInsetLeft(); t = insets.getSystemWindowInsetTop();
                r = insets.getSystemWindowInsetRight(); bo = insets.getSystemWindowInsetBottom();
            }
            v.setPadding(l, t, r, bo);
            return insets;
        });
        LinearLayout shell = column();
        shell.addView(header(), new LinearLayout.LayoutParams(MATCH, WRAP));
        body = new FrameLayout(this);
        shell.addView(body, new LinearLayout.LayoutParams(MATCH, 0, 1));
        root.addView(shell, new FrameLayout.LayoutParams(MATCH, MATCH));
        setContentView(root);
        selectTab(prefs.tab());
    }

    @Override
    protected void onResume() {
        super.onResume();
        if ("phone".equals(tab)) startPhone();
        else if (liveShown) startPolling();
    }

    @Override
    protected void onPause() {
        super.onPause();
        stopPolling();
        stopPhone();
    }

    @Override
    protected void onDestroy() {
        super.onDestroy();
        if (mon != null) mon.stop();
        io.shutdownNow();
    }

    // ------------------------------------------------------------------ header: logo, menu and the My PC / This phone switch

    private View header() {
        LinearLayout h = column();
        h.setPadding(dp(14), dp(8), dp(14), dp(8));
        LinearLayout top = row();
        ImageView logo = new ImageView(this);
        logo.setImageDrawable(getDrawable(R.mipmap.ic_launcher));
        top.addView(logo, new LinearLayout.LayoutParams(dp(30), dp(30)));
        TextView name = text("LagLens", 18, INK, true);
        name.setPadding(dp(10), 0, 0, 0);
        top.addView(name, new LinearLayout.LayoutParams(0, WRAP, 1));
        TextView menu = text("⋮", 24, INK, true);
        menu.setPadding(dp(16), dp(2), dp(4), dp(2));
        menu.setContentDescription("Menu");
        menu.setOnClickListener(this::showMenu);
        top.addView(menu);
        h.addView(top);
        LinearLayout seg = row();
        seg.setBackground(rounded(SURFACE, dp(12), LINE));
        seg.setPadding(dp(4), dp(4), dp(4), dp(4));
        tabPc = segment("My PC");
        tabPhone = segment("This phone");
        seg.addView(tabPc, new LinearLayout.LayoutParams(0, dp(40), 1));
        seg.addView(tabPhone, new LinearLayout.LayoutParams(0, dp(40), 1));
        tabPc.setOnClickListener(v -> selectTab("pc"));
        tabPhone.setOnClickListener(v -> selectTab("phone"));
        h.addView(seg, lp(0, 10, 0, 0));
        return h;
    }

    private TextView segment(String s) {
        TextView t = text(s, 15, INK2, true);
        t.setGravity(Gravity.CENTER);
        return t;
    }

    private void selectTab(String which) {
        String want = "phone".equals(which) ? "phone" : "pc";
        if (want.equals(tab) && body.getChildCount() > 0) return;
        tab = want;
        prefs.tab(tab);
        boolean pc = "pc".equals(tab);
        tabPc.setBackground(pc ? rounded(ACCENT, dp(9), 0) : null);
        tabPc.setTextColor(pc ? 0xFF04131B : INK2);
        tabPc.setSelected(pc);
        tabPhone.setBackground(!pc ? rounded(ACCENT, dp(9), 0) : null);
        tabPhone.setTextColor(!pc ? 0xFF04131B : INK2);
        tabPhone.setSelected(!pc);
        stopPolling();
        stopPhone();
        if (pc) {
            if (prefs.paired()) showLive(); else showConnect();
        } else showPhone();
    }

    private void showMenu(View anchor) {
        PopupMenu m = new PopupMenu(this, anchor);
        Menu menu = m.getMenu();
        menu.add(0, 1, 0, "Keep screen on").setCheckable(true).setChecked(prefs.keepOn());
        menu.add(0, 2, 1, "Vibrate on lag / drops").setCheckable(true).setChecked(prefs.alerts());
        if (prefs.paired()) menu.add(0, 3, 2, "Forget this PC (" + prefs.pc() + ")");
        m.setOnMenuItemClickListener(item -> {
            switch (item.getItemId()) {
                case 1: prefs.keepOn(!prefs.keepOn()); applyKeepOn(); return true;
                case 2: prefs.alerts(!prefs.alerts()); return true;
                case 3: prefs.forget(); if ("pc".equals(tab)) showConnect(); return true;
            }
            return false;
        });
        m.show();
    }

    private void showPhone() {
        liveShown = false;
        screen = null;
        body.removeAllViews();
        if (mon == null) mon = new PhoneMon(this);
        phoneTab = new PhoneTab();
        body.addView(phoneTab.build());
        applyKeepOn();
        startPhone();
    }

    private void startPhone() {
        if (mon != null && phoneTab != null && "phone".equals(tab))
            mon.start(() -> { if (phoneTab != null && "phone".equals(tab)) phoneTab.update(); });
    }

    private void stopPhone() {
        if (mon != null) mon.stop();
    }

    // ------------------------------------------------------------------ connect screen

    private void showConnect() {
        liveShown = false;
        stopPolling();
        screen = null;
        phoneTab = null;
        applyKeepOn();
        body.removeAllViews();
        ScrollView sv = new ScrollView(this);
        LinearLayout col = column();
        col.setPadding(dp(16), dp(8), dp(16), dp(28));
        sv.addView(col);
        body.addView(sv);

        col.addView(text("Connect to your PC", 22, INK, true));
        col.addView(text("See your PC's connection, game server and FPS on this phone while you play.", 15, INK2, false), lp(0, 6, 0, 18));

        LinearLayout step1 = card();
        step1.addView(text("1.  On the PC", 16, INK, true));
        step1.addView(text("Open LagLens, go to Settings > Phone app and switch on \"Let my phone see LagLens\". A 6-digit PIN appears there.", 14, INK2, false), lp(0, 6, 0, 0));
        col.addView(step1);

        LinearLayout step2 = card();
        step2.addView(text("2.  Pick your PC", 16, INK, true));
        TextView status = text("", 14, INK2, false);
        step2.addView(status, lp(0, 6, 0, 8));
        LinearLayout list = column();
        step2.addView(list);
        LinearLayout buttons = row();
        TextView again = button("Search again", false);
        TextView manual = button("Type its address", false);
        buttons.addView(again);
        View gap = new View(this);
        buttons.addView(gap, new LinearLayout.LayoutParams(dp(10), 1));
        buttons.addView(manual);
        step2.addView(buttons, lp(0, 10, 0, 0));
        col.addView(step2);

        LinearLayout note = card();
        note.addView(text("The phone must be on the same Wi-Fi (the same router) as the PC. It works whether Windows calls that network Public or Private. LagLens only talks to devices on the same network and asks for the PIN once.", 13, INK3, false));
        col.addView(note);

        LinearLayout own = card();
        own.addView(text("Just want to check this phone's Wi-Fi?", 16, INK, true));
        own.addView(text("That works without a PC: signal, router ping, internet ping, packet loss and what is causing lag.", 14, INK2, false), lp(0, 6, 0, 10));
        TextView go = button("Check this phone's Wi-Fi", true);
        go.setOnClickListener(v -> selectTab("phone"));
        own.addView(go, new LinearLayout.LayoutParams(WRAP, WRAP));
        col.addView(own);

        again.setOnClickListener(v -> search(list, status));
        manual.setOnClickListener(v -> askManual());
        search(list, status);
    }

    private void search(LinearLayout list, TextView status) {
        status.setText("Looking for LagLens on this Wi-Fi…");
        list.removeAllViews();
        io.execute(() -> {
            List<Discovery.Pc> found = Discovery.find(this, 3000);
            ui.post(() -> {
                if (isFinishing() || liveShown) return;
                list.removeAllViews();
                if (found.isEmpty()) {
                    status.setText("No LagLens PC found yet. Check that the phone is on the same Wi-Fi and that the phone app option is on in LagLens, then search again. You can also type the PC's address (shown in LagLens).");
                    return;
                }
                status.setText("Tap your PC:");
                for (Discovery.Pc pc : found) list.addView(pcRow(pc));
            });
        });
    }

    private View pcRow(Discovery.Pc pc) {
        LinearLayout r = row();
        r.setPadding(dp(14), dp(12), dp(14), dp(12));
        r.setBackground(rounded(SURFACE2, dp(10), LINE));
        LinearLayout c = column();
        c.addView(text(pc.name, 16, INK, true));
        c.addView(text(pc.host + ":" + pc.port + (pc.version.isEmpty() ? "" : "  ·  LagLens " + pc.version), 13, INK2, false));
        r.addView(c, new LinearLayout.LayoutParams(0, WRAP, 1));
        r.addView(text("Pair  ›", 14, ACCENT, true));
        r.setOnClickListener(v -> askPin(pc.host, pc.port, pc.name));
        LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(MATCH, WRAP);
        p.bottomMargin = dp(8);
        r.setLayoutParams(p);
        return r;
    }

    private void askManual() {
        EditText e = new EditText(this);
        e.setHint("192.168.1.4:47620");
        e.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_URI);
        e.setTextColor(INK);
        e.setHintTextColor(INK3);
        FrameLayout f = new FrameLayout(this);
        f.setPadding(dp(20), dp(8), dp(20), 0);
        f.addView(e);
        new AlertDialog.Builder(this, android.R.style.Theme_DeviceDefault_Dialog_Alert)
                .setTitle("PC address")
                .setMessage("Shown in LagLens on the PC under Settings > Phone app.")
                .setView(f)
                .setPositiveButton("Next", (dlg, w) -> {
                    String s = e.getText().toString().trim();
                    if (s.isEmpty()) return;
                    String host = s;
                    int port = 47620;
                    int i = s.lastIndexOf(':');
                    if (i > 0) {
                        host = s.substring(0, i);
                        try { port = Integer.parseInt(s.substring(i + 1)); } catch (NumberFormatException ignored) { }
                    }
                    final String h = host;
                    final int p = port;
                    io.execute(() -> {
                        try {
                            Api.Result r = Api.get(h, p, "/v1/hello", null, 3000);
                            JSONObject o = new JSONObject(r.body);
                            String name = o.optString("pc", h);
                            ui.post(() -> askPin(h, p, name));
                        } catch (Exception ex) {
                            ui.post(() -> toast("No LagLens at " + h + ":" + p + ". Check the address and that the phone app option is on."));
                        }
                    });
                })
                .setNegativeButton("Cancel", null)
                .show();
    }

    private void askPin(String host, int port, String name) {
        EditText e = new EditText(this);
        e.setHint("123456");
        e.setInputType(InputType.TYPE_CLASS_NUMBER);
        e.setFilters(new InputFilter[] { new InputFilter.LengthFilter(6) });
        e.setTextColor(INK);
        e.setHintTextColor(INK3);
        e.setTextSize(TypedValue.COMPLEX_UNIT_SP, 24);
        e.setLetterSpacing(0.2f);
        FrameLayout f = new FrameLayout(this);
        f.setPadding(dp(20), dp(8), dp(20), 0);
        f.addView(e);
        new AlertDialog.Builder(this, android.R.style.Theme_DeviceDefault_Dialog_Alert)
                .setTitle("Pair with " + name)
                .setMessage("Enter the 6-digit PIN shown in LagLens on the PC (Settings > Phone app).")
                .setView(f)
                .setPositiveButton("Pair", (dlg, w) -> pair(host, port, e.getText().toString().trim(), name))
                .setNegativeButton("Cancel", null)
                .show();
    }

    private void pair(String host, int port, String pin, String pcName) {
        io.execute(() -> {
            try {
                JSONObject body = new JSONObject();
                body.put("pin", pin);
                body.put("name", deviceName());
                Api.Result r = Api.post(host, port, "/v1/pair", body.toString(), 4000);
                JSONObject o = new JSONObject(r.body.isEmpty() ? "{}" : r.body);
                if (r.code == 200 && o.has("token")) {
                    prefs.save(host, port, o.getString("token"), o.optString("pc", pcName));
                    ui.post(() -> { if ("pc".equals(tab)) showLive(); });
                } else {
                    String msg = o.optString("error", "Pairing failed (" + r.code + ")");
                    ui.post(() -> toast(msg));
                }
            } catch (Exception ex) {
                ui.post(() -> toast("Couldn't reach the PC: " + ex.getMessage()));
            }
        });
    }

    private String deviceName() {
        try {
            String n = Settings.Global.getString(getContentResolver(), "device_name");
            if (n != null && !n.trim().isEmpty()) return n.trim();
        } catch (Exception ignored) { }
        return Build.MANUFACTURER + " " + Build.MODEL;
    }

    // ------------------------------------------------------------------ live screen + polling

    /** Counts live polls; the keyboard / mouse results are fetched on every tenth. */
    private volatile int inputPoll;

    private void showLive() {
        liveShown = true;
        seeded = false;
        inputPoll = 0;
        failures = 0;
        phoneTab = null;
        body.removeAllViews();
        screen = new Live();
        body.addView(screen.build());
        applyKeepOn();
        startPolling();
    }

    private void applyKeepOn() {
        boolean showingLive = ("pc".equals(tab) && liveShown) || "phone".equals(tab);
        if (showingLive && prefs.keepOn()) getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        else getWindow().clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
    }

    private void startPolling() {
        if (polling) return;
        polling = true;
        ui.post(poll);
    }

    private void stopPolling() {
        polling = false;
        ui.removeCallbacks(poll);
    }

    private void pollOnce() {
        if (!polling) return;
        final String host = prefs.host(), token = prefs.token();
        final int port = prefs.port();
        if (host == null || token == null) return;
        final boolean needSeed = !seeded;
        io.execute(() -> {
            int code = 0;
            long ms = 0;
            JSONObject obj = null, series = null;
            JSONArray inputs = null;
            String err = null;
            try {
                if (needSeed) {
                    Api.Result s = Api.get(host, port, "/v1/series?seconds=180", token, 3000);
                    code = s.code;
                    if (s.code == 200) series = new JSONObject(s.body);
                }
                if (code != 401) {
                    Api.Result r = Api.get(host, port, "/v1/live", token, 2500);
                    code = r.code;
                    ms = r.ms;
                    if (r.code == 200) obj = new JSONObject(r.body);
                }
                if (code == 200 && inputPoll++ % 10 == 0) {
                    // LagLens before 1.2 on the PC answers 404: the section then stays hidden.
                    try {
                        Api.Result r = Api.get(host, port, "/v1/input", token, 2500);
                        if (r.code == 200) inputs = new JSONArray(r.body);
                    } catch (Exception ignored) { }
                }
            } catch (Exception ex) {
                err = ex.getClass().getSimpleName();
            }
            final int fc = code;
            final long fms = ms;
            final JSONObject fo = obj, fs = series;
            final String fe = err;
            final JSONArray fi = inputs;
            ui.post(() -> {
                if (!polling || screen == null) return;
                if (fc == 401) {
                    prefs.forget();
                    toast("This phone was removed on the PC. Pair it again.");
                    showConnect();
                    return;
                }
                if (fs != null) { screen.chart.seed(fs); seeded = true; }
                if (fi != null) screen.updateInput(fi);
                if (fo != null) { failures = 0; screen.update(fo, fms); }
                else {
                    failures++;
                    screen.unreachable(failures, fe);
                    if (failures == 4) rediscover();
                }
                ui.postDelayed(poll, 1000);
            });
        });
    }

    /** The PC's address can change (DHCP): look for a PC with the same name. */
    private void rediscover() {
        final String name = prefs.pc();
        io.execute(() -> {
            for (Discovery.Pc pc : Discovery.find(this, 2500))
                if (pc.name.equalsIgnoreCase(name) && !pc.host.equals(prefs.host())) { prefs.host(pc.host); break; }
        });
    }

    private final class Live {
        final Chart chart = new Chart(MainActivity.this);
        TextView pcName, connText, banner, orbIcon, headline, reason, bigValue, bigLabel, footer;
        View connDot, orb;
        LinearLayout gameCard, causeCard, nowRow, pcBox, inputBox, dnsBox;
        String inputShown = "", dnsShown = "";
        TextView gameTitle, gameServer, gameStats, gameNote, causeVerdict, causeDetail, pcHead, pcReason, fpsLine;
        TextView wifiSignal, wifiBand, wifiSpeed, wifiLatency;
        GridLayout tiles, pcTiles;
        final Map<String, Tile> tileMap = new HashMap<>(), pcMap = new HashMap<>();
        final long[] rtts = new long[10];
        int rttN, rttI;
        boolean prevOnline = true;
        int prevGrade = -1, prevStalls = -1;
        long lastAlert, lastUpdate;

        View build() {
            ScrollView sv = new ScrollView(MainActivity.this);
            LinearLayout col = column();
            col.setPadding(dp(14), dp(4), dp(14), dp(24));
            sv.addView(col);

            // which PC, and whether it answers
            LinearLayout top = row();
            pcName = text(prefs.pc(), 15, INK, true);
            top.addView(pcName, new LinearLayout.LayoutParams(0, WRAP, 1));
            connDot = new View(MainActivity.this);
            connDot.setBackground(rounded(NA, dp(5), 0));
            top.addView(connDot, new LinearLayout.LayoutParams(dp(9), dp(9)));
            connText = text("Connecting…", 12, INK2, false);
            connText.setPadding(dp(6), 0, dp(4), 0);
            top.addView(connText);
            col.addView(top, lp(2, 0, 0, 10));

            banner = text("", 14, 0xFFFFFFFF, true);
            banner.setPadding(dp(14), dp(10), dp(14), dp(10));
            banner.setVisibility(View.GONE);
            col.addView(banner, lp(0, 0, 0, 10));

            // verdict
            LinearLayout verdict = card();
            LinearLayout vr = row();
            orb = new FrameLayout(MainActivity.this);
            orbIcon = text("…", 26, NA, true);
            orbIcon.setGravity(Gravity.CENTER);
            ((FrameLayout) orb).addView(orbIcon, new FrameLayout.LayoutParams(MATCH, MATCH));
            orb.setBackground(rounded(0x33FFFFFF & NA, dp(28), 0));
            vr.addView(orb, new LinearLayout.LayoutParams(dp(56), dp(56)));
            LinearLayout vt = column();
            vt.setPadding(dp(12), 0, 0, 0);
            headline = text("Connecting to " + prefs.pc() + "…", 18, INK, true);
            reason = text("", 13, INK2, false);
            vt.addView(headline);
            vt.addView(reason);
            vr.addView(vt, new LinearLayout.LayoutParams(0, WRAP, 1));
            verdict.addView(vr);
            LinearLayout big = row();
            big.setGravity(Gravity.BOTTOM);
            bigValue = text("–", 44, INK, true);
            big.addView(bigValue);
            TextView ms = text(" ms", 18, INK2, false);
            ms.setPadding(0, 0, 0, dp(8));
            big.addView(ms);
            bigLabel = text("", 13, INK2, false);
            bigLabel.setPadding(dp(12), 0, 0, dp(10));
            big.addView(bigLabel);
            verdict.addView(big, lp(0, 8, 0, 0));
            col.addView(verdict);

            // game
            gameCard = card();
            gameTitle = text("", 17, INK, true);
            gameServer = text("", 13, INK2, false);
            gameStats = text("", 14, INK, false);
            gameNote = text("", 12, INK3, false);
            gameCard.addView(gameTitle);
            gameCard.addView(gameServer, lp(0, 4, 0, 0));
            gameCard.addView(gameStats, lp(0, 8, 0, 0));
            gameCard.addView(gameNote, lp(0, 6, 0, 0));
            gameCard.setVisibility(View.GONE);
            col.addView(gameCard);

            // lag cause
            causeCard = card();
            causeCard.addView(text("What is causing lag right now?", 13, INK2, false));
            causeVerdict = text("", 17, INK, true);
            causeDetail = text("", 13, INK2, false);
            causeCard.addView(causeVerdict, lp(0, 4, 0, 0));
            causeCard.addView(causeDetail, lp(0, 4, 0, 0));
            causeCard.setVisibility(View.GONE);
            col.addView(causeCard);

            col.addView(section("Right now (last 2 minutes)"));
            tiles = grid();
            col.addView(tiles);

            // the PC's DNS servers
            dnsBox = column();
            col.addView(dnsBox);

            // chart
            LinearLayout cc = card();
            cc.addView(text("Ping, last 3 minutes", 16, INK, true));
            nowRow = row();
            cc.addView(nowRow, lp(0, 6, 0, 6));
            cc.addView(chart, new LinearLayout.LayoutParams(MATCH, dp(190)));
            cc.addView(text("Lower is better. Dashed lines show the \"good\" limits. Red ticks at the bottom are lost pings. A router spike that doesn't show on the orange internet line is harmless.", 12, INK3, false), lp(0, 8, 0, 0));
            col.addView(cc);

            // PC
            col.addView(section("PC"));
            pcBox = card();
            pcHead = text("Waiting for PC readings…", 16, INK, true);
            pcReason = text("", 13, INK2, false);
            pcBox.addView(pcHead);
            pcBox.addView(pcReason, lp(0, 2, 0, 8));
            pcTiles = grid();
            pcBox.addView(pcTiles);
            fpsLine = text("", 13, INK2, false);
            pcBox.addView(fpsLine, lp(0, 6, 0, 0));
            col.addView(pcBox);

            // keyboard, mouse and controller tests made on the PC
            inputBox = column();
            col.addView(inputBox);

            // this phone's wi-fi
            col.addView(section("This phone's Wi-Fi"));
            LinearLayout wc = card();
            wifiSignal = text("", 15, INK, false);
            wifiBand = text("", 15, INK, false);
            wifiSpeed = text("", 15, INK, false);
            wifiLatency = text("", 15, INK, false);
            wc.addView(wifiSignal);
            wc.addView(wifiBand, lp(0, 4, 0, 0));
            wc.addView(wifiSpeed, lp(0, 4, 0, 0));
            wc.addView(wifiLatency, lp(0, 4, 0, 0));
            wc.addView(text("This shows how your home Wi-Fi is doing where the phone is. If your PC uses a cable, a weak or slow phone Wi-Fi doesn't slow the game, but other busy devices on the Wi-Fi can still fill up your internet line. For a full check of this phone's Wi-Fi, tap \"This phone\" at the top.", 12, INK3, false), lp(0, 10, 0, 0));
            col.addView(wc);

            footer = text("", 12, INK3, false);
            col.addView(footer, lp(0, 6, 0, 0));
            return sv;
        }

        /** Every DNS server the PC uses. LagLens before 1.2.4 on the PC doesn't send the list: the section then stays hidden. */
        void updateDns(JSONArray list) {
            String now = list == null ? "" : list.toString();
            if (now.equals(dnsShown)) return;
            dnsShown = now;
            dnsBox.removeAllViews();
            if (list == null) return;
            dnsBox.addView(section("PC's DNS servers (last 10 minutes)"));
            LinearLayout c = card();
            if (list.length() == 0) c.addView(text("Windows reports no DNS server for this connection.", 13, INK2, false));
            for (int i = 0; i < list.length(); i++) {
                JSONObject s = list.optJSONObject(i);
                if (s == null) continue;
                String ip = s.optString("ip");
                int n = s.optInt("n"), fail = s.optInt("fail");
                double last = s.optDouble("last", Double.NaN), avg = s.optDouble("avg", Double.NaN);
                LinearLayout r = row();
                LinearLayout l = column();
                l.addView(text(dnsOwner(ip, s.optBoolean("router")) + "  ·  " + (s.optBoolean("v6") ? "IPv6" : "IPv4"), 12, INK2, false));
                l.addView(text(ip, 15, INK, true));
                l.addView(text(n == 0 ? "Checking…" : "Last " + (Double.isNaN(last) ? "no reply" : ms(last)) + "  ·  average " + ms(avg)
                        + "  ·  " + fail + " of " + n + " failed", 12, INK2, false));
                r.addView(l, new LinearLayout.LayoutParams(0, WRAP, 1));
                if (n > 0) r.addView(chip(dnsGrade(avg, fail, n)));
                c.addView(r, lp(0, i == 0 ? 0 : 12, 0, 0));
            }
            c.addView(text("Good is under 50 ms. Slow DNS delays logins, matchmaking and opening websites; it doesn't change your ping in a match.", 12, INK3, false), lp(0, 10, 0, 0));
            dnsBox.addView(c);
        }

        void updateInput(JSONArray tests) {
            if (tests.toString().equals(inputShown)) return;
            inputShown = tests.toString();
            inputBox.removeAllViews();
            inputBox.addView(section("Keyboard and mouse"));
            if (tests.length() == 0) {
                LinearLayout c = card();
                c.addView(text("Not tested yet. On the PC, open LagLens and then Keyboard and mouse; the results show up here.", 13, INK2, false));
                inputBox.addView(c);
                return;
            }
            java.text.DateFormat df = java.text.DateFormat.getDateTimeInstance(java.text.DateFormat.MEDIUM, java.text.DateFormat.SHORT);
            for (int i = 0; i < tests.length(); i++) {
                JSONObject t = tests.optJSONObject(i);
                JSONArray ms = t == null ? null : t.optJSONArray("metrics");
                if (ms == null) continue;
                LinearLayout c = card();
                c.addView(text(t.optString("name"), 16, INK, true));
                c.addView(text("Tested " + df.format(new java.util.Date(t.optLong("ts") * 1000)), 12, INK3, false), lp(0, 2, 0, 4));
                for (int k = 0; k < ms.length(); k++) {
                    JSONObject m = ms.optJSONObject(k);
                    if (m == null) continue;
                    LinearLayout r = row();
                    LinearLayout l = column();
                    l.addView(text(m.optString("title"), 12, INK2, false));
                    l.addView(text(m.optString("text"), 15, INK, true));
                    r.addView(l, new LinearLayout.LayoutParams(0, WRAP, 1));
                    r.addView(chip(m.optInt("grade", -1)));
                    c.addView(r, lp(0, 8, 0, 0));
                }
                inputBox.addView(c);
            }
        }

        void unreachable(int fails, String err) {
            if (fails < 3) return;
            connDot.setBackground(rounded(CRITICAL, dp(5), 0));
            connText.setText("Can't reach the PC");
            if (fails == 3) {
                headline.setText("Can't reach " + prefs.pc());
                reason.setText("Is the PC on, LagLens running and the phone on the same Wi-Fi? Retrying every second…");
                setOrb(-1, false);
            }
        }

        void update(JSONObject o, long rtt) {
            rtts[rttI] = rtt;
            rttI = (rttI + 1) % rtts.length;
            if (rttN < rtts.length) rttN++;
            lastUpdate = SystemClock.elapsedRealtime();
            connDot.setBackground(rounded(GOOD, dp(5), 0));
            connText.setText("Live");
            updateWifi();
            if (o.optBoolean("waiting")) { connText.setText("Connected"); return; }

            JSONObject st = o.optJSONObject("status");
            int grade = st != null ? st.optInt("grade", -1) : -1;
            boolean online = st == null || st.optBoolean("online", true);
            if (st != null) {
                headline.setText(st.optString("headline"));
                reason.setText(st.optString("reason"));
            }
            setOrb(grade, online);

            JSONObject p = o.optJSONObject("p");
            if (p != null) {
                boolean lost = p.optInt("lg") > 0 || p.optInt("li") > 0 || p.optInt("lm") > 0;
                chart.add(f(p, "game"), f(p, "inet"), f(p, "gw"), lost);
            }
            JSONObject game = o.optJSONObject("game");
            JSONObject match = game != null ? game.optJSONObject("match") : null;
            float big = match != null ? chart.lastAvg(0, 5) : chart.lastAvg(1, 5);
            bigValue.setText(Float.isNaN(big) ? "–" : big < 1 ? "<1" : String.valueOf(Math.round(big)));
            bigLabel.setText(!online ? "no reply from the internet" : match != null ? "to the game server now" : "internet ping now");

            // game
            if (game != null) {
                gameCard.setVisibility(View.VISIBLE);
                long now = o.optLong("t");
                gameTitle.setText("🎮  " + game.optString("name") + "  ·  playing " + dur(now - game.optLong("since")));
                if (match != null) {
                    String place = match.optString("place", ""), owner = match.optString("owner", "");
                    gameServer.setText("Server " + match.optString("ip") + ":" + match.optInt("port") + " " + match.optString("proto")
                            + (place.isEmpty() || place.equals("null") ? "" : "  ·  " + place) + (owner.isEmpty() || owner.equals("null") ? "" : "  ·  " + owner));
                    double tick = match.optDouble("tick", 0);
                    gameStats.setText("Server updates " + (tick > 0 ? Math.round(tick) + "/s" : "–") + "    Freezes " + game.optInt("stalls") + "    PC hitches " + game.optInt("hitches"));
                    String mode = match.optString("pingMode", "server");
                    gameNote.setText("hop".equals(mode) ? "This server ignores ping, so LagLens pings the last router in front of it." : "none".equals(mode) ? "This server ignores ping; freezes are measured from the game's own traffic." : "");
                    gameNote.setVisibility(gameNote.getText().length() > 0 ? View.VISIBLE : View.GONE);
                } else {
                    gameServer.setText("No game server in use: offline, in menus or loading");
                    gameStats.setText("Freezes " + game.optInt("stalls") + "    PC hitches " + game.optInt("hitches"));
                    gameNote.setVisibility(View.GONE);
                }
            } else gameCard.setVisibility(View.GONE);

            JSONObject cause = o.optJSONObject("cause");
            if (game != null && cause != null) {
                causeCard.setVisibility(View.VISIBLE);
                causeVerdict.setText(cause.optString("verdict"));
                causeDetail.setText(cause.optString("detail"));
            } else causeCard.setVisibility(View.GONE);

            updateTiles(tiles, tileMap, o.optJSONArray("metrics"));
            JSONObject net = o.optJSONObject("net");
            updateDns(net != null ? net.optJSONArray("dnsServers") : null);

            nowRow.removeAllViews();
            String[][] keys = { { "gamePing", "Game" }, { "inetPing", "Internet" }, { "routerPing", "Router" } };
            int[] colors = Chart.COLORS;
            JSONArray metrics = o.optJSONArray("metrics");
            for (int k = 0; k < keys.length; k++) {
                JSONObject m = find(metrics, keys[k][0]);
                if (m == null) continue;
                View key = new View(MainActivity.this);
                key.setBackgroundColor(colors[k]);
                nowRow.addView(key, new LinearLayout.LayoutParams(dp(12), dp(2)));
                TextView t = text(" " + keys[k][1] + " " + m.optString("text") + "   ", 13, INK, false);
                nowRow.addView(t);
            }

            // PC
            JSONObject ps = o.optJSONObject("pcStatus");
            if (ps != null && ps.optInt("grade", -1) >= 0) {
                pcHead.setText(ps.optString("headline"));
                pcReason.setText(ps.optString("reason"));
            }
            updateTiles(pcTiles, pcMap, o.optJSONArray("pcMetrics"));
            JSONObject pc = o.optJSONObject("pc");
            if (pc != null && pc.optBoolean("framesOn")) {
                String note = pc.optString("frameNote", "");
                double fps = pc.optDouble("fps", Double.NaN);
                int vs = pc.optInt("vsync");
                fpsLine.setText(note.length() > 0 && !note.equals("null") ? note
                        : "FPS now " + (Double.isNaN(fps) ? "–" : Math.round(fps)) + (pc.optInt("refresh") > 0 ? " on a " + pc.optInt("refresh") + " Hz screen" : "")
                        + (vs == 2 ? "  ·  VSync on" : vs == 1 ? "  ·  VSync off" : ""));
                fpsLine.setVisibility(View.VISIBLE);
            } else fpsLine.setVisibility(View.GONE);

            JSONObject u = o.optJSONObject("usage");
            String mode = o.optString("mode", "");
            double ram = u != null ? u.optDouble("ram", Double.NaN) : Double.NaN;
            footer.setText("LagLens on the PC uses " + (Double.isNaN(ram) ? "–" : Math.round(ram) + " MB") + "  ·  " + mode + " mode  ·  updated every second");

            alerts(online, grade, game, st != null ? st.optString("reason") : "");
        }

        void setOrb(int grade, boolean online) {
            int c = online ? gradeColor(grade) : CRITICAL;
            orb.setBackground(rounded((c & 0x00FFFFFF) | 0x33000000, dp(28), 0));
            orbIcon.setTextColor(c);
            orbIcon.setText(!online ? "✕" : grade < 0 ? "…" : grade <= 1 ? "✓" : "!");
        }

        void updateWifi() {
            try {
                WifiManager wm = (WifiManager) getApplicationContext().getSystemService(Context.WIFI_SERVICE);
                @SuppressWarnings("deprecation") WifiInfo wi = wm.getConnectionInfo();
                int rssi = wi != null ? wi.getRssi() : -127, freq = wi != null ? wi.getFrequency() : -1, speed = wi != null ? wi.getLinkSpeed() : -1;
                if (rssi <= -120 || freq <= 0) {
                    wifiSignal.setText("Not connected to Wi-Fi");
                    wifiBand.setText("");
                    wifiSpeed.setText("");
                } else {
                    int g = rssi >= -50 ? 0 : rssi >= -60 ? 1 : rssi >= -67 ? 2 : rssi >= -75 ? 3 : 4;
                    wifiSignal.setText("Signal  " + rssi + " dBm  ·  " + GRADES[g] + "  (good: stronger than -60)");
                    wifiBand.setText("Band  " + (freq >= 5925 ? "6 GHz" : freq >= 4900 ? "5 GHz" : "2.4 GHz") + "  (" + freq + " MHz)" + (freq < 4900 ? "  ·  5 GHz is faster if your router has it" : ""));
                    wifiSpeed.setText("Link speed  " + (speed > 0 ? speed + " Mbps" : "–"));
                }
                long sum = 0;
                for (int i = 0; i < rttN; i++) sum += rtts[i];
                long avg = rttN > 0 ? sum / rttN : -1;
                wifiLatency.setText("Phone to PC  " + (avg >= 0 ? avg + " ms" : "–") + (avg >= 0 ? "  ·  " + (avg <= 15 ? "Excellent" : avg <= 40 ? "Good" : avg <= 80 ? "Okay" : "Slow") : ""));
            } catch (Exception ignored) { }
        }

        void alerts(boolean online, int grade, JSONObject game, String why) {
            String msg = null;
            boolean bad = false;
            if (prevOnline && !online) { msg = "Internet is down on the PC"; bad = true; }
            else if (!prevOnline && online) msg = "Internet is back";
            if (game != null) {
                int stalls = game.optInt("stalls");
                if (msg == null && prevStalls >= 0 && stalls > prevStalls) { msg = "Game freeze: the server stopped sending for a moment"; bad = true; }
                prevStalls = stalls;
            } else prevStalls = -1;
            if (msg == null && prevGrade >= 0 && prevGrade <= 2 && grade >= 3 && online) { msg = "Connection got worse: " + why; bad = true; }
            prevOnline = online;
            prevGrade = grade;
            long now = SystemClock.elapsedRealtime();
            if (msg == null || now - lastAlert < 15000) return;
            lastAlert = now;
            banner.setText(msg);
            banner.setBackground(rounded(bad ? CRITICAL : GOOD, dp(10), 0));
            banner.setVisibility(View.VISIBLE);
            ui.postDelayed(() -> banner.setVisibility(View.GONE), 7000);
            if (prefs.alerts() && bad) buzz();
        }
    }

    // ------------------------------------------------------------------ "This phone": the phone's own Wi-Fi, measured here

    static final String EXPLAIN_INET = "How long a tiny message takes from this phone to big internet servers (1.1.1.1 and 8.8.8.8) and back. Lower feels more responsive in games and calls.";
    static final String EXPLAIN_JITTER = "How much your ping jumps around from second to second. High jitter makes movement and hit registration feel inconsistent.";
    static final String EXPLAIN_LOSS = "Messages between you and the server that never arrive. Even 1–2% causes rubber-banding, teleporting players and shots that don't register.";
    static final String EXPLAIN_ROUTER = "Ping from this phone to your router over Wi-Fi. It should be tiny and steady. If it is high, jumpy or losing packets while the internet ping suffers too, the Wi-Fi is the problem: distance, walls, interference or a crowded channel.\n\nWhile measuring, LagLens keeps the phone's Wi-Fi in low-latency mode (like games do), so the phone's battery saving doesn't add fake delay.";
    static final String EXPLAIN_WIFI = "How strong the Wi-Fi signal is where this phone is. Closer to 0 is stronger: around -50 dBm is excellent, -67 dBm is about the minimum for smooth gaming and calls, below -75 dBm is weak. A weak signal causes ping spikes and packet loss. Moving closer to the router or using its 5 GHz network helps.";
    static final String EXPLAIN_DNS = "How fast names like 'google.com' are turned into server addresses. Slow or failing DNS makes games slow to log in and find matches, and websites slow to start loading. It does not change in-game ping.";
    static final String EXPLAIN_LINK = "The speed the phone and the router agree on over the air right now. It drops when the signal is weak or the channel is crowded. Games need very little bandwidth (well under 1 Mbps), so ping and packet loss matter much more than this number.";
    static final String EXPLAIN_TRAFFIC = "How much this phone is downloading and uploading right now. Big downloads (app updates, videos) on the same Wi-Fi can raise everyone's ping, the PC's too.";

    private final class PhoneTab {
        final Chart ping = new Chart(MainActivity.this);
        final SignalChart signal = new SignalChart(MainActivity.this);
        final float[] bufIn = new float[Chart.N], bufGw = new float[Chart.N], bufSig = new float[Chart.N];
        final boolean[] bufLost = new boolean[Chart.N];
        final long[] seqOut = new long[1];
        final Map<String, Tile> tileMap = new HashMap<>();
        TextView banner, orbIcon, headline, reason, bigValue, bigLabel, connLine, causeVerdict, causeDetail, summary, footer;
        View orb;
        LinearLayout causeCard, segBar, causeLegend, nowRow, signalCard, eventsBox;
        GridLayout tiles;
        long shownSeq;
        int shownEvents = -1;

        View build() {
            ScrollView sv = new ScrollView(MainActivity.this);
            LinearLayout col = column();
            col.setPadding(dp(14), dp(4), dp(14), dp(24));
            sv.addView(col);

            banner = text("", 14, 0xFFFFFFFF, true);
            banner.setPadding(dp(14), dp(10), dp(14), dp(10));
            banner.setVisibility(View.GONE);
            col.addView(banner, lp(0, 0, 0, 10));

            // verdict
            LinearLayout verdict = card();
            LinearLayout vr = row();
            orb = new FrameLayout(MainActivity.this);
            orbIcon = text("…", 26, NA, true);
            orbIcon.setGravity(Gravity.CENTER);
            ((FrameLayout) orb).addView(orbIcon, new FrameLayout.LayoutParams(MATCH, MATCH));
            orb.setBackground(rounded((NA & 0x00FFFFFF) | 0x33000000, dp(28), 0));
            vr.addView(orb, new LinearLayout.LayoutParams(dp(56), dp(56)));
            LinearLayout vt = column();
            vt.setPadding(dp(12), 0, 0, 0);
            headline = text("Checking this phone's connection…", 18, INK, true);
            reason = text("The first results appear in a few seconds.", 13, INK2, false);
            vt.addView(headline);
            vt.addView(reason);
            vr.addView(vt, new LinearLayout.LayoutParams(0, WRAP, 1));
            verdict.addView(vr);
            LinearLayout big = row();
            big.setGravity(Gravity.BOTTOM);
            bigValue = text("–", 44, INK, true);
            big.addView(bigValue);
            TextView ms = text(" ms", 18, INK2, false);
            ms.setPadding(0, 0, 0, dp(8));
            big.addView(ms);
            bigLabel = text("internet ping now", 13, INK2, false);
            bigLabel.setPadding(dp(12), 0, 0, dp(10));
            big.addView(bigLabel);
            verdict.addView(big, lp(0, 8, 0, 0));
            connLine = text("", 13, INK2, false);
            verdict.addView(connLine, lp(0, 2, 0, 0));
            col.addView(verdict);

            // Wi-Fi or internet line?
            causeCard = card();
            causeCard.addView(text("Is it the Wi-Fi or the internet?", 13, INK2, false));
            causeVerdict = text("", 17, INK, true);
            causeDetail = text("", 13, INK2, false);
            causeCard.addView(causeVerdict, lp(0, 4, 0, 0));
            causeCard.addView(causeDetail, lp(0, 4, 0, 0));
            segBar = row();
            LinearLayout.LayoutParams sp = new LinearLayout.LayoutParams(MATCH, dp(12));
            sp.topMargin = dp(10);
            causeCard.addView(segBar, sp);
            causeLegend = column();
            causeCard.addView(causeLegend, lp(0, 8, 0, 0));
            causeCard.addView(text("A laggy second is one where the internet ping was lost or much slower than usual. If the router ping went bad at the same moment, the trouble started on the Wi-Fi; if not, beyond your router.", 12, INK3, false), lp(0, 8, 0, 0));
            causeCard.setVisibility(View.GONE);
            col.addView(causeCard);

            col.addView(section("Right now (last 2 minutes)"));
            tiles = grid();
            col.addView(tiles);

            // ping chart
            LinearLayout cc = card();
            cc.addView(text("Ping, last 3 minutes", 16, INK, true));
            nowRow = row();
            cc.addView(nowRow, lp(0, 6, 0, 6));
            cc.addView(ping, new LinearLayout.LayoutParams(MATCH, dp(190)));
            cc.addView(text("Lower is better. The dashed line is the \"good\" limit for the internet. Red ticks at the bottom are lost pings. A router spike that doesn't show on the orange internet line is harmless.", 12, INK3, false), lp(0, 8, 0, 0));
            col.addView(cc);

            // signal chart
            signalCard = card();
            signalCard.addView(text("Wi-Fi signal, last 3 minutes", 16, INK, true));
            LinearLayout.LayoutParams sg = new LinearLayout.LayoutParams(MATCH, dp(150));
            sg.topMargin = dp(8);
            signalCard.addView(signal, sg);
            signalCard.addView(text("Higher is better (closer to 0 dBm). Below the dashed line the signal gets weak: move closer to the router, or use its 5 GHz network.", 12, INK3, false), lp(0, 8, 0, 0));
            col.addView(signalCard);

            // what happened
            LinearLayout ec = card();
            ec.addView(text("What happened", 16, INK, true));
            summary = text("", 13, INK2, false);
            ec.addView(summary, lp(0, 4, 0, 8));
            eventsBox = column();
            ec.addView(eventsBox);
            col.addView(ec);

            footer = text("", 12, INK3, false);
            col.addView(footer, lp(0, 6, 0, 0));

            seqOut[0] = 0;
            int n = mon.since(0, bufIn, bufGw, bufLost, bufSig, seqOut);
            ping.load(null, bufIn, bufGw, bufLost, n);
            signal.load(bufSig, n);
            shownSeq = seqOut[0];
            update();
            return sv;
        }

        void update() {
            // new points for the charts
            seqOut[0] = shownSeq;
            int n = mon.since(shownSeq, bufIn, bufGw, bufLost, bufSig, seqOut);
            for (int k = 0; k < n; k++) {
                ping.add(Float.NaN, bufIn[k], bufGw[k], bufLost[k]);
                signal.add(bufSig[k]);
            }
            shownSeq = seqOut[0];

            PhoneData.Stats s = mon.stats(120);
            boolean wifi = s.kind == PhoneData.WIFI;
            connLine.setText(connection(s));

            // the numbers, each with what it should be
            JSONArray metrics = new JSONArray();
            int gInet = lower(s.inet.avg, 20, 40, 70, 120);
            metrics.put(metric("inetPing", "Internet ping", ms(s.inet.avg), gInet, "under 40 ms", EXPLAIN_INET,
                    Float.isNaN(s.inet.p95) ? "" : "95% of the time under " + ms(s.inet.p95)));
            int gJit = lower(s.inet.jitter, 3, 8, 15, 30);
            metrics.put(metric("jitter", "Jitter (ping stability)", ms(s.inet.jitter), gJit, "under 8 ms", EXPLAIN_JITTER, "measured on the internet ping"));
            int gLoss = lower(s.loss, 0.1, 0.5, 1.5, 4);
            metrics.put(metric("loss", "Packet loss", pct(s.loss), gLoss, "0% (under 0.5%)", EXPLAIN_LOSS,
                    "pings to the internet" + (s.routerMeasured && s.router.lost > 0 ? " · to the router: " + pct(s.router.lossPct()) : "")));
            int gRouter = -1;
            String routerWhy = "";
            if (wifi && s.routerMeasured) {
                int rg = lower(s.router.p95, 5, 15, 35, 80), speed = rg;
                float rl = s.router.lossPct();
                if (rg >= 0 && s.router.probes >= 20) {
                    if (rl >= 1) rg = Math.max(rg, 3);
                    else if (rl >= 0.3f) rg = Math.max(rg, 2);
                }
                routerWhy = rg > speed ? pct(rl) + " of pings to your router were lost over Wi-Fi (should be none)."
                        : "Ping to your router spikes up to " + ms(s.router.p95) + " (should stay under 8 ms).";
                String sub = "spikes up to " + ms(s.router.p95) + (s.router.lost > 0 ? " · " + pct(rl) + " lost" : "");
                if (rg >= 2 && s.wifiBad < 3 && s.router.p50 <= 8) {   // the router was slow to answer, but the internet didn't suffer
                    rg = 1;
                    sub = "spikes up to " + ms(s.router.max) + ", but they didn't slow the internet (harmless)";
                }
                gRouter = rg;
                metrics.put(metric("routerPing", "Router ping (Wi-Fi link)", ms(s.router.avg), rg, "under 8 ms and steady", EXPLAIN_ROUTER, sub));
            }
            int gSig = -1;
            if (wifi && !Float.isNaN(s.signalNow)) {
                gSig = higher(s.signalNow, -50, -60, -67, -75);
                metrics.put(metric("wifi", "Wi-Fi signal", Math.round(s.signalNow) + " dBm", gSig, "stronger than -60 dBm", EXPLAIN_WIFI,
                        "weakest " + Math.round(s.signalMin) + " dBm in the last 2 minutes" + (mon.freq > 0 ? " · " + band(mon.freq) + ", channel " + channel(mon.freq) : "")));
            }
            int gDns = -1;
            String dnsWhy = "";
            if (s.dnsN > 0) {
                double failPct = 100.0 * s.dnsFail / s.dnsN;
                gDns = lower(s.dnsAvg, 20, 50, 100, 250);
                if (failPct >= 20) gDns = 4;
                else if (failPct >= 5) gDns = Math.max(gDns, 3);
                else if (s.dnsFail > 0) gDns = Math.max(gDns, 2);
                dnsWhy = s.dnsFail > 0 ? s.dnsFail + " of " + s.dnsN + " DNS lookups failed (should be none)." : "DNS lookups take " + ms(s.dnsAvg) + " (should be under 50 ms).";
                metrics.put(metric("dns", "DNS speed", ms(s.dnsAvg), gDns, "under 50 ms", EXPLAIN_DNS,
                        s.dnsFail > 0 ? s.dnsFail + " of " + s.dnsN + " lookups failed" : s.dnsN + (s.dnsN == 1 ? " lookup" : " lookups") + ", none failed"));
            }
            if (wifi && mon.linkNow > 0) {
                String st = standard(mon.std, mon.freq);
                String sub = (mon.txLink > 0 && mon.rxLink > 0 ? "sending " + mon.txLink + " · receiving " + mon.rxLink + " Mbps" : "")
                        + (st.isEmpty() ? "" : (mon.txLink > 0 && mon.rxLink > 0 ? " · " : "") + st);
                metrics.put(metric("link", "Wi-Fi link speed", mon.linkNow + " Mbps", 5, "For info: the radio speed to the router", EXPLAIN_LINK, sub));
            }
            if (!Float.isNaN(s.rxNow))
                metrics.put(metric("traffic", "This phone's traffic", mbps(s.rxNow) + " down", 5, "For info: downloads here can raise ping",
                        EXPLAIN_TRAFFIC, mbps(s.txNow) + " up"));
            updateTiles(tiles, tileMap, metrics);

            // the verdict: the worst of the numbers that matter for lag (signal and DNS only once they are poor)
            int overall = -1;
            String why = "";
            int[] gs = { gLoss, gInet, gJit, gRouter, gSig >= 3 ? gSig : -1, gDns >= 3 ? gDns : -1 };
            String[] whys = { pct(s.loss) + " of pings to the internet were lost (should be under 0.5%).",
                    "Internet ping is " + ms(s.inet.avg) + " (should be under 40 ms).",
                    "Ping jumps around by " + ms(s.inet.jitter) + " on average (should be under 8 ms).",
                    routerWhy,
                    "Wi-Fi signal is " + Math.round(s.signalNow) + " dBm (should be stronger than -60 dBm).",
                    dnsWhy };
            for (int k = 0; k < gs.length; k++) if (gs[k] > overall) { overall = gs[k]; why = whys[k]; }

            float now = ping.lastAvg(1, 5);
            bigValue.setText(Float.isNaN(now) ? "–" : now < 1 ? "<1" : String.valueOf(Math.round(now)));
            bigLabel.setText(s.offlineNow ? "no reply from the internet" : "internet ping now");
            if (s.sessionSeconds < 3) {
                setOrb(-1, true);
                headline.setText("Checking this phone's connection…");
                reason.setText("The first results appear in a few seconds.");
            } else if (s.kind == PhoneData.NONE) {
                setOrb(4, false);
                headline.setText("Not connected");
                reason.setText("This phone isn't on Wi-Fi or mobile data right now.");
            } else if (s.offlineNow) {
                setOrb(4, false);
                headline.setText("No internet right now");
                reason.setText(!wifi || !s.routerMeasured ? "Nothing answers from the internet."
                        : s.routerAnswersNow ? "Your Wi-Fi works (the router answers), but nothing gets through to the internet: the problem is the internet line or the router's connection to it."
                        : "The router doesn't answer this phone either, so the Wi-Fi link is down. Check the Wi-Fi, or restart the router.");
            } else {
                setOrb(overall, true);
                headline.setText(headlineFor(overall, wifi));
                if (overall < 0) reason.setText("Measuring…");
                else if (overall <= 1) reason.setText((wifi ? "Ping, stability, packet loss and the Wi-Fi link all look healthy." : "Ping, stability and packet loss all look healthy.")
                        + (gSig == 2 ? " The Wi-Fi signal is only okay (" + Math.round(s.signalNow) + " dBm), so walls or distance could cause spikes." : ""));
                else reason.setText(why);
            }

            nowRow.removeAllViews();
            legendKey(nowRow, Chart.COLORS[1], "Internet " + ms(ping.lastAvg(1, 5)));
            if (wifi && s.routerMeasured) legendKey(nowRow, Chart.COLORS[2], "Router " + ms(ping.lastAvg(2, 5)));
            signalCard.setVisibility(wifi ? View.VISIBLE : View.GONE);

            updateCause(s, wifi);
            updateEvents(s);

            String gwa = mon.gwAddr;
            footer.setText("Measured on this phone every second while this screen is open: pings to " + (gwa.isEmpty() ? "" : "your router (" + gwa + "), ")
                    + "1.1.1.1 and 8.8.8.8, and a DNS lookup every 5 seconds. Nothing is saved or sent anywhere."
                    + (Probe.method == 2 ? " Pings use the phone's ping tool." : Probe.method == 3 ? " This phone doesn't allow ping, so LagLens times connections instead." : ""));

            Object[] a = mon.takeAlert();
            if (a != null) {
                boolean bad = (Boolean) a[1];
                banner.setText((String) a[0]);
                banner.setBackground(rounded(bad ? CRITICAL : GOOD, dp(10), 0));
                banner.setVisibility(View.VISIBLE);
                final TextView b = banner;
                final CharSequence shown = banner.getText();
                ui.postDelayed(() -> { if (b.getText() == shown) b.setVisibility(View.GONE); }, 7000);
                if (bad && prefs.alerts()) buzz();
            }
        }

        void updateCause(PhoneData.Stats s, boolean wifi) {
            if (!wifi || !s.routerMeasured || s.sessionSeconds < 10) { causeCard.setVisibility(View.GONE); return; }
            causeCard.setVisibility(View.VISIBLE);
            segBar.removeAllViews();
            causeLegend.removeAllViews();
            if (s.bad < 3) {
                causeVerdict.setText("Nothing to blame right now");
                causeDetail.setText("No lost or slow pings in the last 2 minutes."
                        + (s.routerOnly > 0 ? " The router was slow to answer " + s.routerOnly + (s.routerOnly == 1 ? " time" : " times") + ", but the internet didn't slow down: harmless." : ""));
                segBar.setVisibility(View.GONE);
                causeLegend.setVisibility(View.GONE);
                return;
            }
            float wf = (float) s.wifiBad / s.bad, lf = (float) s.lineBad / s.bad;
            if (wf >= 0.6f) {
                causeVerdict.setText("Mostly your Wi-Fi");
                causeDetail.setText("Of " + s.bad + " laggy seconds, " + s.wifiBad + " started between this phone and the router: the Wi-Fi itself. Move closer to the router, use its 5 GHz network, or pause big downloads on other devices.");
            } else if (lf >= 0.6f) {
                causeVerdict.setText("Mostly your internet line");
                causeDetail.setText("Of " + s.bad + " laggy seconds, " + s.lineBad + " happened beyond your router while the Wi-Fi link was fine: your internet provider or the wider internet. Better Wi-Fi won't fix these.");
            } else {
                causeVerdict.setText("Both the Wi-Fi and the internet line");
                causeDetail.setText("Of " + s.bad + " laggy seconds, " + s.wifiBad + " started on the Wi-Fi and " + s.lineBad + " beyond your router.");
            }
            segBar.setVisibility(View.VISIBLE);
            causeLegend.setVisibility(View.VISIBLE);
            if (s.wifiBad > 0) {
                View w = new View(MainActivity.this);
                w.setBackground(rounded(Chart.COLORS[2], dp(4), 0));
                segBar.addView(w, new LinearLayout.LayoutParams(0, MATCH, s.wifiBad));
            }
            if (s.wifiBad > 0 && s.lineBad > 0) segBar.addView(new View(MainActivity.this), new LinearLayout.LayoutParams(dp(2), MATCH));
            if (s.lineBad > 0) {
                View l = new View(MainActivity.this);
                l.setBackground(rounded(Chart.COLORS[1], dp(4), 0));
                segBar.addView(l, new LinearLayout.LayoutParams(0, MATCH, s.lineBad));
            }
            LinearLayout r1 = row(), r2 = row();
            legendKey(r1, Chart.COLORS[2], "Wi-Fi (phone to router): " + s.wifiBad + " s");
            legendKey(r2, Chart.COLORS[1], "Internet line (beyond the router): " + s.lineBad + " s");
            causeLegend.addView(r1);
            causeLegend.addView(r2, lp(0, 4, 0, 0));
        }

        void updateEvents(PhoneData.Stats s) {
            summary.setText("Measured for " + dur(s.sessionSeconds) + "  ·  " + (s.drops == 0 ? "no drops" : s.drops + (s.drops == 1 ? " drop" : " drops"))
                    + (Float.isNaN(s.sessionLoss) ? "" : "  ·  " + pct(s.sessionLoss) + " of pings lost")
                    + (Float.isNaN(s.worst) ? "" : "  ·  worst ping " + ms(s.worst))
                    + (Float.isNaN(s.weakest) ? "" : "  ·  weakest signal " + Math.round(s.weakest) + " dBm"));
            int ec = mon.eventCount();
            if (ec == shownEvents) return;
            shownEvents = ec;
            eventsBox.removeAllViews();
            List<PhoneData.Event> list = mon.recentEvents(8);
            if (list.isEmpty()) {
                eventsBox.addView(text("Nothing went wrong so far.", 14, INK2, false));
                return;
            }
            for (PhoneData.Event e : list) {
                LinearLayout r = row();
                r.setGravity(Gravity.TOP);
                View dot = new View(MainActivity.this);
                dot.setBackground(rounded(e.level == 2 ? CRITICAL : e.level == 1 ? WARN : GOOD, dp(4), 0));
                LinearLayout.LayoutParams dl = new LinearLayout.LayoutParams(dp(8), dp(8));
                dl.topMargin = dp(6);
                dl.rightMargin = dp(10);
                r.addView(dot, dl);
                TextView when = text(clock(e.t), 13, INK2, false);
                when.setPadding(0, 0, dp(10), 0);
                r.addView(when);
                r.addView(text(e.text, 13, INK, false), new LinearLayout.LayoutParams(0, WRAP, 1));
                eventsBox.addView(r, lp(0, 0, 0, 8));
            }
        }

        void setOrb(int grade, boolean online) {
            int c = online ? gradeColor(grade) : CRITICAL;
            orb.setBackground(rounded((c & 0x00FFFFFF) | 0x33000000, dp(28), 0));
            orbIcon.setTextColor(c);
            orbIcon.setText(!online ? "✕" : grade < 0 ? "…" : grade <= 1 ? "✓" : "!");
        }

        String connection(PhoneData.Stats s) {
            switch (s.kind) {
                case PhoneData.WIFI: {
                    StringBuilder b = new StringBuilder("Wi-Fi");
                    int f = mon.freq;
                    if (f > 0) b.append("  ·  ").append(band(f)).append(", channel ").append(channel(f));
                    String st = standard(mon.std, f);
                    if (!st.isEmpty()) b.append("  ·  ").append(st);
                    if (!mon.gwAddr.isEmpty()) b.append("  ·  router ").append(mon.gwAddr);
                    return b.toString();
                }
                case PhoneData.MOBILE:
                    return "Mobile data: this phone isn't on Wi-Fi right now, so this checks the mobile connection.";
                case PhoneData.OTHER:
                    return "Connected, but not over Wi-Fi";
                default:
                    return s.sessionSeconds < 3 ? "" : "Not connected";
            }
        }
    }

    private void legendKey(LinearLayout into, int color, String label) {
        View key = new View(this);
        key.setBackgroundColor(color);
        into.addView(key, new LinearLayout.LayoutParams(dp(12), dp(3)));
        into.addView(text(" " + label + "   ", 13, INK, false));
    }

    private String clock(long epochSeconds) {
        boolean h24 = android.text.format.DateFormat.is24HourFormat(this);
        return new SimpleDateFormat(h24 ? "HH:mm:ss" : "h:mm:ss a", Locale.getDefault()).format(new Date(epochSeconds * 1000));
    }

    private void buzz() {
        try {
            @SuppressWarnings("deprecation") Vibrator v = (Vibrator) getSystemService(Context.VIBRATOR_SERVICE);
            if (v != null && v.hasVibrator()) v.vibrate(VibrationEffect.createWaveform(new long[] { 0, 180, 120, 180 }, -1));
        } catch (Exception ignored) { }
    }

    static String headlineFor(int g, boolean wifi) {
        switch (g) {
            case 0: return wifi ? "Excellent: your Wi-Fi and internet are great for gaming" : "Excellent: this connection is great for gaming";
            case 1: return "Good: fine for gaming";
            case 2: return "Okay: playable, but not perfect";
            case 3: return "Poor: you will notice lag";
            case 4: return "Very bad: expect serious lag or disconnects";
            default: return "Collecting data…";
        }
    }

    /** Same names and limits as the PC's own DNS card (web/app.js). */
    static String dnsOwner(String ip, boolean router) {
        if (router) return "Your router";
        if (ip.matches("8\\.8\\.(8\\.8|4\\.4)|2001:4860:4860:.*")) return "Google";
        if (ip.matches("1\\.[01]\\.[01]\\.[123]|2606:4700:4700:.*")) return "Cloudflare";
        if (ip.matches("(9\\.9\\.9\\.|149\\.112\\.112\\.|2620:fe:).*")) return "Quad9";
        if (ip.matches("(208\\.67\\.22[02]\\.|2620:119:).*")) return "OpenDNS";
        if (ip.matches("(94\\.140\\.1[45]\\.|2a10:50c0:).*")) return "AdGuard";
        return "Other";
    }

    static int dnsGrade(double avg, int fail, int n) {
        if (Double.isNaN(avg)) return 4;
        int g = lower(avg, 20, 50, 100, 250);
        double pct = 100.0 * fail / n;
        return pct >= 20 ? 4 : pct >= 5 ? Math.max(g, 3) : g;
    }

    static int lower(double v, double a, double b, double c, double d) {
        return Double.isNaN(v) ? -1 : v <= a ? 0 : v <= b ? 1 : v <= c ? 2 : v <= d ? 3 : 4;
    }

    static int higher(double v, double a, double b, double c, double d) {
        return Double.isNaN(v) ? -1 : v >= a ? 0 : v >= b ? 1 : v >= c ? 2 : v >= d ? 3 : 4;
    }

    static String ms(double v) {
        if (Double.isNaN(v) || v < 0) return "–";
        return v < 1 ? "<1 ms" : Math.round(v) + " ms";
    }

    static String pct(double v) {
        if (Double.isNaN(v)) return "–";
        if (v == 0) return "0%";
        if (v < 0.1) return "<0.1%";
        return v < 10 ? String.format(Locale.US, "%.1f%%", v) : Math.round(v) + "%";
    }

    static String mbps(double bytesPerSecond) {
        if (Double.isNaN(bytesPerSecond)) return "–";
        double m = bytesPerSecond * 8 / 1e6;
        return m < 0.05 ? "0 Mbps" : m < 10 ? String.format(Locale.US, "%.1f Mbps", m) : Math.round(m) + " Mbps";
    }

    static String band(int freq) { return freq >= 5925 ? "6 GHz" : freq >= 4900 ? "5 GHz" : "2.4 GHz"; }

    static int channel(int f) {
        if (f == 2484) return 14;
        if (f >= 2412 && f < 2484) return (f - 2407) / 5;
        if (f >= 5925) return (f - 5950) / 5;
        if (f >= 4900) return (f - 5000) / 5;
        return 0;
    }

    static String standard(int std, int freq) {
        switch (std) {
            case 4: return "Wi-Fi 4";
            case 5: return "Wi-Fi 5";
            case 6: return freq >= 5925 ? "Wi-Fi 6E" : "Wi-Fi 6";
            case 8: return "Wi-Fi 7";
            default: return "";
        }
    }

    static JSONObject metric(String key, String title, String text, int grade, String should, String explain, String sub) {
        JSONObject o = new JSONObject();
        try {
            o.put("key", key);
            o.put("title", title);
            o.put("text", text);
            o.put("grade", grade);
            o.put("should", should);
            o.put("explain", explain);
            o.put("sub", sub == null ? "" : sub);
        } catch (Exception ignored) { }
        return o;
    }

    // ------------------------------------------------------------------ tiles

    private final class Tile {
        final LinearLayout box = column();
        final TextView title = text("", 12, INK2, false), value = text("", 22, INK, true), should = text("", 11, INK2, false);
        final LinearLayout chipBox = row();
        String explain = "";
        int grade = -99;

        Tile() {
            box.setPadding(dp(12), dp(10), dp(12), dp(10));
            box.setBackground(rounded(SURFACE, dp(12), LINE));
            box.addView(title);
            LinearLayout r = row();
            r.addView(value, new LinearLayout.LayoutParams(0, WRAP, 1));
            r.addView(chipBox);
            box.addView(r, lp(0, 2, 0, 2));
            box.addView(should);
            box.setOnClickListener(v -> new AlertDialog.Builder(MainActivity.this, android.R.style.Theme_DeviceDefault_Dialog_Alert)
                    .setTitle(title.getText()).setMessage(explain).setPositiveButton("OK", null).show());
        }

        void set(JSONObject m) {
            title.setText(m.optString("title"));
            value.setText(m.optString("text"));
            int g = m.optInt("grade", -1);
            should.setText(g == 5 ? m.optString("should") : "Should be " + m.optString("should"));
            explain = m.optString("explain") + (m.optString("sub").isEmpty() ? "" : "\n\n" + m.optString("sub"));
            if (g != grade) {
                grade = g;
                chipBox.removeAllViews();
                chipBox.addView(chip(g));
            }
        }
    }

    private void updateTiles(GridLayout grid, Map<String, Tile> map, JSONArray metrics) {
        if (metrics == null) return;
        boolean same = map.size() == metrics.length();
        for (int i = 0; same && i < metrics.length(); i++) if (!map.containsKey(metrics.optJSONObject(i).optString("key"))) same = false;
        if (!same) {
            grid.removeAllViews();
            map.clear();
            for (int i = 0; i < metrics.length(); i++) {
                JSONObject m = metrics.optJSONObject(i);
                Tile t = new Tile();
                GridLayout.LayoutParams p = new GridLayout.LayoutParams(GridLayout.spec(GridLayout.UNDEFINED), GridLayout.spec(GridLayout.UNDEFINED, 1f));
                p.width = 0;
                p.setMargins(dp(4), dp(4), dp(4), dp(4));
                grid.addView(t.box, p);
                map.put(m.optString("key"), t);
            }
        }
        for (int i = 0; i < metrics.length(); i++) {
            JSONObject m = metrics.optJSONObject(i);
            Tile t = map.get(m.optString("key"));
            if (t != null) t.set(m);
        }
    }

    // ------------------------------------------------------------------ view helpers

    private int dp(float v) { return Math.round(v * d); }

    private TextView text(String s, float sp, int color, boolean bold) {
        TextView t = new TextView(this);
        t.setText(s);
        t.setTextSize(TypedValue.COMPLEX_UNIT_SP, sp);
        t.setTextColor(color);
        if (bold) t.setTypeface(Typeface.create("sans-serif-medium", Typeface.NORMAL));
        return t;
    }

    private LinearLayout column() {
        LinearLayout l = new LinearLayout(this);
        l.setOrientation(LinearLayout.VERTICAL);
        return l;
    }

    private LinearLayout row() {
        LinearLayout l = new LinearLayout(this);
        l.setOrientation(LinearLayout.HORIZONTAL);
        l.setGravity(Gravity.CENTER_VERTICAL);
        return l;
    }

    private GridLayout grid() {
        GridLayout g = new GridLayout(this);
        g.setColumnCount(2);
        g.setUseDefaultMargins(false);
        LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(MATCH, WRAP);
        p.setMargins(-dp(4), 0, -dp(4), dp(8));
        g.setLayoutParams(p);
        return g;
    }

    private LinearLayout card() {
        LinearLayout l = column();
        l.setBackground(rounded(SURFACE, dp(14), LINE));
        l.setPadding(dp(16), dp(14), dp(16), dp(14));
        LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(MATCH, WRAP);
        p.bottomMargin = dp(12);
        l.setLayoutParams(p);
        return l;
    }

    private TextView section(String s) {
        TextView t = text(s, 14, INK2, true);
        t.setPadding(dp(2), dp(8), 0, dp(6));
        return t;
    }

    private TextView button(String s, boolean primary) {
        TextView b = text(s, 14, primary ? 0xFF04131B : INK, true);
        b.setGravity(Gravity.CENTER);
        b.setPadding(dp(14), dp(10), dp(14), dp(10));
        b.setBackground(rounded(primary ? ACCENT : SURFACE2, dp(10), primary ? 0 : LINE));
        return b;
    }

    private View brand(String sub) {
        LinearLayout r = row();
        ImageView logo = new ImageView(this);
        logo.setImageDrawable(getDrawable(R.mipmap.ic_launcher));
        r.addView(logo, new LinearLayout.LayoutParams(dp(48), dp(48)));
        LinearLayout c = column();
        c.setPadding(dp(12), 0, 0, 0);
        c.addView(text("LagLens", 24, INK, true));
        c.addView(text(sub, 14, INK2, false));
        r.addView(c);
        return r;
    }

    private View chip(int g) {
        LinearLayout c = row();
        int color = gradeColor(g);
        c.setPadding(dp(7), dp(2), dp(9), dp(2));
        c.setBackground(rounded((color & 0x00FFFFFF) | 0x2E000000, dp(11), (color & 0x00FFFFFF) | 0x77000000));
        View dot = new View(this);
        dot.setBackground(rounded(color, dp(4), 0));
        c.addView(dot, new LinearLayout.LayoutParams(dp(7), dp(7)));
        TextView t = text(gradeLabel(g), 11, INK, true);
        t.setPadding(dp(5), 0, 0, 0);
        c.addView(t);
        return c;
    }

    private GradientDrawable rounded(int color, int radius, int stroke) {
        GradientDrawable g = new GradientDrawable();
        g.setColor(color);
        g.setCornerRadius(radius);
        if (stroke != 0) g.setStroke(Math.max(1, dp(1)), stroke);
        return g;
    }

    private LinearLayout.LayoutParams lp(int l, int t, int r, int b) {
        LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(MATCH, WRAP);
        p.setMargins(dp(l), dp(t), dp(r), dp(b));
        return p;
    }

    private void toast(String s) { Toast.makeText(this, s, Toast.LENGTH_LONG).show(); }

    static int gradeColor(int g) { return g < 0 || g == 5 ? NA : g <= 1 ? GOOD : g == 2 ? WARN : g == 3 ? SERIOUS : CRITICAL; }
    static String gradeLabel(int g) { return g == 5 ? "Info" : g < 0 ? "No data" : GRADES[Math.min(g, 4)]; }

    static float f(JSONObject o, String k) {
        if (o == null || !o.has(k) || o.isNull(k)) return Float.NaN;
        return (float) o.optDouble(k, Double.NaN);
    }

    static JSONObject find(JSONArray a, String key) {
        if (a == null) return null;
        for (int i = 0; i < a.length(); i++) {
            JSONObject m = a.optJSONObject(i);
            if (m != null && key.equals(m.optString("key"))) return m;
        }
        return null;
    }

    static String dur(long s) {
        if (s < 60) return Math.max(0, s) + " s";
        if (s < 3600) return (s / 60) + " min";
        return (s / 3600) + " h " + (s % 3600 / 60) + " min";
    }
}
