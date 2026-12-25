using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using UsageWidget;

static class Tests
{
    static int failed, count;
    static void Is(string what, object got, object want)
    {
        count++;
        if (!Equals(got, want)) { failed++; Console.WriteLine("FAIL " + what + ": got " + got + ", want " + want); }
    }
    static DateTime Local(int y, int mo, int d, int h, int mi) { return new DateTime(y, mo, d, h, mi, 0, DateTimeKind.Local).ToUniversalTime(); }
    static Usage C(string text, DateTime now)
    {
        return Parse.Claude(new JavaScriptSerializer().Serialize(new Dictionary<string, object> { { "result", text } }), now);
    }
    static string Fails(Action a) { try { a(); return "no error"; } catch (UsageException e) { return e.Message + "|" + e.NeedsUser; } }
    static Usage X(string json, DateTime now) { return Parse.Codex((Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(json), now); }
    static string Codex(double u5, long r5, double uw, long rw, string extra)
    {
        return "{\"id\":2,\"result\":{" + extra + "\"rateLimits\":{\"primary\":{\"usedPercent\":" + u5 + ",\"windowDurationMins\":300,\"resetsAt\":" + r5 +
            "},\"secondary\":{\"usedPercent\":" + uw + ",\"windowDurationMins\":10080,\"resetsAt\":" + rw + "},\"rateLimitReachedType\":null}}}";
    }

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "claude") return Live(Fetch.Claude);
        if (args.Length == 2 && args[0] == "claude") return Live(() => Fetch.Claude(args[1]));
        if (args.Length == 2 && args[0] == "icon") { Icon(args[1]); return 0; }
        if (args.Length == 1 && args[0] == "codex") return Live(Fetch.Codex);

        if (args.Length == 1 && args[0] == "fullscreen") // stands in for a fullscreen app for a moment
        {
            var w = new Window { WindowStyle = WindowStyle.None, AllowsTransparency = true, Opacity = 0.02, WindowState = WindowState.Maximized, Topmost = true, ShowInTaskbar = false };
            var end = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            end.Tick += (x, e) => w.Close();
            w.Loaded += (x, e) => { w.Activate(); end.Start(); };
            return new Application().Run(w);
        }

        DateTime now = Local(2026, 12, 23, 11, 46);
        string week = "\nCurrent week (all models): 0% used \u00b7 day 2 of 7 \u00b7 resets Dec 28, 3pm (Europe/Paris)";
        Usage u = C("Hi\n\nCurrent session: 1% used \u00b7 5m of 5h \u00b7 resets Dec 23, 4:40pm (Europe/Paris)" + week, now);
        Is("claude used", u.Short.Used, 1.0);
        Is("claude reset", u.Short.Reset, Local(2026, 12, 23, 16, 40));
        Is("claude week reset", u.Long.Reset, Local(2026, 12, 28, 15, 0));
        Is("claude active is black", u.StateAt(now), State.Normal);
        Is("claude turns green at reset", u.StateAt(Local(2026, 12, 23, 16, 40)), State.Ready);
        Is("claude 0% but running is black", C("Current session: 0% used \u00b7 resets Dec 23, 4:40pm (X)" + week, now).StateAt(now), State.Normal);
        Is("claude 0% no reset is green", C("Current session: 0% used" + week, now).StateAt(now), State.Ready);
        Is("claude no session line is green", C("x" + week, now).StateAt(now), State.Ready);
        Is("claude odd reset text is not green", C("Current session: 0% used \u00b7 resets soon" + week, now).StateAt(now), State.Normal);
        u = C("Current session: 100% used \u00b7 resets 4:40pm (X)" + week, now);
        Is("claude full is red", u.StateAt(now), State.Empty);
        Is("claude time only", u.BackAt(now), Local(2026, 12, 23, 16, 40));
        u = C("Current session: 0% used\nCurrent week (all models): 100% used \u00b7 resets Dec 28, 3pm (X)", now);
        Is("week full beats green", u.StateAt(now), State.Empty);
        Is("week full back at", u.BackAt(now), Local(2026, 12, 28, 15, 0));
        DateTime late = Local(2026, 12, 31, 23, 0);
        Is("year rollover", C("Current session: 5% used \u00b7 resets Jan 1, 2am (X)" + week, late).Short.Reset, Local(2027, 1, 1, 2, 0));
        Is("past midnight", C("Current session: 5% used \u00b7 resets 2am (X)" + week, late).Short.Reset, Local(2027, 1, 1, 2, 0));
        Is("12am", C("Current session: 5% used \u00b7 resets 12am (X)" + week, late).Short.Reset, Local(2027, 1, 1, 0, 0));
        Is("12:30pm", C("Current session: 5% used \u00b7 resets Dec 23, 12:30pm (X)" + week, now).Short.Reset, Local(2026, 12, 23, 12, 30));
        Is("signed out", Fails(() => C("Estimated cost: $0\nTotal duration (API):  0s", now)), "Sign in: run claude|True");
        Is("load failure", Fails(() => C("Failed to load usage data", now)), "Can't read Claude usage|False");
        Is("garbage", Fails(() => Parse.Claude("", now)), "Can't read Claude usage|False");

        long s = (long)(now - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        Is("codex active is black", X(Codex(9, s + 9000, 57, s + 400000, ""), now).StateAt(now), State.Normal);
        Is("codex sliding window is green", X(Codex(0, s + 18000, 57, s + 400000, ""), now).StateAt(now), State.Ready);
        Is("codex 0% but running is black", X(Codex(0, s + 17000, 57, s + 400000, ""), now).StateAt(now), State.Normal);
        Is("codex full is red", X(Codex(100, s + 9000, 57, s + 400000, ""), now).StateAt(now), State.Empty);
        Is("codex both full waits for week", X(Codex(100, s + 9000, 100, s + 400000, ""), now).BackAt(now), now.AddSeconds(400000));
        Is("codex week full after 5h reset", X(Codex(100, s + 9000, 100, s + 400000, ""), now).StateAt(now.AddSeconds(9001)), State.Empty);
        u = X(Codex(40, s + 9000, 57, s + 400000, "\"ordinaryUsageAllowed\":false,"), now);
        Is("codex blocked is red", u.StateAt(now), State.Empty);
        Is("codex blocked clears at reset", u.StateAt(now.AddSeconds(9001)), State.Ready);
        Is("codex sign in", Fails(() => X("{\"id\":2,\"error\":{\"message\":\"authentication required\"}}", now)), "Sign in to ChatGPT app|True");
        Is("codex no data", Fails(() => X("{\"id\":2,\"result\":{}}", now)), "Can't read ChatGPT usage|False");
        Is("span", Look.Span(TimeSpan.FromMinutes(295)) + "," + Look.Span(TimeSpan.FromHours(123)) + "," + Look.Span(TimeSpan.FromSeconds(9)), "4h 55m,5d 3h,<1m");

        Func<int, int, string> space = (width, wanted) => Convert.ToString(Taskbar.FindSpace(0, 1920, new[] { new[] { 1551, 1920 }, new[] { 662, 1258 }, new[] { 700, 800 } }, width, wanted));
        Is("bar free on the left", space(300, 12), "12");
        Is("bar keeps a free wanted place", space(200, 1300), "1300");
        Is("bar moves off buttons, nearest side", space(200, 1200), "1258");
        Is("bar moves off the clock", space(200, 1500), "1351");
        Is("bar skips a gap that is too small", space(300, 1300), "362");
        Is("bar has no room", space(700, 0), "");

        if (args.Length == 1) Render(args[0]);
        Console.WriteLine(count - failed + "/" + count + " passed");
        return failed;
    }

    static int Live(Func<Usage> fetch)
    {
        var t = System.Diagnostics.Stopwatch.StartNew();
        Usage u = fetch();
        Console.WriteLine("5h used {0}% reset {1:HH:mm} | week used {2}% reset {3:MMM d HH:mm} | {4} | {5} ms", u.Short.Used, u.Short.Reset.HasValue ? u.Short.Reset.Value.ToLocalTime() : (DateTime?)null,
            u.Long.Used, u.Long.Reset.HasValue ? u.Long.Reset.Value.ToLocalTime() : (DateTime?)null, u.StateAt(DateTime.UtcNow), t.ElapsedMilliseconds);
        return 0;
    }

    static Usage Sample(int state)
    {
        DateTime now = DateTime.UtcNow;
        var five = new Limit { Minutes = 300 };
        if (state == 0) { five.Used = 28; five.Reset = now.AddMinutes(192.5); }
        if (state == 2) { five.Used = 100; five.Reset = now.AddMinutes(74.5); }
        return new Usage { Short = five, Long = new Limit { Used = 57, Minutes = 10080, Reset = now.AddDays(4) }, ReadAt = now };
    }

    static void Render(string file)
    {
        DateTime now = DateTime.UtcNow;
        Func<string, int, Feed> feed = (name, state) =>
        {
            Feed f = name == "Claude" ? Feed.Claude() : Feed.ChatGPT();
            if (state == 3) f.Set(null, new UsageException(name + " app not installed", true)); else f.Set(Sample(state), null);
            return f;
        };
        var states = new StackPanel();
        for (int i = 0; i < 4; i++)
        {
            Feed c = feed("Claude", i), g = feed("ChatGPT", 0);
            var p = new UsageWidget.Panel(c, g);
            p.Show(true, i != 3);
            p.Draw(now);
            states.Children.Add(p);
            var strip = new Strip(c, g) { Height = 40, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(14, 0, 14, 10) };
            strip.Show(true, true);
            strip.Draw(now);
            states.Children.Add(strip);
        }
        var all = new StackPanel { Orientation = Orientation.Horizontal, Background = Look.Fade(45, "#C9D6E8", 0, "#8796B5", 1) };
        all.Children.Add(states);
        all.Children.Add(SettingsWindow.Build(new Settings(), null, null));
        Save(all, 192, file);
    }

    static byte[] Png(FrameworkElement e, double dpi)
    {
        e.Measure(new Size(2000, 2000));
        e.Arrange(new Rect(e.DesiredSize));
        e.UpdateLayout();
        var bmp = new RenderTargetBitmap((int)Math.Round(e.ActualWidth * dpi / 96), (int)Math.Round(e.ActualHeight * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
        bmp.Render(e);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bmp));
        using (var m = new MemoryStream()) { png.Save(m); return m.ToArray(); }
    }

    static void Save(FrameworkElement e, double dpi, string file) { File.WriteAllBytes(file, Png(e, dpi)); }

    // Program icon: a small version of the panel.
    static void Icon(string file)
    {
        int[] sizes = { 16, 32, 48, 256 };
        var images = new List<byte[]>();
        foreach (int size in sizes)
        {
            var g = new Grid { Width = 64, Height = 64 };
            g.Children.Add(new Border { CornerRadius = new CornerRadius(14), Background = Look.Black });
            g.Children.Add(new Border { Width = 40, Height = 13, CornerRadius = new CornerRadius(4), Background = Look.Solid("#FF7A4F"), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(10, 16, 0, 0) });
            g.Children.Add(new Border { Width = 26, Height = 13, CornerRadius = new CornerRadius(4), Background = Look.Solid("#7C9BFF"), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(10, 35, 0, 0) });
            images.Add(Png(g, 96.0 * size / 64));
        }
        using (var w = new BinaryWriter(File.Create(file)))
        {
            w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
            int at = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                w.Write((byte)(sizes[i] % 256)); w.Write((byte)(sizes[i] % 256)); w.Write((short)0); w.Write((short)1); w.Write((short)32);
                w.Write(images[i].Length); w.Write(at); at += images[i].Length;
            }
            foreach (byte[] b in images) w.Write(b);
        }
    }
}
