using System.Text;

namespace LagLens;

/// <summary>"--selftest-input": feeds made-up timings through the input maths and lists the real devices → selftest-input.txt.</summary>
internal static class InputSim
{
    public static int Run()
    {
        var sb = new StringBuilder();
        int bad = 0;
        void Check(string what, bool ok, string got) { if (!ok) bad++; sb.AppendLine($"{(ok ? "PASS" : "FAIL")}  {what}: {got}"); }
        var rnd = new Random(1);
        InputStats Move(double hz, int n, double jitter, int lateEvery = 0, int slowFrom = int.MaxValue)
        {
            var s = new InputStats();
            double t = 1000;
            for (int i = 0; i < n; i++)
            {
                bool slow = i >= slowFrom;
                t += 1000 / hz * (slow ? 5 : 1) + (lateEvery > 0 && i % lateEvery == 0 ? 6 : 0);
                s.Motion(t + rnd.NextDouble() * jitter, slow ? 1 : 12);
            }
            return s;
        }
        foreach (int hz in new[] { 125, 500, 1000, 4000, 8000 })
        {
            var s = Move(hz, hz * 3, 0.1 * 1000 / hz);
            Check($"{hz} Hz mouse", InputStats.Nominal(s.Rate) == hz && s.LatePct == 0, $"rate {s.Rate:0.0}, late {s.LatePct:0.00}%");
        }
        var mix = Move(1000, 4000, 0.1, 0, 2500);
        Check("slow movement is not counted as late or as a low rate", InputStats.Nominal(mix.Rate) == 1000 && mix.LatePct == 0, $"rate {mix.Rate:0.0}, late {mix.LatePct:0.00}%");
        var skips = new InputStats();
        double st = 1000;
        for (int i = 0; i < 5000; i++) skips.Motion(st += rnd.NextDouble() < 0.13 ? 2 : 1, 12);
        Check("1000 Hz with 13% skipped reports (as measured on a real mouse) is 1000", InputStats.Nominal(skips.Rate) == 1000, $"rate {skips.Rate:0.0}");
        var late = Move(1000, 5000, 0.1, 50);
        Check("2% late reports are found", late.LatePct is > 1.5 and < 2.5, $"late {late.LatePct:0.00}%");

        MetricResult Rate(double hz, double pollMs) =>
            InputMonitor.Metrics(new InputDevice { Kind = "mouse", Link = "USB", PollMs = pollMs }, Move(hz, (int)hz * 3, 0.1)).First(x => x.Title == "Report rate");
        Check("1000 Hz mouse is Excellent, 125 Hz mouse is Poor", Rate(1000, 1).Grade == 0 && Rate(125, 8).Grade == 3, $"{Rate(1000, 1).Grade}, {Rate(125, 8).Grade}");
        Check("125 on a 1000 Hz USB connection is Poor and points to the setting", Rate(125, 1).Grade == 3 && Rate(125, 1).Sub.Contains("polling rate"), $"{Rate(125, 1).Grade}: {Rate(125, 1).Sub}");
        var wait = InputMonitor.Metrics(new InputDevice { Kind = "mouse", Link = "USB", PollMs = 1 }, Move(125, 400, 0.1)).First(x => x.Title.StartsWith("Added wait"));
        Check("its added wait uses the measured rate", wait.Grade == 3 && wait.Text == "4 ms", $"{wait.Text}, grade {wait.Grade}");
        var uneven = Move(125, 1500, 7.5);
        Check("unevenly arriving 125 Hz is still 125", InputStats.Nominal(uneven.Rate) == 125, $"rate {uneven.Rate:0.0}");

        var k = new InputStats();
        k.Key(1000, 1, true); k.Key(1500, 1, true); k.Key(1530, 1, true);   // auto-repeat of a held key
        k.Key(1600, 1, false);
        Check("held key counts once", k.Presses == 1 && k.Chatter == 0, $"{k.Presses} presses");
        k.Key(1612, 1, true); k.Key(1680, 1, false);
        Check("double press by itself is found", k.Chatter == 1, $"{k.Chatter}");
        k.Key(1800, 1, true); k.Key(1801, 2, true); k.Key(1802, 3, true);
        Check("different keys are not chatter; held together counted", k.Chatter == 1 && k.MaxHeld == 3, $"chatter {k.Chatter}, held {k.MaxHeld}");

        var c = new CompareTest();
        for (int i = 0; i < 30; i++)
        {
            double t = 1000 * (i + 1), push = (rnd.NextDouble() - 0.5) * 6;
            if (i % 5 == 4) { c.Key(t); continue; }                         // a press that only hit the key
            c.Button(t); c.Key(t + 12 + push);
        }
        var (med, margin) = c.Result();
        Check("keyboard 12 ms slower than mouse", c.Diffs.Count == 24 && Math.Abs(med - 12) < 2 && margin < 3, $"{med:0.0} ± {margin:0.0} ms from {c.Diffs.Count}");

        byte[] cfg = { 9, 2, 59, 0, 2, 1, 0, 0xA0, 50, 9, 4, 0, 0, 1, 3, 1, 1, 0, 9, 0x21, 0x11, 1, 0, 1, 0x22, 63, 0, 7, 5, 0x81, 3, 8, 0, 1,
                       9, 4, 1, 0, 1, 3, 0, 0, 0, 9, 0x21, 0x11, 1, 0, 1, 0x22, 63, 0, 7, 5, 0x82, 3, 8, 0, 10 };
        double P(int i, int sp) => InputDevices.PollFromDescriptor(cfg, i, sp);
        Check("USB descriptor: 1 ms, 10 ms asked = 8 ms polled, high speed 0.125 ms", P(0, 1) == 1 && P(1, 1) == 8 && P(0, 2) == 0.125, $"{P(0, 1)}, {P(1, 1)}, {P(0, 2)}");

        sb.AppendLine().AppendLine("Devices on this PC:");
        foreach (var d in InputDevices.List())
            sb.AppendLine($"  {(d.Main ? "*" : " ")} {d.Kind,-10} {d.Link,-9} poll {d.PollMs} ms  [{d.Key}] {d.Name} ({d.Handles.Count} parts)");
        sb.AppendLine($"mouse settings: {InputSettings.Mouse()}, filter keys: {InputSettings.FilterKeys()}, audio: {InputSettings.Audio()}");
        sb.AppendLine(bad == 0 ? "ALL PASS" : $"{bad} FAILED");
        File.WriteAllText(Path.Combine(AppPaths.DataDir, "selftest-input.txt"), sb.ToString());
        return bad == 0 ? 0 : 1;
    }
}
