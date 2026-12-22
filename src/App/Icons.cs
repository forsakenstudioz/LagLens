using System.Drawing.Drawing2D;

namespace LagLens;

internal static class Icons
{
    static Icon? _app;
    static readonly Dictionary<int, Icon> Cache = new();

    public static Icon App
    {
        get
        {
            if (_app != null) return _app;
            using var s = typeof(Icons).Assembly.GetManifestResourceStream("LagLens.ico");
            _app = s != null ? new Icon(s) : SystemIcons.Application;
            return _app;
        }
    }

    public static Color GradeColor(int grade) => grade switch
    {
        0 => Color.FromArgb(46, 204, 113),
        1 => Color.FromArgb(139, 212, 80),
        2 => Color.FromArgb(241, 196, 15),
        3 => Color.FromArgb(255, 140, 66),
        4 => Color.FromArgb(255, 77, 79),
        _ => Color.FromArgb(138, 147, 166),
    };

    /// <summary>Tray icon: a dot in the verdict colour with a pulse line.</summary>
    public static Icon Status(int grade, bool offline)
    {
        int key = offline ? 99 : grade;
        lock (Cache)
        {
            if (Cache.TryGetValue(key, out var cached)) return cached;
            int size = Math.Max(16, SystemInformation.SmallIconSize.Width);
            using var bmp = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);
                float k = size / 32f;
                var c = offline ? Color.FromArgb(255, 77, 79) : GradeColor(grade);
                using (var b = new SolidBrush(c)) g.FillEllipse(b, 1 * k, 1 * k, 30 * k, 30 * k);
                using (var edge = new Pen(Color.FromArgb(170, 10, 14, 22), Math.Max(1f, 1.2f * k))) g.DrawEllipse(edge, 1 * k, 1 * k, 30 * k, 30 * k);
                using var pen = new Pen(Color.FromArgb(18, 24, 34), Math.Max(1.6f, 3.2f * k))
                {
                    LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round,
                };
                if (offline)
                {
                    g.DrawLine(pen, 10 * k, 10 * k, 22 * k, 22 * k);
                    g.DrawLine(pen, 22 * k, 10 * k, 10 * k, 22 * k);
                }
                else
                {
                    PointF[] pts =
                    {
                        new(5 * k, 16.5f * k), new(10.5f * k, 16.5f * k), new(13 * k, 9 * k), new(17 * k, 24 * k),
                        new(20 * k, 12.5f * k), new(22 * k, 16.5f * k), new(27 * k, 16.5f * k),
                    };
                    g.DrawLines(pen, pts);
                }
            }
            var h = bmp.GetHicon();
            Icon icon;
            using (var tmp = Icon.FromHandle(h)) icon = (Icon)tmp.Clone();
            Native.DestroyIcon(h);
            Cache[key] = icon;
            return icon;
        }
    }
}
