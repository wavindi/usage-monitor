// Usage logic: reads limits through the official Claude Code and Codex programs. Never touches login tokens.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace UsageWidget
{
    public enum State { Unknown, Normal, Ready, Empty }

    public class Limit
    {
        public double Used;          // percent, 0-100
        public DateTime? Reset;      // UTC
        public bool ResetUnreadable; // a reset was reported but could not be parsed
        public double Minutes;       // window length

        public Limit At(DateTime now)
        {
            if (Reset.HasValue && Reset.Value <= now) return new Limit { Minutes = Minutes };
            return this;
        }

        // The window only starts counting with the first message. Until then there is no reset time,
        // or (Codex) the reset time keeps sliding a full window ahead of now.
        public bool NotStarted(DateTime now)
        {
            if (Used > 0 || ResetUnreadable) return false;
            return !Reset.HasValue || (Reset.Value - now).TotalMinutes >= Minutes - 2;
        }
    }

    public class Usage
    {
        public Limit Short;   // 5-hour window
        public Limit Long;    // weekly window
        public bool Blocked;  // the service itself says usage is not allowed
        public DateTime ReadAt;

        public IEnumerable<Limit> Limits { get { return new[] { Short, Long }.Where(l => l != null); } }

        public bool ResetPassed(DateTime now)
        {
            return Limits.Any(l => l.Reset.HasValue && l.Reset.Value <= now);
        }

        public State StateAt(DateTime now)
        {
            if (Limits.Any(l => l.At(now).Used >= 100)) return State.Empty;
            if (Blocked && !ResetPassed(now)) return State.Empty;
            Limit main = Short ?? Long;
            if (main == null) return State.Unknown;
            return main.At(now).NotStarted(now) ? State.Ready : State.Normal;
        }

        // When usage comes back: every used-up limit has to reset first.
        public DateTime? BackAt(DateTime now)
        {
            List<Limit> full = Limits.Select(l => l.At(now)).Where(l => l.Used >= 100).ToList();
            if (full.Count == 0 || full.Any(l => !l.Reset.HasValue)) return null;
            return full.Max(l => l.Reset);
        }
    }

    public class UsageException : Exception
    {
        public bool NeedsUser; // retrying will not help until the user does something
        public UsageException(string message, bool needsUser) : base(message) { NeedsUser = needsUser; }
    }

    public static class Parse
    {
        static readonly Regex ResetTime = new Regex(
            @"resets\s+(?:([A-Z][a-z]{2})[a-z]*\s+(\d{1,2})(?:,\s*(\d{4}))?(?:,|\s+at)?\s+)?(\d{1,2})(?::(\d{2}))?\s*(am|pm)",
            RegexOptions.IgnoreCase);

        public static Usage Claude(string json, DateTime nowUtc)
        {
            string text;
            try
            {
                var root = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(json.Trim());
                text = root["result"] as string ?? "";
            }
            catch (Exception) { throw new UsageException("Can't read Claude usage", false); }

            Limit session = null, week = null;
            foreach (string line in text.Split('\n'))
            {
                if (line.StartsWith("Current session")) session = ClaudeLine(line, 300, nowUtc);
                else if (line.StartsWith("Current week (all models)")) week = ClaudeLine(line, 10080, nowUtc);
            }
            if (session == null && week == null)
            {
                if (text.Contains("Total duration") || text.IndexOf("login", StringComparison.OrdinalIgnoreCase) >= 0)
                    throw new UsageException("Sign in: run claude", true);
                throw new UsageException("Can't read Claude usage", false);
            }
            if (session == null) session = new Limit { Minutes = 300 }; // no open 5-hour window
            return new Usage { Short = session, Long = week, ReadAt = nowUtc };
        }

        static Limit ClaudeLine(string line, double minutes, DateTime nowUtc)
        {
            Match pct = Regex.Match(line, @"(\d+(?:\.\d+)?)% used");
            if (!pct.Success) return null;
            var limit = new Limit { Used = double.Parse(pct.Groups[1].Value, CultureInfo.InvariantCulture), Minutes = minutes };
            limit.Reset = ClaudeReset(line, nowUtc);
            limit.ResetUnreadable = !limit.Reset.HasValue && line.Contains("resets");
            return limit;
        }

        static DateTime? ClaudeReset(string line, DateTime nowUtc)
        {
            Match m = ResetTime.Match(line);
            if (!m.Success) return null;
            DateTime now = nowUtc.ToLocalTime();
            int hour = int.Parse(m.Groups[4].Value) % 12 + (m.Groups[6].Value.ToLowerInvariant() == "pm" ? 12 : 0);
            int minute = m.Groups[5].Success ? int.Parse(m.Groups[5].Value) : 0;
            DateTime local;
            if (m.Groups[1].Success)
            {
                int year = m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : now.Year;
                if (!DateTime.TryParseExact(m.Groups[1].Value + " " + m.Groups[2].Value + " " + year, "MMM d yyyy",
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out local)) return null;
                local = local.AddHours(hour).AddMinutes(minute);
                if (!m.Groups[3].Success && local < now.AddDays(-180)) local = local.AddYears(1); // Dec -> Jan
            }
            else
            {
                local = now.Date.AddHours(hour).AddMinutes(minute);
                if (local < now.AddMinutes(-5)) local = local.AddDays(1);
            }
            return DateTime.SpecifyKind(local, DateTimeKind.Local).ToUniversalTime();
        }

        public static Usage Codex(Dictionary<string, object> reply, DateTime nowUtc)
        {
            object error;
            if (reply.TryGetValue("error", out error))
            {
                string message = Convert.ToString(Get(error, "message"));
                bool auth = Regex.IsMatch(message, "auth|log ?in|sign ?in|401", RegexOptions.IgnoreCase);
                throw new UsageException(auth ? "Sign in to ChatGPT app" : "Can't read ChatGPT usage", auth);
            }
            object result = Get(reply, "result");
            object limits = Get(Get(result, "rateLimitsByLimitId"), "codex") ?? Get(result, "rateLimits");
            var usage = new Usage { ReadAt = nowUtc };
            foreach (string key in new[] { "primary", "secondary" })
            {
                object w = Get(limits, key);
                if (w == null || Get(w, "usedPercent") == null) continue;
                var limit = new Limit { Used = Convert.ToDouble(Get(w, "usedPercent"), CultureInfo.InvariantCulture) };
                limit.Minutes = Convert.ToDouble(Get(w, "windowDurationMins") ?? (key == "primary" ? 300 : 10080), CultureInfo.InvariantCulture);
                object reset = Get(w, "resetsAt");
                if (reset != null)
                    limit.Reset = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(Convert.ToDouble(reset, CultureInfo.InvariantCulture));
                if (limit.Minutes <= 1440) usage.Short = limit; else usage.Long = limit;
            }
            if (!usage.Limits.Any()) throw new UsageException("Can't read ChatGPT usage", false);
            usage.Blocked = Equals(Get(result, "ordinaryUsageAllowed"), false) || Get(limits, "rateLimitReachedType") != null;
            return usage;
        }

        static object Get(object o, string key)
        {
            var d = o as Dictionary<string, object>;
            object v;
            return d != null && d.TryGetValue(key, out v) ? v : null;
        }
    }

    public static class Fetch
    {
        const int TimeoutMs = 45000;

        public static Usage Claude() { return Claude(Find("claude", Path.Combine(Home, @".local\bin\claude.exe"))); }

        public static Usage Claude(string exe)
        {
            if (exe == null) throw new UsageException("Claude Code not installed", true);
            // "/usage" is a local command: it sends no message and uses none of the plan.
            using (var p = new Child(exe, "-p \"/usage\" --output-format json --no-session-persistence --strict-mcp-config --setting-sources local"))
            {
                p.CloseInput();
                var output = new StringBuilder();
                string line;
                while ((line = p.ReadLine()) != null) output.AppendLine(line);
                return Parse.Claude(output.ToString(), DateTime.UtcNow);
            }
        }

        public static Usage Codex()
        {
            string bin = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"OpenAI\Codex\bin");
            string newest = null;
            if (Directory.Exists(bin))
                newest = Directory.GetDirectories(bin).Select(d => Path.Combine(d, "codex.exe")).Where(File.Exists)
                    .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
            string exe = Find("codex", newest);
            if (exe == null) throw new UsageException("ChatGPT app not installed", true);
            using (var p = new Child(exe, "app-server"))
            {
                p.WriteLine(""); // .NET can put a byte-order mark before the first line, which Codex would reject
                p.WriteLine("{\"id\":1,\"method\":\"initialize\",\"params\":{\"clientInfo\":{\"name\":\"usage_widget\",\"title\":\"Usage Widget\",\"version\":\"1.0.0\"}}}");
                WaitFor(p, 1);
                p.WriteLine("{\"method\":\"initialized\"}");
                p.WriteLine("{\"id\":2,\"method\":\"account/rateLimits/read\"}");
                return Parse.Codex(WaitFor(p, 2), DateTime.UtcNow);
            }
        }

        static Dictionary<string, object> WaitFor(Child p, int id)
        {
            string line;
            while ((line = p.ReadLine()) != null)
            {
                Dictionary<string, object> m;
                try { m = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(line) as Dictionary<string, object>; }
                catch (ArgumentException) { continue; }
                object got;
                if (m != null && !m.ContainsKey("method") && m.TryGetValue("id", out got) && Equals(got, id)) return m;
            }
            throw new UsageException("Can't read ChatGPT usage", false);
        }

        static string Home { get { return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); } }

        static string Find(string name, string preferred)
        {
            if (preferred != null && File.Exists(preferred)) return preferred;
            string npm = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm");
            foreach (string ext in new[] { ".exe", ".cmd" }) // .cmd: installed with npm
                foreach (string dir in ((Environment.GetEnvironmentVariable("PATH") ?? "") + ";" + npm).Split(';'))
                {
                    try { string f = Path.Combine(dir.Trim(' ', '"'), name + ext); if (dir.Trim() != "" && File.Exists(f)) return f; }
                    catch (ArgumentException) { }
                }
            return null;
        }

        // Hidden child process with one overall timeout. Disposing it ends it and everything it started.
        sealed class Child : IDisposable
        {
            readonly Process process;
            readonly IntPtr job;
            readonly BlockingCollection<string> lines = new BlockingCollection<string>();
            readonly Stopwatch clock = Stopwatch.StartNew();

            public Child(string exe, string args)
            {
                if (exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase))
                {
                    args = "/d /s /c \"\"" + exe + "\" " + args + "\"";
                    exe = Path.Combine(Environment.SystemDirectory, "cmd.exe");
                }
                var info = new ProcessStartInfo(exe, args)
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
                    WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory
                };
                // Always read the signed-in plan, never an API key or another session's settings.
                foreach (string k in info.EnvironmentVariables.Keys.Cast<string>().ToList())
                {
                    string u = k.ToUpperInvariant();
                    if ((u.StartsWith("CLAUDE") && u != "CLAUDE_CONFIG_DIR") || u.StartsWith("ANTHROPIC_")) info.EnvironmentVariables.Remove(k);
                }
                process = new Process { StartInfo = info };
                process.OutputDataReceived += (s, e) => { if (e.Data == null) lines.CompleteAdding(); else lines.Add(e.Data); };
                process.ErrorDataReceived += (s, e) => { };
                job = Native.KillOnCloseJob();
                try { process.Start(); }
                catch (Win32Exception) { Native.CloseHandle(job); process.Dispose(); throw new UsageException("Can't start " + Path.GetFileName(exe), false); }
                Native.AssignProcessToJobObject(job, process.Handle);
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
            }

            public void WriteLine(string s)
            {
                byte[] b = new UTF8Encoding(false).GetBytes(s + "\n");
                process.StandardInput.BaseStream.Write(b, 0, b.Length);
                process.StandardInput.BaseStream.Flush();
            }

            public void CloseInput() { process.StandardInput.Close(); }

            public string ReadLine()
            {
                string line;
                int left = Math.Max(0, TimeoutMs - (int)clock.ElapsedMilliseconds);
                if (lines.TryTake(out line, left)) return line;
                if (lines.IsCompleted) return null;
                throw new UsageException("Usage check timed out", false);
            }

            public void Dispose() { Native.CloseHandle(job); process.Dispose(); }
        }
    }

    public static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        struct ExtendedLimits
        {
            public long ProcessTime, JobTime; public uint Flags; public UIntPtr MinSet, MaxSet;
            public uint Active; public UIntPtr Affinity; public uint Priority, Scheduling;
            public ulong Io1, Io2, Io3, Io4, Io5, Io6; public UIntPtr ProcMem, JobMem, PeakProc, PeakJob;
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObject(IntPtr attributes, string name);
        [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(IntPtr job, int kind, ref ExtendedLimits info, int size);
        [DllImport("kernel32.dll")] public static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr handle);

        public static IntPtr KillOnCloseJob()
        {
            IntPtr job = CreateJobObject(IntPtr.Zero, null);
            var info = new ExtendedLimits { Flags = 0x2000 };
            SetInformationJobObject(job, 9, ref info, Marshal.SizeOf(info));
            return job;
        }

        public delegate void WinEvent(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);
        [DllImport("user32.dll")] public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEvent callback, uint process, uint thread, uint flags);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr hwnd, int index, int value);
        [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    }
}
