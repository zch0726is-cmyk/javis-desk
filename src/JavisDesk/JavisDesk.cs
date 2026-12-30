// JavisDesk.cs - lightweight local virtual mouse/keyboard + overlay CLI
// Build (Windows, .NET Framework 4.x, C# 5): run .\build.ps1 from the repository root.
// Compiles JavisDesk.cs together with JavisMacros.cs.
// No network, no background daemon. Every invocation is a single local process.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Forms;

namespace JavisDesk
{
    internal static class Program
    {
        public const int ExitOk = 0;
        public const int ExitError = 1;
        public const int ExitUsage = 2;
        public const int ExitAborted = 42;

        [STAThread]
        private static int Main(string[] args)
        {
            try { Console.OutputEncoding = new UTF8Encoding(false); } catch { }
            if (args.Length > 0 && string.Equals(args[0], "notify", StringComparison.OrdinalIgnoreCase))
            {
                try { return TaskStatus.Notify(args); }
                catch (UsageException ux) { Json.Fail("USAGE", ux.Message); return ExitUsage; }
                catch (Exception ex) { Json.Fail("EXCEPTION", ex.GetType().Name + ": " + ex.Message); return ExitError; }
            }
            EnableDpiAwareness();
            try { Native.TimeBeginPeriod(1); } catch { }

            if (args.Length == 0 || IsHelp(args[0]))
            {
                PrintHelp();
                return args.Length == 0 ? ExitUsage : ExitOk;
            }

            string cmd = args[0].ToLowerInvariant();
            try
            {
                TaskStatus.Auto(cmd, args);
                switch (cmd)
                {
                    case "status": return Commands.Status();
                    case "screen": return Commands.Screen(args);
                    case "windows": return Commands.Windows();
                    case "focus": return Commands.Focus(args);
                    case "tree": return Commands.Tree(args);
                    case "highlight": return Commands.Highlight(args);
                    case "move": return Commands.Move(args);
                    case "click": return Commands.Click(args);
                    case "drag": return Commands.Drag(args);
                    case "scroll": return Commands.Scroll(args);
                    case "type": return Commands.Type(args);
                    case "key": return Commands.Key(args);
                    case "batch": return Batch.Run(args);
                    case "tile": return Macros.Tile(args);
                    case "split": return Macros.Split(args);
                    case "clip-file": return Macros.ClipFile(args);
                    case "clip-img": return Macros.ClipImg(args);
                    case "send-ai": return Macros.SendAi(args);
                    default:
                        Json.Fail("UNKNOWN_COMMAND", "Unknown command: " + args[0]);
                        return ExitUsage;
                }
            }
            catch (FailsafeException)
            {
                Json.Aborted();
                return ExitAborted;
            }
            catch (UsageException ux)
            {
                Json.Fail("USAGE", ux.Message);
                return ExitUsage;
            }
            catch (Exception ex)
            {
                Json.Fail("EXCEPTION", ex.GetType().Name + ": " + ex.Message);
                return ExitError;
            }
        }

        private static bool IsHelp(string s)
        {
            s = s.ToLowerInvariant();
            return s == "help" || s == "--help" || s == "-h" || s == "/?";
        }

        private static void EnableDpiAwareness()
        {
            bool ok = false;
            try
            {
                // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 == (HANDLE)-4
                ok = Native.SetProcessDpiAwarenessContext(new IntPtr(-4));
            }
            catch (EntryPointNotFoundException) { ok = false; }
            catch (DllNotFoundException) { ok = false; }
            if (!ok)
            {
                try { Native.SetProcessDPIAware(); } catch { }
            }
        }

        private static void PrintHelp()
        {
            Console.WriteLine("javis-desk - local virtual mouse/keyboard + highlight overlay (no network, no daemon)");
            Console.WriteLine("  status");
            Console.WriteLine("  notify <running|done|error|idle> \"<message>\"");
            Console.WriteLine("  screen [--grid] [--step 100] [--fast] [--out <path>]");
            Console.WriteLine("  windows");
            Console.WriteLine("  focus \"<title-substring>\"");
            Console.WriteLine("  tree [--title \"<substring>\"] [--depth 4] [--limit 120]");
            Console.WriteLine("  highlight <x> <y> <w> <h> [--label \"<text>\"] [--ms 1200]");
            Console.WriteLine("  move <x> <y> [--ms 15] [--linger 15] [--label \"<text>\"] [--real]");
            Console.WriteLine("  click <x> <y> [--button left|right|middle] [--double] [--label \"<text>\"] [--ms 15] [--linger 15] [--no-restore]");
            Console.WriteLine("  drag <x1> <y1> <x2> <y2> [--ms 15] [--linger 15] [--label \"<text>\"] [--no-restore]");
            Console.WriteLine("  scroll <delta> [--x <x> --y <y>] [--linger 15]");
            Console.WriteLine("  batch \"<cmd1>; <cmd2>; ...\"   e.g. batch \"click 145 1760; sleep 300; type music; key enter\"");
            Console.WriteLine("  type \"<text>\" [--enter]");
            Console.WriteLine("  key \"<combo>\"   e.g. ctrl+c, alt+tab, win+r, enter, f5");
            Console.WriteLine("  tile <title> <left|right|max|min|restore>");
            Console.WriteLine("  split <leftTitle> <rightTitle>");
            Console.WriteLine("  clip-file <path>");
            Console.WriteLine("  clip-img <path> [--crop x,y,w,h]");
            Console.WriteLine("  send-ai <appTitle> <text> [--file <path>] [--img <path>] [--crop x,y,w,h] [--no-enter]");
            Console.WriteLine("Failsafe: move the real mouse into the top-left corner (x<=5 && y<=5) to abort (exit 42).");
            Console.WriteLine("Runtime state: %USERPROFILE%\\.javis-desk");
        }
    }

    // ---------------------------------------------------------------- batch
    // Runs several commands inside one process: batch "click 1 2; sleep 300; type hi; key enter"
    internal static class Batch
    {
        public static int Run(string[] args)
        {
            if (args.Length < 2) throw new UsageException("Usage: batch \"<cmd1>; <cmd2>; ...\"");
            string script = string.Join(" ", args, 1, args.Length - 1);
            List<string> steps = SplitTop(script, ';');
            Stopwatch total = Stopwatch.StartNew();
            int executed = 0;
            int index = 0;
            foreach (string raw in steps)
            {
                string step = raw.Trim();
                if (step.Length == 0) continue;
                index++;
                List<string> tok = Tokenize(step);
                if (tok.Count == 0) continue;
                string cmd = tok[0].ToLowerInvariant();
                string[] a = tok.ToArray();
                Stopwatch sw = Stopwatch.StartNew();
                int code;
                string output;
                TextWriter prev = Console.Out;
                StringWriter buf = new StringWriter();
                Console.SetOut(buf);
                try
                {
                    TaskStatus.Auto(cmd, a);
                    switch (cmd)
                    {
                        case "notify": code = TaskStatus.Notify(a); break;
                        case "status": code = Commands.Status(); break;
                        case "screen": code = Commands.Screen(a); break;
                        case "windows": code = Commands.Windows(); break;
                        case "focus": code = Commands.Focus(a); break;
                        case "tree": code = Commands.Tree(a); break;
                        case "highlight": code = Commands.Highlight(a); break;
                        case "move": code = Commands.Move(a); break;
                        case "click": code = Commands.Click(a); break;
                        case "drag": code = Commands.Drag(a); break;
                        case "scroll": code = Commands.Scroll(a); break;
                        case "type": code = Commands.Type(a); break;
                        case "key": code = Commands.Key(a); break;
                        case "sleep":
                        case "wait":
                            {
                                int ms;
                                if (tok.Count < 2 || !int.TryParse(tok[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out ms) || ms < 0 || ms > 60000)
                                    throw new UsageException("sleep <ms 0..60000>");
                                Thread.Sleep(ms);
                                Console.WriteLine("{\"ok\":true,\"action\":\"sleep\",\"ms\":" + Json.Num(ms) + "}");
                                code = Program.ExitOk;
                                break;
                            }
                        case "tile": code = Macros.Tile(a); break;
                        case "split": code = Macros.Split(a); break;
                        case "clip-file": code = Macros.ClipFile(a); break;
                        case "clip-img": code = Macros.ClipImg(a); break;
                        case "send-ai": code = Macros.SendAi(a); break;
                        case "batch": throw new UsageException("Nested batch is not supported");
                        default: throw new UsageException("Unknown command in batch: " + tok[0]);
                    }
                }
                catch (FailsafeException) { code = Program.ExitAborted; Json.Aborted(); }
                catch (UsageException ux) { code = Program.ExitUsage; Json.Fail("USAGE", ux.Message); }
                catch (Exception ex) { code = Program.ExitError; Json.Fail("EXCEPTION", ex.GetType().Name + ": " + ex.Message); }
                finally { Console.SetOut(prev); }
                output = buf.ToString().Trim();
                executed++;
                Console.WriteLine("{\"step\":" + Json.Num(index) + ",\"cmd\":" + Json.Str(step) + ",\"exit\":" + Json.Num(code) +
                    ",\"ms\":" + Json.Num(sw.ElapsedMilliseconds) + ",\"result\":" + (output.Length == 0 ? "null" : output.Replace("\r", "").Replace("\n", " ")) + "}");
                if (code != Program.ExitOk)
                {
                    Console.WriteLine("{\"ok\":false,\"action\":\"batch\",\"failedStep\":" + Json.Num(index) + ",\"steps\":" + Json.Num(executed) +
                        ",\"elapsedMs\":" + Json.Num(total.ElapsedMilliseconds) + "}");
                    return code;
                }
            }
            Console.WriteLine("{\"ok\":true,\"action\":\"batch\",\"steps\":" + Json.Num(executed) + ",\"elapsedMs\":" + Json.Num(total.ElapsedMilliseconds) + "}");
            return Program.ExitOk;
        }

        private static List<string> SplitTop(string s, char sep)
        {
            List<string> parts = new List<string>();
            StringBuilder cur = new StringBuilder();
            char quote = '\0';
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (quote != '\0')
                {
                    cur.Append(c);
                    if (c == quote) quote = '\0';
                    continue;
                }
                if (c == '"' || c == '\u201c') { quote = c == '\u201c' ? '\u201d' : '"'; cur.Append(c); continue; }
                if (c == sep) { parts.Add(cur.ToString()); cur.Length = 0; continue; }
                cur.Append(c);
            }
            parts.Add(cur.ToString());
            return parts;
        }

        private static List<string> Tokenize(string s)
        {
            List<string> tok = new List<string>();
            StringBuilder cur = new StringBuilder();
            bool inTok = false;
            char quote = '\0';
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (quote != '\0')
                {
                    if (c == quote) { quote = '\0'; continue; }
                    cur.Append(c);
                    continue;
                }
                if (c == '"' || c == '\u201c') { quote = c == '\u201c' ? '\u201d' : '"'; inTok = true; continue; }
                if (char.IsWhiteSpace(c))
                {
                    if (inTok) { tok.Add(cur.ToString()); cur.Length = 0; inTok = false; }
                    continue;
                }
                cur.Append(c);
                inTok = true;
            }
            if (inTok) tok.Add(cur.ToString());
            return tok;
        }
    }

    internal class UsageException : Exception
    {
        public UsageException(string m) : base(m) { }
    }

    // ---------------------------------------------------------------- arguments
    internal class Args
    {
        public List<string> Pos = new List<string>();
        public Dictionary<string, string> Opt = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public static Args Parse(string[] args, string[] valueOpts, string[] flagOpts)
        {
            Args a = new Args();
            for (int i = 1; i < args.Length; i++)
            {
                string s = args[i];
                if (s.StartsWith("--", StringComparison.Ordinal) && s.Length > 2)
                {
                    string name = s.Substring(2);
                    string inline = null;
                    int eq = name.IndexOf('=');
                    if (eq >= 0) { inline = name.Substring(eq + 1); name = name.Substring(0, eq); }
                    if (Array.IndexOf(flagOpts, name.ToLowerInvariant()) >= 0)
                    {
                        a.Flags.Add(name);
                        continue;
                    }
                    if (Array.IndexOf(valueOpts, name.ToLowerInvariant()) >= 0)
                    {
                        if (inline != null) { a.Opt[name] = inline; continue; }
                        if (i + 1 >= args.Length) throw new UsageException("Missing value for --" + name);
                        a.Opt[name] = args[++i];
                        continue;
                    }
                    throw new UsageException("Unknown option --" + name);
                }
                a.Pos.Add(s);
            }
            return a;
        }

        public bool Has(string flag) { return Flags.Contains(flag); }
        public string Get(string name, string def) { string v; return Opt.TryGetValue(name, out v) ? v : def; }

        public int GetInt(string name, int def)
        {
            string v;
            if (!Opt.TryGetValue(name, out v)) return def;
            int r;
            if (!int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out r))
                throw new UsageException("--" + name + " must be an integer");
            return r;
        }

        public int PosInt(int idx, string what)
        {
            if (idx >= Pos.Count) throw new UsageException("Missing argument <" + what + ">");
            int r;
            if (!int.TryParse(Pos[idx], NumberStyles.Integer, CultureInfo.InvariantCulture, out r))
                throw new UsageException("<" + what + "> must be an integer");
            return r;
        }

        public void RequirePos(int n, string usage)
        {
            if (Pos.Count < n) throw new UsageException("Usage: " + usage);
        }
    }

    // ---------------------------------------------------------------- shared task status
    internal static class TaskStatus
    {
        private static readonly string DirectoryPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".javis-desk");
        private static readonly string FilePath = Path.Combine(DirectoryPath, "task-status.json");

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool MoveFileEx(string existingFile, string newFile, int flags);

        private static string Clean(string value)
        {
            return (value ?? "").Replace("\r", " ").Replace("\n", " ").Replace("\t", " ").Trim();
        }

        public static int Notify(string[] args)
        {
            if (args.Length < 2) throw new UsageException("Usage: notify <running|done|error|idle> message");
            string state = args[1].ToLowerInvariant();
            if (state != "running" && state != "done" && state != "error" && state != "idle")
                throw new UsageException("notify state must be running, done, error or idle");
            if (args.Length < 3 && state != "idle")
                throw new UsageException("Usage: notify <running|done|error|idle> message");
            string text = args.Length > 2 ? Clean(string.Join(" ", args, 2, args.Length - 2)) : "";
            Stopwatch sw = Stopwatch.StartNew();
            long ts = Write(state, text);
            Console.WriteLine("{\"ok\":true,\"action\":\"notify\",\"state\":" + Json.Str(state) +
                ",\"text\":" + Json.Str(text) + ",\"ts\":" + Json.Num(ts) +
                ",\"path\":" + Json.Str(FilePath) + ",\"elapsedMs\":" +
                sw.Elapsed.TotalMilliseconds.ToString("0.00", CultureInfo.InvariantCulture) + "}");
            return Program.ExitOk;
        }

        public static void Auto(string cmd, string[] a)
        {
            string text = null;
            switch (cmd)
            {
                case "move":
                    text = a.Length >= 3 ? "正在移动到 (" + a[1] + ", " + a[2] + ")..." : "正在移动鼠标...";
                    break;
                case "click":
                    text = a.Length >= 3 ? "正在点击 (" + a[1] + ", " + a[2] + ")..." : "正在点击目标按钮...";
                    break;
                case "drag":
                    text = a.Length >= 5 ? "正在拖动到 (" + a[3] + ", " + a[4] + ")..." : "正在拖动...";
                    break;
                case "scroll": text = "正在滚动页面..."; break;
                case "type": text = "正在输入文字..."; break;
                case "key": text = a.Length >= 2 ? "正在按键 " + a[1] + "..." : "正在按键..."; break;
                case "focus": text = a.Length >= 2 ? "正在切换到 " + a[1] + "..." : "正在切换窗口..."; break;
                case "screen": text = "正在截取屏幕..."; break;
                case "batch": text = "正在执行连发操作..."; break;
            }
            if (text == null) return;
            text = Clean(text);
            if (text.Length > 120) text = text.Substring(0, 120) + "…";
            try { Write("running", text); }
            catch { } // Status reporting must never prevent the requested desktop action.
        }

        private static long Write(string state, string text)
        {
            if (!Directory.Exists(DirectoryPath)) Directory.CreateDirectory(DirectoryPath);
            string tmp = Path.Combine(DirectoryPath, ".task-status-" + Guid.NewGuid().ToString("N") + ".tmp");
            using (Mutex mutex = new Mutex(false, @"Local\JavisDeskTaskStatusWriter"))
            {
                bool locked = false;
                try
                {
                    try { locked = mutex.WaitOne(1000); }
                    catch (AbandonedMutexException) { locked = true; }
                    if (!locked) throw new IOException("Task status file is busy");
                    long ts = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
                    string json = "{\"state\":" + Json.Str(state) + ",\"text\":" + Json.Str(text) + ",\"ts\":" + Json.Num(ts) + "}";
                    File.WriteAllText(tmp, json, new UTF8Encoding(false));
                    for (int attempt = 0; ; attempt++)
                    {
                        if (MoveFileEx(tmp, FilePath, 1)) break;
                        int error = Marshal.GetLastWin32Error();
                        if (attempt >= 8 || (error != 5 && error != 32 && error != 33))
                            throw new System.ComponentModel.Win32Exception(error);
                        Thread.Sleep(2);
                    }
                    return ts;
                }
                finally
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                    if (locked) mutex.ReleaseMutex();
                }
            }
        }
    }

    // ---------------------------------------------------------------- JSON
    internal static class Json
    {
        public static string Str(string s)
        {
            if (s == null) return "null";
            StringBuilder sb = new StringBuilder(s.Length + 2);
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }

        public static string Num(int v) { return v.ToString(CultureInfo.InvariantCulture); }
        public static string Num(long v) { return v.ToString(CultureInfo.InvariantCulture); }
        public static string Bool(bool b) { return b ? "true" : "false"; }

        public static void Fail(string code, string message)
        {
            Console.WriteLine("{\"ok\":false,\"error\":" + Str(code) + ",\"message\":" + Str(message) + "}");
        }

        public static void Aborted()
        {
            Console.WriteLine("{\"ok\":false,\"error\":\"ABORTED_FAILSAFE\"}");
        }
    }

    // ---------------------------------------------------------------- native
    internal static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X; public int Y; }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        public struct SIZE { public int cx; public int cy; }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public struct BLENDFUNCTION
        {
            public byte BlendOp;
            public byte BlendFlags;
            public byte SourceConstantAlpha;
            public byte AlphaFormat;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Explicit)]
        public struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct INPUT
        {
            public uint type;
            public InputUnion U;
        }

        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        public const int SM_XVIRTUALSCREEN = 76;
        public const int SM_YVIRTUALSCREEN = 77;
        public const int SM_CXVIRTUALSCREEN = 78;
        public const int SM_CYVIRTUALSCREEN = 79;

        public const uint INPUT_MOUSE = 0;
        public const uint INPUT_KEYBOARD = 1;

        public const uint MOUSEEVENTF_MOVE = 0x0001;
        public const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        public const uint MOUSEEVENTF_LEFTUP = 0x0004;
        public const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
        public const uint MOUSEEVENTF_RIGHTUP = 0x0010;
        public const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
        public const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
        public const uint MOUSEEVENTF_WHEEL = 0x0800;
        public const uint MOUSEEVENTF_VIRTUALDESK = 0x4000;
        public const uint MOUSEEVENTF_ABSOLUTE = 0x8000;

        public const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        public const uint KEYEVENTF_KEYUP = 0x0002;
        public const uint KEYEVENTF_UNICODE = 0x0004;

        public const int WS_EX_TOPMOST = 0x00000008;
        public const int WS_EX_TRANSPARENT = 0x00000020;
        public const int WS_EX_TOOLWINDOW = 0x00000080;
        public const int WS_EX_LAYERED = 0x00080000;
        public const int WS_EX_NOACTIVATE = 0x08000000;
        public const int WS_POPUP = unchecked((int)0x80000000);

        public const int SW_SHOWNOACTIVATE = 4;
        public const int SW_RESTORE = 9;
        public const int SW_SHOW = 5;

        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        public const uint SWP_NOSIZE = 0x0001;
        public const uint SWP_NOMOVE = 0x0002;
        public const uint SWP_NOACTIVATE = 0x0010;
        public const uint SWP_SHOWWINDOW = 0x0040;

        public const int ULW_ALPHA = 0x02;
        public const byte AC_SRC_OVER = 0x00;
        public const byte AC_SRC_ALPHA = 0x01;

        public const int GWL_EXSTYLE = -20;
        public const int DWMWA_CLOAKED = 14;

        [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int cmd);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, StringBuilder sb, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowTextLength(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll")] public static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hWnd, int index);
        [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
        [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")] public static extern uint TimeBeginPeriod(uint period);
        [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint SendInput(uint nInputs, INPUT[] inputs, int cbSize);
        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize,
            IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
        [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr hDC);
        [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);
        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr hObject);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out RECT value, int size);
        public const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;

        public static POINT Cursor()
        {
            POINT p;
            GetCursorPos(out p);
            return p;
        }

        public static bool FailsafeTriggered()
        {
            POINT p;
            if (!GetCursorPos(out p)) return false;
            return p.X <= 5 && p.Y <= 5;
        }

        public static string WindowTitle(IntPtr h)
        {
            int len = GetWindowTextLength(h);
            if (len <= 0) return "";
            StringBuilder sb = new StringBuilder(len + 2);
            GetWindowText(h, sb, sb.Capacity);
            return sb.ToString();
        }
    }

    // ---------------------------------------------------------------- input
    internal static class Input
    {
        public static void MoveAbsolute(int x, int y)
        {
            int vx = Native.GetSystemMetrics(Native.SM_XVIRTUALSCREEN);
            int vy = Native.GetSystemMetrics(Native.SM_YVIRTUALSCREEN);
            int vw = Native.GetSystemMetrics(Native.SM_CXVIRTUALSCREEN);
            int vh = Native.GetSystemMetrics(Native.SM_CYVIRTUALSCREEN);
            if (vw <= 1) vw = 2;
            if (vh <= 1) vh = 2;
            Native.INPUT inp = new Native.INPUT();
            inp.type = Native.INPUT_MOUSE;
            inp.U.mi.dx = (int)Math.Round((x - vx) * 65535.0 / (vw - 1));
            inp.U.mi.dy = (int)Math.Round((y - vy) * 65535.0 / (vh - 1));
            inp.U.mi.dwFlags = Native.MOUSEEVENTF_MOVE | Native.MOUSEEVENTF_ABSOLUTE | Native.MOUSEEVENTF_VIRTUALDESK;
            Send(new Native.INPUT[] { inp });
        }

        public static void MouseButton(string button, bool down)
        {
            Native.INPUT inp = new Native.INPUT();
            inp.type = Native.INPUT_MOUSE;
            if (button == "right") inp.U.mi.dwFlags = down ? Native.MOUSEEVENTF_RIGHTDOWN : Native.MOUSEEVENTF_RIGHTUP;
            else if (button == "middle") inp.U.mi.dwFlags = down ? Native.MOUSEEVENTF_MIDDLEDOWN : Native.MOUSEEVENTF_MIDDLEUP;
            else inp.U.mi.dwFlags = down ? Native.MOUSEEVENTF_LEFTDOWN : Native.MOUSEEVENTF_LEFTUP;
            Send(new Native.INPUT[] { inp });
        }

        public static void Wheel(int notches)
        {
            Native.INPUT inp = new Native.INPUT();
            inp.type = Native.INPUT_MOUSE;
            inp.U.mi.mouseData = unchecked((uint)(notches * 120));
            inp.U.mi.dwFlags = Native.MOUSEEVENTF_WHEEL;
            Send(new Native.INPUT[] { inp });
        }

        public static void KeyVk(ushort vk, bool down)
        {
            Native.INPUT inp = new Native.INPUT();
            inp.type = Native.INPUT_KEYBOARD;
            inp.U.ki.wVk = vk;
            uint f = down ? 0u : Native.KEYEVENTF_KEYUP;
            if (IsExtended(vk)) f |= Native.KEYEVENTF_EXTENDEDKEY;
            inp.U.ki.dwFlags = f;
            Send(new Native.INPUT[] { inp });
        }

        public static void KeyUnicode(char c, bool down)
        {
            Native.INPUT inp = new Native.INPUT();
            inp.type = Native.INPUT_KEYBOARD;
            inp.U.ki.wVk = 0;
            inp.U.ki.wScan = c;
            inp.U.ki.dwFlags = Native.KEYEVENTF_UNICODE | (down ? 0u : Native.KEYEVENTF_KEYUP);
            Send(new Native.INPUT[] { inp });
        }

        private static bool IsExtended(ushort vk)
        {
            switch (vk)
            {
                case 0x21: case 0x22: case 0x23: case 0x24: // pgup pgdn end home
                case 0x25: case 0x26: case 0x27: case 0x28: // arrows
                case 0x2D: case 0x2E: // insert delete
                case 0x5B: case 0x5C: // win
                case 0xA3: case 0xA5: // right ctrl / right alt
                case 0x90: // numlock
                    return true;
                default:
                    return false;
            }
        }

        private static void Send(Native.INPUT[] inputs)
        {
            uint sent = Native.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(Native.INPUT)));
            if (sent != inputs.Length)
                throw new InvalidOperationException("SendInput failed (sent " + sent + " of " + inputs.Length + ", win32 error " + Marshal.GetLastWin32Error() + ")");
        }

        private static Native.INPUT MouseEvent(uint flags)
        {
            Native.INPUT inp = new Native.INPUT();
            inp.type = Native.INPUT_MOUSE;
            inp.U.mi.dwFlags = flags;
            return inp;
        }

        private static Native.INPUT MoveEvent(int x, int y)
        {
            int vx = Native.GetSystemMetrics(Native.SM_XVIRTUALSCREEN);
            int vy = Native.GetSystemMetrics(Native.SM_YVIRTUALSCREEN);
            int vw = Native.GetSystemMetrics(Native.SM_CXVIRTUALSCREEN);
            int vh = Native.GetSystemMetrics(Native.SM_CYVIRTUALSCREEN);
            if (vw <= 1) vw = 2;
            if (vh <= 1) vh = 2;
            Native.INPUT inp = MouseEvent(Native.MOUSEEVENTF_MOVE | Native.MOUSEEVENTF_ABSOLUTE | Native.MOUSEEVENTF_VIRTUALDESK);
            inp.U.mi.dx = (int)Math.Round((x - vx) * 65535.0 / (vw - 1));
            inp.U.mi.dy = (int)Math.Round((y - vy) * 65535.0 / (vh - 1));
            return inp;
        }

        public static void ClickAt(int x, int y, string button, bool dbl)
        {
            uint down = button == "right" ? Native.MOUSEEVENTF_RIGHTDOWN :
                button == "middle" ? Native.MOUSEEVENTF_MIDDLEDOWN : Native.MOUSEEVENTF_LEFTDOWN;
            uint up = button == "right" ? Native.MOUSEEVENTF_RIGHTUP :
                button == "middle" ? Native.MOUSEEVENTF_MIDDLEUP : Native.MOUSEEVENTF_LEFTUP;
            List<Native.INPUT> list = new List<Native.INPUT>();
            list.Add(MoveEvent(x, y));
            int count = dbl ? 2 : 1;
            for (int n = 0; n < count; n++)
            {
                list.Add(MouseEvent(down));
                list.Add(MouseEvent(up));
            }
            try
            {
                Send(list.ToArray());
            }
            catch
            {
                try { MouseButton(button, false); } catch { }
                throw;
            }
        }

        // Smooth cubic ease-in-out glide. Checks failsafe before every step.
        public static bool Glide(int tx, int ty, int ms)
        {
            if (Native.FailsafeTriggered()) return false;
            Native.POINT start = Native.Cursor();
            double dist = Math.Sqrt(Math.Pow(tx - start.X, 2) + Math.Pow(ty - start.Y, 2));
            if (ms < 0) ms = 0;
            int steps = ms <= 0 ? 1 : Math.Max(1, Math.Min(240, ms / 8));
            if (dist < 1.0) steps = 1;
            Stopwatch sw = Stopwatch.StartNew();
            for (int i = 1; i <= steps; i++)
            {
                if (Native.FailsafeTriggered()) return false;
                double t = (double)i / steps;
                double e = t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
                int x = (int)Math.Round(start.X + (tx - start.X) * e);
                int y = (int)Math.Round(start.Y + (ty - start.Y) * e);
                if (i == steps) { x = tx; y = ty; }
                MoveAbsolute(x, y);
                if (ms > 0 && i < steps)
                {
                    int target = (int)Math.Round(ms * (double)i / steps);
                    int wait = target - (int)sw.ElapsedMilliseconds;
                    if (wait > 0) Thread.Sleep(wait);
                }
            }
            if (ms > 0)
            {
                int wait = ms - (int)sw.ElapsedMilliseconds;
                if (wait > 0) Thread.Sleep(Math.Min(wait, ms));
            }
            return true;
        }

        private static Native.INPUT VkInput(ushort vk, bool down)
        {
            Native.INPUT inp = new Native.INPUT();
            inp.type = Native.INPUT_KEYBOARD;
            inp.U.ki.wVk = vk;
            uint f = down ? 0u : Native.KEYEVENTF_KEYUP;
            if (IsExtended(vk)) f |= Native.KEYEVENTF_EXTENDEDKEY;
            inp.U.ki.dwFlags = f;
            return inp;
        }

        private static Native.INPUT UnicodeInput(char c, bool down)
        {
            Native.INPUT inp = new Native.INPUT();
            inp.type = Native.INPUT_KEYBOARD;
            inp.U.ki.wVk = 0;
            inp.U.ki.wScan = c;
            inp.U.ki.dwFlags = Native.KEYEVENTF_UNICODE | (down ? 0u : Native.KEYEVENTF_KEYUP);
            return inp;
        }

        // One SendInput call for the whole string (chunked only past 200 chars, 5 ms between chunks).
        // UTF-16 code units go out as KEYEVENTF_UNICODE, so Chinese and surrogate pairs are preserved
        // and the user's clipboard is never touched.
        public static void TypeText(string text)
        {
            const int chunkChars = 200;
            List<Native.INPUT> buf = new List<Native.INPUT>();
            int inChunk = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\r')
                {
                    if (i + 1 < text.Length && text[i + 1] == '\n') continue;
                    buf.Add(VkInput(0x0D, true));
                    buf.Add(VkInput(0x0D, false));
                }
                else if (c == '\n')
                {
                    buf.Add(VkInput(0x0D, true));
                    buf.Add(VkInput(0x0D, false));
                }
                else if (c == '\t')
                {
                    buf.Add(VkInput(0x09, true));
                    buf.Add(VkInput(0x09, false));
                }
                else
                {
                    buf.Add(UnicodeInput(c, true));
                    buf.Add(UnicodeInput(c, false));
                }
                inChunk++;
                if (inChunk >= chunkChars && i + 1 < text.Length)
                {
                    Send(buf.ToArray());
                    buf.Clear();
                    inChunk = 0;
                    Thread.Sleep(5);
                }
            }
            if (buf.Count > 0) Send(buf.ToArray());
        }
    }
    // ---------------------------------------------------------------- overlay
    internal class OverlayForm : Form
    {
        private readonly Bitmap bmp;
        private readonly int px, py;

        public OverlayForm(Bitmap b, int x, int y)
        {
            bmp = b; px = x; py = y;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.Style = Native.WS_POPUP;
                cp.ExStyle |= Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOPMOST
                           | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Push();
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_MOUSEACTIVATE = 0x0021;
            const int MA_NOACTIVATE = 3;
            const int WM_NCHITTEST = 0x0084;
            const int HTTRANSPARENT = -1;
            if (m.Msg == WM_MOUSEACTIVATE) { m.Result = (IntPtr)MA_NOACTIVATE; return; }
            if (m.Msg == WM_NCHITTEST) { m.Result = (IntPtr)HTTRANSPARENT; return; }
            base.WndProc(ref m);
        }

        private void Push()
        {
            IntPtr screenDc = Native.GetDC(IntPtr.Zero);
            IntPtr memDc = Native.CreateCompatibleDC(screenDc);
            IntPtr hBmp = IntPtr.Zero;
            IntPtr old = IntPtr.Zero;
            try
            {
                hBmp = bmp.GetHbitmap(Color.FromArgb(0));
                old = Native.SelectObject(memDc, hBmp);
                Native.SIZE size = new Native.SIZE();
                size.cx = bmp.Width; size.cy = bmp.Height;
                Native.POINT src = new Native.POINT();
                Native.POINT dst = new Native.POINT();
                dst.X = px; dst.Y = py;
                Native.BLENDFUNCTION blend = new Native.BLENDFUNCTION();
                blend.BlendOp = Native.AC_SRC_OVER;
                blend.BlendFlags = 0;
                blend.SourceConstantAlpha = 255;
                blend.AlphaFormat = Native.AC_SRC_ALPHA;
                Native.UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, Native.ULW_ALPHA);
                Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0,
                    Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            }
            finally
            {
                Native.ReleaseDC(IntPtr.Zero, screenDc);
                if (hBmp != IntPtr.Zero)
                {
                    Native.SelectObject(memDc, old);
                    Native.DeleteObject(hBmp);
                }
                Native.DeleteDC(memDc);
            }
        }
    }

    internal class Overlay : IDisposable
    {
        private Thread thread;
        private OverlayForm form;
        private readonly ManualResetEvent ready = new ManualResetEvent(false);

        public static Overlay ShowTarget(int x, int y, int w, int h, string label, bool ring)
        {
            Overlay o = new Overlay();
            o.Start(x, y, w, h, label, ring);
            return o;
        }

        private void Start(int x, int y, int w, int h, string label, bool ring)
        {
            thread = new Thread(delegate ()
            {
                try
                {
                    Bitmap bmp;
                    int ox, oy;
                    Render(x, y, w, h, label, ring, out bmp, out ox, out oy);
                    form = new OverlayForm(bmp, ox, oy);
                    form.Shown += delegate { ready.Set(); };
                    Native.ShowWindow(form.Handle, Native.SW_SHOWNOACTIVATE);
                    form.Visible = true;
                    Application.Run(form);
                    bmp.Dispose();
                }
                catch { ready.Set(); }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            ready.WaitOne(1500);
            Thread.Sleep(60); // let the compositor present the overlay
        }

        public void Close()
        {
            try
            {
                OverlayForm f = form;
                if (f != null && f.IsHandleCreated)
                {
                    f.BeginInvoke(new MethodInvoker(delegate { try { f.Close(); } catch { } }));
                }
            }
            catch { }
            if (thread != null) thread.Join(1500);
        }

        public void Dispose() { Close(); }

        private static GraphicsPath RoundRect(RectangleF r, float radius)
        {
            GraphicsPath p = new GraphicsPath();
            float d = radius * 2;
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            if (d <= 0) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        private static void Render(int x, int y, int w, int h, string label, bool ring,
            out Bitmap bmp, out int ox, out int oy)
        {
            if (w < 2) w = 2;
            if (h < 2) h = 2;
            const int pad = 26;
            int labelH = 0, labelW = 0;
            Font font = new Font("Microsoft YaHei UI", 11f, FontStyle.Bold, GraphicsUnit.Point);
            SizeF ts = SizeF.Empty;
            bool hasLabel = !string.IsNullOrEmpty(label);
            using (Bitmap tmp = new Bitmap(1, 1))
            using (Graphics g0 = Graphics.FromImage(tmp))
            {
                if (hasLabel)
                {
                    ts = g0.MeasureString(label, font);
                    labelW = (int)Math.Ceiling(ts.Width) + 22;
                    labelH = (int)Math.Ceiling(ts.Height) + 10;
                }
            }
            int contentW = Math.Max(w, labelW);
            int topExtra = hasLabel ? labelH + 8 : 0;
            int bw = contentW + pad * 2;
            int bh = h + pad * 2 + topExtra;
            ox = x - pad - (contentW - w) / 2;
            oy = y - pad - topExtra;

            bmp = new Bitmap(bw, bh, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);

                float rx = pad + (contentW - w) / 2f;
                float ry = pad + topExtra;
                RectangleF rect = new RectangleF(rx, ry, w, h);
                float radius = Math.Min(12f, Math.Min(w, h) / 3f);

                Color cyan = Color.FromArgb(255, 0, 229, 255);
                Color coral = Color.FromArgb(255, 255, 107, 107);

                // outer glow
                for (int i = 7; i >= 1; i--)
                {
                    RectangleF gr = RectangleF.Inflate(rect, i * 2.2f, i * 2.2f);
                    using (GraphicsPath gp = RoundRect(gr, radius + i * 2.2f))
                    using (Pen pen = new Pen(Color.FromArgb(10 + (7 - i) * 5, cyan), 2.4f))
                        g.DrawPath(pen, gp);
                }
                // soft fill
                using (GraphicsPath fp = RoundRect(rect, radius))
                using (Brush fb = new SolidBrush(Color.FromArgb(28, cyan)))
                    g.FillPath(fb, fp);
                // main border: cyan with coral accent on the inner stroke
                using (GraphicsPath bp = RoundRect(rect, radius))
                using (Pen pen = new Pen(cyan, 3f))
                    g.DrawPath(pen, bp);
                RectangleF inner = RectangleF.Inflate(rect, -3.5f, -3.5f);
                if (inner.Width > 2 && inner.Height > 2)
                {
                    using (GraphicsPath ip = RoundRect(inner, Math.Max(1f, radius - 3f)))
                    using (Pen pen = new Pen(Color.FromArgb(200, coral), 1.4f))
                        g.DrawPath(pen, ip);
                }
                // corner brackets
                float bl = Math.Min(18f, Math.Min(w, h) / 3f);
                using (Pen cp = new Pen(coral, 3.2f))
                {
                    cp.StartCap = LineCap.Round; cp.EndCap = LineCap.Round;
                    float L = rect.Left - 5, T = rect.Top - 5, R = rect.Right + 5, B = rect.Bottom + 5;
                    g.DrawLine(cp, L, T + bl, L, T); g.DrawLine(cp, L, T, L + bl, T);
                    g.DrawLine(cp, R - bl, T, R, T); g.DrawLine(cp, R, T, R, T + bl);
                    g.DrawLine(cp, L, B - bl, L, B); g.DrawLine(cp, L, B, L + bl, B);
                    g.DrawLine(cp, R - bl, B, R, B); g.DrawLine(cp, R, B, R, B - bl);
                }
                if (ring)
                {
                    float cx = rect.Left + rect.Width / 2f, cy = rect.Top + rect.Height / 2f;
                    float rr = Math.Min(16f, Math.Min(w, h) / 2f);
                    using (Pen rp = new Pen(Color.FromArgb(230, coral), 2.2f))
                        g.DrawEllipse(rp, cx - rr, cy - rr, rr * 2, rr * 2);
                    using (Brush rb = new SolidBrush(Color.FromArgb(220, cyan)))
                        g.FillEllipse(rb, cx - 3, cy - 3, 6, 6);
                }

                if (hasLabel)
                {
                    float lx = rx + w / 2f - labelW / 2f;
                    float ly = pad - 2;
                    RectangleF pill = new RectangleF(lx, ly, labelW, labelH);
                    using (GraphicsPath pp = RoundRect(pill, labelH / 2f))
                    {
                        using (Brush pb = new SolidBrush(Color.FromArgb(225, 12, 20, 32)))
                            g.FillPath(pb, pp);
                        using (Pen pe = new Pen(cyan, 1.6f))
                            g.DrawPath(pe, pp);
                    }
                    using (Brush tb = new SolidBrush(Color.White))
                    using (StringFormat sf = new StringFormat())
                    {
                        sf.Alignment = StringAlignment.Center;
                        sf.LineAlignment = StringAlignment.Center;
                        g.DrawString(label, font, tb, pill, sf);
                    }
                }
            }
            font.Dispose();
        }
    }

    // ---------------------------------------------------------------- independent virtual cursor
    internal class FailsafeException : Exception { }

    internal static class CursorState
    {
        public static readonly string FilePath = Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".javis-desk"), "cursor.state");

        public static bool TryLoad(out Point p)
        {
            p = Point.Empty;
            try
            {
                if (!File.Exists(FilePath)) return false;
                string[] parts = File.ReadAllText(FilePath).Trim().Split(',');
                int x, y;
                if (parts.Length == 2 &&
                    int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out x) &&
                    int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out y))
                {
                    p = new Point(x, y);
                    return true;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return false;
        }

        public static Point LoadOrDefault()
        {
            Point p;
            if (TryLoad(out p) && SystemInformation.VirtualScreen.Contains(p)) return p;
            Rectangle b = System.Windows.Forms.Screen.PrimaryScreen.Bounds;
            return new Point(b.Left + b.Width / 2, b.Top + b.Height / 2);
        }

        public static void Save(Point p)
        {
            string dir = Path.GetDirectoryName(FilePath);
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, Json.Num(p.X) + "," + Json.Num(p.Y), new UTF8Encoding(false));
            if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null);
            else File.Move(tmp, FilePath);
        }
    }

    internal class CursorForm : Form
    {
        public CursorForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            TopMost = true;
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.Style = Native.WS_POPUP;
                cp.ExStyle |= Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOPMOST
                           | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
                return cp;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0021) { m.Result = (IntPtr)3; return; }       // WM_MOUSEACTIVATE -> MA_NOACTIVATE
            if (m.Msg == 0x0084) { m.Result = (IntPtr)(-1); return; }    // WM_NCHITTEST -> HTTRANSPARENT
            if (m.Msg == 0x02E0) { m.Result = IntPtr.Zero; return; }     // WM_DPICHANGED: keep physical size
            base.WndProc(ref m);
        }
    }

    internal class VirtualCursor : IDisposable
    {
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Native.POINT pt, uint flags);
        [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);

        private CursorForm form;
        private Bitmap bmp;
        private Font font;
        private string text;
        private float scale = 1f;
        private int hx, hy;
        private float badgeW, badgeH;
        private bool flipX, flipY;
        private double ripple = -1;
        private bool closed;
        public Point Position { get; private set; }
        public Point StartPosition { get; private set; }

        public VirtualCursor(string label)
        {
            StartPosition = CursorState.LoadOrDefault();
            Position = StartPosition;
            text = string.IsNullOrEmpty(label) ? "" : label.Replace("\r", " ").Replace("\n", " ");
            try
            {
                scale = GetScale(Position);
                font = new Font("Microsoft YaHei UI", 11f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
                using (Bitmap tmp = new Bitmap(1, 1))
                using (Graphics g = Graphics.FromImage(tmp))
                {
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    SizeF sz = g.MeasureString(text, font);
                    float maxText = Math.Min(280f * scale, System.Windows.Forms.Screen.PrimaryScreen.Bounds.Width * 0.4f);
                    if (sz.Width > maxText)
                    {
                        while (text.Length > 1 && g.MeasureString(text + "\u2026", font).Width > maxText)
                        {
                            text = text.Substring(0, text.Length - 1);
                            if (text.Length > 0 && char.IsHighSurrogate(text[text.Length - 1]))
                                text = text.Substring(0, text.Length - 1);
                        }
                        text += "\u2026";
                        sz = g.MeasureString(text, font);
                    }
                    badgeW = text.Length == 0 ? 0 : (float)Math.Ceiling(sz.Width) + 14f * scale;
                    badgeH = text.Length == 0 ? 0 : (float)Math.Ceiling(sz.Height + 6f * scale);
                }
                hx = (int)Math.Ceiling(Math.Max(30f * scale, badgeW + 24f * scale));
                hy = (int)Math.Ceiling(Math.Max(30f * scale, badgeH + 30f * scale));
                bmp = new Bitmap(hx * 2, hy * 2, PixelFormat.Format32bppPArgb);
                bmp.SetResolution(96f, 96f);
                UpdateFlip();
                Render();
                form = new CursorForm();
                form.Bounds = new Rectangle(Position.X - hx, Position.Y - hy, bmp.Width, bmp.Height);
                IntPtr h = form.Handle;
                Present();
                Native.ShowWindow(h, Native.SW_SHOWNOACTIVATE);
                form.Visible = true;
                Present();
                Native.SetWindowPos(h, Native.HWND_TOPMOST, Position.X - hx, Position.Y - hy, bmp.Width, bmp.Height,
                    Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
                Application.DoEvents();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private static float GetScale(Point p)
        {
            try
            {
                Native.POINT pt = new Native.POINT();
                pt.X = p.X; pt.Y = p.Y;
                IntPtr mon = MonitorFromPoint(pt, 2);
                uint dx, dy;
                if (GetDpiForMonitor(mon, 0, out dx, out dy) == 0 && dx > 0)
                    return Math.Max(1f, dx / 96f);
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
                return Math.Max(1f, g.DpiX / 96f);
        }

        private static GraphicsPath Pill(RectangleF r, float radius)
        {
            GraphicsPath p = new GraphicsPath();
            float d = Math.Min(radius * 2f, Math.Min(r.Width, r.Height));
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        private static void Stroke(Graphics g, GraphicsPath p, Color c, float width)
        {
            using (Pen pen = new Pen(c, width))
            {
                pen.LineJoin = LineJoin.Round;
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                g.DrawPath(pen, p);
            }
        }

        private bool UpdateFlip()
        {
            if (text.Length == 0) return false;
            Rectangle mon = System.Windows.Forms.Screen.FromPoint(Position).Bounds;
            bool nx = Position.X + 14f * scale + badgeW + 4f * scale > mon.Right;
            bool ny = Position.Y + 18f * scale + badgeH + 4f * scale > mon.Bottom;
            bool changed = nx != flipX || ny != flipY;
            flipX = nx; flipY = ny;
            return changed;
        }

        private void Render()
        {
            float s = scale;
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

                if (ripple >= 0 && ripple <= 1)
                {
                    float t = (float)ripple;
                    float r = (4f + 12f * t) * s;
                    int alpha = (int)Math.Round(170 * (1f - t));
                    using (Pen pen = new Pen(Color.FromArgb(alpha, 255, 255, 255), 3f))
                        g.DrawEllipse(pen, hx - r, hy - r, r * 2, r * 2);
                    using (Pen pen = new Pen(Color.FromArgb(alpha, 0, 0, 0), 1.5f))
                        g.DrawEllipse(pen, hx - r, hy - r, r * 2, r * 2);
                }

                if (text.Length > 0)
                {
                    float bx = flipX ? hx - 5f * s - badgeW : hx + 14f * s;
                    float by = flipY ? hy - 5f * s - badgeH : hy + 18f * s;
                    RectangleF badge = new RectangleF(bx, by, badgeW, badgeH);
                    using (GraphicsPath p = Pill(badge, 4f * s))
                    {
                        using (Brush b = new SolidBrush(Color.FromArgb(220, 30, 30, 30)))
                            g.FillPath(b, p);
                    }
                    using (Brush b = new SolidBrush(Color.White))
                    using (StringFormat sf = new StringFormat())
                    {
                        sf.Alignment = StringAlignment.Center;
                        sf.LineAlignment = StringAlignment.Center;
                        sf.FormatFlags |= StringFormatFlags.NoWrap;
                        g.DrawString(text, font, b, badge, sf);
                    }
                }

                // Standard cursor proportions: about 36 x 24 physical pixels at 200% DPI,
                // including the thin white outline.
                using (GraphicsPath arrow = new GraphicsPath())
                {
                    float w = 10f * s;
                    float h = 16f * s;
                    float[,] points = new float[,] {
                        { 0f, 0f },
                        { 0f, 0.900f },
                        { 0.320f, 0.690f },
                        { 0.535f, 1f },
                        { 0.750f, 0.930f },
                        { 0.535f, 0.625f },
                        { 1f, 0.625f }
                    };
                    PointF[] pts = new PointF[points.GetLength(0)];
                    for (int i = 0; i < pts.Length; i++)
                        pts[i] = new PointF(hx + points[i, 0] * w, hy + points[i, 1] * h);
                    arrow.AddPolygon(pts);

                    using (GraphicsPath shadow = (GraphicsPath)arrow.Clone())
                    using (Matrix m = new Matrix())
                    {
                        m.Translate(1f, 1.5f);
                        shadow.Transform(m);
                        Stroke(g, shadow, Color.FromArgb(45, 0, 0, 0), 4f);
                    }
                    // Half of this stroke is covered by the fill, leaving a 1.8 px white border.
                    Stroke(g, arrow, Color.FromArgb(255, 255, 255, 255), 3.6f);
                    using (Brush b = new SolidBrush(Color.FromArgb(255, 0, 0, 0)))
                        g.FillPath(b, arrow);
                }
            }
        }

        private void Present()
        {
            IntPtr screenDc = Native.GetDC(IntPtr.Zero);
            IntPtr memDc = IntPtr.Zero;
            IntPtr hBmp = IntPtr.Zero;
            IntPtr old = IntPtr.Zero;
            try
            {
                memDc = Native.CreateCompatibleDC(screenDc);
                hBmp = bmp.GetHbitmap(Color.FromArgb(0));
                old = Native.SelectObject(memDc, hBmp);
                Native.SIZE size = new Native.SIZE(); size.cx = bmp.Width; size.cy = bmp.Height;
                Native.POINT src = new Native.POINT();
                Native.POINT dst = new Native.POINT(); dst.X = Position.X - hx; dst.Y = Position.Y - hy;
                Native.BLENDFUNCTION blend = new Native.BLENDFUNCTION();
                blend.BlendOp = Native.AC_SRC_OVER;
                blend.SourceConstantAlpha = 255;
                blend.AlphaFormat = Native.AC_SRC_ALPHA;
                if (!Native.UpdateLayeredWindow(form.Handle, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, Native.ULW_ALPHA))
                    throw new InvalidOperationException("UpdateLayeredWindow failed, win32 error " + Marshal.GetLastWin32Error());
            }
            finally
            {
                if (hBmp != IntPtr.Zero)
                {
                    Native.SelectObject(memDc, old);
                    Native.DeleteObject(hBmp);
                }
                if (memDc != IntPtr.Zero) Native.DeleteDC(memDc);
                if (screenDc != IntPtr.Zero) Native.ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        public static void CheckFailsafe()
        {
            if (Native.FailsafeTriggered()) throw new FailsafeException();
        }

        public static double Ease(double t)
        {
            if (t <= 0) return 0;
            if (t >= 1) return 1;
            return t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
        }

        public static Point Interpolate(Point a, Point b, double e)
        {
            return new Point((int)Math.Round(a.X + (b.X - a.X) * e), (int)Math.Round(a.Y + (b.Y - a.Y) * e));
        }

        public void Place(Point p)
        {
            Position = p;
            if (UpdateFlip()) PresentAfterRender();
            else Native.SetWindowPos(form.Handle, Native.HWND_TOPMOST, p.X - hx, p.Y - hy, 0, 0,
                Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            Application.DoEvents();
        }

        private void PresentAfterRender()
        {
            Render();
            Present();
        }

        // realMode: 0 = virtual only, 1 = move real cursor independently to target, 2 = real cursor follows virtual cursor (drag)
        public void Glide(int x, int y, int ms, int realMode)
        {
            CheckFailsafe();
            Point start = Position;
            Point end = new Point(x, y);
            Point realStart = Point.Empty;
            if (realMode == 1)
            {
                Native.POINT c = Native.Cursor();
                realStart = new Point(c.X, c.Y);
            }
            Stopwatch sw = Stopwatch.StartNew();
            while (true)
            {
                CheckFailsafe();
                double t = ms <= 0 ? 1 : Math.Min(1.0, sw.Elapsed.TotalMilliseconds / ms);
                double e = Ease(t);
                Point p = t >= 1 ? end : Interpolate(start, end, e);
                if (realMode == 1)
                {
                    Point rp = t >= 1 ? end : Interpolate(realStart, end, e);
                    Input.MoveAbsolute(rp.X, rp.Y);
                }
                else if (realMode == 2)
                {
                    Input.MoveAbsolute(p.X, p.Y);
                }
                Place(p);
                if (t >= 1) break;
                double remaining = ms - sw.Elapsed.TotalMilliseconds;
                Thread.Sleep((int)Math.Max(1, Math.Min(16, Math.Ceiling(remaining))));
            }
            CursorState.Save(Position);
        }

        public void Hold(int ms, bool showRipple)
        {
            Stopwatch sw = Stopwatch.StartNew();
            int rippleDuration = showRipple ? Math.Min(450, Math.Max(ms, 15)) : 0;
            int total = Math.Max(ms, rippleDuration);
            while (true)
            {
                CheckFailsafe();
                double elapsed = sw.Elapsed.TotalMilliseconds;
                if (showRipple)
                {
                    ripple = elapsed >= rippleDuration ? -1 : elapsed / rippleDuration;
                    PresentAfterRender();
                    if (elapsed >= rippleDuration) showRipple = false;
                }
                Application.DoEvents();
                if (elapsed >= total) break;
                Thread.Sleep((int)Math.Max(1, Math.Min(16, Math.Ceiling(total - elapsed))));
            }
        }

        public void Dispose()
        {
            if (closed) return;
            closed = true;
            try
            {
                if (form != null)
                {
                    CursorState.Save(Position);
                    form.Close();
                    form.Dispose();
                    form = null;
                }
            }
            finally
            {
                if (bmp != null) { bmp.Dispose(); bmp = null; }
                if (font != null) { font.Dispose(); font = null; }
            }
        }
    }

    // ---------------------------------------------------------------- windows
    internal class WinInfo
    {
        public IntPtr Hwnd;
        public uint Pid;
        public string Title;
        public int X, Y, W, H;
        public bool Active;
    }

    internal static class WinList
    {
        public static List<WinInfo> Enumerate()
        {
            List<WinInfo> list = new List<WinInfo>();
            IntPtr fg = Native.GetForegroundWindow();
            IntPtr shell = Native.GetShellWindow();
            Native.EnumWindows(delegate (IntPtr h, IntPtr lp)
            {
                if (h == shell) return true;
                if (!Native.IsWindowVisible(h)) return true;
                string title = Native.WindowTitle(h);
                if (string.IsNullOrEmpty(title)) return true;
                int cloaked = 0;
                try { Native.DwmGetWindowAttribute(h, Native.DWMWA_CLOAKED, out cloaked, sizeof(int)); } catch { }
                if (cloaked != 0) return true;
                int ex = Native.GetWindowLong(h, Native.GWL_EXSTYLE);
                // Tool windows are skipped, except the JAVIS floating wake bar so it can be located.
                if ((ex & Native.WS_EX_TOOLWINDOW) != 0 && title != "JAVIS 悬浮窗") return true;
                Native.RECT r;
                if (!Native.GetWindowRect(h, out r)) return true;
                uint pid;
                Native.GetWindowThreadProcessId(h, out pid);
                WinInfo wi = new WinInfo();
                wi.Hwnd = h; wi.Pid = pid; wi.Title = title;
                wi.X = r.Left; wi.Y = r.Top; wi.W = r.Right - r.Left; wi.H = r.Bottom - r.Top;
                wi.Active = h == fg;
                list.Add(wi);
                return true;
            }, IntPtr.Zero);
            return list;
        }

        public static WinInfo Find(string substring)
        {
            List<WinInfo> all = Enumerate();
            foreach (WinInfo w in all)
                if (w.Title.IndexOf(substring, StringComparison.OrdinalIgnoreCase) >= 0) return w;
            return null;
        }
    }

    // ---------------------------------------------------------------- commands
    internal static class Commands
    {
        private static Rectangle Primary()
        {
            return System.Windows.Forms.Screen.PrimaryScreen.Bounds;
        }

        private static void CheckPoint(int x, int y)
        {
            Rectangle vs = SystemInformation.VirtualScreen;
            if (!vs.Contains(x, y))
                throw new UsageException("Point (" + x + "," + y + ") is outside the virtual screen " +
                    vs.Left + "," + vs.Top + " " + vs.Width + "x" + vs.Height);
        }

        public static int Status()
        {
            Rectangle b = Primary();
            Native.POINT p = Native.Cursor();
            IntPtr fg = Native.GetForegroundWindow();
            string title = fg == IntPtr.Zero ? "" : Native.WindowTitle(fg);
            StringBuilder sb = new StringBuilder();
            sb.Append("{\"ok\":true");
            sb.Append(",\"width\":").Append(Json.Num(b.Width));
            sb.Append(",\"height\":").Append(Json.Num(b.Height));
            sb.Append(",\"cursorX\":").Append(Json.Num(p.X));
            sb.Append(",\"cursorY\":").Append(Json.Num(p.Y));
            Point vc;
            bool hasVc = CursorState.TryLoad(out vc);
            sb.Append(",\"virtualCursorX\":").Append(hasVc ? Json.Num(vc.X) : "null");
            sb.Append(",\"virtualCursorY\":").Append(hasVc ? Json.Num(vc.Y) : "null");
            sb.Append(",\"activeWindow\":").Append(Json.Str(title));
            sb.Append(",\"failsafeCorner\":\"0..5,0..5\"");
            Rectangle vs = SystemInformation.VirtualScreen;
            sb.Append(",\"virtualScreen\":{\"x\":").Append(Json.Num(vs.Left)).Append(",\"y\":").Append(Json.Num(vs.Top))
              .Append(",\"w\":").Append(Json.Num(vs.Width)).Append(",\"h\":").Append(Json.Num(vs.Height)).Append("}");
            sb.Append(",\"screens\":").Append(Json.Num(System.Windows.Forms.Screen.AllScreens.Length));
            sb.Append("}");
            Console.WriteLine(sb.ToString());
            return Program.ExitOk;
        }

        public static int Screen(string[] args)
        {
            Stopwatch timer = Stopwatch.StartNew();
            Args a = Args.Parse(args, new string[] { "step", "out" }, new string[] { "grid", "fast" });
            int step = a.GetInt("step", 100);
            if (step < 10) step = 10;
            bool fast = a.Has("fast");
            string outPath = a.Get("out", null);
            if (string.IsNullOrEmpty(outPath))
                outPath = Path.Combine(Path.GetTempPath(), "javis-desk-screen-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + (fast ? ".jpg" : ".png"));
            outPath = Path.GetFullPath(outPath);
            Rectangle b = Primary();
            int outW = b.Width, outH = b.Height;
            using (Bitmap bmp = new Bitmap(b.Width, b.Height, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.CopyFromScreen(b.Left, b.Top, 0, 0, new Size(b.Width, b.Height), CopyPixelOperation.SourceCopy);
                    if (a.Has("grid")) DrawGrid(g, b.Width, b.Height, step);
                }
                string dir = Path.GetDirectoryName(outPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                if (fast)
                {
                    // Half-scale JPEG (quality 78): labels keep the true full-resolution coordinates.
                    outW = Math.Max(1, b.Width / 2);
                    outH = Math.Max(1, b.Height / 2);
                    using (Bitmap small = new Bitmap(outW, outH, PixelFormat.Format24bppRgb))
                    {
                        using (Graphics g2 = Graphics.FromImage(small))
                        {
                            g2.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g2.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g2.SmoothingMode = SmoothingMode.HighQuality;
                            g2.CompositingQuality = CompositingQuality.HighQuality;
                            using (ImageAttributes ia = new ImageAttributes())
                            {
                                ia.SetWrapMode(WrapMode.TileFlipXY);
                                g2.DrawImage(bmp, new Rectangle(0, 0, outW, outH), 0, 0, b.Width, b.Height, GraphicsUnit.Pixel, ia);
                            }
                        }
                        SaveJpeg(small, outPath, 78L);
                    }
                }
                else bmp.Save(outPath, ImageFormat.Png);
            }
            long bytes = new FileInfo(outPath).Length;
            Console.WriteLine("{\"ok\":true,\"width\":" + Json.Num(b.Width) + ",\"height\":" + Json.Num(b.Height) +
                ",\"path\":" + Json.Str(outPath) + ",\"grid\":" + Json.Bool(a.Has("grid")) +
                ",\"fast\":" + Json.Bool(fast) +
                ",\"imageWidth\":" + Json.Num(outW) + ",\"imageHeight\":" + Json.Num(outH) +
                ",\"bytes\":" + Json.Num(bytes) +
                ",\"elapsedMs\":" + Json.Num(timer.ElapsedMilliseconds) + "}");
            return Program.ExitOk;
        }

        private static void SaveJpeg(Bitmap bmp, string path, long quality)
        {
            ImageCodecInfo codec = null;
            foreach (ImageCodecInfo c in ImageCodecInfo.GetImageEncoders())
                if (c.FormatID == ImageFormat.Jpeg.Guid) { codec = c; break; }
            if (codec == null) { bmp.Save(path, ImageFormat.Jpeg); return; }
            using (EncoderParameters ep = new EncoderParameters(1))
            {
                ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
                bmp.Save(path, codec, ep);
            }
        }

        private static void DrawGrid(Graphics g, int w, int h, int step)
        {
            g.SmoothingMode = SmoothingMode.None;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using (Pen minor = new Pen(Color.FromArgb(70, 0, 200, 255), 1f))
            using (Pen major = new Pen(Color.FromArgb(120, 255, 80, 80), 1.4f))
            {
                for (int x = 0; x < w; x += step)
                    g.DrawLine((x % (step * 5) == 0) ? major : minor, x, 0, x, h);
                for (int y = 0; y < h; y += step)
                    g.DrawLine((y % (step * 5) == 0) ? major : minor, 0, y, w, y);
            }
            // Pick the largest font whose widest label "(W-step, H-step)" still fits inside one grid cell.
            string widest = "(" + (((w - 1) / step) * step) + ", " + (((h - 1) / step) * step) + ")";
            float fontSize = 9f;
            Font f = new Font("Consolas", fontSize, FontStyle.Bold, GraphicsUnit.Point);
            while (fontSize > 5f && g.MeasureString(widest, f).Width > step - 8)
            {
                f.Dispose();
                fontSize -= 0.5f;
                f = new Font("Consolas", fontSize, FontStyle.Bold, GraphicsUnit.Point);
            }
            using (f)
            using (Brush bg = new SolidBrush(Color.FromArgb(175, 0, 0, 0)))
            using (Brush fg = new SolidBrush(Color.FromArgb(255, 255, 240, 120)))
            {
                for (int x = 0; x < w; x += step)
                {
                    for (int y = 0; y < h; y += step)
                    {
                        string s = "(" + x + ", " + y + ")";
                        SizeF sz = g.MeasureString(s, f);
                        float lx = x + 3, ly = y + 2;
                        // keep each label inside its own cell and inside the image
                        if (lx + sz.Width > x + step - 2) lx = x + step - 2 - sz.Width;
                        if (lx + sz.Width > w - 1) lx = w - 1 - sz.Width;
                        if (lx < 0) lx = 0;
                        if (ly + sz.Height > h - 1) ly = h - 1 - sz.Height;
                        g.FillRectangle(bg, lx - 1, ly, sz.Width + 1, sz.Height);
                        g.DrawString(s, f, fg, lx, ly);
                    }
                }
            }
        }

        public static int Windows()
        {
            List<WinInfo> list = WinList.Enumerate();
            StringBuilder sb = new StringBuilder();
            sb.Append("{\"ok\":true,\"count\":").Append(Json.Num(list.Count)).Append(",\"windows\":[");
            for (int i = 0; i < list.Count; i++)
            {
                WinInfo w = list[i];
                if (i > 0) sb.Append(",");
                sb.Append("{\"hwnd\":").Append(Json.Str(w.Hwnd.ToInt64().ToString(CultureInfo.InvariantCulture)));
                sb.Append(",\"pid\":").Append(Json.Num((long)w.Pid));
                sb.Append(",\"title\":").Append(Json.Str(w.Title));
                sb.Append(",\"x\":").Append(Json.Num(w.X));
                sb.Append(",\"y\":").Append(Json.Num(w.Y));
                sb.Append(",\"w\":").Append(Json.Num(w.W));
                sb.Append(",\"h\":").Append(Json.Num(w.H));
                sb.Append(",\"active\":").Append(Json.Bool(w.Active));
                sb.Append("}");
            }
            sb.Append("]}");
            Console.WriteLine(sb.ToString());
            return Program.ExitOk;
        }

        public static int Focus(string[] args)
        {
            Args a = Args.Parse(args, new string[0], new string[0]);
            a.RequirePos(1, "focus \"<title-substring>\"");
            string sub = a.Pos[0];
            WinInfo w = WinList.Find(sub);
            if (w == null)
            {
                Json.Fail("WINDOW_NOT_FOUND", "No visible window title contains: " + sub);
                return Program.ExitError;
            }
            if (Native.IsIconic(w.Hwnd)) Native.ShowWindow(w.Hwnd, Native.SW_RESTORE);
            else Native.ShowWindow(w.Hwnd, Native.SW_SHOW);
            bool ok = Native.SetForegroundWindow(w.Hwnd);
            if (!ok || Native.GetForegroundWindow() != w.Hwnd)
            {
                uint pid;
                uint fgThread = Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out pid);
                uint cur = Native.GetCurrentThreadId();
                bool attached = false;
                if (fgThread != cur) attached = Native.AttachThreadInput(cur, fgThread, true);
                Native.BringWindowToTop(w.Hwnd);
                ok = Native.SetForegroundWindow(w.Hwnd);
                if (attached) Native.AttachThreadInput(cur, fgThread, false);
            }
            Thread.Sleep(120);
            IntPtr fg = Native.GetForegroundWindow();
            bool active = fg == w.Hwnd;
            Console.WriteLine("{\"ok\":" + Json.Bool(active) + ",\"hwnd\":" + Json.Str(w.Hwnd.ToInt64().ToString(CultureInfo.InvariantCulture)) +
                ",\"title\":" + Json.Str(Native.WindowTitle(w.Hwnd)) + ",\"active\":" + Json.Bool(active) +
                (active ? "" : ",\"error\":\"FOREGROUND_DENIED\"") + "}");
            return active ? Program.ExitOk : Program.ExitError;
        }

        private class Ctrl
        {
            public string Name, Type;
            public int X, Y, W, H;
        }

        public static int Tree(string[] args)
        {
            Args a = Args.Parse(args, new string[] { "title", "depth", "limit" }, new string[0]);
            int depth = a.GetInt("depth", 4);
            int limit = a.GetInt("limit", 120);
            if (depth < 1) depth = 1;
            if (limit < 1) limit = 1;
            string titleFilter = a.Get("title", null);

            IntPtr hwnd;
            string winTitle;
            if (!string.IsNullOrEmpty(titleFilter))
            {
                WinInfo w = WinList.Find(titleFilter);
                if (w == null)
                {
                    Json.Fail("WINDOW_NOT_FOUND", "No visible window title contains: " + titleFilter);
                    return Program.ExitError;
                }
                hwnd = w.Hwnd; winTitle = w.Title;
            }
            else
            {
                hwnd = Native.GetForegroundWindow();
                winTitle = hwnd == IntPtr.Zero ? "" : Native.WindowTitle(hwnd);
            }
            if (hwnd == IntPtr.Zero)
            {
                Json.Fail("NO_ACTIVE_WINDOW", "No foreground window");
                return Program.ExitError;
            }

            AutomationElement root = AutomationElement.FromHandle(hwnd);
            List<Ctrl> found = new List<Ctrl>();
            TreeWalker walker = TreeWalker.ControlViewWalker;
            Walk(walker, root, 0, depth, limit, found);

            StringBuilder sb = new StringBuilder();
            sb.Append("{\"ok\":true,\"window\":").Append(Json.Str(winTitle));
            sb.Append(",\"hwnd\":").Append(Json.Str(hwnd.ToInt64().ToString(CultureInfo.InvariantCulture)));
            sb.Append(",\"count\":").Append(Json.Num(found.Count));
            sb.Append(",\"controls\":[");
            for (int i = 0; i < found.Count; i++)
            {
                Ctrl c = found[i];
                if (i > 0) sb.Append(",");
                sb.Append("{\"name\":").Append(Json.Str(c.Name));
                sb.Append(",\"type\":").Append(Json.Str(c.Type));
                sb.Append(",\"x\":").Append(Json.Num(c.X));
                sb.Append(",\"y\":").Append(Json.Num(c.Y));
                sb.Append(",\"w\":").Append(Json.Num(c.W));
                sb.Append(",\"h\":").Append(Json.Num(c.H));
                sb.Append(",\"cx\":").Append(Json.Num(c.X + c.W / 2));
                sb.Append(",\"cy\":").Append(Json.Num(c.Y + c.H / 2));
                sb.Append("}");
            }
            sb.Append("]}");
            Console.WriteLine(sb.ToString());
            return Program.ExitOk;
        }

        private static readonly HashSet<string> Interactive = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Button", "Edit", "Hyperlink", "CheckBox", "ComboBox", "ListItem", "MenuItem", "RadioButton",
            "TabItem", "Slider", "Spinner", "SplitButton", "TreeItem", "DataItem", "Document", "Thumb", "ScrollBar"
        };

        private static void Walk(TreeWalker walker, AutomationElement el, int level, int maxDepth, int limit, List<Ctrl> found)
        {
            if (level > maxDepth || found.Count >= limit) return;
            AutomationElement child;
            try { child = walker.GetFirstChild(el); } catch { return; }
            while (child != null && found.Count < limit)
            {
                try
                {
                    AutomationElement.AutomationElementInformation cur = child.Current;
                    string name = cur.Name ?? "";
                    string type = cur.ControlType != null ? cur.ControlType.ProgrammaticName.Replace("ControlType.", "") : "";
                    System.Windows.Rect r = cur.BoundingRectangle;
                    bool valid = !r.IsEmpty && !double.IsInfinity(r.Width) && !double.IsInfinity(r.Height) && r.Width >= 1 && r.Height >= 1;
                    if (valid && !cur.IsOffscreen && (name.Length > 0 || Interactive.Contains(type)) && level >= 0)
                    {
                        // skip pure containers without names? keep named containers too, they help orientation
                        Ctrl c = new Ctrl();
                        c.Name = name; c.Type = type;
                        c.X = (int)Math.Round(r.X); c.Y = (int)Math.Round(r.Y);
                        c.W = (int)Math.Round(r.Width); c.H = (int)Math.Round(r.Height);
                        found.Add(c);
                    }
                }
                catch { }
                if (level + 1 <= maxDepth) Walk(walker, child, level + 1, maxDepth, limit, found);
                try { child = walker.GetNextSibling(child); } catch { child = null; }
            }
        }

        public static int Highlight(string[] args)
        {
            Args a = Args.Parse(args, new string[] { "label", "ms" }, new string[0]);
            a.RequirePos(4, "highlight <x> <y> <w> <h> [--label \"<text>\"] [--ms 1200]");
            int x = a.PosInt(0, "x"), y = a.PosInt(1, "y"), w = a.PosInt(2, "w"), h = a.PosInt(3, "h");
            int ms = a.GetInt("ms", 1200);
            if (ms < 100) ms = 100;
            if (ms > 20000) ms = 20000;
            string label = a.Get("label", null);
            using (Overlay o = Overlay.ShowTarget(x, y, w, h, label, false))
            {
                Thread.Sleep(ms);
            }
            Console.WriteLine("{\"ok\":true,\"action\":\"highlight\",\"x\":" + Json.Num(x) + ",\"y\":" + Json.Num(y) +
                ",\"w\":" + Json.Num(w) + ",\"h\":" + Json.Num(h) + ",\"ms\":" + Json.Num(ms) +
                ",\"label\":" + Json.Str(label) + "}");
            return Program.ExitOk;
        }

        private static int Abort(Overlay o, string buttonHeld)
        {
            if (buttonHeld != null) { try { Input.MouseButton(buttonHeld, false); } catch { } }
            if (o != null) o.Close();
            Json.Aborted();
            return Program.ExitAborted;
        }

        private static int Linger(Args a)
        {
            bool l = a.Opt.ContainsKey("linger");
            bool h = a.Opt.ContainsKey("hold");
            if (l && h) throw new UsageException("Use either --linger or --hold, not both");
            int v = l ? a.GetInt("linger", 15) : h ? a.GetInt("hold", 15) : 15;
            if (v < 0 || v > 60000) throw new UsageException("--linger/--hold must be between 0 and 60000 ms");
            return v;
        }

        private static int Duration(Args a, int def)
        {
            int v = a.GetInt("ms", def);
            if (v < 0 || v > 60000) throw new UsageException("--ms must be between 0 and 60000 ms");
            return v;
        }

        private static Native.POINT SaveRealCursor()
        {
            Native.POINT p;
            if (!Native.GetCursorPos(out p))
                throw new InvalidOperationException("GetCursorPos failed");
            if (p.X <= 5 && p.Y <= 5) throw new FailsafeException();
            return p;
        }

        private static void RestoreRealCursor(Native.POINT original, bool preserveFailsafe)
        {
            if (preserveFailsafe && Native.FailsafeTriggered()) return;
            if (!Native.SetCursorPos(original.X, original.Y))
                throw new InvalidOperationException("Restoring the cursor failed");
        }

        private static string CursorJson()
        {
            Native.POINT p = Native.Cursor();
            Point v = CursorState.LoadOrDefault();
            return ",\"cursorX\":" + Json.Num(p.X) + ",\"cursorY\":" + Json.Num(p.Y) +
                ",\"virtualCursorX\":" + Json.Num(v.X) + ",\"virtualCursorY\":" + Json.Num(v.Y);
        }

        public static int Move(string[] args)
        {
            Args a = Args.Parse(args, new string[] { "ms", "label", "linger", "hold" }, new string[] { "real" });
            a.RequirePos(2, "move <x> <y> [--ms 15] [--linger 15] [--label \"<text>\"] [--real]");
            int x = a.PosInt(0, "x"), y = a.PosInt(1, "y");
            int ms = Duration(a, 15);
            int linger = Linger(a);
            string label = a.Get("label", null);
            bool real = a.Has("real");
            CheckPoint(x, y);
            if (Native.FailsafeTriggered()) return Abort(null, null);
            Point start;
            using (VirtualCursor vc = new VirtualCursor(label))
            {
                start = vc.StartPosition;
                vc.Glide(x, y, ms, real ? 1 : 0);
                vc.Hold(linger, false);
            }
            Console.WriteLine("{\"ok\":true,\"action\":\"move\",\"x\":" + Json.Num(x) + ",\"y\":" + Json.Num(y) +
                ",\"fromX\":" + Json.Num(start.X) + ",\"fromY\":" + Json.Num(start.Y) +
                ",\"real\":" + Json.Bool(real) + CursorJson() + "}");
            return Program.ExitOk;
        }

        public static int Click(string[] args)
        {
            Args a = Args.Parse(args, new string[] { "button", "label", "ms", "linger", "hold" }, new string[] { "double", "no-restore" });
            a.RequirePos(2, "click <x> <y> [--button left|right|middle] [--double] [--label \"<text>\"] [--ms 15] [--linger 15] [--no-restore]");
            int x = a.PosInt(0, "x"), y = a.PosInt(1, "y");
            int ms = Duration(a, 15);
            int linger = Linger(a);
            string button = a.Get("button", "left").ToLowerInvariant();
            if (button != "left" && button != "right" && button != "middle")
                throw new UsageException("--button must be left, right or middle");
            bool dbl = a.Has("double");
            bool restore = !a.Has("no-restore");
            string label = a.Get("label", null);
            CheckPoint(x, y);
            if (Native.FailsafeTriggered()) return Abort(null, null);

            double takenMs = 0;
            using (VirtualCursor vc = new VirtualCursor(label))
            {
                vc.Glide(x, y, ms, 0);
                CursorState.Save(new Point(x, y));
                Native.POINT original = SaveRealCursor();
                bool aborted = false;
                Stopwatch sw = Stopwatch.StartNew();
                try
                {
                    VirtualCursor.CheckFailsafe();
                    Input.ClickAt(x, y, button, dbl);
                }
                catch (FailsafeException)
                {
                    aborted = true;
                    throw;
                }
                finally
                {
                    if (restore && !aborted)
                    {
                        if (Native.FailsafeTriggered())
                        {
                            // A click on the top-left corner itself should still restore;
                            // otherwise preserve the user's emergency-stop position.
                            Native.POINT now = Native.Cursor();
                            if (x <= 5 && y <= 5 && now.X <= 5 && now.Y <= 5)
                                RestoreRealCursor(original, false);
                        }
                        else RestoreRealCursor(original, false);
                    }
                    takenMs = sw.Elapsed.TotalMilliseconds;
                }
                vc.Hold(linger, true);
            }
            Console.WriteLine("{\"ok\":true,\"action\":\"click\",\"x\":" + Json.Num(x) + ",\"y\":" + Json.Num(y) +
                ",\"button\":" + Json.Str(button) + ",\"double\":" + Json.Bool(dbl) +
                ",\"restored\":" + Json.Bool(restore) +
                ",\"realCursorUseMs\":" + takenMs.ToString("0.###", CultureInfo.InvariantCulture) +
                CursorJson() + "}");
            return Program.ExitOk;
        }

        public static int Drag(string[] args)
        {
            Args a = Args.Parse(args, new string[] { "ms", "label", "linger", "hold" }, new string[] { "no-restore" });
            a.RequirePos(4, "drag <x1> <y1> <x2> <y2> [--ms 15] [--linger 15] [--label \"<text>\"]");
            int x1 = a.PosInt(0, "x1"), y1 = a.PosInt(1, "y1"), x2 = a.PosInt(2, "x2"), y2 = a.PosInt(3, "y2");
            int ms = Duration(a, 15);
            int linger = Linger(a);
            string label = a.Get("label", null);
            bool restore = !a.Has("no-restore");
            CheckPoint(x1, y1); CheckPoint(x2, y2);
            if (Native.FailsafeTriggered()) return Abort(null, null);

            using (VirtualCursor vc = new VirtualCursor(label))
            {
                vc.Glide(x1, y1, ms, 0);
                Native.POINT original = SaveRealCursor();
                bool pressed = false;
                bool aborted = false;
                try
                {
                    VirtualCursor.CheckFailsafe();
                    Input.MoveAbsolute(x1, y1);
                    Thread.Sleep(12);
                    VirtualCursor.CheckFailsafe();
                    Input.MouseButton("left", true);
                    pressed = true;
                    Thread.Sleep(12);
                    vc.Glide(x2, y2, ms, 2);
                    Thread.Sleep(12);
                    VirtualCursor.CheckFailsafe();
                }
                catch (FailsafeException)
                {
                    aborted = true;
                    throw;
                }
                finally
                {
                    try
                    {
                        if (pressed) Input.MouseButton("left", false);
                    }
                    finally
                    {
                        if (restore) RestoreRealCursor(original, aborted);
                    }
                }
                CursorState.Save(new Point(x2, y2));
                vc.Hold(linger, false);
            }
            Console.WriteLine("{\"ok\":true,\"action\":\"drag\",\"x1\":" + Json.Num(x1) + ",\"y1\":" + Json.Num(y1) +
                ",\"x2\":" + Json.Num(x2) + ",\"y2\":" + Json.Num(y2) +
                ",\"restored\":" + Json.Bool(restore) + CursorJson() + "}");
            return Program.ExitOk;
        }

        public static int Scroll(string[] args)
        {
            Args a = Args.Parse(args, new string[] { "x", "y", "ms", "label", "linger", "hold" }, new string[0]);
            a.RequirePos(1, "scroll <delta> [--x <x> --y <y>] [--ms 160] [--linger 15] [--label \"<text>\"]");
            int delta = a.PosInt(0, "delta");
            bool hasX = a.Opt.ContainsKey("x"), hasY = a.Opt.ContainsKey("y");
            if (hasX != hasY) throw new UsageException("--x and --y must be given together");
            int ms = Duration(a, 160);
            int linger = Linger(a);
            if (Native.FailsafeTriggered()) return Abort(null, null);

            Point target;
            if (hasX)
            {
                target = new Point(a.GetInt("x", 0), a.GetInt("y", 0));
                CheckPoint(target.X, target.Y);
            }
            else
            {
                Native.POINT initial = Native.Cursor();
                target = new Point(initial.X, initial.Y);
            }

            using (VirtualCursor vc = new VirtualCursor(a.Get("label", null)))
            {
                vc.Glide(target.X, target.Y, ms, 0);
                int dir = delta >= 0 ? 1 : -1;
                int n = (int)Math.Min(100L, Math.Abs((long)delta));

                // Send the wheel event(s) quickly and restore the user's cursor.
                Native.POINT original = SaveRealCursor();
                bool moved = false;
                try
                {
                    for (int i = 0; i < n; i++)
                    {
                        VirtualCursor.CheckFailsafe();
                        if (hasX && !moved)
                        {
                            Input.MoveAbsolute(target.X, target.Y);
                            moved = true;
                        }
                        Input.Wheel(dir);
                        if (hasX && moved)
                        {
                            RestoreRealCursor(original, true);
                            moved = false;
                        }
                        if (i + 1 < n)
                        {
                            Thread.Sleep(10);
                            Application.DoEvents();
                            if (hasX) original = SaveRealCursor();
                        }
                    }
                }
                finally
                {
                    if (moved) RestoreRealCursor(original, true);
                }
                vc.Hold(linger, false);
            }
            Console.WriteLine("{\"ok\":true,\"action\":\"scroll\",\"delta\":" + Json.Num(delta) + CursorJson() + "}");
            return Program.ExitOk;
        }

        public static int Type(string[] args)
        {
            Args a = Args.Parse(args, new string[0], new string[] { "enter" });
            a.RequirePos(1, "type \"<text>\" [--enter]");
            string text = string.Join(" ", a.Pos.ToArray());
            Input.TypeText(text);
            if (a.Has("enter")) { Thread.Sleep(10); Input.KeyVk(0x0D, true); Input.KeyVk(0x0D, false); }
            Console.WriteLine("{\"ok\":true,\"action\":\"type\",\"chars\":" + Json.Num(text.Length) +
                ",\"enter\":" + Json.Bool(a.Has("enter")) + "}");
            return Program.ExitOk;
        }

        private static readonly Dictionary<string, ushort> KeyMap = BuildKeyMap();

        private static Dictionary<string, ushort> BuildKeyMap()
        {
            Dictionary<string, ushort> m = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase);
            m["ctrl"] = 0x11; m["control"] = 0x11; m["lctrl"] = 0xA2;
            m["shift"] = 0x10; m["lshift"] = 0xA0;
            m["alt"] = 0x12; m["menu"] = 0x12;
            m["win"] = 0x5B; m["lwin"] = 0x5B; m["cmd"] = 0x5B; m["super"] = 0x5B;
            m["enter"] = 0x0D; m["return"] = 0x0D;
            m["esc"] = 0x1B; m["escape"] = 0x1B;
            m["tab"] = 0x09;
            m["backspace"] = 0x08; m["bksp"] = 0x08;
            m["space"] = 0x20;
            m["delete"] = 0x2E; m["del"] = 0x2E;
            m["insert"] = 0x2D; m["ins"] = 0x2D;
            m["home"] = 0x24; m["end"] = 0x23;
            m["pageup"] = 0x21; m["pgup"] = 0x21;
            m["pagedown"] = 0x22; m["pgdn"] = 0x22;
            m["up"] = 0x26; m["down"] = 0x28; m["left"] = 0x25; m["right"] = 0x27;
            m["capslock"] = 0x14;
            m["printscreen"] = 0x2C; m["prtsc"] = 0x2C;
            m["plus"] = 0xBB; m["minus"] = 0xBD;
            for (int i = 1; i <= 24; i++) m["f" + i] = (ushort)(0x70 + i - 1);
            for (char c = 'a'; c <= 'z'; c++) m[c.ToString()] = (ushort)(0x41 + (c - 'a'));
            for (char c = '0'; c <= '9'; c++) m[c.ToString()] = (ushort)(0x30 + (c - '0'));
            return m;
        }

        public static int Key(string[] args)
        {
            Args a = Args.Parse(args, new string[0], new string[0]);
            a.RequirePos(1, "key \"<combo>\"");
            string combo = a.Pos[0].Trim();
            string[] parts = combo.Split(new char[] { '+' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
            {
                if (combo == "+") parts = new string[] { "plus" };
                else throw new UsageException("Empty key combo");
            }
            List<ushort> mods = new List<ushort>();
            List<ushort> keys = new List<ushort>();
            foreach (string raw in parts)
            {
                string k = raw.Trim();
                ushort vk;
                if (!KeyMap.TryGetValue(k, out vk))
                {
                    if (k.Length == 1)
                    {
                        short s = VkKeyScan(k[0]);
                        if (s == -1) throw new UsageException("Unknown key: " + k);
                        vk = (ushort)(s & 0xFF);
                        if ((s & 0x100) != 0 && !mods.Contains((ushort)0x10)) mods.Add(0x10);
                    }
                    else throw new UsageException("Unknown key: " + k);
                }
                if (vk == 0x11 || vk == 0xA2 || vk == 0x10 || vk == 0xA0 || vk == 0x12 || vk == 0x5B)
                {
                    if (!mods.Contains(vk)) mods.Add(vk);
                }
                else keys.Add(vk);
            }
            foreach (ushort m in mods) Input.KeyVk(m, true);
            Thread.Sleep(10);
            foreach (ushort k in keys)
            {
                Input.KeyVk(k, true);
                Thread.Sleep(10);
                Input.KeyVk(k, false);
            }
            Thread.Sleep(10);
            for (int i = mods.Count - 1; i >= 0; i--) Input.KeyVk(mods[i], false);
            Console.WriteLine("{\"ok\":true,\"action\":\"key\",\"combo\":" + Json.Str(combo) + "}");
            return Program.ExitOk;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern short VkKeyScan(char ch);
    }
}
