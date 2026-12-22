package dev.laglens.phone;

import android.content.Context;
import android.graphics.Canvas;
import android.graphics.DashPathEffect;
import android.graphics.Paint;
import android.graphics.Path;
import android.view.View;

import org.json.JSONArray;
import org.json.JSONObject;

/** Live ping chart: game server, internet and router lines, lost-ping ticks, and the "good" limits as dashed lines. */
final class Chart extends View {
    static final int N = 180;
    private final float[][] v = new float[3][N];
    private final boolean[] lost = new boolean[N];
    private int count;
    private final Paint line = new Paint(Paint.ANTI_ALIAS_FLAG), grid = new Paint(), ref = new Paint(Paint.ANTI_ALIAS_FLAG),
            text = new Paint(Paint.ANTI_ALIAS_FLAG), tick = new Paint(), halo = new Paint();
    private final Path path = new Path();
    private final float d;
    static final int[] COLORS = { 0xFF338CED, 0xFFE76624, 0xFF00A888 };

    Chart(Context c) {
        super(c);
        d = c.getResources().getDisplayMetrics().density;
        line.setStyle(Paint.Style.STROKE);
        line.setStrokeWidth(2 * d);
        line.setStrokeJoin(Paint.Join.ROUND);
        line.setStrokeCap(Paint.Cap.ROUND);
        grid.setColor(0xFF262B37);
        grid.setStrokeWidth(1);
        ref.setStyle(Paint.Style.STROKE);
        ref.setColor(0xCC9AA1B1);
        ref.setStrokeWidth(1.5f * d);
        ref.setPathEffect(new DashPathEffect(new float[] { 6 * d, 4 * d }, 0));
        text.setColor(0xFF9AA1B1);
        text.setTextSize(11 * d);
        tick.setColor(0xFFDC3C3D);
        halo.setColor(0xE6151821);   // card colour behind labels, so they stay readable over the lines
        for (float[] a : v) java.util.Arrays.fill(a, Float.NaN);
    }

    /** Replaces everything with the last points of these series (negative = not measured, NaN = lost). */
    void load(float[] game, float[] inet, float[] gw, boolean[] wasLost, int n) {
        count = 0;
        for (float[] a : v) java.util.Arrays.fill(a, Float.NaN);
        java.util.Arrays.fill(lost, false);
        for (int k = Math.max(0, n - N); k < n; k++) {
            v[0][count] = game != null ? game[k] : Float.NaN;
            v[1][count] = inet != null ? inet[k] : Float.NaN;
            v[2][count] = gw != null ? gw[k] : Float.NaN;
            lost[count] = wasLost != null && wasLost[k];
            count++;
        }
        invalidate();
    }

    void clear() {
        count = 0;
        for (float[] a : v) java.util.Arrays.fill(a, Float.NaN);
        java.util.Arrays.fill(lost, false);
        invalidate();
    }

    void add(float game, float inet, float gw, boolean wasLost) {
        if (count == N) {
            for (float[] a : v) System.arraycopy(a, 1, a, 0, N - 1);
            System.arraycopy(lost, 1, lost, 0, N - 1);
            count = N - 1;
        }
        v[0][count] = game; v[1][count] = inet; v[2][count] = gw;
        lost[count] = wasLost;
        count++;
        invalidate();
    }

    /** Fills the chart from /v1/series. */
    void seed(JSONObject s) {
        clear();
        JSONArray t = s.optJSONArray("t");
        if (t == null) return;
        JSONArray g = s.optJSONArray("game"), i = s.optJSONArray("inet"), r = s.optJSONArray("gw");
        JSONArray lg = s.optJSONArray("lg"), li = s.optJSONArray("li"), lm = s.optJSONArray("lm");
        int n = t.length();
        for (int k = Math.max(0, n - N); k < n; k++) {
            boolean l = (lg != null && lg.optInt(k) > 0) || (li != null && li.optInt(k) > 0) || (lm != null && lm.optInt(k) > 0);
            add(num(g, k), num(i, k), num(r, k), l);
        }
    }

    static float num(JSONArray a, int k) {
        if (a == null || a.isNull(k)) return Float.NaN;
        return (float) a.optDouble(k, Double.NaN);
    }

    float lastAvg(int series, int points) {
        float sum = 0; int n = 0;
        for (int k = Math.max(0, count - points); k < count; k++) {
            float x = v[series][k];
            if (x >= 0) { sum += x; n++; }
        }
        return n > 0 ? sum / n : Float.NaN;
    }

    boolean hasGame() {
        for (int k = 0; k < count; k++) if (v[0][k] >= 0) return true;
        return false;
    }

    @Override
    protected void onDraw(Canvas c) {
        int w = getWidth(), h = getHeight();
        float left = 44 * d, right = w - 6 * d, top = 8 * d, bottom = h - 6 * d;
        boolean game = hasGame();
        float max = 0;
        for (int s = 0; s < 3; s++) for (int k = 0; k < count; k++) if (v[s][k] >= 0) max = Math.max(max, v[s][k]);
        max = Math.max(max, game ? 60 : 40);
        float nice = niceMax(max * 1.12f);
        for (int g = 0; g <= 4; g++) {
            float val = nice * g / 4f, y = bottom - (bottom - top) * g / 4f;
            c.drawLine(left, y, right, y, grid);
            c.drawText(val == 0 ? "0" : Math.round(val) + " ms", 2 * d, y + 4 * d, text);
        }
        drawRef(c, 40, "Internet good below 40 ms", nice, left, right, top, bottom);
        if (game) drawRef(c, 60, "Game good below 60 ms", nice, left, right, top, bottom);
        float step = (right - left) / (N - 1);
        float x0 = right - (count - 1) * step;
        for (int k = 0; k < count; k++) {
            if (lost[k]) c.drawRect(x0 + k * step - d, bottom - 8 * d, x0 + k * step + d, bottom, tick);
        }
        for (int s = 2; s >= 0; s--) {
            line.setColor(COLORS[s]);
            path.reset();
            boolean pen = false;
            for (int k = 0; k < count; k++) {
                float val = v[s][k];
                if (Float.isNaN(val) || val < 0) { pen = false; continue; }
                float x = x0 + k * step, y = bottom - (bottom - top) * Math.min(val, nice) / nice;
                if (!pen) { path.moveTo(x, y); pen = true; } else path.lineTo(x, y);
            }
            c.drawPath(path, line);
        }
    }

    private void drawRef(Canvas c, float value, String label, float max, float l, float r, float t, float b) {
        if (value > max) return;
        float y = b - (b - t) * value / max;
        c.drawLine(l, y, r, y, ref);
        float tw = text.measureText(label);
        c.drawRect(r - tw - 8 * d, y - 4 * d - text.getTextSize(), r - 1 * d, y - 1 * d, halo);
        c.drawText(label, r - tw - 4 * d, y - 4 * d, text);
    }

    static float niceMax(float m) {
        float p = (float) Math.pow(10, Math.floor(Math.log10(Math.max(m, 1))));
        float n = m / p;
        float[] steps = { 1, 1.2f, 1.5f, 2, 2.5f, 3, 4, 5, 6, 8, 10 };
        for (float s : steps) if (n <= s + 1e-6) return s * p;
        return 10 * p;
    }
}
