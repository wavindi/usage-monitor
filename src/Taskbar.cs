// Finds the Windows taskbar and free space on it.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using Microsoft.Win32;

namespace UsageWidget
{
    public static class Taskbar
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct Box { public int Left, Top, Right, Bottom; public int Width { get { return Right - Left; } } public int Height { get { return Bottom - Top; } } }
        [StructLayout(LayoutKind.Sequential)]
        public struct Spot { public int X, Y; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out Box box);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr hwnd);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out Spot p);

        static IntPtr Bar { get { return FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Shell_TrayWnd", null); } }

        // The main taskbar, or null when it is hidden, on the side of the screen, or covered by a fullscreen app.
        public static Box? Visible()
        {
            IntPtr bar = Bar;
            Box b;
            if (bar == IntPtr.Zero || !IsWindowVisible(bar) || !GetWindowRect(bar, out b)) return null;
            int height = GetSystemMetrics(1);
            if (b.Width < b.Height || b.Top > height - b.Height / 2 || b.Bottom < b.Height / 2) return null;
            return Fullscreen(GetSystemMetrics(0), height) ? (Box?)null : b;
        }

        static bool Fullscreen(int width, int height)
        {
            IntPtr w = GetForegroundWindow();
            Box b;
            if (w == IntPtr.Zero || !GetWindowRect(w, out b)) return false;
            if (b.Left > 0 || b.Top > 0 || b.Right < width || b.Bottom < height) return false;
            const int caption = 0xC00000;
            if (IsZoomed(w) && (Native.GetWindowLong(w, -16) & caption) == caption) return false; // maximized, not fullscreen
            var name = new StringBuilder(128);
            GetClassName(w, name, name.Capacity);
            // Desktop, Start menu, search and task view also span the screen, but the taskbar stays visible.
            return !new[] { "Progman", "WorkerW", "Shell_TrayWnd", "Windows.UI.Core.CoreWindow", "XamlExplorerHostIslandWindow" }.Contains(name.ToString());
        }

        // Parts of the taskbar already used by buttons and the clock area, as left/right pairs. Slow: call off the UI thread.
        public static List<int[]> Busy()
        {
            var busy = new List<int[]>();
            IntPtr bar = Bar, tray = FindWindowEx(bar, IntPtr.Zero, "TrayNotifyWnd", null);
            Box whole, b;
            if (bar == IntPtr.Zero || !GetWindowRect(bar, out whole)) return busy;
            if (tray != IntPtr.Zero && GetWindowRect(tray, out b)) busy.Add(new[] { b.Left, whole.Right });
            var kinds = new[] { ControlType.Button, ControlType.Edit, ControlType.SplitButton, ControlType.ListItem, ControlType.MenuItem }
                .Select(t => (Condition)new PropertyCondition(AutomationElement.ControlTypeProperty, t)).ToArray();
            foreach (AutomationElement e in AutomationElement.FromHandle(bar).FindAll(TreeScope.Descendants, new OrCondition(kinds)))
            {
                System.Windows.Rect r = e.Current.BoundingRectangle;
                if (!r.IsEmpty && r.Width > 0 && r.Width < whole.Width / 2) busy.Add(new[] { (int)r.Left, (int)r.Right });
            }
            return busy;
        }

        // Free position closest to the wanted one, or null if nothing is wide enough.
        public static int? FindSpace(int left, int right, IEnumerable<int[]> busy, int width, int wanted)
        {
            int? best = null;
            int from = left;
            foreach (int[] b in busy.Concat(new[] { new[] { right, right } }).OrderBy(b => b[0]))
            {
                if (b[0] - from >= width)
                {
                    int x = Math.Max(from, Math.Min(b[0] - width, wanted));
                    if (!best.HasValue || Math.Abs(x - wanted) < Math.Abs(best.Value - wanted)) best = x;
                }
                from = Math.Max(from, b[1]);
            }
            return best;
        }

        public static bool LeftAligned
        {
            get
            {
                // Environment.OSVersion reports Windows 8 to programs without a compatibility manifest, so ask the registry.
                int build;
                int.TryParse(Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuildNumber", "") as string, out build);
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced"))
                    return build < 22000 || (k != null && Equals(k.GetValue("TaskbarAl"), 0));
            }
        }
    }
}
