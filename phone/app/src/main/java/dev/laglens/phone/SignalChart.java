package dev.laglens.phone;

import android.content.Context;
import android.graphics.Canvas;
import android.graphics.DashPathEffect;
import android.graphics.Paint;
import android.graphics.Path;
import android.view.View;

import java.util.Arrays;

/** Wi-Fi signal over the last 3 minutes, in dBm: higher (closer to 0) is better; the dashed line is "good". */
final class SignalChart extends View {
    static final int N = 180;
    static final float TOP = -30, BOTTOM = -90, GOOD = -60;
    private final float[] v = new float[N];
    private int count;
    private final Paint line = new Paint(Paint.ANTI_ALIAS_FLAG), grid = new Paint(), ref = new Paint(Paint.ANTI_ALIAS_FLAG),
            text = new Paint(Paint.ANTI_ALIAS_FLAG), halo = new Paint();
    private final Path path = new Path();
    private final float d;

    SignalChart(Context c) {
        super(c);
        d = c.getResources().getDisplayMetrics().density;
        line.setStyle(Paint.Style.STROKE);
        line.setStrokeWidth(2 * d);
        line.setStrokeJoin(Paint.Join.ROUND);
        line.setStrokeCap(Paint.Cap.ROUND);
        line.setColor(0xFF338CED);
        grid.setColor(0xFF262B37);
        grid.setStrokeWidth(1);
        ref.setStyle(Paint.Style.STROKE);
        ref.setColor(0xCC9AA1B1);
        ref.setStrokeWidth(1.5f * d);
        ref.setPathEffect(new DashPathEffect(new float[] { 6 * d, 4 * d }, 0));
        text.setColor(0xFF9AA1B1);
        text.setTextSize(11 * d);
        halo.setColor(0xE6151821);
        Arrays.fill(v, Float.NaN);
        setContentDescription("Wi-Fi signal chart");
    }

    void add(float dbm) {
        if (count == N) {
            System.arraycopy(v, 1, v, 0, N - 1);
            count = N - 1;
        }
        v[count++] = dbm;
        invalidate();
    }

    void load(float[] a, int n) {
        count = 0;
        Arrays.fill(v, Float.NaN);
        for (int k = Math.max(0, n - N); k < n; k++) v[count++] = a[k];
        invalidate();
    }

    @Override
    protected void onDraw(Canvas c) {
        int w = getWidth(), h = getHeight();
        float left = 52 * d, right = w - 6 * d, top = 8 * d, bottom = h - 6 * d;
        for (int g = 0; g <= 4; g++) {
            float val = BOTTOM + (TOP - BOTTOM) * g / 4f, y = bottom - (bottom - top) * g / 4f;
            c.drawLine(left, y, right, y, grid);
            c.drawText(Math.round(val) + " dBm", 2 * d, y + 4 * d, text);
        }
        float gy = y(GOOD, top, bottom);
        c.drawLine(left, gy, right, gy, ref);
        String label = "Good: stronger than " + Math.round(GOOD) + " dBm";
        float tw = text.measureText(label);
        c.drawRect(right - tw - 8 * d, gy - 4 * d - text.getTextSize(), right - 1 * d, gy - 1 * d, halo);
        c.drawText(label, right - tw - 4 * d, gy - 4 * d, text);

        float step = (right - left) / (N - 1);
        float x0 = right - (count - 1) * step;
        path.reset();
        boolean pen = false;
        for (int k = 0; k < count; k++) {
            float val = v[k];
            if (Float.isNaN(val)) { pen = false; continue; }
            float x = x0 + k * step, yy = y(val, top, bottom);
            if (!pen) { path.moveTo(x, yy); pen = true; } else path.lineTo(x, yy);
        }
        c.drawPath(path, line);
    }

    private static float y(float dbm, float top, float bottom) {
        float f = (Math.max(BOTTOM, Math.min(TOP, dbm)) - BOTTOM) / (TOP - BOTTOM);
        return bottom - (bottom - top) * f;
    }
}
