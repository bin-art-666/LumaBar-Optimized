using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LumaBar
{
    internal static partial class Tests
    {
        // Exercise the installed tray process through actual foreground changes.
        private static void SceneLatencyTest(int rounds = 10, bool recover = false, bool restore = false)
        {
            if (rounds < 1 || rounds > 10) throw new ArgumentOutOfRangeException("rounds");
            Native.EnableDpi();
            Application.EnableVisualStyles();
            Native.Rect bar;
            if (!Native.GetWindowRect(Native.FindWindow("Shell_TrayWnd", null), out bar))
                throw new InvalidOperationException("Primary taskbar is unavailable.");
            Rectangle work = Screen.PrimaryScreen.WorkingArea;
            using (Form window = new Form { Text = "LumaBar scene latency", BackColor = Color.White, TopMost = true,
                StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(work.Left + 80, work.Top + 80, work.Width / 2, work.Height / 2) })
            using (Form behind = new Form { Text = "LumaBar ordinary window", BackColor = Color.Gray, TopMost = true,
                StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(work.Left, work.Bottom - work.Height / 3, work.Width / 3, work.Height / 3) })
            {
                behind.Show(); window.Show();
                for (int i = 0; i < rounds; i++)
                {
                    if (!restore) behind.Activate();
                    window.WindowState = FormWindowState.Normal;
                    window.Activate(); Application.DoEvents(); SettleLatency(1000);
                    if (restore && Native.GetForegroundWindow() != window.Handle)
                        throw new InvalidOperationException("Restore measurement requires the test window in the foreground.");
                    if (recover)
                    {
                        IntPtr tray = Native.FindWindow(null, "LumaBar"), result;
                        uint pid;
                        Native.GetWindowThreadProcessId(tray, out pid);
                        if (pid == 0 || Process.GetProcessById((int)pid).ProcessName != "LumaBar" ||
                            Native.SendMessageTimeout(tray, Native.RegisterWindowMessage("TaskbarCreated"), IntPtr.Zero, null, 2, 1000, out result) == IntPtr.Zero)
                            throw new InvalidOperationException("Could not signal the installed tray's recovery handler.");
                        SettleLatency(4500);
                        if (Native.GetForegroundWindow() != window.Handle) throw new InvalidOperationException("Foreground changed before recovery measurement.");
                    }
                    MeasureScene(window, FormWindowState.Maximized, bar, i);
                    MeasureScene(window, restore ? FormWindowState.Normal : FormWindowState.Minimized, bar, i);
                }
                if (restore) return;
                if (recover)
                {
                    window.WindowState = FormWindowState.Normal; window.Activate(); SettleLatency(500);
                    var guard = new RecoveryGeometryWatch();
                    var clock = Stopwatch.StartNew();
                    IntPtr handle = window.Handle;
                    guard.Start();
                    guard.Schedule(handle, Native.FrameOf(handle), Native.IsZoomed(handle), 0, 1000);
                    window.WindowState = FormWindowState.Maximized;
                    // No WinEvent callback wakes this guard. Exercise it on the real window.
                    SettleLatency(80);
                    long elapsed = clock.ElapsedMilliseconds;
                    Check(Native.GetForegroundWindow() == handle && guard.NeedsSample(handle, Native.FrameOf(handle), Native.IsZoomed(handle), elapsed)
                        && guard.RemainingIdleWait(elapsed) > 0, "real maximization detected before idle sample deadline without event delivery");
                    Console.WriteLine("Geometry-only probe: detected_ms={0}, idle_wait_saved_ms={1}", elapsed, guard.RemainingIdleWait(elapsed));
                    return;
                }
                window.WindowState = FormWindowState.Normal; window.Activate(); SettleLatency(500);
                MeasureScene(window, FormWindowState.Maximized, bar, 10, true);
                window.WindowState = FormWindowState.Normal;
                window.FormBorderStyle = FormBorderStyle.None;
                window.Bounds = Screen.PrimaryScreen.Bounds;
                window.Activate(); SettleLatency(900);
                Native.Point probe = new Native.Point(bar.Left + (bar.Right - bar.Left) / 8, (bar.Top + bar.Bottom) / 2);
                Check(Native.GetAncestor(Native.WindowFromPoint(probe), 2) == window.Handle,
                    "borderless fullscreen covers the taskbar region");
                using (Bitmap pixel = new Bitmap(1, 1))
                using (Graphics graphics = Graphics.FromImage(pixel))
                {
                    graphics.CopyFromScreen(probe.X, probe.Y, 0, 0, pixel.Size);
                    Check(pixel.GetPixel(0, 0).R > 235, "fullscreen pixels remain visible at the covered taskbar");
                }
                window.WindowState = FormWindowState.Minimized; SettleLatency(900);
                Check(Native.GetAncestor(Native.WindowFromPoint(probe), 2) == Native.FindWindow("Shell_TrayWnd", null),
                    "minimizing fullscreen reveals the interactive taskbar");
            }
        }
        private static void SettleLatency(int ms)
        {
            Stopwatch clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < ms) { Application.DoEvents(); Thread.Sleep(3); }
        }
        private static void MeasureScene(Form window, FormWindowState target, Native.Rect bar, int iteration, bool reverse = false)
        {
            var frames = new List<Tuple<long, double>>();
            var scenePixels = new List<double>();
            Stopwatch clock = Stopwatch.StartNew();
            int x = bar.Left + (bar.Right - bar.Left) / 8, y = bar.Top + (bar.Bottom - bar.Top) * 3 / 4;
            long signal;
            using (var ready = new ManualResetEventSlim())
            {
                Task capture = Task.Run(delegate {
                    int sceneY = bar.Top - 8;
                    using (Bitmap line = new Bitmap(64, y - sceneY + 1))
                    using (Graphics g = Graphics.FromImage(line))
                    {
                        Stopwatch cadence = Stopwatch.StartNew();
                        while (cadence.ElapsedMilliseconds < 1550)
                        {
                            long before = clock.ElapsedMilliseconds;
                            g.CopyFromScreen(x, sceneY, 0, 0, line.Size);
                            double sum = 0, above = 0;
                            for (int j = 0; j < line.Width; j += 4)
                            {
                                Color c = line.GetPixel(j, line.Height - 1), s = line.GetPixel(j, 0);
                                sum += (c.R + c.G + c.B) / 3.0; above += (s.R + s.G + s.B) / 3.0;
                            }
                            frames.Add(Tuple.Create(clock.ElapsedMilliseconds, sum / 16));
                            scenePixels.Add(above / 16);
                            ready.Set();
                            Thread.Sleep((int)Math.Max(1, 16 - (clock.ElapsedMilliseconds - before)));
                        }
                    }
                });
                if (!ready.Wait(2000)) throw new TimeoutException("Desktop pixel sampler did not start.");
                SettleLatency(75);
                signal = clock.ElapsedMilliseconds;
                window.WindowState = target;
                if (reverse) { SettleLatency(35); window.WindowState = FormWindowState.Minimized; }
                while (!capture.IsCompleted) { Application.DoEvents(); Thread.Sleep(3); }
                capture.GetAwaiter().GetResult();
            }
            double baseline = frames.Where(f => f.Item1 <= signal).Average(f => f.Item2);
            double final = frames.Skip(frames.Count - 5).Average(f => f.Item2);
            double delta = final - baseline;
            if (reverse)
            {
                bool flash = Enumerable.Range(0, frames.Count - 1).Any(i => frames[i].Item1 >= signal &&
                    Math.Abs(frames[i].Item2 - baseline) > 20 && Math.Abs(frames[i+1].Item2 - baseline) > 20);
                Check(Math.Abs(delta) < 12 && !flash, "35ms reversal leaves the original taskbar without a sustained stale brush");
                return;
            }
            if (Math.Abs(delta) < 12)
            {
                IntPtr active = Native.GetForegroundWindow();
                throw new InvalidOperationException(String.Format("Insufficient taskbar contrast ({0:F0} to {1:F0}) at {2} #{3}; foreground={4}, test window active={5}.", baseline, final, target, iteration, Native.ClassOf(active), window.Handle == active));
            }
            var changes = frames.Where(f => f.Item1 >= signal).ToArray();
            var visible = Enumerable.Range(0, changes.Length - 1).Where(i =>
                (changes[i].Item2 - baseline) / delta >= .08 && (changes[i+1].Item2 - baseline) / delta >= .08).ToArray();
            if (visible.Length == 0) throw new Exception("No sustained taskbar change.");
            int first = visible[0];
            if (target == FormWindowState.Normal)
            {
                int levels = changes.Where(f => (f.Item2 - baseline) / delta > .1 && (f.Item2 - baseline) / delta < .9)
                    .Select(f => (int)Math.Round(f.Item2 / 4)).Distinct().Count();
                Console.WriteLine("Restore intermediate brightness levels: " + levels);
                Check(levels >= 3, "soft return to normal window traverses intermediate taskbar brightness levels");
            }
            long lastChange = changes[first].Item1, longestHold = 0;
            double previous = changes[first].Item2;
            for (int i = first + 1; i < changes.Length; i++)
            {
                long at = changes[i].Item1;
                if (Math.Abs(changes[i].Item2 - previous) > 2) {
                    longestHold = Math.Max(longestHold, at - lastChange); lastChange = at; previous = changes[i].Item2;
                }
                if ((changes[i].Item2 - baseline) / delta >= .9) break;
            }
            double sceneDelta = scenePixels[scenePixels.Count - 1] - scenePixels[0];
            int edge = Math.Abs(sceneDelta) < 12 ? -1 : scenePixels.FindIndex(v => (v - scenePixels[0]) / sceneDelta > .5);
            long lag = edge < 0 ? -1 : changes[first].Item1 - frames[edge].Item1;
            Console.WriteLine("{0},{1},first_ms={2},hold_ms={3},delta={4:F0},frames={5},scene_to_bar_ms={6}", target, iteration,
                changes[first].Item1 - signal, longestHold, delta, frames.Count, lag);
        }
    }
}
