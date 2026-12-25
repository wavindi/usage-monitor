// Installer and uninstaller in one file. Installs for the current user only, so it needs no administrator rights.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.Win32;

namespace UsageWidget
{
    public static class Setup
    {
        const string Name = "Usage Widget", UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\UsageWidget";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\UsageWidget");
        static readonly string App = Path.Combine(Folder, "UsageWidget.exe"), Uninstaller = Path.Combine(Folder, "Uninstall.exe");
        static readonly string DesktopLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Name + ".lnk");
        static readonly string MenuLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Name + ".lnk");
        static string Me { get { return Assembly.GetExecutingAssembly().Location; } }

        [STAThread]
        public static int Main(string[] args)
        {
            bool quiet = args.Contains("/quiet");
            try
            {
                if (args.Contains("/uninstall"))
                {
                    if (!quiet && MessageBox.Show("Remove Usage Widget from this computer?", Name, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return 1;
                    Uninstall();
                    if (!quiet) MessageBox.Show("Usage Widget was removed.", Name);
                }
                else if (quiet) Install(true, Startup.Enabled);
                else new Application().Run(new SetupWindow());
                return 0;
            }
            catch (Exception e)
            {
                if (!quiet) MessageBox.Show("Something went wrong:\n" + e.Message, Name, MessageBoxButton.OK, MessageBoxImage.Error);
                return 2;
            }
        }

        public static void Install(bool desktop, bool startup)
        {
            CloseWidget();
            Directory.CreateDirectory(Folder);
            byte[] app;
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("UsageWidget.exe"))
            using (var m = new MemoryStream()) { s.CopyTo(m); app = m.ToArray(); }
            Retry(() => File.WriteAllBytes(App, app));
            if (!string.Equals(Me, Uninstaller, StringComparison.OrdinalIgnoreCase)) Retry(() => File.Copy(Me, Uninstaller, true));
            Link(MenuLink);
            if (desktop) Link(DesktopLink); else if (PointsHere(DesktopLink)) File.Delete(DesktopLink);
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                if (startup) k.SetValue("UsageWidget", "\"" + App + "\""); else k.DeleteValue("UsageWidget", false);
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                k.SetValue("DisplayName", Name);
                k.SetValue("DisplayVersion", Assembly.GetExecutingAssembly().GetName().Version.ToString(2));
                k.SetValue("DisplayIcon", App);
                k.SetValue("InstallLocation", Folder);
                k.SetValue("UninstallString", "\"" + Uninstaller + "\" /uninstall");
                k.SetValue("QuietUninstallString", "\"" + Uninstaller + "\" /uninstall /quiet");
                k.SetValue("NoModify", 1);
                k.SetValue("NoRepair", 1);
                k.SetValue("EstimatedSize", (int)((new FileInfo(App).Length + new FileInfo(Uninstaller).Length) / 1024));
            }
            Process.Start(new ProcessStartInfo(App) { UseShellExecute = true, WorkingDirectory = Folder });
        }

        static void Uninstall()
        {
            CloseWidget();
            if (PointsHere(DesktopLink)) File.Delete(DesktopLink);
            if (PointsHere(MenuLink)) File.Delete(MenuLink);
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                string run = k.GetValue("UsageWidget") as string;
                if (run != null && run.IndexOf(App, StringComparison.OrdinalIgnoreCase) >= 0) k.DeleteValue("UsageWidget", false);
            }
            Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
            Retry(() => File.Delete(App));
            File.Delete(Path.Combine(Folder, "widget-settings.json"));
            // A running program can't delete itself, so a hidden command does it a moment later.
            // rmdir without /s only removes the folder if nothing else is in it.
            Process.Start(new ProcessStartInfo("cmd.exe", "/d /c ping -n 4 127.0.0.1 >nul & del \"" + Uninstaller + "\" & rmdir \"" + Folder + "\"")
            { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath() });
        }

        static void CloseWidget()
        {
            int session = Process.GetCurrentProcess().SessionId;
            foreach (Process p in Process.GetProcessesByName("UsageWidget").Where(p => p.SessionId == session))
            {
                try { p.Kill(); p.WaitForExit(5000); }
                catch (InvalidOperationException) { } // already closed
            }
        }

        // Windows can keep a program file locked for a moment after it closes.
        static void Retry(Action act)
        {
            for (int i = 0; ; i++)
            {
                try { act(); return; }
                catch (Exception e)
                {
                    if (i >= 20 || !(e is IOException || e is UnauthorizedAccessException)) throw;
                    Thread.Sleep(300);
                }
            }
        }

        static dynamic Open(string link)
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            return shell.CreateShortcut(link);
        }

        static void Link(string link)
        {
            dynamic l = Open(link);
            l.TargetPath = App;
            l.WorkingDirectory = Folder;
            l.Description = "Claude and ChatGPT usage left";
            l.Save();
        }

        static bool PointsHere(string link)
        {
            return File.Exists(link) && string.Equals((string)Open(link).TargetPath, App, StringComparison.OrdinalIgnoreCase);
        }
    }

    public class SetupWindow : Window
    {
        public SetupWindow()
        {
            Title = "Usage Widget Setup";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            SizeToContent = SizeToContent.WidthAndHeight;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            UseLayoutRounding = true;

            var stack = new StackPanel { Margin = new Thickness(24, 20, 24, 24), Width = 300 };
            TextBlock head = Look.Label(19, FontWeights.SemiBold, Look.Text);
            head.Text = "Install Usage Widget";
            TextBlock note = Look.Label(12, FontWeights.Normal, Look.Soft);
            note.Text = "Shows your Claude and ChatGPT usage. Claude Code and the ChatGPT app must be installed and signed in on this computer.";
            note.TextWrapping = TextWrapping.Wrap;
            note.Margin = new Thickness(0, 8, 0, 18);
            var desktop = new CheckBox { Content = "Desktop shortcut", IsChecked = true, Margin = new Thickness(0, 0, 0, 12) };
            var startup = new CheckBox { Content = "Start with Windows", IsChecked = true, Margin = new Thickness(0, 0, 0, 20) };
            var install = new Button { Content = "Install", Padding = new Thickness(8), IsDefault = true };
            var cancel = new Button { Content = "Cancel", Padding = new Thickness(8), IsCancel = true, Margin = new Thickness(0, 8, 0, 0) };
            install.Click += (s, e) =>
            {
                try { Setup.Install(desktop.IsChecked == true, startup.IsChecked == true); Close(); }
                catch (Exception x) { MessageBox.Show(this, "Could not install:\n" + x.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error); }
            };
            cancel.Click += (s, e) => Close();
            foreach (UIElement e in new UIElement[] { head, note, desktop, startup, install, cancel }) stack.Children.Add(e);

            Grid glass = Look.Glass(22, Look.Fade(65, "#22232E", 0, "#07070B", 1));
            ((Border)glass.Children[1]).Background = Look.Fade(90, "#2CFFFFFF", 0, "#00FFFFFF", 0.3);
            glass.Children.Add(stack);
            glass.Margin = new Thickness(16);
            glass.Resources = (ResourceDictionary)XamlReader.Parse(SettingsWindow.Styles);
            System.Windows.Documents.TextElement.SetFontFamily(glass, Look.Font);
            Content = glass;
            MouseLeftButtonDown += (s, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
        }
    }
}
