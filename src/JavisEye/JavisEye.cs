// JavisEye.cs - JAVIS continuous local screen-watching daemon (Windows, .NET Framework 4.x, C# 5)
// Build: run .\build.ps1 from the repository root (JavisEye.cs + DxgiCapture.cs).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Automation;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("JAVIS Eye")]
[assembly: System.Reflection.AssemblyProduct("JAVIS Eye")]

namespace JavisEye
{
    internal static class Native
    {
        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left, Top, Right, Bottom;
        }

        public const int GWL_EXSTYLE = -20;
        public const int WS_EX_TOOLWINDOW = 0x00000080;
        public const int DWMWA_CLOAKED = 14;
        public const int SRCCOPY = 0x00CC0020;
        public const int COLORONCOLOR = 3;
        public const int HALFTONE = 4;
        public const int ATTACH_PARENT_PROCESS = -1;

        [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, StringBuilder sb, int max);
        [DllImport("user32.dll")] public static extern int GetWindowTextLength(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hWnd, int idx);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int val, int size);
        [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll")] public static extern int SetStretchBltMode(IntPtr hdc, int mode);
        [DllImport("gdi32.dll")] public static extern bool StretchBlt(
            IntPtr hdcDest, int xDest, int yDest, int wDest, int hDest,
            IntPtr hdcSrc, int xSrc, int ySrc, int wSrc, int hSrc, int rop);
        [DllImport("kernel32.dll")] public static extern bool AttachConsole(int dwProcessId);

        public static string WindowTitle(IntPtr h)
        {
            if (h == IntPtr.Zero) return "";
            int len = GetWindowTextLength(h);
            if (len <= 0) return "";
            StringBuilder sb = new StringBuilder(len + 1);
            GetWindowText(h, sb, sb.Capacity);
            return sb.ToString();
        }
    }

    internal sealed class WinInfo
    {
        public IntPtr Hwnd;
        public uint Pid;
        public string Title;
        public int X, Y, W, H;
        public bool Active;
    }

    internal sealed class CtrlInfo
    {
        public string Name;
        public string Type;
        public int Cx, Cy, W, H;
    }

    internal sealed class WatchRule
    {
        public string Id;
        public bool Enabled;
        public string TitleContains;
        public string ControlTextContains;
        public double MinChangePct;
        public string Cmd;
        public int CooldownSec;
        public bool OneShot;
        public long LastFiredMs;
    }

    internal static class Program
    {
        private const string MutexNameGlobal = "Global\\JavisEyeSingleton";
        private const string MutexNameLocal = "Local\\JavisEyeSingleton";
        private const string StopEventNameGlobal = "Global\\JavisEyeStopEvent";
        private const string StopEventNameLocal = "Local\\JavisEyeStopEvent";

        private const int TickMs = 280;
        private static uint DxgiTimeoutMs = 80;
        private static int CustomIntervalMs = 0;
        private const int DxgiUpdateThrottleMs = 40;
        private const int UiaRefreshMs = 1200;
        private const int FullUpdateThrottleMs = 900;
        private const int HeartbeatWriteMs = 10000;
        private const int ThumbW = 96;
        private const int ThumbH = 60;
        private const double ChangeThresholdPct = 0.8;

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly HashSet<string> InteractiveTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Button", "Edit", "Document", "Hyperlink", "MenuItem", "ListItem", "TabItem",
            "CheckBox", "RadioButton", "ComboBox", "Slider", "TreeItem", "DataItem", "SplitButton"
        };

        private static string BaseDir;
        private static string StatePath;
        private static string ImagePath;
        private static string WatchPath;
        private static string LogPath;
        private static string WebhookUrlPath;
        private static string WebhookSecretPath;

        private static readonly object LogLock = new object();
        private static readonly object WebhookLock = new object();
        private static readonly Dictionary<string, long> RuleLastFired = new Dictionary<string, long>(StringComparer.Ordinal);
        private static List<WatchRule> CachedRules = new List<WatchRule>();
        private static DateTime CachedRulesMtime = DateTime.MinValue;
        private static bool CachedRulesWrapped = false;

        [STAThread]
        private static int Main(string[] args)
        {
            EnableDpiAwareness();

            BaseDir = Path.GetDirectoryName(Application.ExecutablePath);
            StatePath = Path.Combine(BaseDir, "eye-state.json");
            ImagePath = Path.Combine(BaseDir, "eye-latest.jpg");
            WatchPath = Path.Combine(BaseDir, "eye-watch.json");
            LogPath = Path.Combine(BaseDir, "javis-eye.log");
            WebhookUrlPath = Path.Combine(BaseDir, "webhook.url");
            WebhookSecretPath = Path.Combine(BaseDir, "webhook.secret");

            string cmd = (args != null && args.Length > 0) ? (args[0] ?? "").Trim().ToLowerInvariant() : "";
            if (cmd == "--stop" || cmd == "stop")
            {
                TryAttachConsole();
                return DoStop();
            }
            if (cmd == "--status" || cmd == "status")
            {
                TryAttachConsole();
                return DoStatus();
            }

            if (cmd == "--help" || cmd == "-h" || cmd == "help" || cmd == "/?")
            {
                TryAttachConsole();
                PrintHelp();
                return 0;
            }

            try
            {
                string interval = Environment.GetEnvironmentVariable("JAVIS_EYE_INTERVAL_MS");
                string cliInterval = null;
                if (args != null)
                {
                    for (int i = 0; i < args.Length; i++)
                    {
                        string arg = (args[i] ?? "").Trim();
                        if (string.Equals(arg, "--interval-ms", StringComparison.OrdinalIgnoreCase))
                        {
                            if (i + 1 >= args.Length) throw new ArgumentException("--interval-ms requires a value.");
                            cliInterval = args[++i];
                        }
                        else if (arg.StartsWith("--interval-ms=", StringComparison.OrdinalIgnoreCase))
                        {
                            cliInterval = arg.Substring("--interval-ms=".Length);
                        }
                        else if (!(i == 0 && (string.Equals(arg, "start", StringComparison.OrdinalIgnoreCase) ||
                                             string.Equals(arg, "--start", StringComparison.OrdinalIgnoreCase))))
                        {
                            throw new ArgumentException("Unknown argument: " + arg);
                        }
                    }
                }
                if (cliInterval != null) interval = cliInterval;
                if (cliInterval != null || !string.IsNullOrEmpty(interval))
                {
                    int value;
                    if (!int.TryParse(interval, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) || value < 1 || value > 60000)
                        throw new ArgumentException("--interval-ms / JAVIS_EYE_INTERVAL_MS must be an integer between 1 and 60000.");
                    CustomIntervalMs = value;
                    DxgiTimeoutMs = (uint)Math.Min(80, value);
                }
            }
            catch (ArgumentException ex)
            {
                TryAttachConsole();
                Log("argument error: " + ex.Message);
                try
                {
                    Console.WriteLine(new JavaScriptSerializer().Serialize(new Dictionary<string, object> {
                        { "ok", false }, { "error", ex.Message }
                    }));
                    PrintHelp();
                }
                catch { }
                return 2;
            }

            return RunDaemon();
        }

        private static void PrintHelp()
        {
            try
            {
                Console.WriteLine("javis-eye - continuous DXGI screen perception daemon");
                Console.WriteLine("  javis-eye [start] [--interval-ms <1..60000>]");
                Console.WriteLine("  javis-eye --status");
                Console.WriteLine("  javis-eye --stop");
                Console.WriteLine("  javis-eye --help");
                Console.WriteLine("Environment: JAVIS_EYE_INTERVAL_MS (overridden by --interval-ms).");
                Console.WriteLine("Default: DXGI wait 80 ms; minimum interval after changed frames 16 ms.");
                Console.WriteLine("Runtime data and optional webhook configuration are stored next to the executable.");
            }
            catch { }
        }

        private static void TryAttachConsole()
        {
            try { Native.AttachConsole(Native.ATTACH_PARENT_PROCESS); } catch { }
        }

        private static void EnableDpiAwareness()
        {
            bool ok = false;
            try { ok = Native.SetProcessDpiAwarenessContext(new IntPtr(-4)); }
            catch (EntryPointNotFoundException) { ok = false; }
            catch (DllNotFoundException) { ok = false; }
            if (!ok)
            {
                try { Native.SetProcessDPIAware(); } catch { }
            }
        }

        private static long NowUnixMs()
        {
            return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
        }

        private static void Log(string msg)
        {
            try
            {
                lock (LogLock)
                {
                    if (File.Exists(LogPath))
                    {
                        FileInfo fi = new FileInfo(LogPath);
                        if (fi.Length > 524288)
                        {
                            File.WriteAllText(LogPath, "", Utf8NoBom);
                        }
                    }
                    string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " " + msg + Environment.NewLine;
                    File.AppendAllText(LogPath, line, Utf8NoBom);
                }
            }
            catch { }
        }

        private static Mutex CreateSingleInstanceMutex(out bool created, out bool useGlobal)
        {
            try
            {
                Mutex m = new Mutex(true, MutexNameGlobal, out created);
                useGlobal = true;
                return m;
            }
            catch (UnauthorizedAccessException)
            {
                Mutex m = new Mutex(true, MutexNameLocal, out created);
                useGlobal = false;
                return m;
            }
        }

        private static bool IsDaemonRunning(out int pid)
        {
            pid = 0;
            int myPid = Process.GetCurrentProcess().Id;
            try
            {
                Process[] procs = Process.GetProcessesByName("javis-eye");
                foreach (Process p in procs)
                {
                    try
                    {
                        if (p.Id != myPid && !p.HasExited)
                        {
                            pid = p.Id;
                            return true;
                        }
                    }
                    catch { }
                    finally { p.Dispose(); }
                }
            }
            catch { }
            return false;
        }

        private static int DoStop()
        {
            bool signaled = false;
            string[] names = new string[] { StopEventNameGlobal, StopEventNameLocal };
            foreach (string name in names)
            {
                try
                {
                    using (EventWaitHandle ev = EventWaitHandle.OpenExisting(name))
                    {
                        ev.Set();
                        signaled = true;
                    }
                }
                catch { }
            }

            int pid;
            if (!IsDaemonRunning(out pid))
            {
                Console.WriteLine("{\"ok\":true,\"stopped\":true,\"wasRunning\":false}");
                return 0;
            }

            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 3500)
            {
                if (!IsDaemonRunning(out pid))
                {
                    Console.WriteLine("{\"ok\":true,\"stopped\":true,\"wasRunning\":true,\"signaled\":" + (signaled ? "true" : "false") + "}");
                    return 0;
                }
                Thread.Sleep(100);
            }

            try
            {
                using (Process p = Process.GetProcessById(pid))
                {
                    p.Kill();
                    p.WaitForExit(1500);
                }
                Console.WriteLine("{\"ok\":true,\"stopped\":true,\"forced\":true}");
                return 0;
            }
            catch (Exception ex)
            {
                JavaScriptSerializer js = new JavaScriptSerializer();
                Console.WriteLine(js.Serialize(new Dictionary<string, object> {
                    { "ok", false }, { "error", ex.Message }
                }));
                return 1;
            }
        }

        private static int DoStatus()
        {
            int pid;
            bool running = IsDaemonRunning(out pid);
            Dictionary<string, object> res = new Dictionary<string, object>();
            res["ok"] = true;
            res["running"] = running;
            res["pid"] = pid;
            res["stateExists"] = File.Exists(StatePath);
            res["latestImageExists"] = File.Exists(ImagePath);

            if (File.Exists(StatePath))
            {
                try
                {
                    string raw = File.ReadAllText(StatePath, Utf8NoBom);
                    JavaScriptSerializer js = new JavaScriptSerializer();
                    Dictionary<string, object> st = js.Deserialize<Dictionary<string, object>>(raw);
                    if (st != null)
                    {
                        if (st.ContainsKey("ts"))
                        {
                            long ts = Convert.ToInt64(st["ts"], CultureInfo.InvariantCulture);
                            res["stateAgeMs"] = Math.Max(0L, NowUnixMs() - ts);
                        }
                        if (st.ContainsKey("updatedAt")) res["updatedAt"] = st["updatedAt"];
                        if (st.ContainsKey("activeWindow")) res["activeWindow"] = st["activeWindow"];
                        if (st.ContainsKey("frameHash")) res["frameHash"] = st["frameHash"];
                        if (st.ContainsKey("changePct")) res["changePct"] = st["changePct"];
                        ArrayList ctrls = st.ContainsKey("controls") ? (st["controls"] as ArrayList) : null;
                        res["controlCount"] = ctrls != null ? ctrls.Count : 0;
                    }
                }
                catch (Exception ex)
                {
                    res["stateParseError"] = ex.Message;
                }
            }

            JavaScriptSerializer serializer = new JavaScriptSerializer();
            Console.WriteLine(serializer.Serialize(res));
            return 0;
        }

        private static int RunDaemon()
        {
            bool created;
            bool useGlobal;
            Mutex mutex = CreateSingleInstanceMutex(out created, out useGlobal);
            if (!created)
            {
                try { mutex.Dispose(); } catch { }
                return 0;
            }

            EventWaitHandle stopEvent = null;
            try
            {
                bool evCreated;
                stopEvent = new EventWaitHandle(false, EventResetMode.ManualReset,
                    useGlobal ? StopEventNameGlobal : StopEventNameLocal, out evCreated);
                stopEvent.Reset();

                Rectangle bounds = Screen.PrimaryScreen.Bounds;
                Log("started pid=" + Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture) +
                    " screen=" + bounds.Width.ToString(CultureInfo.InvariantCulture) + "x" + bounds.Height.ToString(CultureInfo.InvariantCulture));

                Bitmap thumbBmp = new Bitmap(ThumbW, ThumbH, PixelFormat.Format24bppRgb);
                Bitmap halfBmp = null;
                Bitmap dxgiFrame = null;
                byte[] prevThumb = null;
                byte[] currThumb = new byte[ThumbW * ThumbH * 3];
                ImageCodecInfo jpegCodec = FindJpegCodec();
                DxgiCapture dxgi = new DxgiCapture();
                bool dxgiOk = dxgi.Init();
                string captureBackend = dxgiOk ? "dxgi" : "gdi";
                string dxgiError = dxgiOk ? "" : dxgi.LastError;
                long nextDxgiRetryMs = NowUnixMs() + 3000;
                double captureMs = 0;
                double uiaMs = 0;
                long lastDxgiLogMs = 0;
                Log("capture backend=" + captureBackend + (dxgiOk ? " " + dxgi.Width + "x" + dxgi.Height : " reason=" + dxgiError));

                IntPtr lastTargetHwnd = IntPtr.Zero;
                IntPtr lastFullHwnd = IntPtr.Zero;
                IntPtr lastUiaHwnd = IntPtr.Zero;
                long lastUiaMs = 0;
                string lastFrameHash = "";
                string lastImageHash = "";
                long lastFullUpdateMs = 0;
                long lastWriteMs = 0;
                long lastChangedMs = NowUnixMs();
                double lastChangePct = 0.0;

                List<WinInfo> cachedWindows = new List<WinInfo>();
                WinInfo cachedActive = null;
                List<CtrlInfo> cachedControls = new List<CtrlInfo>();

                try
                {
                    while (!stopEvent.WaitOne(0))
                    {
                        Stopwatch tickSw = Stopwatch.StartNew();
                        bool dxgiTimedOut = false;
                        bool gotDxgiPixels = false;
                        try
                        {
                            Rectangle curBounds = Screen.PrimaryScreen.Bounds;
                            if (curBounds.Width != bounds.Width || curBounds.Height != bounds.Height)
                            {
                                bounds = curBounds;
                                if (halfBmp != null) { halfBmp.Dispose(); halfBmp = null; }
                            }

                            long nowMs = NowUnixMs();

                            // Retry DXGI after access loss / init failure (lock screen, UAC secure desktop, sleep).
                            if (!dxgiOk && nowMs >= nextDxgiRetryMs)
                            {
                                nextDxgiRetryMs = nowMs + 3000;
                                if (dxgi.Init())
                                {
                                    dxgiOk = true;
                                    captureBackend = "dxgi";
                                    dxgiError = "";
                                    Log("capture backend=dxgi reinitialized " + dxgi.Width + "x" + dxgi.Height);
                                }
                                else dxgiError = dxgi.LastError;
                            }

                            // 1. Track foreground window, ignoring JAVIS floating bar
                            IntPtr fg = Native.GetForegroundWindow();
                            if (fg != IntPtr.Zero && !IsIgnoredWindow(fg) && Native.IsWindowVisible(fg))
                            {
                                lastTargetHwnd = fg;
                            }
                            else if (lastTargetHwnd == IntPtr.Zero || !Native.IsWindow(lastTargetHwnd) || !Native.IsWindowVisible(lastTargetHwnd))
                            {
                                lastTargetHwnd = FindFallbackTargetWindow();
                            }

                            // 2. Capture: DXGI Desktop Duplication when available, otherwise GDI.
                            string frameHash = lastFrameHash;
                            double changePct = 0.0;
                            bool capturedNew = false;
                            bool firstRun = (lastFullUpdateMs == 0);

                            if (dxgiOk)
                            {
                                Stopwatch capSw = Stopwatch.StartNew();
                                bool contentChanged;
                                DxgiResult dr = dxgi.Acquire(DxgiTimeoutMs, ref dxgiFrame, out contentChanged);
                                if (dr == DxgiResult.Frame && contentChanged && dxgiFrame != null)
                                {
                                    changePct = SampleBitmapDiff(dxgiFrame, thumbBmp, currThumb, prevThumb, out frameHash);
                                    gotDxgiPixels = true;
                                    capturedNew = true;
                                    captureMs = Math.Round(capSw.Elapsed.TotalMilliseconds, 2);
                                    captureBackend = "dxgi";
                                }
                                else if (dr == DxgiResult.Timeout || (dr == DxgiResult.Frame && !contentChanged))
                                {
                                    dxgiTimedOut = true;
                                }
                                else
                                {
                                    dxgiOk = false;
                                    captureBackend = "gdi";
                                    dxgiError = dxgi.LastError;
                                    nextDxgiRetryMs = nowMs + 1500;
                                    dxgi.Dispose();
                                    if (nowMs - lastDxgiLogMs > 5000)
                                    {
                                        lastDxgiLogMs = nowMs;
                                        Log("dxgi lost, fallback gdi: " + dxgiError);
                                    }
                                }
                            }

                            if (!dxgiOk)
                            {
                                Stopwatch capSw = Stopwatch.StartNew();
                                frameHash = null;
                                changePct = SampleScreenDiff(bounds, thumbBmp, currThumb, prevThumb, out frameHash);
                                capturedNew = true;
                                captureMs = Math.Round(capSw.Elapsed.TotalMilliseconds, 2);
                                captureBackend = "gdi";
                            }

                            if (capturedNew)
                            {
                                if (prevThumb == null)
                                {
                                    prevThumb = new byte[currThumb.Length];
                                    Buffer.BlockCopy(currThumb, 0, prevThumb, 0, currThumb.Length);
                                    changePct = 100.0;
                                }
                                else
                                {
                                    Buffer.BlockCopy(currThumb, 0, prevThumb, 0, currThumb.Length);
                                }
                            }

                            bool windowChanged = (lastTargetHwnd != lastFullHwnd);
                            bool screenChanged = capturedNew && ((changePct >= ChangeThresholdPct) || (frameHash != lastFrameHash) || firstRun);
                            if (dxgiOk && capturedNew && dxgi.LastAccumulatedFrames > 0) screenChanged = true;
                            if (screenChanged)
                            {
                                lastChangedMs = nowMs;
                                lastChangePct = Math.Round(changePct, 2);
                            }

                            // DXGI path updates quickly; keep a small throttle so JPEG encoding cannot spin.
                            int throttleMs = dxgiOk ? DxgiUpdateThrottleMs : FullUpdateThrottleMs;
                            bool throttleReady = (nowMs - lastFullUpdateMs >= throttleMs);
                            bool needFullUpdate = firstRun || ((windowChanged || screenChanged) && throttleReady);
                            if (dxgiTimedOut && !windowChanged && !firstRun) needFullUpdate = false;
                            bool needHeartbeat = (!needFullUpdate) && (nowMs - lastWriteMs >= HeartbeatWriteMs);

                            if (needFullUpdate)
                            {
                                cachedWindows = EnumerateWindows(lastTargetHwnd);
                                cachedActive = FindWinByHwnd(cachedWindows, lastTargetHwnd);
                                if (cachedActive == null && cachedWindows.Count > 0)
                                {
                                    cachedActive = cachedWindows[0];
                                    lastTargetHwnd = cachedActive.Hwnd;
                                    cachedActive.Active = true;
                                }

                                // UIA hot cache: reuse controls while the same window stays active and was walked recently,
                                // unless the window itself changed.
                                bool hwndChanged = lastTargetHwnd != lastUiaHwnd;
                                bool uiaStale = (nowMs - lastUiaMs) >= UiaRefreshMs;
                                if (hwndChanged || uiaStale || cachedControls.Count == 0 || firstRun)
                                {
                                    Stopwatch uiaSw = Stopwatch.StartNew();
                                    cachedControls = CaptureControls(lastTargetHwnd, 5, 70, 350);
                                    uiaMs = Math.Round(uiaSw.Elapsed.TotalMilliseconds, 2);
                                    lastUiaHwnd = lastTargetHwnd;
                                    lastUiaMs = nowMs;
                                }

                                if (firstRun || frameHash != lastImageHash || screenChanged)
                                {
                                    int halfW = Math.Max(1, bounds.Width / 2);
                                    int halfH = Math.Max(1, bounds.Height / 2);
                                    if (halfBmp == null || halfBmp.Width != halfW || halfBmp.Height != halfH)
                                    {
                                        if (halfBmp != null) halfBmp.Dispose();
                                        halfBmp = new Bitmap(halfW, halfH, PixelFormat.Format24bppRgb);
                                    }
                                    if (gotDxgiPixels && dxgiFrame != null)
                                        SaveBitmapHalfJpeg(dxgiFrame, halfBmp, jpegCodec, ImagePath, 55L);
                                    else
                                        CaptureHalfResJpeg(bounds, halfBmp, jpegCodec, ImagePath, 55L);
                                    lastImageHash = frameHash;
                                }

                                lastFullHwnd = lastTargetHwnd;
                                lastFrameHash = frameHash;
                                lastFullUpdateMs = nowMs;
                                lastWriteMs = nowMs;

                                WriteStateAtomic(nowMs, bounds, cachedActive, cachedWindows, cachedControls, frameHash, lastChangePct, lastChangedMs, captureBackend, captureMs, uiaMs, dxgiError);
                                EvaluateWatchRules(nowMs, cachedActive, cachedWindows, cachedControls, changePct);
                            }
                            else if (needHeartbeat)
                            {
                                lastWriteMs = nowMs;
                                WriteStateAtomic(nowMs, bounds, cachedActive, cachedWindows, cachedControls, lastFrameHash, lastChangePct, lastChangedMs, captureBackend, captureMs, uiaMs, dxgiError);
                            }
                        }
                        catch (Exception ex)
                        {
                            Log("tick error: " + ex.Message);
                        }

                        tickSw.Stop();
                        if (!dxgiOk)
                        {
                            int period = CustomIntervalMs > 0 ? CustomIntervalMs : TickMs;
                            int sleepMs = period - (int)Math.Min(tickSw.ElapsedMilliseconds, 60000L);
                            int minSleep = CustomIntervalMs > 0 ? 1 : 40;
                            if (sleepMs < minSleep) sleepMs = minSleep;
                            if (stopEvent.WaitOne(sleepMs)) break;
                        }
                        else
                        {
                            // Pointer-only DXGI updates can return immediately. Pace these too,
                            // so an unchanged desktop cannot cause a busy loop.
                            int period = CustomIntervalMs > 0 ? CustomIntervalMs : 16;
                            int sleepMs = period - (int)Math.Min(tickSw.ElapsedMilliseconds, 60000L);
                            if (sleepMs > 0 && stopEvent.WaitOne(sleepMs)) break;
                        }
                    }
                }
                finally
                {
                    if (halfBmp != null) halfBmp.Dispose();
                    if (dxgiFrame != null) dxgiFrame.Dispose();
                    thumbBmp.Dispose();
                    dxgi.Dispose();
                }

                Log("stopped cleanly");
                return 0;
            }
            catch (Exception ex)
            {
                Log("fatal: " + ex.ToString());
                return 1;
            }
            finally
            {
                if (stopEvent != null) stopEvent.Dispose();
                try { mutex.ReleaseMutex(); } catch { }
                try { mutex.Dispose(); } catch { }
            }
        }

        private static bool IsIgnoredWindow(IntPtr h)
        {
            if (h == IntPtr.Zero) return true;
            string title = Native.WindowTitle(h);
            if (string.IsNullOrEmpty(title)) return true;
            if (title == "JAVIS 悬浮窗") return true;
            try
            {
                uint pid;
                Native.GetWindowThreadProcessId(h, out pid);
                if (pid == (uint)Process.GetCurrentProcess().Id) return true;
                using (Process p = Process.GetProcessById((int)pid))
                {
                    if (string.Equals(p.ProcessName, "javis-bar", StringComparison.OrdinalIgnoreCase)) return true;
                    if (string.Equals(p.ProcessName, "javis-eye", StringComparison.OrdinalIgnoreCase)) return true;
                }
            }
            catch { }
            return false;
        }

        private static IntPtr FindFallbackTargetWindow()
        {
            List<WinInfo> wins = EnumerateWindows(IntPtr.Zero);
            return wins.Count > 0 ? wins[0].Hwnd : IntPtr.Zero;
        }

        private static WinInfo FindWinByHwnd(List<WinInfo> wins, IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return null;
            foreach (WinInfo w in wins)
                if (w.Hwnd == hwnd) return w;
            return null;
        }

        private static List<WinInfo> EnumerateWindows(IntPtr activeTarget)
        {
            List<WinInfo> list = new List<WinInfo>();
            IntPtr shell = Native.GetShellWindow();
            Native.EnumWindows(delegate(IntPtr h, IntPtr lp)
            {
                if (h == shell) return true;
                if (!Native.IsWindowVisible(h)) return true;
                string title = Native.WindowTitle(h);
                if (string.IsNullOrEmpty(title)) return true;
                if (title == "JAVIS 悬浮窗") return true;
                int cloaked = 0;
                try { Native.DwmGetWindowAttribute(h, Native.DWMWA_CLOAKED, out cloaked, sizeof(int)); } catch { }
                if (cloaked != 0) return true;
                int ex = Native.GetWindowLong(h, Native.GWL_EXSTYLE);
                if ((ex & Native.WS_EX_TOOLWINDOW) != 0) return true;
                Native.RECT r;
                if (!Native.GetWindowRect(h, out r)) return true;
                int w = r.Right - r.Left;
                int hh = r.Bottom - r.Top;
                if (w <= 0 || hh <= 0) return true;
                uint pid;
                Native.GetWindowThreadProcessId(h, out pid);
                WinInfo wi = new WinInfo();
                wi.Hwnd = h;
                wi.Pid = pid;
                wi.Title = Trunc(title, 120);
                wi.X = r.Left;
                wi.Y = r.Top;
                wi.W = w;
                wi.H = hh;
                wi.Active = (h == activeTarget);
                list.Add(wi);
                return list.Count < 25;
            }, IntPtr.Zero);
            return list;
        }

        private static List<CtrlInfo> CaptureControls(IntPtr hwnd, int maxDepth, int limit, int budgetMs)
        {
            List<CtrlInfo> found = new List<CtrlInfo>();
            if (hwnd == IntPtr.Zero) return found;
            try
            {
                AutomationElement root = AutomationElement.FromHandle(hwnd);
                if (root == null) return found;
                Stopwatch budget = Stopwatch.StartNew();
                Walk(TreeWalker.ControlViewWalker, root, 0, maxDepth, limit, budget, budgetMs, found);
            }
            catch { }
            return found;
        }

        private static void Walk(TreeWalker walker, AutomationElement el, int level, int maxDepth, int limit,
            Stopwatch budget, int budgetMs, List<CtrlInfo> found)
        {
            if (found.Count >= limit || budget.ElapsedMilliseconds >= budgetMs) return;
            AutomationElement child;
            try { child = walker.GetFirstChild(el); }
            catch { return; }

            while (child != null && found.Count < limit && budget.ElapsedMilliseconds < budgetMs)
            {
                try
                {
                    AutomationElement.AutomationElementInformation cur = child.Current;
                    string name = (cur.Name ?? "").Trim();
                    string type = cur.ControlType != null ? cur.ControlType.ProgrammaticName.Replace("ControlType.", "") : "";
                    System.Windows.Rect r = cur.BoundingRectangle;
                    bool valid = !r.IsEmpty && !double.IsInfinity(r.Width) && !double.IsInfinity(r.Height) && r.Width >= 2 && r.Height >= 2;
                    if (valid && !cur.IsOffscreen && (name.Length > 0 || InteractiveTypes.Contains(type)))
                    {
                        CtrlInfo c = new CtrlInfo();
                        c.Name = Trunc(name, 80);
                        c.Type = type;
                        c.W = (int)Math.Round(r.Width);
                        c.H = (int)Math.Round(r.Height);
                        c.Cx = (int)Math.Round(r.X + r.Width / 2.0);
                        c.Cy = (int)Math.Round(r.Y + r.Height / 2.0);
                        found.Add(c);
                    }
                }
                catch { }

                if (level + 1 <= maxDepth && found.Count < limit && budget.ElapsedMilliseconds < budgetMs)
                {
                    Walk(walker, child, level + 1, maxDepth, limit, budget, budgetMs, found);
                }

                try { child = walker.GetNextSibling(child); }
                catch { child = null; }
            }
        }


        private static double SampleBitmapDiff(Bitmap src, Bitmap thumbBmp, byte[] currBuf, byte[] prevBuf, out string frameHash)
        {
            using (Graphics g = Graphics.FromImage(thumbBmp))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Low;
                g.DrawImage(src, new Rectangle(0, 0, ThumbW, ThumbH));
            }
            BitmapData bd = thumbBmp.LockBits(new Rectangle(0, 0, ThumbW, ThumbH), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                int rowBytes = ThumbW * 3;
                for (int y = 0; y < ThumbH; y++)
                {
                    IntPtr srcRow = IntPtr.Add(bd.Scan0, y * bd.Stride);
                    Marshal.Copy(srcRow, currBuf, y * rowBytes, rowBytes);
                }
            }
            finally { thumbBmp.UnlockBits(bd); }

            ulong hash = 14695981039346656037UL;
            int changedPixels = 0;
            for (int i = 0; i < currBuf.Length; i += 3)
            {
                byte b = currBuf[i];
                byte gg = currBuf[i + 1];
                byte r = currBuf[i + 2];
                hash ^= (byte)(b >> 4); hash *= 1099511628211UL;
                hash ^= (byte)(gg >> 4); hash *= 1099511628211UL;
                hash ^= (byte)(r >> 4); hash *= 1099511628211UL;
                if (prevBuf != null)
                {
                    int diff = Math.Abs(b - prevBuf[i]) + Math.Abs(gg - prevBuf[i + 1]) + Math.Abs(r - prevBuf[i + 2]);
                    if (diff > 24) changedPixels++;
                }
            }
            frameHash = hash.ToString("x16", CultureInfo.InvariantCulture);
            if (prevBuf == null) return 100.0;
            return (changedPixels * 100.0) / (ThumbW * ThumbH);
        }

        private static void SaveBitmapHalfJpeg(Bitmap src, Bitmap halfBmp, ImageCodecInfo codec, string outPath, long quality)
        {
            using (Graphics g2 = Graphics.FromImage(halfBmp))
            {
                g2.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
                g2.DrawImage(src, new Rectangle(0, 0, halfBmp.Width, halfBmp.Height));
            }
            string tmp = outPath + ".tmp";
            if (codec != null)
            {
                using (EncoderParameters ep = new EncoderParameters(1))
                using (EncoderParameter p = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality))
                {
                    ep.Param[0] = p;
                    halfBmp.Save(tmp, codec, ep);
                }
            }
            else halfBmp.Save(tmp, ImageFormat.Jpeg);
            AtomicReplace(tmp, outPath);
        }

        private static double SampleScreenDiff(Rectangle bounds, Bitmap thumbBmp, byte[] currBuf, byte[] prevBuf, out string frameHash)
        {
            IntPtr desktopDc = Native.GetDC(IntPtr.Zero);
            if (desktopDc == IntPtr.Zero)
            {
                frameHash = "0000000000000000";
                return 0.0;
            }
            try
            {
                using (Graphics g = Graphics.FromImage(thumbBmp))
                {
                    IntPtr destDc = g.GetHdc();
                    try
                    {
                        Native.SetStretchBltMode(destDc, Native.COLORONCOLOR);
                        Native.StretchBlt(destDc, 0, 0, ThumbW, ThumbH,
                            desktopDc, bounds.X, bounds.Y, bounds.Width, bounds.Height, Native.SRCCOPY);
                    }
                    finally
                    {
                        g.ReleaseHdc(destDc);
                    }
                }
            }
            finally
            {
                Native.ReleaseDC(IntPtr.Zero, desktopDc);
            }

            BitmapData bd = thumbBmp.LockBits(new Rectangle(0, 0, ThumbW, ThumbH), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                int rowBytes = ThumbW * 3;
                for (int y = 0; y < ThumbH; y++)
                {
                    IntPtr srcRow = IntPtr.Add(bd.Scan0, y * bd.Stride);
                    Marshal.Copy(srcRow, currBuf, y * rowBytes, rowBytes);
                }
            }
            finally
            {
                thumbBmp.UnlockBits(bd);
            }

            // FNV-1a 64-bit quantized hash + pixel diff
            ulong hash = 14695981039346656037UL;
            int totalPixels = ThumbW * ThumbH;
            int changedPixels = 0;
            for (int i = 0; i < currBuf.Length; i += 3)
            {
                byte b = currBuf[i];
                byte g = currBuf[i + 1];
                byte r = currBuf[i + 2];

                byte qb = (byte)(b >> 4);
                byte qg = (byte)(g >> 4);
                byte qr = (byte)(r >> 4);
                hash ^= qb; hash *= 1099511628211UL;
                hash ^= qg; hash *= 1099511628211UL;
                hash ^= qr; hash *= 1099511628211UL;

                if (prevBuf != null)
                {
                    int diff = Math.Abs(b - prevBuf[i]) + Math.Abs(g - prevBuf[i + 1]) + Math.Abs(r - prevBuf[i + 2]);
                    if (diff > 24) changedPixels++;
                }
            }

            frameHash = hash.ToString("x16", CultureInfo.InvariantCulture);
            if (prevBuf == null) return 100.0;
            return (changedPixels * 100.0) / totalPixels;
        }

        private static ImageCodecInfo FindJpegCodec()
        {
            foreach (ImageCodecInfo c in ImageCodecInfo.GetImageEncoders())
                if (c.FormatID == ImageFormat.Jpeg.Guid) return c;
            return null;
        }

        private static void CaptureHalfResJpeg(Rectangle bounds, Bitmap halfBmp, ImageCodecInfo codec, string outPath, long quality)
        {
            IntPtr desktopDc = Native.GetDC(IntPtr.Zero);
            if (desktopDc == IntPtr.Zero) return;
            try
            {
                using (Graphics g2 = Graphics.FromImage(halfBmp))
                {
                    IntPtr destDc = g2.GetHdc();
                    try
                    {
                        Native.SetStretchBltMode(destDc, Native.HALFTONE);
                        Native.StretchBlt(destDc, 0, 0, halfBmp.Width, halfBmp.Height,
                            desktopDc, bounds.X, bounds.Y, bounds.Width, bounds.Height, Native.SRCCOPY);
                    }
                    finally
                    {
                        g2.ReleaseHdc(destDc);
                    }
                }
            }
            finally
            {
                Native.ReleaseDC(IntPtr.Zero, desktopDc);
            }

            string tmp = outPath + ".tmp";
            if (codec != null)
            {
                using (EncoderParameters ep = new EncoderParameters(1))
                using (EncoderParameter p = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality))
                {
                    ep.Param[0] = p;
                    halfBmp.Save(tmp, codec, ep);
                }
            }
            else
            {
                halfBmp.Save(tmp, ImageFormat.Jpeg);
            }
            AtomicReplace(tmp, outPath);
        }

        private static void WriteStateAtomic(long nowMs, Rectangle bounds, WinInfo active,
            List<WinInfo> windows, List<CtrlInfo> controls, string frameHash, double changePct, long changedAtMs,
            string captureBackend, double captureMs, double uiaMs, string dxgiError)
        {
            Dictionary<string, object> root = new Dictionary<string, object>();
            root["ts"] = nowMs;
            root["updatedAt"] = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
            root["screen"] = new Dictionary<string, object> { { "w", bounds.Width }, { "h", bounds.Height } };
            root["activeWindow"] = active != null ? WinToDict(active, false) : null;

            List<Dictionary<string, object>> winList = new List<Dictionary<string, object>>(windows.Count);
            foreach (WinInfo w in windows) winList.Add(WinToDict(w, true));
            root["windows"] = winList;

            List<Dictionary<string, object>> ctrlList = new List<Dictionary<string, object>>(controls.Count);
            foreach (CtrlInfo c in controls) ctrlList.Add(CtrlToDict(c));
            root["controls"] = ctrlList;

            root["frameHash"] = frameHash;
            root["changePct"] = changePct;
            root["changedAtMs"] = changedAtMs;
            root["latestImage"] = ImagePath;
            root["captureBackend"] = captureBackend;
            root["captureMs"] = captureMs;
            root["uiaMs"] = uiaMs;
            if (!string.IsNullOrEmpty(dxgiError) && captureBackend != "dxgi") root["captureFallbackReason"] = dxgiError;

            JavaScriptSerializer js = new JavaScriptSerializer();
            string json = js.Serialize(root);
            string tmp = StatePath + ".tmp";
            File.WriteAllText(tmp, json, Utf8NoBom);
            AtomicReplace(tmp, StatePath);
        }

        private static Dictionary<string, object> WinToDict(WinInfo w, bool includeActive)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["title"] = w.Title;
            d["hwnd"] = w.Hwnd.ToInt64();
            d["pid"] = w.Pid;
            d["x"] = w.X;
            d["y"] = w.Y;
            d["w"] = w.W;
            d["h"] = w.H;
            if (includeActive) d["active"] = w.Active;
            return d;
        }

        private static Dictionary<string, object> CtrlToDict(CtrlInfo c)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["name"] = c.Name;
            d["type"] = c.Type;
            d["cx"] = c.Cx;
            d["cy"] = c.Cy;
            d["w"] = c.W;
            d["h"] = c.H;
            return d;
        }

        private static void AtomicReplace(string tmpPath, string targetPath)
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    if (File.Exists(targetPath))
                    {
                        File.Replace(tmpPath, targetPath, null, true);
                    }
                    else
                    {
                        File.Move(tmpPath, targetPath);
                    }
                    return;
                }
                catch (IOException)
                {
                    Thread.Sleep(25);
                }
                catch (UnauthorizedAccessException)
                {
                    Thread.Sleep(25);
                }
            }
            try
            {
                File.Copy(tmpPath, targetPath, true);
                File.Delete(tmpPath);
            }
            catch { }
        }

        private static string Trunc(string s, int maxLen)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Replace("\r", " ").Replace("\n", " ").Trim();
            if (s.Length <= maxLen) return s;
            return s.Substring(0, maxLen);
        }

        // ---------------------------------------------------------------- watch rules
        private static void LoadWatchRulesIfNeeded()
        {
            if (!File.Exists(WatchPath))
            {
                CachedRules = new List<WatchRule>();
                CachedRulesMtime = DateTime.MinValue;
                return;
            }

            DateTime mtime = File.GetLastWriteTimeUtc(WatchPath);
            if (mtime == CachedRulesMtime) return;

            try
            {
                string raw = File.ReadAllText(WatchPath, Utf8NoBom);
                JavaScriptSerializer js = new JavaScriptSerializer();
                object parsed = js.DeserializeObject(raw);
                object[] arr = parsed as object[];
                CachedRulesWrapped = false;
                if (arr == null)
                {
                    Dictionary<string, object> obj = parsed as Dictionary<string, object>;
                    if (obj != null && obj.ContainsKey("rules"))
                    {
                        arr = obj["rules"] as object[];
                        CachedRulesWrapped = true;
                    }
                }

                List<WatchRule> list = new List<WatchRule>();
                if (arr != null)
                {
                    int idx = 0;
                    foreach (object item in arr)
                    {
                        idx++;
                        Dictionary<string, object> d = item as Dictionary<string, object>;
                        if (d == null) continue;
                        WatchRule r = new WatchRule();
                        r.Id = GetStr(d, "id", "rule-" + idx.ToString(CultureInfo.InvariantCulture));
                        r.Enabled = GetBool(d, "enabled", true);
                        r.TitleContains = GetStr(d, "titleContains", "");
                        r.ControlTextContains = GetStr(d, "controlTextContains", "");
                        r.MinChangePct = GetDouble(d, "minChangePct", 0.0);
                        r.Cmd = GetStr(d, "cmd", "");
                        r.CooldownSec = GetInt(d, "cooldownSec", 30);
                        if (r.CooldownSec < 1) r.CooldownSec = 1;
                        r.OneShot = GetBool(d, "oneShot", false);
                        long prevFired;
                        if (RuleLastFired.TryGetValue(r.Id, out prevFired)) r.LastFiredMs = prevFired;
                        list.Add(r);
                    }
                }
                CachedRules = list;
                CachedRulesMtime = mtime;
            }
            catch (Exception ex)
            {
                Log("watch parse error: " + ex.Message);
                CachedRulesMtime = mtime;
            }
        }

        private static void EvaluateWatchRules(long nowMs, WinInfo active, List<WinInfo> windows, List<CtrlInfo> controls, double changePct)
        {
            LoadWatchRulesIfNeeded();
            if (CachedRules.Count == 0) return;

            bool dirty = false;
            foreach (WatchRule r in CachedRules)
            {
                if (!r.Enabled || string.IsNullOrEmpty(r.Cmd)) continue;
                bool hasCondition = !string.IsNullOrEmpty(r.TitleContains) || !string.IsNullOrEmpty(r.ControlTextContains) || r.MinChangePct > 0.0;
                if (!hasCondition) continue;

                if (r.LastFiredMs > 0 && (nowMs - r.LastFiredMs) < (long)r.CooldownSec * 1000L) continue;

                bool matched = true;
                if (!string.IsNullOrEmpty(r.TitleContains))
                {
                    bool titleOk = false;
                    if (active != null && active.Title.IndexOf(r.TitleContains, StringComparison.OrdinalIgnoreCase) >= 0)
                        titleOk = true;
                    if (!titleOk)
                    {
                        foreach (WinInfo w in windows)
                        {
                            if (w.Title.IndexOf(r.TitleContains, StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                titleOk = true;
                                break;
                            }
                        }
                    }
                    if (!titleOk) matched = false;
                }

                if (matched && !string.IsNullOrEmpty(r.ControlTextContains))
                {
                    bool ctrlOk = false;
                    foreach (CtrlInfo c in controls)
                    {
                        if (c.Name.IndexOf(r.ControlTextContains, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            ctrlOk = true;
                            break;
                        }
                    }
                    if (!ctrlOk) matched = false;
                }

                if (matched && r.MinChangePct > 0.0 && changePct < r.MinChangePct)
                {
                    matched = false;
                }

                if (!matched) continue;

                r.LastFiredMs = nowMs;
                RuleLastFired[r.Id] = nowMs;
                if (r.OneShot)
                {
                    r.Enabled = false;
                    dirty = true;
                }

                Dictionary<string, object> ctx = BuildCompactContext(active, windows, controls);
                FireWatchWebhookAsync(r.Id, r.Cmd, ctx);
            }

            if (dirty)
            {
                SaveWatchRules();
            }
        }

        private static void SaveWatchRules()
        {
            try
            {
                List<Dictionary<string, object>> arr = new List<Dictionary<string, object>>(CachedRules.Count);
                foreach (WatchRule r in CachedRules)
                {
                    Dictionary<string, object> d = new Dictionary<string, object>();
                    d["id"] = r.Id;
                    d["enabled"] = r.Enabled;
                    if (!string.IsNullOrEmpty(r.TitleContains)) d["titleContains"] = r.TitleContains;
                    if (!string.IsNullOrEmpty(r.ControlTextContains)) d["controlTextContains"] = r.ControlTextContains;
                    if (r.MinChangePct > 0.0) d["minChangePct"] = r.MinChangePct;
                    d["cmd"] = r.Cmd;
                    d["cooldownSec"] = r.CooldownSec;
                    d["oneShot"] = r.OneShot;
                    arr.Add(d);
                }
                JavaScriptSerializer js = new JavaScriptSerializer();
                string json = CachedRulesWrapped
                    ? js.Serialize(new Dictionary<string, object> { { "rules", arr } })
                    : js.Serialize(arr);
                string tmp = WatchPath + ".tmp";
                File.WriteAllText(tmp, json, Utf8NoBom);
                AtomicReplace(tmp, WatchPath);
                CachedRulesMtime = File.GetLastWriteTimeUtc(WatchPath);
            }
            catch (Exception ex)
            {
                Log("watch save error: " + ex.Message);
            }
        }

        private static Dictionary<string, object> BuildCompactContext(WinInfo active, List<WinInfo> windows, List<CtrlInfo> controls)
        {
            Dictionary<string, object> ctx = new Dictionary<string, object>();
            ctx["updatedAt"] = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
            ctx["latestImage"] = ImagePath;
            ctx["activeWindow"] = active != null ? WinToDict(active, false) : null;

            List<Dictionary<string, object>> wl = new List<Dictionary<string, object>>();
            for (int i = 0; i < windows.Count && i < 10; i++) wl.Add(WinToDict(windows[i], true));
            ctx["windows"] = wl;

            List<Dictionary<string, object>> cl = new List<Dictionary<string, object>>();
            for (int i = 0; i < controls.Count && i < 40; i++) cl.Add(CtrlToDict(controls[i]));
            ctx["controls"] = cl;
            return ctx;
        }

        private static void FireWatchWebhookAsync(string watchId, string cmd, Dictionary<string, object> ctx)
        {
            if (!File.Exists(WebhookUrlPath) || !File.Exists(WebhookSecretPath))
            {
                Log("watch skip id=" + watchId + " reason=missing_webhook_config");
                return;
            }

            ThreadPool.QueueUserWorkItem(delegate
            {
                lock (WebhookLock)
                {
                    Stopwatch sw = Stopwatch.StartNew();
                    int statusCode = 0;
                    try
                    {
                        ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | SecurityProtocolType.Tls12;
                        string url = File.ReadAllText(WebhookUrlPath, Utf8NoBom).Trim();
                        Uri uri = new Uri(url, UriKind.Absolute);
                        if (uri.Scheme != Uri.UriSchemeHttps)
                            throw new InvalidOperationException("Webhook requires HTTPS");

                        JavaScriptSerializer js = new JavaScriptSerializer();
                        Dictionary<string, object> payload = new Dictionary<string, object>();
                        payload["cmd"] = cmd;
                        payload["source"] = "javis-eye";
                        payload["watchId"] = watchId;
                        payload["context"] = ctx;
                        string jsonBody = js.Serialize(payload);

                        long ts = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
                        string timestamp = ts.ToString(CultureInfo.InvariantCulture);
                        string signedPayload = timestamp + "." + jsonBody;

                        byte[] key = Utf8NoBom.GetBytes(File.ReadAllText(WebhookSecretPath, Utf8NoBom).Trim());
                        string v1;
                        try
                        {
                            using (HMACSHA256 hmac = new HMACSHA256(key))
                            {
                                byte[] hash = hmac.ComputeHash(Utf8NoBom.GetBytes(signedPayload));
                                StringBuilder hex = new StringBuilder(hash.Length * 2);
                                foreach (byte b in hash)
                                    hex.Append(b.ToString("x2", CultureInfo.InvariantCulture));
                                v1 = hex.ToString();
                            }
                        }
                        finally { Array.Clear(key, 0, key.Length); }

                        HttpWebRequest request = (HttpWebRequest)WebRequest.Create(uri);
                        request.Method = "POST";
                        request.ContentType = "application/json; charset=utf-8";
                        request.Headers["X-Javis-Signature"] = "t=" + timestamp + ",v1=" + v1;
                        request.AllowAutoRedirect = false;
                        request.Timeout = 15000;
                        request.ReadWriteTimeout = 15000;
                        request.ServicePoint.Expect100Continue = false;

                        byte[] body = Utf8NoBom.GetBytes(jsonBody);
                        request.ContentLength = body.Length;
                        using (Stream s = request.GetRequestStream())
                            s.Write(body, 0, body.Length);
                        using (HttpWebResponse resp = (HttpWebResponse)request.GetResponse())
                            statusCode = (int)resp.StatusCode;
                    }
                    catch (WebException ex)
                    {
                        try
                        {
                            HttpWebResponse resp = ex.Response as HttpWebResponse;
                            if (resp != null) statusCode = (int)resp.StatusCode;
                            if (ex.Response != null) ex.Response.Close();
                        }
                        catch { }
                    }
                    catch (Exception ex)
                    {
                        Log("watch webhook error id=" + watchId + " err=" + ex.Message);
                    }
                    sw.Stop();
                    Log("watch fired id=" + watchId + " HTTP=" + statusCode.ToString(CultureInfo.InvariantCulture) +
                        " elapsedMs=" + sw.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture));
                }
            });
        }

        private static string GetStr(Dictionary<string, object> d, string k, string defVal)
        {
            object v;
            if (!d.TryGetValue(k, out v) || v == null) return defVal;
            return Convert.ToString(v, CultureInfo.InvariantCulture) ?? defVal;
        }

        private static bool GetBool(Dictionary<string, object> d, string k, bool defVal)
        {
            object v;
            if (!d.TryGetValue(k, out v) || v == null) return defVal;
            try { return Convert.ToBoolean(v, CultureInfo.InvariantCulture); }
            catch { return defVal; }
        }

        private static int GetInt(Dictionary<string, object> d, string k, int defVal)
        {
            object v;
            if (!d.TryGetValue(k, out v) || v == null) return defVal;
            try { return Convert.ToInt32(v, CultureInfo.InvariantCulture); }
            catch { return defVal; }
        }

        private static double GetDouble(Dictionary<string, object> d, string k, double defVal)
        {
            object v;
            if (!d.TryGetValue(k, out v) || v == null) return defVal;
            try { return Convert.ToDouble(v, CultureInfo.InvariantCulture); }
            catch { return defVal; }
        }
    }
}
