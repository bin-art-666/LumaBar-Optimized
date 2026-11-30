using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace LumaBar
{
    internal static class Native
    {
        [StructLayout(LayoutKind.Sequential)] internal struct Point { public int X, Y; public Point(int x, int y) { X = x; Y = y; } }
        [StructLayout(LayoutKind.Sequential)] internal struct Rect { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern uint RegisterWindowMessage(string name);
        [DllImport("user32.dll")] internal static extern bool AllowSetForegroundWindow(uint processId);
        [DllImport("user32.dll")] internal static extern bool GetClientRect(IntPtr hwnd, out Rect rect);
        [DllImport("user32.dll")] internal static extern bool ClientToScreen(IntPtr hwnd, ref Point point);
        [DllImport("user32.dll")] internal static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
        [DllImport("user32.dll")] internal static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] internal static extern bool IsZoomed(IntPtr hwnd);
        [DllImport("user32.dll")] internal static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] internal static extern IntPtr GetWindow(IntPtr hwnd, uint command);
        [DllImport("user32.dll")] internal static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] internal static extern IntPtr WindowFromPoint(Point point);
        [DllImport("user32.dll")] internal static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int GetClassName(IntPtr hwnd, StringBuilder name, int count);
        [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
        [DllImport("user32.dll")] internal static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] internal static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
        [DllImport("gdi32.dll")] internal static extern uint GetPixel(IntPtr dc, int x, int y);
        [DllImport("gdi32.dll")] internal static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [StructLayout(LayoutKind.Sequential)]
        internal struct BitmapInfoHeader
        {
            public uint Size;
            public int Width, Height;
            public ushort Planes, BitCount;
            public uint Compression, SizeImage;
            public int XPelsPerMeter, YPelsPerMeter;
            public uint ColorsUsed, ColorsImportant;
        }
        [DllImport("gdi32.dll")] internal static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfoHeader info,
            uint usage, out IntPtr bits, IntPtr section, uint offset);
        [DllImport("gdi32.dll")] internal static extern bool GdiFlush();
        [DllImport("gdi32.dll")] internal static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
        [DllImport("gdi32.dll")] internal static extern bool DeleteObject(IntPtr item);
        [DllImport("gdi32.dll")] internal static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] internal static extern int SetStretchBltMode(IntPtr dc, int mode);
        [DllImport("gdi32.dll")] internal static extern bool StretchBlt(IntPtr destination, int x, int y, int width, int height,
            IntPtr source, int sourceX, int sourceY, int sourceWidth, int sourceHeight, uint operation);
        [DllImport("user32.dll")] internal static extern bool SetProcessDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")] internal static extern bool SetProcessDPIAware();
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, IntPtr wparam,
            string lparam, uint flags, uint timeout, out IntPtr result);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll")] internal static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] internal static extern uint GetGuiResources(IntPtr process, uint flags);
        internal delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr param);
        [DllImport("user32.dll")] internal static extern bool EnumWindows(EnumWindowsProc callback, IntPtr param);
        [DllImport("dwmapi.dll")] internal static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);
        [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")] internal static extern int GetFrameBounds(IntPtr hwnd, int attr, out Rect value, int size);

        internal static void EnableDpi()
        {
            try { if (SetProcessDpiAwarenessContext(new IntPtr(-4))) return; }
            catch (EntryPointNotFoundException) { }
            SetProcessDPIAware();
        }

        internal static bool NotifyThemeWindow(IntPtr hwnd, bool isShell, uint timeout)
        {
            IntPtr result;
            bool immersive = SendMessageTimeout(hwnd, 0x001A, IntPtr.Zero, "ImmersiveColorSet", 0x0022, timeout, out result) != IntPtr.Zero;
            // Explorer also caches tray settings. ImmersiveColorSet alone can
            // leave the taskbar dark while Start and the registry are light.
            bool tray = !isShell || SendMessageTimeout(hwnd, 0x001A, IntPtr.Zero, "TraySettings", 0x0022, timeout, out result) != IntPtr.Zero;
            return immersive && tray;
        }

        private sealed class ThemeTarget
        {
            internal IntPtr Window;
            internal bool Shell;
            internal ThemeTarget(IntPtr window, bool shell) { Window = window; Shell = shell; }
        }
        private sealed class ThemeBatch
        {
            internal readonly List<ThemeTarget> Targets = new List<ThemeTarget>();
            internal int Taskbars, Delivered, Failed, Generation;
            internal long SynchronousMilliseconds, DiscoveryMilliseconds, NotifyMilliseconds, MaterialMilliseconds;
        }
        private static readonly object refreshGate = new object();
        private static readonly System.Threading.ManualResetEvent refreshIdle = new System.Threading.ManualResetEvent(true);
        private static ThemeBatch pendingRefresh;
        private static bool refreshRunning;
        private static int refreshGeneration;
        private static volatile bool notifyingTaskbars;
        internal static bool NotifyingTaskbars { get { return notifyingTaskbars; } }

        // Refresh actual taskbars first. Other windows receive the same bounded,
        // synchronous messages on one coalescing worker, not on the detection UI thread.
        internal static void RefreshTaskbars() { RefreshTaskbars(null); }
        internal static async void RefreshTaskbars(Action afterTaskbars)
        {
            Stopwatch caller = Stopwatch.StartNew();
            bool asyncNotification = afterTaskbars != null &&
                System.Threading.SynchronizationContext.Current is WindowsFormsSynchronizationContext;
            ThemeBatch batch = new ThemeBatch();
            lock (refreshGate)
            {
                batch.Generation = ++refreshGeneration;
                pendingRefresh = null;
                notifyingTaskbars = true;
                refreshIdle.Reset();
            }
            try
            {
                if (asyncNotification)
                {
                    var delivery = System.Threading.Tasks.Task.Run(delegate { NotifyTaskbars(batch); });
                    batch.SynchronousMilliseconds = caller.ElapsedMilliseconds;
                    await delivery;
                }
                else
                {
                    NotifyTaskbars(batch);
                    batch.SynchronousMilliseconds = caller.ElapsedMilliseconds;
                }
                lock (refreshGate)
                {
                    if (batch.Generation != refreshGeneration) return;
                }
                Stopwatch submit = Stopwatch.StartNew();
                if (afterTaskbars != null) afterTaskbars();
                batch.MaterialMilliseconds = submit.ElapsedMilliseconds;
                batch.SynchronousMilliseconds += batch.MaterialMilliseconds;
                lock (refreshGate)
                {
                    if (batch.Generation != refreshGeneration) return;
                    notifyingTaskbars = false;
                    pendingRefresh = batch;
                    if (refreshRunning) return;
                    refreshRunning = true;
                    System.Threading.ThreadPool.QueueUserWorkItem(delegate { DrainRefreshes(); });
                }
            }
            catch (Exception error)
            {
                lock (refreshGate)
                {
                    if (batch.Generation == refreshGeneration)
                    {
                        notifyingTaskbars = false;
                        if (!refreshRunning) refreshIdle.Set();
                    }
                }
                Files.Log("Taskbar notification: " + error);
            }
        }
        private static void NotifyTaskbars(ThemeBatch batch)
        {
            Stopwatch elapsed = Stopwatch.StartNew();
            List<IntPtr> taskbars = TaskbarGeometry.Windows();
            batch.Taskbars = taskbars.Count;
            batch.DiscoveryMilliseconds = elapsed.ElapsedMilliseconds;
            foreach (IntPtr hwnd in taskbars)
            {
                lock (refreshGate) { if (batch.Generation != refreshGeneration) break; }
                if (elapsed.ElapsedMilliseconds >= 120) { batch.Targets.Add(new ThemeTarget(hwnd, true)); continue; }
                if (NotifyThemeWindow(hwnd, true, (uint)Math.Max(1, Math.Min(60, (120 - elapsed.ElapsedMilliseconds) / 2)))) batch.Delivered++; else batch.Failed++;
            }
            batch.NotifyMilliseconds = elapsed.ElapsedMilliseconds - batch.DiscoveryMilliseconds;
        }
        private static List<ThemeTarget> BackgroundThemeTargets()
        {
            List<ThemeTarget> shell = new List<ThemeTarget>();
            List<ThemeTarget> others = new List<ThemeTarget>();
            HashSet<uint> shellHosts = new HashSet<uint>();
            uint shellPid;
            GetWindowThreadProcessId(GetShellWindow(), out shellPid);
            foreach (string name in new string[] { "StartMenuExperienceHost", "ShellExperienceHost", "SearchHost", "ShellHost" })
                foreach (Process process in Process.GetProcessesByName(name))
                    using (process) { shellHosts.Add((uint)process.Id); }
            EnumWindows(delegate(IntPtr hwnd, IntPtr unused)
            {
                string cls = ClassOf(hwnd);
                if (cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd") return true;
                else
                {
                    uint pid; GetWindowThreadProcessId(hwnd, out pid);
                    bool explorer = shellPid != 0 && pid == shellPid;
                    ThemeTarget target = new ThemeTarget(hwnd, explorer);
                    if (explorer || shellHosts.Contains(pid)) shell.Add(target); else others.Add(target);
                }
                return true;
            }, IntPtr.Zero);
            shell.AddRange(others);
            return shell;
        }
        private static void DrainRefreshes()
        {
            while (true)
            {
                ThemeBatch batch;
                lock (refreshGate)
                {
                    if (pendingRefresh == null) { refreshRunning = false; if (!notifyingTaskbars) refreshIdle.Set(); return; }
                    batch = pendingRefresh; pendingRefresh = null;
                }
                Stopwatch budget = Stopwatch.StartNew();
                try
                {
                    batch.Targets.AddRange(BackgroundThemeTargets());
                    foreach (ThemeTarget target in batch.Targets)
                    {
                        lock (refreshGate) { if (batch.Generation != refreshGeneration) break; }
                        if (budget.ElapsedMilliseconds >= 1200) break;
                        if (NotifyThemeWindow(target.Window, target.Shell, target.Shell ? 30U : 20U)) batch.Delivered++; else batch.Failed++;
                    }
                    Files.Log(String.Format("Theme refresh: taskbars={0}, synchronous_ms={1}, delivered={2}, failed={3}, background_ms={4}, discovery_ms={5}, taskbar_ms={6}, material_submit_ms={7}. Delivery is not visual confirmation.",
                        batch.Taskbars, batch.SynchronousMilliseconds, batch.Delivered, batch.Failed, budget.ElapsedMilliseconds, batch.DiscoveryMilliseconds, batch.NotifyMilliseconds, batch.MaterialMilliseconds));
                }
                catch (Exception error) { Files.Log("Background theme notification: " + error); }
            }
        }
        internal static bool WaitForThemeRefresh(int milliseconds) { return refreshIdle.WaitOne(milliseconds); }

        // Diagnostic pixels only, never an image. Do not equate a registry value
        // or a successful SendMessage with the taskbar's rendered background.
        internal static double? TaskbarBrightness()
        {
            IntPtr hwnd = FindWindow("Shell_TrayWnd", null);
            Rect rect;
            if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out rect) || rect.Bottom - rect.Top < 10) return null;
            List<double> samples = new List<double>();
            IntPtr dc = GetDC(IntPtr.Zero);
            if (dc == IntPtr.Zero) return null;
            try
            {
                for (int column = 1; column <= 23; column++)
                {
                    Point p = new Point(rect.Left + (rect.Right - rect.Left) * column / 24,
                        rect.Top + Math.Max(3, (rect.Bottom - rect.Top) / 6));
                    if (GetAncestor(WindowFromPoint(p), 2) != hwnd) continue;
                    uint pixel = GetPixel(dc, p.X, p.Y);
                    if (pixel != 0xFFFFFFFF)
                        samples.Add(Brightness.Of((byte)(pixel & 255), (byte)((pixel >> 8) & 255), (byte)((pixel >> 16) & 255)));
                }
            }
            finally { ReleaseDC(IntPtr.Zero, dc); }
            return samples.Count >= 8 ? (double?)Brightness.Median(samples) : null;
        }

        internal static System.Drawing.Rectangle FrameOf(IntPtr window)
        {
            Rect rect;
            if (window == IntPtr.Zero || (GetFrameBounds(window, 9, out rect, Marshal.SizeOf(typeof(Rect))) != 0 && !GetWindowRect(window, out rect)))
                return System.Drawing.Rectangle.Empty;
            return System.Drawing.Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
        }

        internal static string ClassOf(IntPtr hwnd)
        {
            StringBuilder name = new StringBuilder(256);
            GetClassName(hwnd, name, name.Capacity);
            return name.ToString();
        }
    }

    // One bounded GPU/desktop read per frame instead of 77 GetPixel screen
    // round-trips. The 96x64 thumbnail lives only in memory and is disposed.
    internal sealed class WindowPixels : IDisposable
    {
        private IntPtr dc, bitmap, previous;
        private readonly int[] pixels = new int[96 * 64];
        private readonly Native.Point origin;
        private readonly int width, height;
        private WindowPixels(Native.Point origin, int width, int height) { this.origin = origin; this.width = width; this.height = height; }
        internal static WindowPixels Capture(Native.Point origin, int width, int height)
        {
            IntPtr screen = Native.GetDC(IntPtr.Zero);
            if (screen == IntPtr.Zero) return null;
            WindowPixels pixels = new WindowPixels(origin, width, height);
            bool success = false;
            try
            {
                pixels.dc = Native.CreateCompatibleDC(screen);
                Native.BitmapInfoHeader header = new Native.BitmapInfoHeader {
                    Size = (uint)Marshal.SizeOf(typeof(Native.BitmapInfoHeader)), Width = 96, Height = -64, Planes = 1, BitCount = 32
                };
                IntPtr bits;
                pixels.bitmap = Native.CreateDIBSection(screen, ref header, 0, out bits, IntPtr.Zero, 0);
                if (pixels.dc == IntPtr.Zero || pixels.bitmap == IntPtr.Zero) return null;
                pixels.previous = Native.SelectObject(pixels.dc, pixels.bitmap);
                if (pixels.previous == IntPtr.Zero || pixels.previous == new IntPtr(-1)) { pixels.previous = IntPtr.Zero; return null; }
                Native.SetStretchBltMode(pixels.dc, 3);
                if (!Native.StretchBlt(pixels.dc, 0, 0, 96, 64, screen, origin.X, origin.Y, width, height, 0x40CC0020) || !Native.GdiFlush()) return null;
                Marshal.Copy(bits, pixels.pixels, 0, pixels.pixels.Length);
                success = true;
                return success ? pixels : null;
            }
            finally
            {
                Native.ReleaseDC(IntPtr.Zero, screen);
                if (!success) pixels.Dispose();
            }
        }
        internal uint At(Native.Point point)
        {
            int x = (point.X - origin.X) * 96 / width, y = (point.Y - origin.Y) * 64 / height;
            if (x < 0 || x >= 96 || y < 0 || y >= 64) return 0xFFFFFFFF;
            uint rgb = (uint)pixels[y * 96 + x];
            return ((rgb & 255) << 16) | (rgb & 0xff00) | ((rgb >> 16) & 255);
        }
        public void Dispose()
        {
            if (previous != IntPtr.Zero) { Native.SelectObject(dc, previous); previous = IntPtr.Zero; }
            if (bitmap != IntPtr.Zero) { Native.DeleteObject(bitmap); bitmap = IntPtr.Zero; }
            if (dc != IntPtr.Zero) { Native.DeleteDC(dc); dc = IntPtr.Zero; }
        }
    }

    internal sealed class WindowSample
    {
        public IntPtr Window;
        public string ProcessName;
        public double Brightness;
        public int Count;
        public string Reason;
        public bool Valid;
        public bool ExplicitRule;
        public bool IsApplication;
        public bool IsWallpaper;
        public bool IsDesktop;
        public MaterialScene? Scene;
        public BackdropReading Backdrop;
        public long WallpaperContext;
        public long DecisionContext { get { return IsWallpaper ? WallpaperContext : Window.ToInt64(); } }
        public double DecisionBrightness { get { return IsWallpaper ? (double)WallpaperAnalyzer.ToneOf(Brightness) : Brightness; } }
    }

    internal static class WindowSampler
    {
        private static readonly int OwnProcessId = Process.GetCurrentProcess().Id;
        internal static WindowSample Read(Settings settings) { return Read(settings, false); }
        internal static WindowSample Read(Settings settings, bool includeOwnWindow)
        { return Read(settings, includeOwnWindow, IntPtr.Zero); }
        // Explicit target is for visible synthetic-window regression tests;
        // production always resolves the actual foreground window above.
        internal static WindowSample Read(Settings settings, bool includeOwnWindow, IntPtr targetWindow)
        { return Read(settings, includeOwnWindow, targetWindow, true); }
        internal static WindowSample Read(Settings settings, bool includeOwnWindow, IntPtr targetWindow, bool applyCoveragePolicy,
            Func<System.Drawing.Rectangle, WindowSample> wallpaperReader = null)
        {
            WindowSample sample = new WindowSample();
            IntPtr hwnd = targetWindow == IntPtr.Zero ? Native.GetForegroundWindow() : targetWindow;
            sample.Window = hwnd;
            sample.Reason = "等待可取样的活动窗口";
            if (!includeOwnWindow && (Native.GetAsyncKeyState(0x12) & 0x8000) != 0)
            { sample.Reason = "正在切换窗口：暂缓适应"; return sample; }
            if (hwnd == IntPtr.Zero || Native.IsIconic(hwnd) || !Native.IsWindowVisible(hwnd))
                return applyCoveragePolicy ? ReadWallpaper(sample, hwnd, wallpaperReader, settings) : sample;
            string cls = Native.ClassOf(hwnd);
            if ((cls == "Progman" || cls == "WorkerW") && applyCoveragePolicy) return ReadWallpaper(sample, hwnd, wallpaperReader, settings);
            if (cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd" || cls == "Progman" || cls == "WorkerW" || cls == "#32768" || cls == "MultitaskingViewFrame" || cls == "TaskSwitcherWnd")
            { sample.Reason = "桌面或系统菜单：保持当前明暗"; return sample; }
            uint pid;
            Native.GetWindowThreadProcessId(hwnd, out pid);
            if (!includeOwnWindow && pid == OwnProcessId) { sample.Reason = "设置窗口：保持当前明暗"; return sample; }
            try
            {
                using (Process process = Process.GetProcessById((int)pid)) sample.ProcessName = process.ProcessName;
            }
            catch (ArgumentException) { return sample; }
            catch (InvalidOperationException) { return sample; }
            catch (System.ComponentModel.Win32Exception)
            { sample.Reason = "暂时无法读取应用信息：保持当前明暗"; return sample; }
            string[] systemProcesses = { "StartMenuExperienceHost", "ShellExperienceHost", "ShellHost", "SearchHost", "SearchApp", "LockApp", "LogonUI", "Taskmgr" };
            foreach (string name in systemProcesses)
                if (String.Equals(name, sample.ProcessName, StringComparison.OrdinalIgnoreCase))
                { sample.Reason = "系统界面：保持当前明暗"; return sample; }
            sample.IsApplication = true;
            int cloaked;
            if (Native.DwmGetWindowAttribute(hwnd, 14, out cloaked, sizeof(int)) == 0 && cloaked != 0) return sample;
            IntPtr owner = Native.GetWindow(hwnd, 4);
            if (settings.HoldOwnedDialogs && owner != IntPtr.Zero && Native.IsWindowVisible(owner))
            {
                uint ownerPid; Native.GetWindowThreadProcessId(owner, out ownerPid);
                if (ownerPid == pid)
                { sample.Reason = "临时对话框：保持主窗口明暗"; return sample; }
            }
            if (applyCoveragePolicy)
            {
                System.Windows.Forms.Screen screen = Screen.FromHandle(hwnd);
                Native.Rect frame;
                bool expanded = Native.IsZoomed(hwnd);
                if (!expanded && (Native.GetFrameBounds(hwnd, 9, out frame, Marshal.SizeOf(typeof(Native.Rect))) == 0 || Native.GetWindowRect(hwnd, out frame)))
                    expanded = WindowCoverage.Expanded(false, System.Drawing.Rectangle.FromLTRB(frame.Left, frame.Top, frame.Right, frame.Bottom), screen.Bounds, screen.WorkingArea);
                if (!expanded) return ReadWallpaper(sample, hwnd, wallpaperReader, settings);
                sample.Scene = MaterialScene.Maximized;
            }
            foreach (string name in settings.IgnoredProcesses)
                if (String.Equals(Settings.ProcessKey(name), sample.ProcessName, StringComparison.OrdinalIgnoreCase))
                { sample.Reason = "已忽略应用：" + sample.ProcessName; return sample; }
            string rule = settings.RuleFor(sample.ProcessName);
            if (rule == "hold") { sample.Reason = "应用规则：保持当前明暗 · " + sample.ProcessName; return sample; }
            if (rule == "auto" && settings.HoldMediaPlayers)
            {
                string[] players = { "vlc", "mpv", "PotPlayerMini", "PotPlayerMini64", "wmplayer", "Microsoft.Media.Player" };
                foreach (string player in players)
                    if (String.Equals(player, sample.ProcessName, StringComparison.OrdinalIgnoreCase))
                    { sample.Reason = "播放器：保持当前明暗（可通过应用规则更改）"; return sample; }
            }
            if (rule == "light" || rule == "dark")
            {
                sample.ExplicitRule = true; sample.Valid = true;
                sample.Brightness = rule == "light" ? 1 : 0;
                sample.Reason = "应用规则：" + (rule == "light" ? "浅色" : "深色") + " · " + sample.ProcessName;
                return sample;
            }
            Native.Rect client;
            Native.Point origin = new Native.Point(0, 0);
            if (!Native.GetClientRect(hwnd, out client) || !Native.ClientToScreen(hwnd, ref origin)) return sample;
            int width = client.Right - client.Left, height = client.Bottom - client.Top;
            if (width < 160 || height < 100) return sample;
            List<double> bottom = new List<double>(), content = new List<double>(), top = new List<double>();
            using (WindowPixels pixels = WindowPixels.Capture(origin, width, height))
            {
                if (pixels == null) { sample.Reason = "暂时无法取样窗口：保持当前明暗"; return sample; }
                SampleRows(bottom, pixels, hwnd, origin, width, height, new double[] { 0.78, 0.86, 0.93 });
                SampleRows(content, pixels, hwnd, origin, width, height, new double[] { 0.38, 0.58 });
                SampleRows(top, pixels, hwnd, origin, width, height, new double[] { 0.06, 0.14 });
            }
            if ((targetWindow == IntPtr.Zero && Native.GetForegroundWindow() != hwnd) || bottom.Count < 12 || content.Count < 8 || top.Count < 8)
            { sample.Reason = "窗口切换或被遮挡：等待稳定取样"; return sample; }
            sample.Count = bottom.Count + content.Count + top.Count;
            sample.Brightness = Brightness.Regional(bottom, content, top);
            sample.Valid = true;
            sample.Reason = "底部优先识别 · " + sample.ProcessName;
            return sample;
        }

        private static WindowSample ReadWallpaper(WindowSample application, IntPtr hwnd, Func<System.Drawing.Rectangle, WindowSample> reader, Settings settings)
        {
            WindowSample sample = (reader ?? ThemeWallpaperSampler.Read)(Screen.FromHandle(hwnd).Bounds);
            string cls = Native.ClassOf(hwnd);
            sample.IsDesktop = hwnd == IntPtr.Zero || Native.IsIconic(hwnd) || cls == "Progman" || cls == "WorkerW";
            sample.Scene = sample.IsDesktop ? MaterialScene.Desktop : MaterialScene.Window;
            sample.Window = hwnd;
            sample.ProcessName = application.ProcessName;
            sample.IsApplication = application.IsApplication;
            return sample;
        }

        private static void SampleRows(List<double> values, WindowPixels pixels, IntPtr hwnd, Native.Point origin, int width, int height, double[] rows)
        {
            foreach (double row in rows)
                for (int col = 1; col <= 11; col++)
                    Add(values, pixels, hwnd, new Native.Point(origin.X + width * col / 12, origin.Y + (int)(height * row)));
        }

        private static void Add(List<double> values, WindowPixels pixels, IntPtr expected, Native.Point point)
        {
            IntPtr at = Native.WindowFromPoint(point);
            if (Native.GetAncestor(at, 2) != expected) return; // Avoid sampling another window/monitor/taskbar.
            uint pixel = pixels.At(point);
            if (pixel == 0xFFFFFFFF) return;
            byte r = (byte)(pixel & 255), g = (byte)((pixel >> 8) & 255), b = (byte)((pixel >> 16) & 255);
            if (Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) > 100) return; // Ignore saturated toolbars/images.
            values.Add(Brightness.Of(r, g, b));
        }
    }
}
