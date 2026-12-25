// The always-on-top widget and its settings window.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Microsoft.Win32;

[assembly: AssemblyTitle("Usage Widget")]
[assembly: AssemblyVersion("2.2.0.0")]

namespace UsageWidget
{
    public class Settings
    {
        public bool ShowClaude { get; set; }
        public bool ShowChatGPT { get; set; }
        public bool ShowWidget { get; set; }  // floating widget
        public bool ShowBar { get; set; }     // strip on the taskbar
        public double Scale { get; set; }     // floating widget size, 1 = 100%
        public int? BarLeft { get; set; }     // where the strip was dragged to, in pixels
        public double? Left { get; set; }
        public double? Top { get; set; }
        public Settings() { ShowClaude = ShowChatGPT = ShowWidget = ShowBar = true; Scale = 1; }

        static string FilePath { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "widget-settings.json"); } }

        public static Settings Load()
        {
            try { return new JavaScriptSerializer().Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings(); }
            catch (Exception) { return new Settings(); }
        }

        public void Save()
        {
            try { File.WriteAllText(FilePath, new JavaScriptSerializer().Serialize(this)); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public static class Startup
    {
        const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run", Name = "UsageWidget";
        static string Command { get { return "\"" + Assembly.GetExecutingAssembly().Location + "\""; } }

        public static bool Enabled
        {
            get { using (var k = Registry.CurrentUser.OpenSubKey(Key)) return k != null && k.GetValue(Name) != null; }
            set
            {
                using (var k = Registry.CurrentUser.CreateSubKey(Key))
                    if (value) k.SetValue(Name, Command); else k.DeleteValue(Name, false);
            }
        }
    }

    // What to show for one provider right now.
    public class View
    {
        public State State;
        public string Headline, Unit = "", Note = "", Time = "";
        public int Five;
        public int? Week;
    }

    // One provider: reads its usage every 2 minutes and turns it into a View.
    public class Feed
    {
        public readonly string Name;
        public readonly Brush Accent;
        readonly Func<Usage> fetch;
        readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
        Usage usage;
        UsageException error;
        bool busy, resetChecked;
        DateTime next = DateTime.MinValue;

        Feed(string name, Brush accent, Func<Usage> fetch) { Name = name; Accent = accent; this.fetch = fetch; }
        public static Feed Claude() { return new Feed("Claude", Look.Fade(0, "#14FF6B4A", 0, "#78FF7A4F", 1), Fetch.Claude); }
        public static Feed ChatGPT() { return new Feed("ChatGPT", Look.Fade(0, "#145B8CFF", 0, "#785F86FF", 1), Fetch.Codex); }

        public void Set(Usage u, UsageException e)
        {
            if (u != null) { usage = u; error = null; resetChecked = false; }
            else { error = e; if (e != null && e.NeedsUser) usage = null; }
        }

        public void RefreshSoon() { next = DateTime.MinValue; }

        public void Tick(DateTime now)
        {
            if (usage != null && !resetChecked && usage.ResetPassed(now)) { resetChecked = true; next = now.AddSeconds(5); }
            // Also polls if the clock was moved back.
            if (busy || (now < next && next <= now.AddMinutes(3))) return;
            busy = true;
            next = now.AddMinutes(2);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Usage u = null;
                UsageException e = null;
                try { u = fetch(); }
                catch (UsageException x) { e = x; }
                catch (Exception) { e = new UsageException("Can't read " + Name + " usage", false); }
                ui.BeginInvoke(new Action(() => { busy = false; Set(u, e); }));
            });
        }

        public View Read(DateTime now)
        {
            // Old numbers must not look current: after 15 minutes without a good read, go gray.
            bool usable = usage != null && (error == null || now - usage.ReadAt < TimeSpan.FromMinutes(15));
            var v = new View { State = usable ? usage.StateAt(now) : State.Unknown };
            if (v.State == State.Unknown)
            {
                v.Headline = error == null ? "Checking..." : error.Message;
                v.Note = error == null ? "" : "no data";
                return v;
            }
            if (usage.Short != null && usage.Long != null) v.Week = Left(usage.Long.At(now));
            if (v.State == State.Empty)
            {
                DateTime? back = usage.BackAt(now);
                v.Headline = "Nothing left";
                v.Time = back.HasValue ? Look.Span(back.Value - now) : "";
                v.Note = back.HasValue ? "back in " + v.Time : "limit reached";
            }
            else if (v.State == State.Ready)
            {
                v.Headline = "Send a message";
                v.Note = "starts timer";
            }
            else
            {
                Limit five = (usage.Short ?? usage.Long).At(now);
                v.Five = Left(five);
                v.Headline = v.Five.ToString();
                v.Unit = "% left";
                v.Time = five.Reset.HasValue ? Look.Span(five.Reset.Value - now) : "";
                v.Note = five.Reset.HasValue ? "resets " + v.Time : "";
            }
            return v;
        }

        // Rounds down so it never promises more than there is.
        static int Left(Limit l) { return (int)Math.Floor(100 - Math.Max(0, Math.Min(100, l.Used))); }
    }

    // Colored tile whose background fill is the 5-hour usage left.
    public abstract class Tile : Grid
    {
        protected readonly Feed Feed;
        readonly Border fill = new Border { HorizontalAlignment = HorizontalAlignment.Left };

        protected Tile(Feed feed, double width)
        {
            Feed = feed;
            Width = width;
            fill.Background = feed.Accent;
            Children.Add(fill);
            var gloss = new Grid();
            gloss.RowDefinitions.Add(new RowDefinition());
            gloss.RowDefinitions.Add(new RowDefinition());
            gloss.Children.Add(new Border { Background = Look.Fade(90, "#26FFFFFF", 0, "#0AFFFFFF", 1) });
            Children.Add(gloss);
        }

        public void Draw(DateTime now)
        {
            View v = Feed.Read(now);
            Background = v.State == State.Normal ? Look.Black : v.State == State.Ready ? Look.Green : v.State == State.Empty ? Look.Red : Look.Gray;
            fill.Width = v.State == State.Normal ? Width * v.Five / 100 : 0;
            Write(v);
        }

        protected abstract void Write(View v);

        protected static TextBlock Put(Grid g, TextBlock t, HorizontalAlignment h, VerticalAlignment v, double bottom)
        {
            t.HorizontalAlignment = h;
            t.VerticalAlignment = v;
            t.Margin = new Thickness(0, 0, 0, bottom);
            g.Children.Add(t);
            return t;
        }
    }

    // One provider in the floating widget. The white line is the week.
    public class Card : Tile
    {
        public const double Wide = 270;
        const double Line = Wide - 26;
        readonly Border weekFill = new Border { Background = Look.Text, CornerRadius = new CornerRadius(1.5), HorizontalAlignment = HorizontalAlignment.Left };
        readonly Grid weekLine = new Grid { Height = 3, Width = Line, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 7) };
        readonly TextBlock title = Look.Label(12, FontWeights.SemiBold, Look.Text), top = Look.Label(11, FontWeights.Normal, Look.Soft);
        readonly TextBlock main = Look.Label(25, FontWeights.SemiBold, Look.Text), week = Look.Label(11, FontWeights.Normal, Look.Soft);
        readonly Run big = new Run(), small = new Run { FontSize = 13, FontWeight = FontWeights.Normal };

        public Card(Feed feed) : base(feed, Wide)
        {
            Height = 64;
            title.Text = feed.Name;
            main.Inlines.Add(big);
            main.Inlines.Add(small);
            weekLine.Children.Add(new Border { Background = Look.Solid("#33FFFFFF"), CornerRadius = new CornerRadius(1.5) });
            weekLine.Children.Add(weekFill);
            var text = new Grid { Margin = new Thickness(13, 7, 13, 0) };
            Put(text, title, HorizontalAlignment.Left, VerticalAlignment.Top, 0);
            Put(text, top, HorizontalAlignment.Right, VerticalAlignment.Top, 0);
            Put(text, main, HorizontalAlignment.Left, VerticalAlignment.Bottom, 11);
            Put(text, week, HorizontalAlignment.Right, VerticalAlignment.Bottom, 15);
            Children.Add(text);
            Children.Add(weekLine);
        }

        protected override void Write(View v)
        {
            week.Visibility = weekLine.Visibility = v.Week.HasValue ? Visibility.Visible : Visibility.Collapsed;
            week.Text = "week " + v.Week + "% left";
            weekFill.Width = Line * (v.Week ?? 0) / 100;
            top.Text = v.Note;
            big.Text = v.Headline;
            small.Text = v.Unit;
            double size = v.State == State.Normal ? 25 : v.State == State.Unknown ? 14 : 19;
            main.FontSize = size;
            main.Margin = new Thickness(0, 0, 0, size > 20 ? 11 : size > 15 ? 13 : 16);
        }
    }

    // One provider on the taskbar.
    public class MiniCard : Tile
    {
        readonly TextBlock time = Look.Label(10, FontWeights.Normal, Look.Soft), week = Look.Label(10, FontWeights.Normal, Look.Soft);
        readonly TextBlock main = Look.Label(15, FontWeights.SemiBold, Look.Text);

        public MiniCard(Feed feed) : base(feed, 112)
        {
            var text = new Grid { Margin = new Thickness(9, 4, 9, 0) };
            Put(text, Look.Label(10.5, FontWeights.SemiBold, Look.Text), HorizontalAlignment.Left, VerticalAlignment.Top, 0).Text = feed.Name;
            Put(text, time, HorizontalAlignment.Right, VerticalAlignment.Top, 0);
            Put(text, main, HorizontalAlignment.Left, VerticalAlignment.Bottom, 3);
            Put(text, week, HorizontalAlignment.Right, VerticalAlignment.Bottom, 4);
            Children.Add(text);
        }

        protected override void Write(View v)
        {
            bool normal = v.State == State.Normal;
            time.Text = v.Time;
            main.Text = normal ? v.Headline + "%" : v.State != State.Unknown ? v.Headline : v.Note == "" ? "Checking..." : "No data";
            main.FontSize = normal ? 15 : 12;
            week.Text = normal && v.Week.HasValue ? "week " + v.Week + "%" : "";
            ToolTip = Feed.Name + ": " + v.Headline + v.Unit + (v.Note == "" ? "" : ", " + v.Note) + (v.Week.HasValue ? ", week " + v.Week + "% left" : "")
                + "\nDrag to move along the taskbar. Right-click for settings.";
        }
    }

    // Both providers in one rounded block, stacked or side by side.
    public class Pair : Grid
    {
        readonly Tile claude, chatgpt;
        readonly Border divider = new Border { Background = Look.Solid("#3C3D46") };
        readonly Border none = new Border { Background = Look.Gray, Padding = new Thickness(12, 0, 12, 0) };

        protected Pair(Tile claude, Tile chatgpt, Orientation way, double radius, bool shadow)
        {
            this.claude = claude;
            this.chatgpt = chatgpt;
            if (way == Orientation.Vertical) divider.Height = 1; else divider.Width = 1;
            TextBlock hidden = Look.Label(12, FontWeights.Normal, Look.Text);
            hidden.Text = "Right-click for settings";
            hidden.VerticalAlignment = VerticalAlignment.Center;
            hidden.Margin = new Thickness(0, 9, 0, 9);
            none.Child = hidden;
            var stack = new StackPanel { Orientation = way };
            foreach (UIElement e in new UIElement[] { claude, divider, chatgpt, none }) stack.Children.Add(e);
            stack.SizeChanged += (s, e) => stack.Clip = new RectangleGeometry(new Rect(e.NewSize), radius, radius);
            if (shadow)
                Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(radius), Background = Look.Black, CacheMode = new BitmapCache(),
                    Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 4, Direction = 270, Opacity = 0.5 }
                });
            Children.Add(stack);
            Children.Add(new Border { CornerRadius = new CornerRadius(radius), BorderThickness = new Thickness(1), BorderBrush = Look.Fade(90, "#66FFFFFF", 0, "#2AFFFFFF", 1), IsHitTestVisible = false });
        }

        public void Show(bool c, bool g)
        {
            claude.Visibility = On(c);
            chatgpt.Visibility = On(g);
            divider.Visibility = On(c && g);
            none.Visibility = On(!c && !g);
        }

        public void Draw(DateTime now) { claude.Draw(now); chatgpt.Draw(now); }

        static Visibility On(bool on) { return on ? Visibility.Visible : Visibility.Collapsed; }
    }

    public class Panel : Pair
    {
        public Panel(Feed claude, Feed chatgpt) : base(new Card(claude), new Card(chatgpt), Orientation.Vertical, 14, true) { Margin = new Thickness(14, 10, 14, 18); }
    }

    public class Strip : Pair
    {
        public Strip(Feed claude, Feed chatgpt) : base(new MiniCard(claude), new MiniCard(chatgpt), Orientation.Horizontal, 9, false) { }
    }

    // Borderless window that stays above everything and never takes focus from your app.
    public abstract class Overlay : Window
    {
        public static bool Paused; // while the settings window is open
        protected IntPtr Handle;

        protected Overlay(string title)
        {
            Title = title;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            UseLayoutRounding = true;
            SourceInitialized += (s, e) =>
            {
                Handle = new WindowInteropHelper(this).Handle;
                Native.SetWindowLong(Handle, -20, Native.GetWindowLong(Handle, -20) | 0x80 | 0x08000000); // no Alt+Tab entry, no focus
            };
        }

        public void StayOnTop()
        {
            if (Handle != IntPtr.Zero && IsVisible && !Paused) Native.SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0213);
        }

        protected double PixelsPerUnit
        {
            get { PresentationSource p = PresentationSource.FromVisual(this); return p == null ? 1 : p.CompositionTarget.TransformToDevice.M11; }
        }

        protected static Taskbar.Spot Mouse() { Taskbar.Spot p; Taskbar.GetCursorPos(out p); return p; }
    }

    // The floating widget.
    public class Widget : Overlay
    {
        public const double MinScale = 0.6, MaxScale = 2.5;
        readonly Hub hub;
        readonly Settings settings;
        readonly Panel panel;
        readonly ScaleTransform zoom = new ScaleTransform(1, 1);
        double startScale;
        int startX;

        public Widget(Hub hub) : base("Usage Widget")
        {
            this.hub = hub;
            settings = hub.Settings;
            panel = new Panel(hub.Claude, hub.ChatGPT);
            ToolTip = "Drag to move. Drag the bottom-right corner to resize. Right-click for settings.";

            var grip = new Border { Width = 20, Height = 20, Background = Brushes.Transparent, Cursor = Cursors.SizeNWSE, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
            var lines = new System.Windows.Shapes.Path { Data = Geometry.Parse("M 14,6 L 6,14 M 14,10.5 L 10.5,14"), Stroke = Look.Text, StrokeThickness = 1.5, Opacity = 0 };
            grip.Child = lines;
            panel.Children.Add(grip);
            MouseEnter += (s, e) => lines.Opacity = 0.9;
            MouseLeave += (s, e) => { if (!grip.IsMouseCaptured) lines.Opacity = 0; };
            grip.MouseLeftButtonDown += (s, e) => { startX = Mouse().X; startScale = settings.Scale; grip.CaptureMouse(); e.Handled = true; };
            grip.MouseMove += (s, e) => { if (grip.IsMouseCaptured) hub.Resize(startScale + (Mouse().X - startX) / PixelsPerUnit / Card.Wide, false); };
            grip.MouseLeftButtonUp += (s, e) => { if (grip.IsMouseCaptured) { grip.ReleaseMouseCapture(); hub.Resize(settings.Scale); e.Handled = true; } };

            var root = new Grid { LayoutTransform = zoom };
            root.Children.Add(panel);
            Content = root;
            MouseLeftButtonDown += (s, e) => { if (e.ButtonState == MouseButtonState.Pressed) { DragMove(); SavePlace(); } };
            MouseRightButtonUp += (s, e) => hub.OpenSettings();
            Loaded += (s, e) => { if (settings.Left.HasValue && settings.Top.HasValue) { Left = settings.Left.Value; Top = settings.Top.Value; KeepOnScreen(); } else ResetPlace(); };
        }

        public void Update(DateTime now)
        {
            panel.Show(settings.ShowClaude, settings.ShowChatGPT);
            panel.Draw(now);
        }

        public void ApplyScale(bool finished)
        {
            zoom.ScaleX = zoom.ScaleY = settings.Scale;
            if (!finished || !IsLoaded) return;
            // Growing must not push it off the screen.
            UpdateLayout();
            double right = SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth, bottom = SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight;
            Left = Math.Max(SystemParameters.VirtualScreenLeft, Math.Min(Left, right - ActualWidth));
            Top = Math.Max(SystemParameters.VirtualScreenTop, Math.Min(Top, bottom - ActualHeight));
            SavePlace();
        }

        public void ResetPlace()
        {
            if (!IsLoaded) { settings.Left = settings.Top = null; return; } // placed when first shown
            Rect area = SystemParameters.WorkArea;
            Left = area.Right - ActualWidth - 8;
            Top = area.Top + 8;
            SavePlace();
        }

        public void KeepOnScreen()
        {
            if (Handle != IntPtr.Zero && IsVisible && Native.MonitorFromWindow(Handle, 0) == IntPtr.Zero) ResetPlace();
        }

        void SavePlace() { settings.Left = Left; settings.Top = Top; settings.Save(); }
    }

    // The strip on the taskbar. Windows 11 has no way to put it inside, so it floats exactly over free taskbar space.
    public class BarWindow : Overlay
    {
        const int Gap = 8;
        readonly Settings settings;
        readonly Strip strip;
        List<int[]> busy;
        bool scanning, dragging;
        DateTime nextScan = DateTime.MinValue;
        int offset, x;

        public BarWindow(Hub hub) : base("Usage Widget taskbar")
        {
            settings = hub.Settings;
            strip = new Strip(hub.Claude, hub.ChatGPT);
            Content = strip;
            new WindowInteropHelper(this).EnsureHandle();
            MouseRightButtonUp += (s, e) => hub.OpenSettings();
            MouseLeftButtonDown += (s, e) => { offset = Mouse().X - x; dragging = CaptureMouse(); };
            MouseMove += (s, e) => { if (dragging) { x = Mouse().X - offset; Native.SetWindowPos(Handle, IntPtr.Zero, x, y, 0, 0, 0x0215); } };
            MouseLeftButtonUp += (s, e) => ReleaseMouseCapture();
            LostMouseCapture += (s, e) =>
            {
                if (!dragging) return;
                dragging = false;
                settings.BarLeft = x;
                settings.Save();
                Update(DateTime.UtcNow);
            };
        }
        int y;

        public void Rescan() { nextScan = DateTime.MinValue; }

        public void Update(DateTime now)
        {
            if (dragging) return;
            Taskbar.Box? bar = settings.ShowBar ? Taskbar.Visible() : null;
            if (bar.HasValue && !scanning && (now >= nextScan || nextScan > now.AddMinutes(1))) Scan(now);
            if (!bar.HasValue || busy == null) { Hide(); return; }
            strip.Show(settings.ShowClaude, settings.ShowChatGPT);
            strip.Draw(now);
            strip.Height = Math.Max(24, bar.Value.Height / PixelsPerUnit - 8);
            strip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            int width = (int)Math.Ceiling(strip.DesiredSize.Width * PixelsPerUnit);
            int wanted = settings.BarLeft ?? (Taskbar.LeftAligned ? bar.Value.Right : bar.Value.Left);
            int? place = Taskbar.FindSpace(bar.Value.Left, bar.Value.Right, busy, width + 2 * Gap, wanted - Gap);
            if (!place.HasValue) { Hide(); return; }
            x = place.Value + Gap;
            y = bar.Value.Top + (bar.Value.Height - (int)Math.Round(strip.Height * PixelsPerUnit)) / 2;
            if (!IsVisible) Show();
            Native.SetWindowPos(Handle, IntPtr.Zero, x, y, 0, 0, 0x0215);
        }

        void Scan(DateTime now)
        {
            scanning = true;
            nextScan = now.AddSeconds(10);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                List<int[]> found = null;
                try { found = Taskbar.Busy(); }
                catch (Exception) { } // taskbar restarting: keep the last known layout
                Dispatcher.BeginInvoke(new Action(() => { scanning = false; if (found != null && found.Count > 0) busy = found; }));
            });
        }
    }

    // Ties the usage feeds, both displays and the settings together.
    public class Hub
    {
        public readonly Settings Settings;
        public readonly Feed Claude = Feed.Claude(), ChatGPT = Feed.ChatGPT();
        public event Action Resized;
        readonly Widget widget;
        readonly BarWindow bar;
        readonly Native.WinEvent onForeground; // kept in a field so it is not garbage collected
        SettingsWindow open;

        public Hub(Settings settings)
        {
            Settings = settings;
            Settings.Scale = Limit(Settings.Scale);
            widget = new Widget(this);
            bar = new BarWindow(this);
            widget.ApplyScale(false);
            onForeground = (a, b, c, d, e, f, g) => { bar.Update(DateTime.UtcNow); StayOnTop(); };
            Native.SetWinEventHook(3, 3, IntPtr.Zero, onForeground, 0, 0, 0);
            SystemEvents.DisplaySettingsChanged += (s, e) => widget.Dispatcher.BeginInvoke(new Action(() => { widget.KeepOnScreen(); bar.Rescan(); }));
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += (s, e) => Tick();
            timer.Start();
            Apply();
        }

        void Tick()
        {
            DateTime now = DateTime.UtcNow;
            if (Settings.ShowClaude) Claude.Tick(now);
            if (Settings.ShowChatGPT) ChatGPT.Tick(now);
            widget.Update(now);
            bar.Update(now);
            StayOnTop();
        }

        void StayOnTop() { widget.StayOnTop(); bar.StayOnTop(); }

        public void Apply()
        {
            Settings.Save();
            widget.Update(DateTime.UtcNow);
            if (Settings.ShowWidget) widget.Show(); else widget.Hide();
            Tick();
        }

        static double Limit(double scale) { return Math.Max(Widget.MinScale, Math.Min(Widget.MaxScale, scale)); }

        public void Resize(double scale, bool finished = true)
        {
            Settings.Scale = Limit(Math.Round(scale, 2));
            widget.ApplyScale(finished);
            if (finished) Settings.Save();
            if (Resized != null) Resized();
        }

        public void Refresh() { Claude.RefreshSoon(); ChatGPT.RefreshSoon(); }

        public void ResetPlaces()
        {
            widget.ResetPlace();
            Settings.BarLeft = null;
            Settings.Save();
            bar.Rescan();
        }

        public void OpenSettings()
        {
            if (open == null)
            {
                open = new SettingsWindow(this);
                open.Closed += (s, e) => { open = null; Overlay.Paused = false; Resized = null; };
                Overlay.Paused = true;
                open.Show();
            }
            open.Activate();
        }
    }

    public class SettingsWindow : Window
    {
        public const string Styles = @"<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
<Style TargetType='CheckBox'><Setter Property='Foreground' Value='White'/><Setter Property='FontSize' Value='14'/><Setter Property='Cursor' Value='Hand'/>
<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='CheckBox'><DockPanel Background='Transparent'>
<Grid DockPanel.Dock='Right' Width='42' Height='23'>
<Border x:Name='track' CornerRadius='11.5' Background='#33FFFFFF' BorderBrush='#55FFFFFF' BorderThickness='1'/>
<Ellipse x:Name='knob' Width='17' Height='17' HorizontalAlignment='Left' Margin='3,0' Fill='White'/></Grid>
<ContentPresenter VerticalAlignment='Center'/></DockPanel>
<ControlTemplate.Triggers><Trigger Property='IsChecked' Value='True'><Setter TargetName='knob' Property='HorizontalAlignment' Value='Right'/>
<Setter TargetName='track' Property='Background'><Setter.Value><LinearGradientBrush EndPoint='1,0'><GradientStop Color='#5CC8FF'/><GradientStop Color='#7A6BFF' Offset='1'/></LinearGradientBrush></Setter.Value></Setter></Trigger>
<Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='track' Property='BorderBrush' Value='White'/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>
<Style TargetType='Button'><Setter Property='Foreground' Value='White'/><Setter Property='FontSize' Value='12.5'/><Setter Property='Cursor' Value='Hand'/>
<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Button'><Border x:Name='b' CornerRadius='10' Padding='{TemplateBinding Padding}' BorderThickness='1' BorderBrush='#44FFFFFF' Background='#1FFFFFFF'>
<ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/></Border>
<ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='Background' Value='#40FFFFFF'/></Trigger>
<Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='b' Property='BorderBrush' Value='White'/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style></ResourceDictionary>";

        public SettingsWindow(Hub hub)
        {
            Title = "Usage Widget settings";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            SizeToContent = SizeToContent.WidthAndHeight;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Topmost = true;
            UseLayoutRounding = true;
            Content = Build(hub.Settings, hub, Close);
            MouseLeftButtonDown += (s, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
            KeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };
        }

        public static FrameworkElement Build(Settings settings, Hub hub, Action close)
        {
            var stack = new StackPanel { Margin = new Thickness(22, 16, 22, 22), Width = 276 };
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
            Button x = Push("Close", close);
            DockPanel.SetDock(x, Dock.Right);
            head.Children.Add(x);
            TextBlock name = Look.Label(17, FontWeights.SemiBold, Look.Text);
            name.Text = "Usage Widget";
            name.VerticalAlignment = VerticalAlignment.Center;
            head.Children.Add(name);
            stack.Children.Add(head);
            stack.Children.Add(Check("Show Claude", settings.ShowClaude, on => { settings.ShowClaude = on; hub.Apply(); }));
            stack.Children.Add(Check("Show ChatGPT", settings.ShowChatGPT, on => { settings.ShowChatGPT = on; hub.Apply(); }));
            CheckBox floating = null, bar = null;
            // One of the two always stays on, so there is always something to right-click.
            floating = Check("Floating widget", settings.ShowWidget, on => { settings.ShowWidget = on; hub.Apply(); if (!on) bar.IsChecked = true; });
            bar = Check("Show on taskbar", settings.ShowBar, on => { settings.ShowBar = on; hub.Apply(); if (!on) floating.IsChecked = true; });
            stack.Children.Add(floating);
            stack.Children.Add(bar);
            stack.Children.Add(SizeRow(settings, hub));
            stack.Children.Add(Check("Start with Windows", Startup.Enabled, on => Startup.Enabled = on));
            stack.Children.Add(Key("#08090D", "Usage left, timer running"));
            stack.Children.Add(Key("#0B8A43", "Send a message to start the timer"));
            stack.Children.Add(Key("#B8231A", "No usage left"));
            stack.Children.Add(Key("#4A4B57", "Can't read usage right now"));
            var buttons = new UniformGrid { Rows = 1, Margin = new Thickness(-4, 18, -4, 0) };
            buttons.Children.Add(Push("Refresh", () => hub.Refresh()));
            buttons.Children.Add(Push("Reset place", () => hub.ResetPlaces()));
            buttons.Children.Add(Push("Quit", () => Application.Current.Shutdown()));
            stack.Children.Add(buttons);

            Grid glass = Look.Glass(22, Look.Fade(65, "#22232E", 0, "#07070B", 1));
            ((Border)glass.Children[1]).Background = Look.Fade(90, "#2CFFFFFF", 0, "#00FFFFFF", 0.3);
            glass.Children.Add(stack);
            glass.Margin = new Thickness(16);
            glass.Resources = (ResourceDictionary)XamlReader.Parse(Styles);
            TextElement.SetFontFamily(glass, Look.Font);
            return glass;
        }

        static UIElement SizeRow(Settings settings, Hub hub)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
            TextBlock label = Look.Label(14, FontWeights.Normal, Look.Text), value = Look.Label(14, FontWeights.Normal, Look.Text);
            label.Text = "Widget size";
            label.VerticalAlignment = value.VerticalAlignment = VerticalAlignment.Center;
            value.Width = 46;
            value.TextAlignment = TextAlignment.Center;
            Action show = () => value.Text = Math.Round(settings.Scale * 100) + "%";
            Button less = Push("-", () => hub.Resize(settings.Scale - 0.1)), more = Push("+", () => hub.Resize(settings.Scale + 0.1));
            System.Windows.Automation.AutomationProperties.SetName(less, "Smaller");
            System.Windows.Automation.AutomationProperties.SetName(more, "Bigger");
            less.Width = more.Width = 32;
            less.Margin = more.Margin = new Thickness(0);
            if (hub != null) hub.Resized += show;
            show();
            foreach (FrameworkElement e in new FrameworkElement[] { more, value, less }) { DockPanel.SetDock(e, Dock.Right); row.Children.Add(e); }
            row.Children.Add(label);
            return row;
        }

        static CheckBox Check(string text, bool on, Action<bool> changed)
        {
            var box = new CheckBox { Content = text, IsChecked = on, Margin = new Thickness(0, 0, 0, 12) };
            box.Checked += (s, e) => changed(true);
            box.Unchecked += (s, e) => changed(false);
            return box;
        }

        static UIElement Key(string color, string text)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            row.Children.Add(new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(5), Background = Look.Solid(color), BorderBrush = Look.Solid("#77FFFFFF"), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 9, 0) });
            TextBlock t = Look.Label(12, FontWeights.Normal, Look.Soft);
            t.Text = text;
            row.Children.Add(t);
            return row;
        }

        static Button Push(string text, Action act)
        {
            var b = new Button { Content = text, Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(4, 0, 4, 0) };
            b.Click += (s, e) => act();
            return b;
        }
    }

    public static class Program
    {
        [STAThread]
        public static void Main()
        {
            bool first;
            const string id = "UsageWidget";
            using (new Mutex(true, id + "Mutex", out first))
            using (var show = new EventWaitHandle(false, EventResetMode.AutoReset, id + "Show"))
            {
                if (!first) { show.Set(); return; } // already running: open its settings instead
                if (Startup.Enabled) Startup.Enabled = true; // keeps the path right if the folder moved
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                var hub = new Hub(Settings.Load());
                ThreadPool.RegisterWaitForSingleObject(show, (s, t) => app.Dispatcher.BeginInvoke(new Action(hub.OpenSettings)), null, -1, false);
                app.Run();
            }
        }
    }
}
