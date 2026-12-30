// JavisMacros.cs - high-frequency atomic window/clipboard/AI macros for javis-desk (C# 5)
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Forms;

namespace JavisDesk
{
    internal static class Macros
    {
        private const int SW_RESTORE = 9;
        private const int SW_SHOWNOACTIVATE = 4;
        private const int SW_MAXIMIZE = 3;
        private const int SW_MINIMIZE = 6;
        private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
        private const uint MONITOR_DEFAULTTONEAREST = 2;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_SHOWWINDOW = 0x0040;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int cmd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO info);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out RECT rect, int size);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint a, uint b, bool attach);

        private static WinInfo RequireWindow(string title)
        {
            WinInfo w = WinList.Find(title);
            if (w == null) throw new InvalidOperationException("No visible window title contains: " + title);
            return w;
        }

        private static void RestoreIfNeeded(IntPtr h)
        {
            if (IsIconic(h) || IsZoomed(h)) ShowWindow(h, SW_RESTORE);
        }

        private static RECT WorkArea(IntPtr h)
        {
            IntPtr mon = MonitorFromWindow(h, MONITOR_DEFAULTTONEAREST);
            MONITORINFO mi = new MONITORINFO();
            mi.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
            if (mon == IntPtr.Zero || !GetMonitorInfo(mon, ref mi))
                throw new InvalidOperationException("GetMonitorInfo failed");
            return mi.rcWork;
        }

        private static void FrameInsets(IntPtr h, out int left, out int top, out int right, out int bottom, out RECT wr, out RECT ext)
        {
            if (!GetWindowRect(h, out wr)) throw new InvalidOperationException("GetWindowRect failed");
            ext = wr;
            int hr = -1;
            try { hr = DwmGetWindowAttribute(h, DWMWA_EXTENDED_FRAME_BOUNDS, out ext, Marshal.SizeOf(typeof(RECT))); }
            catch { hr = -1; }
            if (hr != 0) ext = wr;
            left = ext.Left - wr.Left;
            top = ext.Top - wr.Top;
            right = wr.Right - ext.Right;
            bottom = wr.Bottom - ext.Bottom;
            if (left < -40 || left > 80) left = 0;
            if (right < -40 || right > 80) right = 0;
            if (top < -40 || top > 80) top = 0;
            if (bottom < -40 || bottom > 80) bottom = 0;
        }

        private static Dictionary<string, object> Place(WinInfo w, string mode)
        {
            IntPtr h = w.Hwnd;
            if (mode == "min")
            {
                ShowWindow(h, SW_MINIMIZE);
            }
            else if (mode == "max")
            {
                ShowWindow(h, SW_MAXIMIZE);
            }
            else if (mode == "restore")
            {
                ShowWindow(h, SW_RESTORE);
            }
            else if (mode == "left" || mode == "right")
            {
                RestoreIfNeeded(h);
                Thread.Sleep(15);
                RECT work = WorkArea(h);
                int il, it, ir, ib;
                RECT wr, ext;
                FrameInsets(h, out il, out it, out ir, out ib, out wr, out ext);
                int mid = work.Left + (work.Right - work.Left) / 2;
                int visL = mode == "left" ? work.Left : mid;
                int visR = mode == "left" ? mid : work.Right;
                int visT = work.Top;
                int visB = work.Bottom;
                int x = visL - il;
                int y = visT - it;
                int cx = (visR + ir) - x;
                int cy = (visB + ib) - y;
                SetWindowPos(h, IntPtr.Zero, x, y, cx, cy, SWP_NOZORDER | SWP_NOACTIVATE | SWP_SHOWWINDOW);
            }
            else throw new UsageException("tile mode must be left, right, max, min or restore");

            RECT after, extAfter;
            GetWindowRect(h, out after);
            extAfter = after;
            try { DwmGetWindowAttribute(h, DWMWA_EXTENDED_FRAME_BOUNDS, out extAfter, Marshal.SizeOf(typeof(RECT))); } catch { }
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["title"] = Native.WindowTitle(h);
            d["hwnd"] = h.ToInt64();
            d["mode"] = mode;
            d["x"] = after.Left;
            d["y"] = after.Top;
            d["w"] = after.Right - after.Left;
            d["h"] = after.Bottom - after.Top;
            d["visibleX"] = extAfter.Left;
            d["visibleY"] = extAfter.Top;
            d["visibleW"] = extAfter.Right - extAfter.Left;
            d["visibleH"] = extAfter.Bottom - extAfter.Top;
            return d;
        }

        public static int Tile(string[] args)
        {
            Args a = Args.Parse(args, new string[0], new string[0]);
            a.RequirePos(2, "tile <title> <left|right|max|min|restore>");
            string mode = a.Pos[1].ToLowerInvariant();
            Stopwatch sw = Stopwatch.StartNew();
            WinInfo w = RequireWindow(a.Pos[0]);
            Dictionary<string, object> d = Place(w, mode);
            sw.Stop();
            Console.WriteLine("{\"ok\":true,\"action\":\"tile\",\"elapsedMs\":" + sw.Elapsed.TotalMilliseconds.ToString("0.0", CultureInfo.InvariantCulture) +
                ",\"title\":" + Json.Str((string)d["title"]) + ",\"mode\":" + Json.Str(mode) +
                ",\"x\":" + d["x"] + ",\"y\":" + d["y"] + ",\"w\":" + d["w"] + ",\"h\":" + d["h"] +
                ",\"visibleX\":" + d["visibleX"] + ",\"visibleY\":" + d["visibleY"] + ",\"visibleW\":" + d["visibleW"] + ",\"visibleH\":" + d["visibleH"] + "}");
            return 0;
        }

        public static int Split(string[] args)
        {
            Args a = Args.Parse(args, new string[0], new string[0]);
            a.RequirePos(2, "split <leftTitle> <rightTitle>");
            Stopwatch sw = Stopwatch.StartNew();
            WinInfo left = RequireWindow(a.Pos[0]);
            WinInfo right = RequireWindow(a.Pos[1]);
            if (left.Hwnd == right.Hwnd) throw new UsageException("split needs two different windows");
            Dictionary<string, object> dl = Place(left, "left");
            Dictionary<string, object> dr = Place(right, "right");
            sw.Stop();
            int gap = Convert.ToInt32(dr["visibleX"], CultureInfo.InvariantCulture) - (Convert.ToInt32(dl["visibleX"], CultureInfo.InvariantCulture) + Convert.ToInt32(dl["visibleW"], CultureInfo.InvariantCulture));
            Console.WriteLine("{\"ok\":true,\"action\":\"split\",\"elapsedMs\":" + sw.Elapsed.TotalMilliseconds.ToString("0.0", CultureInfo.InvariantCulture) +
                ",\"left\":" + Json.Str((string)dl["title"]) + ",\"right\":" + Json.Str((string)dr["title"]) +
                ",\"centerGap\":" + gap.ToString(CultureInfo.InvariantCulture) +
                ",\"leftVisible\":{\"x\":" + dl["visibleX"] + ",\"y\":" + dl["visibleY"] + ",\"w\":" + dl["visibleW"] + ",\"h\":" + dl["visibleH"] + "}" +
                ",\"rightVisible\":{\"x\":" + dr["visibleX"] + ",\"y\":" + dr["visibleY"] + ",\"w\":" + dr["visibleW"] + ",\"h\":" + dr["visibleH"] + "}}");
            return 0;
        }

        private static string FullExisting(string path)
        {
            if (string.IsNullOrEmpty(path)) throw new UsageException("Missing path");
            string full = Path.GetFullPath(path);
            if (!File.Exists(full)) throw new InvalidOperationException("File not found: " + full);
            return full;
        }

        private static void SetClipboardFile(string path)
        {
            StringCollection files = new StringCollection();
            files.Add(path);
            DataObject data = new DataObject();
            data.SetFileDropList(files);
            Clipboard.SetDataObject(data, true);
        }

        private static Rectangle ParseCrop(string crop)
        {
            string[] p = crop.Split(',');
            if (p.Length != 4) throw new UsageException("--crop must be x,y,w,h");
            int x, y, w, h;
            if (!int.TryParse(p[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out x) ||
                !int.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out y) ||
                !int.TryParse(p[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out w) ||
                !int.TryParse(p[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out h) || w <= 0 || h <= 0)
                throw new UsageException("--crop must be x,y,w,h");
            return new Rectangle(x, y, w, h);
        }

        private static void SetClipboardImage(string path, string crop)
        {
            using (Image src = Image.FromFile(path))
            {
                Bitmap bmp;
                if (!string.IsNullOrEmpty(crop))
                {
                    Rectangle c = ParseCrop(crop);
                    if (c.X < 0 || c.Y < 0 || c.Right > src.Width || c.Bottom > src.Height)
                        throw new UsageException("--crop is outside the image");
                    bmp = new Bitmap(c.Width, c.Height, PixelFormat.Format32bppArgb);
                    using (Graphics g = Graphics.FromImage(bmp))
                        g.DrawImage(src, new Rectangle(0, 0, c.Width, c.Height), c, GraphicsUnit.Pixel);
                }
                else
                {
                    bmp = new Bitmap(src);
                }
                try { Clipboard.SetDataObject(bmp, true); }
                finally { bmp.Dispose(); }
            }
        }

        public static int ClipFile(string[] args)
        {
            Args a = Args.Parse(args, new string[0], new string[0]);
            a.RequirePos(1, "clip-file <path>");
            string full = FullExisting(a.Pos[0]);
            Stopwatch sw = Stopwatch.StartNew();
            SetClipboardFile(full);
            bool ok = Clipboard.ContainsFileDropList();
            sw.Stop();
            Console.WriteLine("{\"ok\":" + Json.Bool(ok) + ",\"action\":\"clip-file\",\"path\":" + Json.Str(full) +
                ",\"containsFileDropList\":" + Json.Bool(ok) +
                ",\"elapsedMs\":" + sw.Elapsed.TotalMilliseconds.ToString("0.0", CultureInfo.InvariantCulture) + "}");
            return ok ? 0 : 1;
        }

        public static int ClipImg(string[] args)
        {
            Args a = Args.Parse(args, new string[] { "crop" }, new string[0]);
            a.RequirePos(1, "clip-img <path> [--crop x,y,w,h]");
            string full = FullExisting(a.Pos[0]);
            Stopwatch sw = Stopwatch.StartNew();
            SetClipboardImage(full, a.Get("crop", null));
            bool ok = Clipboard.ContainsImage();
            sw.Stop();
            Console.WriteLine("{\"ok\":" + Json.Bool(ok) + ",\"action\":\"clip-img\",\"path\":" + Json.Str(full) +
                ",\"containsImage\":" + Json.Bool(ok) +
                ",\"elapsedMs\":" + sw.Elapsed.TotalMilliseconds.ToString("0.0", CultureInfo.InvariantCulture) + "}");
            return ok ? 0 : 1;
        }

        private static void FocusWindow(IntPtr h)
        {
            if (IsIconic(h)) ShowWindow(h, SW_RESTORE);
            bool ok = SetForegroundWindow(h);
            if (!ok || GetForegroundWindow() != h)
            {
                uint pid;
                uint fgThread = GetWindowThreadProcessId(GetForegroundWindow(), out pid);
                uint cur = GetCurrentThreadId();
                bool attached = false;
                if (fgThread != cur) attached = AttachThreadInput(cur, fgThread, true);
                BringWindowToTop(h);
                SetForegroundWindow(h);
                if (attached) AttachThreadInput(cur, fgThread, false);
            }
            Thread.Sleep(40);
        }

        private static bool FindInputPoint(IntPtr hwnd, out int x, out int y, out string how)
        {
            x = y = 0; how = "fallback";
            try
            {
                AutomationElement root = AutomationElement.FromHandle(hwnd);
                if (root != null)
                {
                    System.Windows.Rect wr = root.Current.BoundingRectangle;
                    Condition cond = new OrCondition(
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document));
                    AutomationElementCollection found = root.FindAll(TreeScope.Descendants, cond);
                    AutomationElement best = null;
                    double bestScore = double.MinValue;
                    foreach (AutomationElement el in found)
                    {
                        try
                        {
                            if (el.Current.IsOffscreen) continue;
                            System.Windows.Rect r = el.Current.BoundingRectangle;
                            if (r.Width < 40 || r.Height < 12) continue;
                            double score = r.Bottom + r.Width * 0.01;
                            if (score > bestScore) { bestScore = score; best = el; }
                        }
                        catch { }
                    }
                    if (best != null)
                    {
                        System.Windows.Rect r = best.Current.BoundingRectangle;
                        x = (int)Math.Round(r.X + r.Width / 2.0);
                        y = (int)Math.Round(r.Y + r.Height / 2.0);
                        how = "uia";
                        return true;
                    }
                    if (!wr.IsEmpty)
                    {
                        x = (int)Math.Round(wr.X + wr.Width / 2.0);
                        y = (int)Math.Round(wr.Bottom - Math.Max(48, wr.Height * 0.08));
                        how = "fallback";
                        return true;
                    }
                }
            }
            catch { }
            RECT wr2;
            if (GetWindowRect(hwnd, out wr2))
            {
                x = (wr2.Left + wr2.Right) / 2;
                y = wr2.Bottom - Math.Max(48, (wr2.Bottom - wr2.Top) / 12);
                how = "fallback";
                return true;
            }
            return false;
        }

        private static void ChordCtrlV()
        {
            Input.KeyVk(0x11, true);
            Thread.Sleep(8);
            Input.KeyVk(0x56, true);
            Thread.Sleep(8);
            Input.KeyVk(0x56, false);
            Thread.Sleep(8);
            Input.KeyVk(0x11, false);
        }

        public static int SendAi(string[] args)
        {
            Args a = Args.Parse(args, new string[] { "file", "img", "crop" }, new string[] { "no-enter" });
            a.RequirePos(1, "send-ai <appTitle> <text> [--file <path>] [--img <path>] [--crop x,y,w,h] [--no-enter]");
            string title = a.Pos[0];
            string text = a.Pos.Count > 1 ? string.Join(" ", a.Pos.GetRange(1, a.Pos.Count - 1).ToArray()) : "";
            string file = a.Get("file", null);
            string img = a.Get("img", null);
            string crop = a.Get("crop", null);
            bool enter = !a.Has("no-enter");
            if (!string.IsNullOrEmpty(file) && !string.IsNullOrEmpty(img))
                throw new UsageException("Use only one of --file or --img");
            Stopwatch sw = Stopwatch.StartNew();
            WinInfo w = RequireWindow(title);
            FocusWindow(w.Hwnd);

            bool attached = false;
            if (!string.IsNullOrEmpty(file))
            {
                SetClipboardFile(FullExisting(file));
                attached = true;
            }
            else if (!string.IsNullOrEmpty(img))
            {
                SetClipboardImage(FullExisting(img), crop);
                attached = true;
            }

            int x, y;
            string how;
            if (!FindInputPoint(w.Hwnd, out x, out y, out how))
                throw new InvalidOperationException("Could not locate input area");
            Input.ClickAt(x, y, "left", false);
            Thread.Sleep(40);
            if (attached)
            {
                ChordCtrlV();
                Thread.Sleep(350);
            }
            if (!string.IsNullOrEmpty(text)) Input.TypeText(text);
            if (enter)
            {
                Thread.Sleep(20);
                Input.KeyVk(0x0D, true);
                Input.KeyVk(0x0D, false);
            }
            sw.Stop();
            Console.WriteLine("{\"ok\":true,\"action\":\"send-ai\",\"title\":" + Json.Str(Native.WindowTitle(w.Hwnd)) +
                ",\"input\":" + Json.Str(how) + ",\"x\":" + x + ",\"y\":" + y +
                ",\"attached\":" + Json.Bool(attached) + ",\"enter\":" + Json.Bool(enter) +
                ",\"chars\":" + text.Length.ToString(CultureInfo.InvariantCulture) +
                ",\"elapsedMs\":" + sw.Elapsed.TotalMilliseconds.ToString("0.0", CultureInfo.InvariantCulture) + "}");
            return 0;
        }
    }
}
