using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace LumaBar
{
    internal sealed class FakeMaterialBackend : IMaterialBackend
    {
        internal uint Pid = 100;
        internal int Connections, Applies, Restores, Disposals;
        internal bool FailConnect, FailApply, FailRestore;
        internal ManualResetEvent ConnectEntered, ConnectContinue;
        internal ManualResetEvent RestoreEntered, RestoreContinue;
        internal readonly List<MaterialTarget> Applied = new List<MaterialTarget>();
        public uint ExplorerPid { get { return Pid; } }
        public void Connect()
        {
            Connections++;
            if (ConnectEntered != null) ConnectEntered.Set();
            if (ConnectContinue != null && !ConnectContinue.WaitOne(3000)) throw new TimeoutException("Test connect timeout");
            if (FailConnect) throw new IOException("Injected unavailable component");
        }
        public void Apply(MaterialTarget target)
        {
            Applies++;
            if (FailApply) throw new IOException("Injected partial apply failure");
            Applied.Add(target);
        }
        public void Restore()
        {
            Restores++;
            if (RestoreEntered != null) RestoreEntered.Set();
            if (RestoreContinue != null && !RestoreContinue.WaitOne(3000)) throw new TimeoutException("Test restore timeout");
            if (FailRestore) throw new IOException("Injected restore failure");
        }
        public void Dispose() { Disposals++; }
    }

    internal static partial class Tests
    {
        private static void StabilityTests()
        {
            GlowTests(); RecoveryInteractionTests(); WallpaperInvalidationTests(); ContrastTests(); DisplayEditorTests(); SceneCoordinationTests(); VisualTransitionTests(); BlendSafetyTests(); UiConsistencyTests(); MaterialRecoveryTests(); AsyncTrayRestorationTests();
            using (StatusWindow window = new StatusWindow())
            {
                int retry = 0; window.RetryRequested += delegate { retry++; };
                window.UpdateSceneStatus("桌面", "壁纸偏亮 82%");
                window.UpdateMaterialStatus("已降级为原生材质", true);
                window.Show(); Pump();
                Button action = (Button)window.Controls.Find("HomeRetry", true)[0];
                action.PerformClick();
                Check(retry == 1 && action.Text == "重试玻璃效果", "fallback state exposes a working one-click retry action");
                window.UpdateMaterialStatus("仅检测", false, false);
                Check(!action.Visible, "monitor-only status hides material modification actions");

                System.Text.StringBuilder actions = new System.Text.StringBuilder();
                window.SettingsRequested += delegate { actions.Append('S'); };
                window.PauseRequested += delegate { actions.Append('P'); };
                window.RulesRequested += delegate { actions.Append('R'); };
                window.PaceRequested += delegate { actions.Append('T'); };
                window.HideRequested += delegate { actions.Append('H'); };
                window.ExitRequested += delegate { actions.Append('E'); };
                foreach (string name in new[] { "HomeSettings", "HomePause", "HomeRules", "HomePace", "HomeHide", "HomeExit" })
                    ((Button)window.Controls.Find(name, true)[0]).PerformClick();
                Check(actions.ToString() == "SPRTHE", "redesigned main window routes each command to its original action");

                string mode = null;
                window.ModeChanged += delegate(string value) { mode = value; };
                window.SelectMode("固定深色");
                window.SetRestoring(true);
                Check(mode == "固定深色" && !window.Controls.Find("HomeMode", true)[0].Enabled && !window.Controls.Find("HomePause", true)[0].Enabled,
                    "main window selector reports mode changes and restoration disables both affected controls");
            }
        }
        private static void WallpaperInvalidationTests()
        {
            Rectangle bounds = Screen.PrimaryScreen.Bounds;
            ThemeWallpaperSampler.Read(bounds);
            WallpaperSampler.ReadTaskbar(bounds);
            Check(!IsWallpaperCacheInvalidated(typeof(ThemeWallpaperSampler)) && !IsWallpaperCacheInvalidated(typeof(WallpaperSampler)),
                "both wallpaper consumers schedule their own fingerprint recheck");
            WallpaperSampler.Invalidate();
            Check(IsWallpaperCacheInvalidated(typeof(ThemeWallpaperSampler)) && IsWallpaperCacheInvalidated(typeof(WallpaperSampler)),
                "one wallpaper notification invalidates both consumers before their next read");
            ThemeWallpaperSampler.Read(bounds);
            WallpaperSampler.ReadTaskbar(bounds);
            Check(!IsWallpaperCacheInvalidated(typeof(ThemeWallpaperSampler)) && !IsWallpaperCacheInvalidated(typeof(WallpaperSampler)),
                "both consumers recheck immediately after invalidation");
        }
        private static bool IsWallpaperCacheInvalidated(Type sampler)
        {
            var fields = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
            var entries = (System.Collections.IDictionary)sampler.GetField("cache", fields).GetValue(null);
            foreach (object entry in entries.Values)
                if ((long)entry.GetType().GetField("NextCheck", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(entry) != 0) return false;
            return true;
        }
        private static void RecoveryInteractionTests()
        {
            using (StatusWindow messageTarget = new StatusWindow { AllowClose = true })
            {
                int restarts = 0; messageTarget.ShellRestarted += delegate { restarts++; };
                Message restart = Message.Create(messageTarget.Handle,(int)Native.RegisterWindowMessage("TaskbarCreated"),IntPtr.Zero,IntPtr.Zero);
                typeof(StatusWindow).GetMethod("WndProc",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).Invoke(messageTarget,new object[] { restart });
                Check(restarts == 1, "Explorer taskbar recreation message reaches appearance recovery");
            }
            Settings original = new Settings(); original.Validate();
            string glass = Files.Json.Serialize(original.Glass);
            string timing = original.SourceStableMilliseconds + ":" + original.MinimumSwitchMilliseconds;
            Check(original.Transition == "soft" && original.TransitionMilliseconds == 280, "fresh settings use the 280ms soft blend");
            original.Transition = "standard"; original.Validate();
            Check(original.TransitionMilliseconds == 180 && Files.Json.Serialize(original.Glass) == glass && timing == original.SourceStableMilliseconds + ":" + original.MinimumSwitchMilliseconds,
                "explicit standard animation preserves glass and detection timing");
            original.Transition = "off"; original.Validate();
            using (TaskbarBlend disabled = new TaskbarBlend()) { disabled.Begin(original.TransitionMilliseconds); Check(!disabled.Active, "disabled animation creates no taskbar overlays"); }
            Settings loaded = Files.Json.Deserialize<Settings>(Files.Json.Serialize(original)); loaded.Validate();
            Check(loaded.Transition == "off" && !Files.Json.Serialize(original).Contains("TransitionMilliseconds"), "animation preference round trips without a derived duration setting");
            bool invalid = false; try { new Settings { Transition = "unknown" }.Validate(); } catch(ArgumentException) { invalid = true; }
            Check(invalid, "invalid animation choice is rejected");
            Settings saved = new Settings(); saved.Validate();
            using (PreferencesWindow preferences = new PreferencesWindow(saved,null,delegate(Action<Settings> change) { change(saved); saved.Validate(); return true; }))
            {
                TabControl pages = (TabControl)preferences.Controls[0];
                ComboBox animation = (ComboBox)pages.TabPages[0].Controls.Find("Transition", true)[0];
                Check(animation.SelectedIndex == 1 && animation.AccessibleName == "过渡动画", "animation selector defaults to soft and has an accessible name");
                animation.SelectedIndex = 0; preferences.Show(); Pump();
                foreach(Control control in preferences.Controls) if(control is Button && control.Text == "保存并应用") ((Button)control).PerformClick();
                Check(saved.Transition == "standard" && Files.Json.Serialize(saved.Glass) == glass, "saving an explicit standard animation preserves all glass values");
            }
            string eventName = @"Local\LumaBar-Test-Activate-" + Guid.NewGuid().ToString("N");
            FakeStore store = new FakeStore();
            using (TrayApp app = new TrayApp(new Settings(),new ThemeController(store,new FakeJournal()),true,true,eventName))
            {
                Check(!app.StatusWindowVisible && Program.RequestActivation(eventName), "second launch signals the existing hidden instance");
                System.Diagnostics.Stopwatch wait = System.Diagnostics.Stopwatch.StartNew();
                while(!app.StatusWindowVisible && wait.ElapsedMilliseconds < 2000) { Application.DoEvents(); Thread.Sleep(5); }
                Check(app.StatusWindowVisible, "activation opens the existing main window without another instance");
                app.ScheduleRecovery("test display change"); app.ScheduleRecovery("test duplicate display change");
                Check(app.RecoveryPending, "display recovery requests coalesce into a pending settle interval");
                int refreshes = store.Refreshes;
                wait.Restart(); while(app.RecoveryPending && wait.ElapsedMilliseconds < 2000) { Application.DoEvents(); Thread.Sleep(5); }
                Check(!app.RecoveryPending && store.Refreshes == refreshes && store.Writes == 0,
                    "monitor-only recovery settles without writing or refreshing the real theme");
                // Simulate lifecycle notifications through the same event handlers;
                // do not lock or suspend the user's computer during a coding session.
                System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                typeof(TrayApp).GetMethod("OnSessionSwitch",hidden).Invoke(app,new object[] { null,new Microsoft.Win32.SessionSwitchEventArgs(Microsoft.Win32.SessionSwitchReason.SessionLock) });
                Pump();
                Check((bool)typeof(TrayApp).GetField("sessionLocked",hidden).GetValue(app), "session lock notification enters idle restoration state");
                typeof(TrayApp).GetMethod("OnSessionSwitch",hidden).Invoke(app,new object[] { null,new Microsoft.Win32.SessionSwitchEventArgs(Microsoft.Win32.SessionSwitchReason.SessionUnlock) });
                Application.DoEvents();
                Check(!(bool)typeof(TrayApp).GetField("sessionLocked",hidden).GetValue(app) && app.RecoveryPending, "session unlock schedules a fresh recovery instead of reusing a pending scene");
                typeof(TrayApp).GetMethod("OnPowerMode",hidden).Invoke(app,new object[] { null,new Microsoft.Win32.PowerModeChangedEventArgs(Microsoft.Win32.PowerModes.Suspend) });
                Pump();
                Check((bool)typeof(TrayApp).GetField("suspended",hidden).GetValue(app), "suspend notification releases managed appearance");
                typeof(TrayApp).GetMethod("OnPowerMode",hidden).Invoke(app,new object[] { null,new Microsoft.Win32.PowerModeChangedEventArgs(Microsoft.Win32.PowerModes.Resume) });
                Application.DoEvents();
                Check(!(bool)typeof(TrayApp).GetField("suspended",hidden).GetValue(app) && app.RecoveryPending, "resume schedules a fresh settled scene");
                typeof(TrayApp).GetMethod("OnDisplaySettings",hidden).Invoke(app,new object[] { null,EventArgs.Empty }); Application.DoEvents();
                Check(app.RecoveryPending, "display notification uses the same coalesced recovery path");
                app.ExitThread();
            }
        }
        private static void ContrastTests()
        {
            TaskbarAppearance clear = new TaskbarAppearance { Material = "clear", TintOpacity = 8 };
            BackdropReading mixed = new BackdropReading { Brightness = .5, Low = 0, High = 1 };
            TaskbarAppearance light = ReadabilityPolicy.Adapt(clear, Tone.Light, mixed, true);
            TaskbarAppearance dark = ReadabilityPolicy.Adapt(clear, Tone.Dark, mixed, true);
            Check(light.TintOpacity >= 55 && dark.TintOpacity >= 65, "mixed wallpaper increases tint for both global glyph modes");
            Check(clear.TintOpacity == 8, "contrast protection never mutates saved user opacity");
            Check(ReadabilityPolicy.Adapt(clear, Tone.Light, new BackdropReading { Low = .8, High = .95 }, true).TintOpacity == 8,
                "uniform bright wallpaper retains clear glass with dark glyphs");
            Check(ReadabilityPolicy.Adapt(clear, Tone.Dark, new BackdropReading { Low = .02, High = .1 }, true).TintOpacity == 8,
                "uniform dark wallpaper retains clear glass with light glyphs");
            Check(ReadabilityPolicy.Adapt(clear, Tone.Dark, mixed, false).TintOpacity == 8, "contrast protection can be disabled");
            TaskbarAppearance manual = clear.Copy(); manual.AutomaticColor = false;
            Check(ReadabilityPolicy.Adapt(manual, Tone.Dark, mixed, true).TintOpacity == 8, "manual tint remains under user control");
            TaskbarAppearance native = new TaskbarAppearance { Material = "normal", TintOpacity = 8 };
            Check(ReadabilityPolicy.Adapt(native, Tone.Dark, mixed, true).TintOpacity == 8, "native materials are not overridden by contrast policy");
            Check(ReadabilityPolicy.Adapt(clear, Tone.Dark, null, true).TintOpacity >= 65, "unreadable wallpaper gets a conservative tint fallback");
            using (Bitmap image = new Bitmap(100, 40))
            {
                using (Graphics graphics = Graphics.FromImage(image)) { graphics.Clear(Color.Black); graphics.FillRectangle(Brushes.White, 50, 0, 50, 40); }
                BackdropReading actual = WallpaperAnalyzer.AnalyzeDetails(image, new WallpaperDescription { Monitor = new Rectangle(0, 0, 100, 40), VirtualDesktop = new Rectangle(0, 0, 100, 40), Position = 2 });
                Check(actual.Low < .001 && actual.High > .999 && Math.Abs(actual.Brightness - .5) < .001, "wallpaper analysis retains bright and dark tails instead of median alone");
            }
            GlassSettings settings = new GlassSettings { Desktop = clear.Copy() };
            List<DisplayBackdrop> displays = TwoDisplays();
            MaterialPlan plan = ReadabilityPolicy.Build(settings, MaterialScene.Desktop, Tone.Dark, displays, "left");
            Check(plan.Targets[0].Appearance.TintOpacity > plan.Targets[1].Appearance.TintOpacity, "bright and dark monitors receive independent protective tint");
            Check(plan.Targets[0].Tone == Tone.Dark && plan.Targets[1].Tone == Tone.Dark, "per-monitor background protection respects globally shared glyph mode");
            settings.MonitorOverrides.Add("right", new MonitorAppearanceSet { Enabled = true, Desktop = new TaskbarAppearance { Material = "acrylic", AutomaticColor = false, TintOpacity = 48 } });
            plan = ReadabilityPolicy.Build(settings, MaterialScene.Desktop, Tone.Dark, displays, "left");
            Check(plan.Targets[0].Appearance.Material == "clear" && plan.Targets[1].Appearance.Material == "acrylic", "one display override does not change the other display's material");
            settings.PerMonitor = false;
            plan = ReadabilityPolicy.Build(settings, MaterialScene.Desktop, Tone.Dark, displays, "left");
            Check(plan.Targets[0].Appearance.Material == plan.Targets[1].Appearance.Material && plan.Targets[0].Appearance.TintOpacity == plan.Targets[1].Appearance.TintOpacity,
                "disabling per-monitor mode uses common appearance and backdrop reading");
            Settings saved = new Settings { Glass = settings };
            Settings loaded = Files.Json.Deserialize<Settings>(Files.Json.Serialize(saved)); loaded.Validate();
            Check(loaded.Glass.MonitorOverrides["RIGHT"].Desktop.Material == "acrylic" && !loaded.Glass.PerMonitor, "per-monitor overrides and global switches survive settings round trip");
        }
        private static List<DisplayBackdrop> TwoDisplays()
        {
            return new List<DisplayBackdrop> {
                new DisplayBackdrop { DeviceName = "left", Taskbar = new IntPtr(1), Reading = new BackdropReading { Brightness = .95, Low = .9, High = 1 } },
                new DisplayBackdrop { DeviceName = "right", Taskbar = new IntPtr(2), Reading = new BackdropReading { Brightness = .05, Low = .02, High = .1 } }
            };
        }
        private static void ReadabilityNativeTest()
        {
            Native.EnableDpi();
            GlassSettings settings = new GlassSettings();
            Tone tone = new RegistryThemeStore().Read().Tone;
            MaterialPlan plan = ReadabilityPolicy.Capture(settings, MaterialScene.Desktop, tone);
            Check(plan.Targets.Count == TaskbarGeometry.Windows().Count && plan.Targets.Count > 0, "live per-monitor planning covers all discovered taskbars");
            foreach (MaterialTarget target in plan.Targets)
                Check(target.Tone == tone && target.Appearance.TintOpacity >= settings.Desktop.TintOpacity, "live contrast plan preserves global glyph mode and user opacity floor");
            System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
            for (int iteration = 0; iteration < 5; iteration++) ReadabilityPolicy.Capture(settings, MaterialScene.Desktop, tone);
            Console.WriteLine("Physical displays={0}, taskbars={1}, cached readability plan average={2:F1}ms", Screen.AllScreens.Length, plan.Targets.Count, clock.Elapsed.TotalMilliseconds / 5);
        }
        private static void DisplayEditorTests()
        {
            GlassSettings original = new GlassSettings { Desktop = new TaskbarAppearance { Material = "clear", TintOpacity = 14 } };
            using (AppearanceEditor editor = new AppearanceEditor(original, new string[] { "left", "right" }))
            {
                ComboBox display = (ComboBox)editor.Controls["Display"];
                ComboBox preset = (ComboBox)editor.Controls["Preset"];
                CheckBox custom = (CheckBox)editor.Controls["UseOverride"];
                display.SelectedIndex = 2;
                Check(!custom.Checked && !preset.Enabled, "display without override visibly inherits defaults");
                custom.Checked = true; preset.SelectedIndex = 3;
                Check(editor.Value.MonitorOverrides["right"].Desktop.Material == "acrylic" && editor.Value.Desktop.Material == "clear",
                    "display editor changes only the selected monitor");
                display.SelectedIndex = 0;
                Check(editor.Value.MonitorOverrides["right"].Desktop.Material == "acrylic" && editor.Value.Desktop.TintOpacity == 14,
                    "switching back to defaults preserves pending monitor edits");
                Check(original.MonitorOverrides.Count == 0 && original.Desktop.TintOpacity == 14, "canceling per-monitor preview can retain the original configuration");
                display.SelectedIndex = 2; custom.Checked = false;
                Check(!editor.Value.MonitorOverrides["right"].Enabled && editor.Value.For(MaterialScene.Desktop, "right").Material == "clear",
                    "disabling a monitor override restores inheritance without losing its saved preset");
            }
        }
        private static void SceneCoordinationTests()
        {
            var restoreEngine = new DecisionEngine(new Settings());
            restoreEngine.ObserveScene(8, 0, Tone.Dark, 0, true, true, true, false);
            restoreEngine.ObserveScene(9, 1, Tone.Dark, 100, false, false, false, false);
            restoreEngine.ObserveScene(9, 1, Tone.Dark, 200, false, false, true, true);
            Check(!restoreEngine.RestoreKnownWallpaper(8, 0, Tone.Light, 210).HasValue &&
                !restoreEngine.RestoreKnownWallpaper(7, 0, Tone.Light, 1000).HasValue &&
                !restoreEngine.RestoreKnownWallpaper(8, 1, Tone.Light, 1000).HasValue,
                "verified restore honors cooldown, wallpaper identity and fresh brightness");
            Check(restoreEngine.RestoreKnownWallpaper(8, 0, Tone.Light, 1000) == Tone.Dark,
                "verified restore uses the previously confirmed wallpaper without waiting for another poll");
            var watch = new RecoveryGeometryWatch();
            var hwnd = new IntPtr(1); var frame = new Rectangle(0,0,800,600);
            watch.Start(); watch.Schedule(hwnd, frame, false, 100, 1000);
            Check(!watch.NeedsSample(hwnd, frame, false, 180), "recovery guard skips expensive reads on unchanged desktop");
            Check(watch.NeedsSample(hwnd, frame, true, 180), "missed maximize event wakes recovery on zoom flag alone");
            Check(watch.NeedsSample(hwnd, new Rectangle(0,0,1920,1080), false, 180), "borderless fullscreen geometry wakes recovery");
            Check(watch.NeedsSample(new IntPtr(2), frame, false, 180), "new foreground wakes recovery even with identical bounds");
            Check(watch.NeedsSample(hwnd, frame, false, 1100), "unchanged geometry still samples content at its normal deadline");
            watch.Wake(); Check(watch.NeedsSample(hwnd, frame, false, 180), "explicit activity bypasses the idle deadline");
            watch.Finish(); Check(!watch.Active, "first confirmed maximization disarms recovery probes");
            SceneCoordinator scene = new SceneCoordinator();
            scene.Observe(MaterialScene.Window, 1, 0);
            Check(!scene.Ready, "one observation cannot commit a new brush");
            scene.Observe(MaterialScene.Window, 1, 25);
            Check(scene.Ready && scene.Current == MaterialScene.Window, "second consistent sample confirms glass independently of theme");
            scene.Observe(MaterialScene.Maximized, 1, 45);
            scene.Observe(MaterialScene.Window, 1, 65);
            Check(!scene.Ready && scene.Current == MaterialScene.Window, "rapid reversal discards the intermediate maximize");
            scene.Observe(MaterialScene.Maximized, 1, 85);
            scene.Observe(MaterialScene.Maximized, 2, 105);
            Check(!scene.Ready, "different foreground windows cannot confirm one another");
            scene.Observe(MaterialScene.Maximized, 2, 125);
            Check(scene.Ready && scene.Current == MaterialScene.Maximized && scene.FirstSeen == 105, "maximize confirms on the second matching window sample");
            scene.ResetPending();
            scene.Observe(MaterialScene.Desktop, 3, 200);
            Check(!scene.Ready, "first sample after resume cannot restore stale glass");
            scene.Observe(MaterialScene.Desktop, 3, 1600);
            Check(!scene.Ready, "stale samples cannot confirm the latest destination");
            scene.Observe(MaterialScene.Desktop, 3, 1620);
            Check(scene.Ready && scene.Current == MaterialScene.Desktop, "minimize to desktop promptly confirms desktop material");
            var decision = new DecisionEngine(new Settings());
            Check(!decision.ObserveScene(1, .94, Tone.Dark, 0, false, false, false, false).HasValue &&
                decision.ObserveScene(1, .92, Tone.Dark, 45, false, false, false, true) == Tone.Light,
                "two decisive samples commit tone and confirmed material in one transition");
            decision.ObserveScene(2, 0, Tone.Light, 60, true, true, false, false);
            Check(!decision.ObserveScene(2, 0, Tone.Light, 85, true, true, false, true).HasValue,
                "a rapid reverse cannot bypass the source switch cooldown");
        }
        private static void VisualTransitionTests()
        {
            VisualTransitionGate gate = new VisualTransitionGate();
            Rectangle full = new Rectangle(0, 0, 1920, 1080), window = new Rectangle(150, 100, 1000, 700);
            Check(gate.Observe(MaterialScene.Maximized, 1, full, 0), "startup has no artificial animation delay");
            Check(!gate.Observe(MaterialScene.Window, 1, window, 10) && gate.Waiting, "restore holds theme and glass together while window is animating");
            Check(!gate.Observe(MaterialScene.Window, 1, window, 130), "mature 120ms source decision cannot interrupt a restore animation");
            Check(!gate.Observe(MaterialScene.Window, 1, window, 229), "restore waits through the minimum settling window");
            Check(gate.Observe(MaterialScene.Window, 1, window, 230) && !gate.Waiting, "restore releases once after 220ms with stable geometry");
            Check(gate.Observe(MaterialScene.Window, 2, window, 240), "ordinary app or content changes do not acquire animation delay");
            Check(!gate.Observe(MaterialScene.Maximized, 2, full, 300), "maximize also retains the previous appearance during animation");
            Check(gate.Observe(MaterialScene.Window, 2, window, 350) && !gate.Waiting, "cancelled maximize discards its intermediate appearance");
            gate.Observe(MaterialScene.Maximized, 2, full, 400);
            gate.Observe(MaterialScene.Maximized, 2, full, 520);
            Rectangle moving = new Rectangle(1, 0, 1919, 1080);
            Check(!gate.Observe(MaterialScene.Maximized, 2, moving, 610), "late geometry movement extends the quiet interval");
            Check(!gate.Observe(MaterialScene.Maximized, 2, moving, 650), "minimum dwell alone does not release moving geometry");
            Check(gate.Observe(MaterialScene.Maximized, 2, moving, 690), "stable geometry eventually releases without restarting the full delay");
            Check(!gate.Observe(MaterialScene.Window, 2, window, 700), "fullscreen settling does not depend on the separate minimize-animation setting");
            gate.Reset(); gate.Observe(MaterialScene.Window, 2, window, 700);
            gate.Observe(MaterialScene.Maximized, 3, full, 800);
            Check(!gate.Observe(MaterialScene.Maximized, 3, full, 1100), "observation gap cannot approve a stale animation candidate");
            gate.Reset();
            Check(gate.Observe(MaterialScene.Desktop, 0, Rectangle.Empty, 1200), "resume starts with a fresh observed appearance");
            DecisionEngine engine = new DecisionEngine(new Settings());
            engine.Observe(1, 1, Tone.Dark, 0, true, true, false);
            engine.Observe(1, 1, Tone.Dark, 100, true, true, false);
            Check(engine.Observe(1, 1, Tone.Dark, 180, true, true, false) == null, "ready theme remains pending until the animation gate opens");
            Check(engine.Observe(1, 1, Tone.Dark, 220, true, true, true) == Tone.Light, "opening animation gate commits an already stable tone without another dwell");
            engine = new DecisionEngine(new Settings());
            engine.Observe(1, 1, Tone.Dark, 0, true, true, false);
            engine.Observe(1, 1, Tone.Dark, 200, true, true, false);
            engine.Observe(2, 1, Tone.Dark, 250, true, false, false);
            Check(engine.Observe(2, 1, Tone.Dark, 450, true, false, true) == Tone.Light, "cancelled deferred switch did not consume the real theme cooldown");
        }
        private static void BlendSafetyTests()
        {
            Check(TaskbarBlend.OpacityAt(-1) == 1 && TaskbarBlend.OpacityAt(2) == 0, "standard blend clamps endpoints");
            Check(TaskbarBlend.OpacityAt(.5) == .125 && TaskbarBlend.OpacityAt(.5, true) == .5,
                "standard blend reveals the new scene early while soft retains its gradual midpoint");
            using (TaskbarBlend blend = new TaskbarBlend())
            {
                Check(!blend.Active, "blend starts without a window or captured taskbar");
                blend.Cancel(); blend.Cancel();
                Check(!blend.Active, "repeated blend cancellation is safe");
            }
            using (TaskbarBlendWindow window = new TaskbarBlendWindow(new Rectangle(10, 10, 60, 30), new Bitmap(60, 30)))
            {
                Check(!window.ShowInTaskbar && !window.Enabled && window.Bounds == new Rectangle(10, 10, 60, 30), "temporary blend preserves taskbar bounds without a taskbar entry");
            }
            FakeMaterialBackend backend = new FakeMaterialBackend();
            using (MaterialController material = new MaterialController(backend))
            {
                long requested = material.Apply(TestPlan(Tone.Dark), true);
                WaitUntil(delegate { return material.CompletedUpdates > 0; });
                Check(requested > 0 && material.AppliedSequence == requested, "blend readiness acknowledges the successfully applied request");
                long completed = material.CompletedUpdates;
                long absent = material.Apply(new MaterialPlan { Enabled = true, Scene = MaterialScene.Window, Tone = Tone.Dark }, true);
                WaitUntil(delegate { return material.CompletedUpdates > completed; });
                Check(material.Snapshot.State == MaterialState.Waiting && backend.Restores == 0 && material.AppliedSequence < absent,
                    "transient missing taskbar retains brush without fallback or false completion");
                requested = material.Apply(TestPlan(Tone.Dark), true);
                WaitUntil(delegate { return material.AppliedSequence == requested; });
                Check(material.Snapshot.State == MaterialState.Applied && backend.Restores == 0,
                    "taskbar reappearance resumes material without an intermediate native flash");
                completed = material.CompletedUpdates;
                backend.FailApply = true;
                long failed = material.Apply(TestPlan(Tone.Light), true);
                WaitUntil(delegate { return material.CompletedUpdates > completed; });
                Check(material.AppliedSequence < failed && material.Snapshot.CanRetry, "failed material request cannot release a blend as successful");
            }
        }
        private static void UiConsistencyTests()
        {
            Settings settings = new Settings();
            string glass = Files.Json.Serialize(settings.Glass);
            using (StatusWindow home = new StatusWindow { AllowClose = true })
            using (PreferencesWindow preferences = new PreferencesWindow(settings,null,delegate { return true; }))
            {
                Label dynamicLabel = (Label)home.Controls.Find("DetectionStatus", true)[0];
                home.UpdateStatus("恢复后正在确认场景",null,Tone.Dark);
                Check(dynamicLabel.AccessibilityObject.Name == "恢复后正在确认场景", "screen-reader status follows updated visible text after tab ordering");
                Check(home.BackColor == preferences.BackColor && home.ForeColor == preferences.ForeColor, "home and settings use one application palette");
                Check(Ui.Chrome(home) == 0 && Ui.Chrome(preferences) == 0, "Windows accepts unified rounded caption, color and border attributes before display");
                Check(home.Icon != null && preferences.Icon != null && Ui.AppIcon.ToBitmap().Width == 32, "branded application icon loads from embedded resources");
                TabControl pages = (TabControl)preferences.Controls[0];
                Check(pages is SettingsPages && pages.TabCount == 3, "modern settings navigation retains all three accessible pages");
                preferences.Show(); Pump();
                ModernButton general = (ModernButton)preferences.Controls["SettingsNavigation0"];
                ModernButton appearance = (ModernButton)preferences.Controls["SettingsNavigation2"];
                appearance.PerformClick();
                Check(pages.SelectedIndex == 2 && appearance.Selected && !general.Selected, "sidebar switches pages and follows the active navigation selection");
                Check(Files.Json.Serialize(settings.Glass) == glass, "styling and changing settings pages never mutate glass preferences");
            }
            using (TintPicker picker = new TintPicker(Color.FromArgb(12,34,56)))
            {
                TextBox hex = (TextBox)picker.Controls.Find("HexColor", true)[0];
                TrackBar red = (TrackBar)picker.Controls.Find("ColorChannel0", true)[0];
                Check(hex.Text == "#0C2238", "themed color dialog preserves the existing tint exactly");
                hex.Text = "#AABBCC";
                Check(picker.SelectedColor.R == 170 && picker.SelectedColor.G == 187 && picker.SelectedColor.B == 204 && red.Value == 170,
                    "hex tint editing updates RGB without a legacy color dialog");
                hex.Text = "#ABC";
                Check(picker.SelectedColor.R == 170, "incomplete tint text cannot overwrite a valid color");
                bool rejected = false, synchronized = false;
                picker.Shown += delegate { picker.BeginInvoke(new Action(delegate {
                    picker.AcceptButton.PerformClick();
                    rejected = picker.DialogResult == DialogResult.None && picker.Controls["ColorHint"].ForeColor == Ui.ErrorText;
                    red.Value = 16;
                    synchronized = hex.Text == "#10BBCC" && picker.Controls.Find("ColorPreview", true)[0].BackColor == picker.SelectedColor;
                    picker.AcceptButton.PerformClick();
                })); };
                DialogResult accepted = picker.ShowDialog();
                Check(rejected && synchronized && accepted == DialogResult.OK && picker.SelectedColor.R == 16,
                    "invalid color stays open and RGB editing synchronizes the preview before confirmation");
            }
            using (TintPicker picker = new TintPicker(Color.Navy))
            {
                picker.Shown += delegate { picker.BeginInvoke(new Action(delegate { picker.CancelButton.PerformClick(); })); };
                Check(picker.ShowDialog() == DialogResult.Cancel, "color dialog cancel returns without confirming the color");
            }
            string message = String.Join("\n", new[] { "更新未完成。", "请检查文件权限。", new string('中', 220), "诊断详情结束。" });
            using (NoticeDialog notice = new NoticeDialog(message, "LumaBar", false))
            {
                TextBox body = (TextBox)notice.Controls.Find("NoticeBody", true)[0];
                bool canScroll = false;
                notice.Shown += delegate { notice.BeginInvoke(new Action(delegate {
                    canScroll = body.ScrollBars == ScrollBars.Vertical;
                    notice.AcceptButton.PerformClick();
                })); };
                Check(notice.AcceptButton == notice.CancelButton && notice.ShowDialog() == DialogResult.OK,
                    "notification retains modal confirmation and keyboard dismissal");
                Check(body.ReadOnly && body.Multiline && body.ShortcutsEnabled && body.Text.Replace("\r\n", "\n") == message && canScroll,
                    "notification keeps the complete plain message and supports scrolling and copying");
            }
            using (ContextMenuStrip menu = Ui.Menu())
                Check(menu.Renderer is UiMenuRenderer && menu.Font.FontFamily.Name == Ui.BodyFont.FontFamily.Name && !menu.ShowImageMargin,
                    "tray menu shares the application typography and uses a text-first layout");
        }
        private static MaterialPlan TestPlan(Tone tone)
        { return ReadabilityPolicy.Build(new GlassSettings(), MaterialScene.Desktop, tone, TwoDisplays(), "left"); }
        private static void WorkerApply(MaterialController controller, MaterialPlan plan)
        {
            long before = controller.CompletedUpdates;
            controller.Apply(plan, true);
            WaitUntil(delegate { return controller.CompletedUpdates > before; });
        }
        private static void WaitUntil(Func<bool> condition)
        {
            System.Diagnostics.Stopwatch wait = System.Diagnostics.Stopwatch.StartNew();
            while (!condition() && wait.ElapsedMilliseconds < 5000) Thread.Sleep(5);
            if (!condition()) throw new Exception("Material worker did not complete");
        }
        private static void WaitForTray(Func<bool> condition)
        {
            var wait = System.Diagnostics.Stopwatch.StartNew();
            while (!condition() && wait.ElapsedMilliseconds < 2500) { Application.DoEvents(); Thread.Sleep(5); }
            if (!condition()) throw new Exception("Tray restoration did not reach the expected state");
        }
        private static ToolStripItem TrayAction(TrayApp app, string text)
        {
            foreach (ToolStripItem item in app.TrayMenu.Items) if (item.Text == text) return item;
            throw new Exception("Missing tray action: " + text);
        }
        private static void AsyncTrayRestorationTests()
        {
            using (var entered = new ManualResetEvent(false))
            using (var release = new ManualResetEvent(false))
            {
                var backend = new FakeMaterialBackend { RestoreEntered = entered, RestoreContinue = release };
                var store = new FakeStore();
                var theme = new ThemeController(store, new FakeJournal());
                using (var materials = new MaterialController(backend))
                using (var app = new TrayApp(new Settings { MouseGlow = false }, theme, false, true,
                    @"Local\LumaBar-Test-AsyncRestore-" + Guid.NewGuid().ToString("N")))
                {
                    var hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                    typeof(TrayApp).GetField("materials", hidden).SetValue(app, materials);
                    var window = (StatusWindow)typeof(TrayApp).GetField("window", hidden).GetValue(app);
                    bool exited = false;
                    app.ThreadExit += delegate { exited = true; };
                    try
                    {
                        theme.Apply(Tone.Dark);
                        WorkerApply(materials, TestPlan(Tone.Dark));
                        ToolStripItem pause = TrayAction(app, "暂停并恢复原主题");
                        pause.PerformClick();
                        bool responsive = false;
                        window.BeginInvoke(new Action(delegate { responsive = true; }));
                        WaitForTray(delegate { return entered.WaitOne(0) && responsive; });
                        Check(!pause.Enabled && store.Value.Tone == Tone.Dark, "pause leaves the UI responsive while material restoration is blocked");
                        release.Set();
                        WaitForTray(delegate { return pause.Enabled; });
                        Check(backend.Restores == 1 && store.Value.Tone == Tone.Light && !exited, "pause completes after restoring material and theme");

                        theme.Apply(Tone.Dark);
                        WorkerApply(materials, TestPlan(Tone.Dark));
                        release.Reset(); entered.Reset(); backend.FailRestore = true;
                        ToolStripItem exit = TrayAction(app, "退出并恢复");
                        exit.PerformClick(); exit.PerformClick();
                        responsive = false;
                        window.BeginInvoke(new Action(delegate { responsive = true; }));
                        WaitForTray(delegate { return entered.WaitOne(0) && responsive; });
                        Check(!exited && !pause.Enabled && store.Value.Tone == Tone.Dark, "exit processes UI messages while waiting for material restoration");
                        release.Set();
                        WaitForTray(delegate { return pause.Enabled; });
                        Check(!exited && pause.Text == "重试恢复" && backend.Restores == 2, "failed exit keeps the tray paused and offers a retry");
                        Check(store.Value.Tone == Tone.Light, "failed material restoration during exit still restores the theme");

                        backend.FailRestore = false;
                        typeof(TrayApp).GetMethod("RetryMaterials", hidden).Invoke(app, null);
                        WaitForTray(delegate { return pause.Enabled && pause.Text == "恢复自动适应"; });
                        Check(!exited && backend.Restores == 3, "the tray retry confirms restoration and leaves the app paused");
                        exit.PerformClick();
                        WaitForTray(delegate { return exited; });
                        Check(backend.Restores == 3 && backend.Disposals == 1, "exit releases the worker without restoring already released material again");
                    }
                    finally
                    {
                        backend.FailRestore = false;
                        release.Set();
                        if (!exited) app.ExitThread();
                    }
                }
            }
        }
        private static void MaterialRecoveryTests()
        {
            bool restoredTheme = false;
            bool failed = false;
            try { TrayApp.RestoreBoth(delegate { throw new IOException("material restore failed"); }, delegate { restoredTheme = true; }); }
            catch (AggregateException) { failed = true; }
            Check(failed && restoredTheme, "material restoration failure does not prevent original system theme restoration");
            int restorationErrors = 0;
            try { TrayApp.RestoreBoth(delegate { throw new IOException("material"); }, delegate { throw new IOException("theme"); }); }
            catch (AggregateException error) { restorationErrors = error.InnerExceptions.Count; }
            Check(restorationErrors == 2, "both restoration failures remain visible for diagnostics and retry");
            FakeMaterialBackend backend = new FakeMaterialBackend { FailConnect = true };
            using (MaterialController controller = new MaterialController(backend))
            {
                WorkerApply(controller, TestPlan(Tone.Dark));
                Check(controller.Snapshot.State == MaterialState.Fallback && controller.Snapshot.CanRetry, "connection failure publishes native fallback with a retry action");
                WorkerApply(controller, TestPlan(Tone.Light));
                Check(backend.Connections == 1, "fallback suppresses repeated connection attempts during ordinary theme changes");
                backend.FailConnect = false;
                controller.Retry(); WorkerApply(controller, TestPlan(Tone.Dark));
                Check(controller.Snapshot.State == MaterialState.Applied && backend.Applied.Count == 2, "one retry reconnects and applies both display targets");
                controller.Restore();
                Check(controller.Snapshot.State == MaterialState.Native && backend.Restores == 1, "pause restores all managed display materials");
            }
            backend = new FakeMaterialBackend { FailApply = true };
            using (MaterialController controller = new MaterialController(backend))
            {
                WorkerApply(controller, TestPlan(Tone.Light));
                Check(backend.Restores == 1 && controller.Snapshot.State == MaterialState.Fallback, "partial apply failure restores all taskbars before claiming native fallback");
                FakeStore store = new FakeStore();
                ThemeController theme = new ThemeController(store, new FakeJournal()); theme.Apply(Tone.Dark);
                Check(store.Value.Tone == Tone.Dark, "material fallback leaves the independent light-dark controller functional");
            }
            backend = new FakeMaterialBackend { FailApply = true, FailRestore = true };
            using (MaterialController controller = new MaterialController(backend))
            {
                WorkerApply(controller, TestPlan(Tone.Dark));
                Check(controller.Snapshot.State == MaterialState.RestoreFailed && controller.Snapshot.CanRetry,
                    "restore failure is explicitly unconfirmed rather than falsely reported as native fallback");
                backend.FailApply = backend.FailRestore = false;
                controller.Retry(); WorkerApply(controller, TestPlan(Tone.Dark));
                Check(controller.Snapshot.State == MaterialState.Applied, "retry recovers after a transient restoration failure");
            }
            backend = new FakeMaterialBackend { FailConnect = true };
            using (MaterialController controller = new MaterialController(backend))
            {
                WorkerApply(controller, TestPlan(Tone.Light));
                backend.Pid = 200; backend.FailConnect = false;
                WorkerApply(controller, TestPlan(Tone.Light));
                Check(backend.Connections == 2 && controller.Snapshot.State == MaterialState.Applied, "Explorer process change automatically retries a failed material connection");
            }
            backend = new FakeMaterialBackend { FailConnect = true };
            using (MaterialController controller = new MaterialController(backend))
            {
                WorkerApply(controller, TestPlan(Tone.Light)); backend.FailConnect = false;
                MaterialPlan topology = TestPlan(Tone.Light); topology.Targets[1].Taskbar = new IntPtr(3);
                WorkerApply(controller, topology);
                Check(backend.Connections == 2 && controller.Snapshot.State == MaterialState.Applied, "taskbar topology change can recover fallback without a manual restart");
            }
            using (ManualResetEvent entered = new ManualResetEvent(false))
            using (ManualResetEvent proceed = new ManualResetEvent(false))
            {
                backend = new FakeMaterialBackend { ConnectEntered = entered, ConnectContinue = proceed };
                using (MaterialController controller = new MaterialController(backend))
                {
                    controller.Apply(TestPlan(Tone.Dark), true);
                    Check(entered.WaitOne(2000) && controller.Snapshot.State == MaterialState.Connecting, "pending initialization is shown as connecting, not applied");
                    controller.InvalidatePending(); controller.Apply(TestPlan(Tone.Light), true); proceed.Set();
                    WaitUntil(delegate { return controller.CompletedUpdates >= 2; });
                    Check(backend.Applied.Count == 2 && backend.Applied[0].Tone == Tone.Light && backend.Applied[1].Tone == Tone.Light,
                        "stale dark material is discarded when a newer tone arrives during connection");
                }
            }
        }
    }
}
