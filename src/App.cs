using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyVersion(LumaBar.Program.BuildVersion)]
[assembly: System.Reflection.AssemblyFileVersion(LumaBar.Program.BuildVersion)]

namespace LumaBar
{
    internal static class Program
    {
        internal const string BuildVersion = "0.6.15.11";
        internal static string ActivationName { get { return @"Local\LumaBar-Activate-" + WindowsIdentity.GetCurrent().User.Value; } }
        internal static bool RequestActivation(string eventName = null)
        {
            // The mutex may be acquired before the tray context has created its event.
            for (int attempt = 0; attempt < 40; attempt++)
            {
                try
                {
                    using (EventWaitHandle activation = EventWaitHandle.OpenExisting(eventName ?? ActivationName))
                    {
                        IntPtr window = eventName == null ? Native.FindWindow(null, "LumaBar") : IntPtr.Zero;
                        uint pid; Native.GetWindowThreadProcessId(window, out pid);
                        if (pid != 0) Native.AllowSetForegroundWindow(pid);
                        activation.Set(); return true;
                    }
                }
                catch (WaitHandleCannotBeOpenedException) { Thread.Sleep(50); }
            }
            return false;
        }
        [STAThread]
        private static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Native.EnableDpi();
            string healthToken = UpdateLauncher.Argument(args,"--update-health");
            try
            {
                if (Array.IndexOf(args,"--update") >= 0)
                {
                    string package = UpdateLauncher.Argument(args,"--update");
                    if (String.IsNullOrEmpty(package)) throw new ArgumentException("请指定更新包路径。");
                    UpdateLauncher.Start(Files.Root,package); return 0;
                }
                if (UpdateLauncher.RecoverBeforeStartup(Files.Root,healthToken)) return 0;
            }
            catch (Exception error) { Files.Log(error.ToString()); Ui.Message(null,error.Message,"LumaBar 更新未完成"); return 1; }
            string sid = WindowsIdentity.GetCurrent().User.Value;
            using (Mutex mutex = new Mutex(false, @"Local\LumaBar-" + sid))
            {
                bool acquired;
                try { acquired = mutex.WaitOne(0); }
                catch (AbandonedMutexException) { acquired = true; }
                if (!acquired)
                {
                    if (Array.IndexOf(args, "--startup") >= 0) return 0;
                    return RequestActivation() ? 0 : 2;
                }
                try
                {
                    ThemeController controller = new ThemeController(new RegistryThemeStore(), new FileJournal());
                    if (Array.IndexOf(args, "--restore") >= 0)
                    {
                        bool restored = controller.Restore();
                        Ui.Message(null, restored ? "恢复完成（或没有待恢复的更改）。" : "主题已被其他程序更改，保留当前设置。", "LumaBar");
                        return 0;
                    }
                    Settings settings = Files.ReadSettings();
                    controller.Restore(); // Recover interrupted session before capturing a new baseline.
                    using (TrayApp context = new TrayApp(settings, controller, Array.IndexOf(args, "--monitor") >= 0, Array.IndexOf(args, "--startup") >= 0, null, healthToken)) Application.Run(context);
                    return 0;
                }
                catch (Exception error)
                {
                    Files.Log(error.ToString());
                    Ui.Message(null, error.Message + "\n\n请在可写文件夹中运行；详细信息见 LumaBar.log。", "LumaBar 无法启动");
                    return 1;
                }
                finally { mutex.ReleaseMutex(); }
            }
        }
    }

    internal sealed class TrayApp : ApplicationContext
    {
        private Settings settings;
        private MaterialController materials;
        private MaterialScene materialScene = MaterialScene.Desktop;
        private IntPtr maximizedWindow;
        private readonly SceneCoordinator sceneCoordinator = new SceneCoordinator();
        private readonly VisualTransitionGate visualTransition = new VisualTransitionGate();
        private readonly SamplingCadence cadence = new SamplingCadence();
        private readonly ForegroundActivity activity;
        private readonly RecoveryGeometryWatch recoveryGeometry = new RecoveryGeometryWatch();
        private long lastReadAt = -1, candidateReadGap, candidateReadCost, candidateSavedWait;
        private bool activityTickQueued;
        private long lastActivityTick = -1000;
        private readonly TaskbarBlend blend = new TaskbarBlend();
        private readonly TaskbarGlow glow;
        private string visualKey;
        private long sceneSeenAt = -1, sceneConfirmedAt;
        private GlassSettings previewGlass;
        private bool? previewGlowEnabled;
        private int previewGlowRadius, previewGlowStrength;
        private readonly ThemeController controller;
        private DecisionEngine engine;
        private readonly NotifyIcon tray;
        private readonly System.Windows.Forms.Timer timer;
        private readonly StatusWindow window;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly ToolStripMenuItem pauseItem;
        private readonly EventWaitHandle activation;
        private readonly EventWaitHandle shutdown;
        private readonly RegisteredWaitHandle activationWait, shutdownWait;
        internal static string ShutdownName(int pid) { return @"Local\LumaBar-Exit-" + WindowsIdentity.GetCurrent().User.Value + "-" + pid; }
        private long recoveryAt = -1;
        private bool refreshAfterRecovery;
        internal bool RecoveryPending { get { return recoveryAt >= 0; } }
        private EventWaitHandle startupHealth;
        private int successfulStartupTicks;
        private long nextUpdateNotice;
        private bool idleReleased;
        private bool paused;
        private bool sessionLocked;
        private bool suspended;
        private bool restoring;
        private bool exitRequested;
        private bool exiting;
        private Exception restoreFailure;
        private string pendingMode;
        private string pauseStatus;
        private string mode = "自动适应";
        private string lastApplication;
        private long lastApplicationAt = -100000;
        internal ContextMenuStrip TrayMenu { get { return tray.ContextMenuStrip; } }
        internal bool StatusWindowVisible { get { return window.Visible; } }
        internal bool StatusHandleCreated { get { return window.IsHandleCreated; } }

        internal TrayApp(Settings settings, ThemeController controller, bool monitorOnly, bool startHidden = false, string activationName = null, string healthToken = null)
        {
            this.settings = settings;
            if (healthToken != null) startupHealth = EventWaitHandle.OpenExisting(healthToken);
            activation = new EventWaitHandle(false, EventResetMode.AutoReset, activationName ?? Program.ActivationName);
            this.controller = controller;
            engine = new DecisionEngine(settings);
            window = new StatusWindow();
            if (monitorOnly) { mode = "仅检测（不修改）"; window.SelectMode(mode); }
            window.HideRequested += delegate { window.Hide(); };
            window.ExitRequested += delegate { ExitThread(); };
            window.ModeChanged += ChangeMode;
            window.PauseRequested += TogglePause;
            window.RulesRequested += delegate { ShowPreferenceMenu(true); };
            window.PaceRequested += delegate { ShowPreferenceMenu(false); };
            window.SettingsRequested += ShowSettings;
            window.RetryRequested += RetryMaterials;
            ContextMenuStrip menu = Ui.Menu();
            menu.Items.Add("打开 LumaBar", null, delegate { ShowWindow(); }).Name = "TrayOpen";
            menu.Items.Add("设置…", null, delegate { ShowSettings(); }).Name = "TraySettings";
            pauseItem = new ToolStripMenuItem("暂停并恢复原主题", null, delegate { TogglePause(); });
            menu.Items.Add(new ToolStripSeparator());
            pauseItem.Name = "TrayPause";
            menu.Items.Add(pauseItem);
            menu.Items.Add("重新同步任务栏", null, delegate { Resync(); }).Name = "TraySync";
            menu.Items.Add("重试玻璃效果", null, delegate { RetryMaterials(); }).Name = "TrayRetry";
            ToolStripMenuItem rules = new ToolStripMenuItem("应用纠正") { Name = "TrayRules" };
            rules.DropDownItems.Add("读取目标应用…");
            rules.DropDownOpening += delegate { PopulateRules(rules.DropDownItems); };
            menu.Items.Add(rules);
            ToolStripMenuItem pace = new ToolStripMenuItem("切换节奏") { Name = "TrayPace" };
            pace.DropDownItems.Add("读取切换节奏…");
            pace.DropDownOpening += delegate { PopulatePace(pace.DropDownItems); };
            menu.Items.Add(pace);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("打开设置文件", null, delegate
            {
                try { Process.Start("notepad.exe", "\"" + Path.Combine(Files.Root, "settings.json") + "\""); }
                catch (Exception error) { Report(error); }
            }).Name = "TrayFile";
            menu.Items.Add("从更新包更新…", null, delegate {
                ShowWindow();
                using (OpenFileDialog picker = new OpenFileDialog { Filter = "LumaBar 更新包 (*.zip)|*.zip", Title = "选择 LumaBar 更新包" })
                    if (picker.ShowDialog(window) == DialogResult.OK)
                        try { UpdateLauncher.Start(Files.Root,picker.FileName); window.UpdateStatus("更新包已验证，正在准备更新…",null,controller.Current.Tone); }
                        catch (Exception error) { Report(error); }
            }).Name = "TrayUpdate";
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出并恢复", null, delegate { ExitThread(); }).Name = "TrayExit";
            tray = new NotifyIcon { Icon = Ui.AppIcon, Text = "LumaBar · 自动适应", Visible = true, ContextMenuStrip = menu };
            tray.DoubleClick += delegate { ShowWindow(); };
            timer = new System.Windows.Forms.Timer { Interval = settings.PollMilliseconds };
            timer.Tick += delegate {
                Tick();
                if (startupHealth != null && !paused && !restoring && !exiting && ++successfulStartupTicks >= 2)
                { startupHealth.Set(); startupHealth.Dispose(); startupHealth = null; }
                if (clock.ElapsedMilliseconds >= nextUpdateNotice)
                {
                    nextUpdateNotice = clock.ElapsedMilliseconds + 5000;
                    string notice = UpdateLauncher.TakeNotice(Files.Root);
                    if (notice != null) tray.ShowBalloonTip(5000,"LumaBar 更新",notice,ToolTipIcon.Info);
                }
            };
            activity = new ForegroundActivity(OnForegroundActivity);
            glow = new TaskbarGlow(delegate { return (previewGlowEnabled ?? this.settings.MouseGlow) && mode != "仅检测（不修改）" && !paused && !sessionLocked && !suspended && !restoring && !exiting && recoveryAt < 0 && !blend.Active; }, delegate { return controller.Current.Tone == Tone.Light; }, radius: delegate { return previewGlowEnabled.HasValue ? previewGlowRadius : this.settings.MouseGlowRadius; }, strength: delegate { return previewGlowEnabled.HasValue ? previewGlowStrength : this.settings.MouseGlowStrength; });
            activationWait = ThreadPool.RegisterWaitForSingleObject(activation, delegate { Dispatch(ShowWindow); }, null, Timeout.Infinite, false);
            shutdown = new EventWaitHandle(false,EventResetMode.AutoReset,ShutdownName(Process.GetCurrentProcess().Id));
            shutdownWait = ThreadPool.RegisterWaitForSingleObject(shutdown, delegate { Dispatch(delegate { ExitThread(); }); }, null, Timeout.Infinite, false);
            SystemEvents.SessionSwitch += OnSessionSwitch;
            SystemEvents.SessionEnding += OnSessionEnding;
            SystemEvents.PowerModeChanged += OnPowerMode;
            SystemEvents.DisplaySettingsChanged += OnDisplaySettings;
            SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
            window.ShellRestarted += delegate { ScheduleRecovery("Explorer taskbar recreated"); };
            // Create a handle for session callbacks even when logging in to tray.
            IntPtr handle = window.Handle;
            if (!startHidden) window.Show();
            controller.Refresh(); // Also repair stale visuals when the registry already matches.
            timer.Start();
            Files.Log("Started. No images or window titles are recorded.");
        }

        private void OnForegroundActivity()
        {
            WakeSampling();
            if (activityTickQueued || restoring || exiting || clock.ElapsedMilliseconds - lastActivityTick < 30) return;
            activityTickQueued = true;
            Dispatch(delegate {
                activityTickQueued = false;
                lastActivityTick = clock.ElapsedMilliseconds;
                Tick();
            });
        }
        private void WakeSampling()
        {
            if (restoring || exiting) return;
            recoveryGeometry.Wake();
            cadence.Wake(clock.ElapsedMilliseconds);
            timer.Interval = Math.Min(16,settings.PollMilliseconds);
        }
        private void OnPreferenceChanged(object sender, UserPreferenceChangedEventArgs args)
        {
            if (args.Category == UserPreferenceCategory.Desktop)
                Dispatch(delegate { WallpaperSampler.Invalidate(); WakeSampling(); });
        }
        private void ShowWindow() { WakeSampling(); window.Show(); window.WindowState = FormWindowState.Normal; window.Activate(); }
        private void Resync()
        {
            if (restoring || exiting || restoreFailure != null) return;
            try { controller.Refresh(); ApplyMaterials(true); window.UpdateStatus("已重新发送主题与任务栏设置通知", null, controller.Current.Tone); }
            catch (Exception error) { Report(error); }
        }
        private bool SavePreferences(Action<Settings> change)
        {
            try
            {
                // Write a new configuration first; a failure must not change
                // live rules or timing without also persisting that choice.
                Settings next = Files.Json.Deserialize<Settings>(Files.Json.Serialize(settings));
                next.Validate(); change(next); next.Validate(); Files.SaveSettings(next);
                settings = next; if (!settings.MouseGlow || settings.MouseGlowStrength == 0) glow.Clear(); engine = new DecisionEngine(settings); visualTransition.Reset();
                cadence.Wake(clock.ElapsedMilliseconds);
                timer.Interval = settings.PollMilliseconds;
                window.UpdateStatus("设置已保存，立即生效", null, controller.Current.Tone);
                return true;
            }
            catch (Exception error) { Report(error); return false; }
        }
        private bool CanApplyAppearance
        { get { return mode != "仅检测（不修改）" && !paused && !sessionLocked && !suspended && !restoring && !exiting && !SystemInformation.HighContrast && sceneCoordinator.Ready; } }
        private MaterialPlan PrepareAppearance(Tone tone)
        {
            GlassSettings glass = previewGlass ?? settings.Glass;
            MaterialPlan plan = ReadabilityPolicy.Capture(glass, materialScene, tone);
            string key = plan.Key;
            if (visualKey != null && visualKey != key)
            {
                glow.Clear();
                blend.Begin(settings.TransitionMilliseconds, settings.Transition == "soft", materialScene == MaterialScene.Window);
            }
            visualKey = key;
            return plan;
        }
        private void ApplyMaterials(bool force = false, bool afterNotification = false)
        {
            if (!CanApplyAppearance || (Native.NotifyingTaskbars && !afterNotification)) return;
            SubmitMaterials(PrepareAppearance(controller.Current.Tone), force);
        }
        private void SubmitMaterials(MaterialPlan plan, bool force)
        {
            if (materials == null && plan.Enabled) materials = new MaterialController();
            if (materials != null)
            {
                long submitted = materials.Apply(plan, force);
                blend.WhenReady(delegate { return materials.AppliedSequence >= submitted; });
            }
            else blend.WhenReady(delegate { return true; });
            if (sceneSeenAt >= 0)
            {
                long seen = sceneSeenAt, confirmed = sceneConfirmedAt, submitted = clock.ElapsedMilliseconds;
                MaterialScene scene = materialScene;
                sceneSeenAt = -1;
                if (blend.Active) blend.OnFirstFade = delegate {
                    long first = clock.ElapsedMilliseconds;
                    ThreadPool.QueueUserWorkItem(delegate {
                        Files.Log(String.Format("Scene {0}: observed_ms={1}, confirmed_ms={2}, submitted_ms={3}, first_alpha_ms={4}",
                            scene, seen, confirmed, submitted, first));
                    });
                };
            }
        }
        internal static void RestoreBoth(Action material, Action theme)
        {
            Exception failure = null;
            try { material(); } catch (Exception error) { failure = error; }
            RestoreBoth(failure, theme);
        }
        private static void RestoreBoth(Exception materialFailure, Action theme)
        {
            System.Collections.Generic.List<Exception> errors = new System.Collections.Generic.List<Exception>();
            if (materialFailure != null) errors.Add(materialFailure);
            try { theme(); } catch (Exception error) { errors.Add(error); }
            if (errors.Count > 0) throw new AggregateException("部分恢复未完成，请重试。", errors);
        }
        private void ClearManagedAppearance() { glow.Clear(); blend.Cancel(); visualKey = null; }
        private void ResetDecisions() { sceneSeenAt = -1; engine.Reset(); sceneCoordinator.ResetPending(); visualTransition.Reset(); }
        private void SetPaused(bool value)
        {
            paused = value;
            bool retry = restoreFailure != null;
            pauseItem.Text = retry ? "重试恢复" : value ? "恢复自动适应" : "暂停并恢复原主题";
            window.SetPaused(value, retry);
        }
        private void ShowRestoreProgress()
        {
            window.UpdateStatusText(exitRequested ? "正在恢复任务栏与主题，完成后退出…" : "正在恢复任务栏与主题…");
            UpdateMaterialStatus();
        }
        private void BeginRestore()
        {
            if (restoring || exiting) return;
            restoring = true;
            restoreFailure = null;
            window.SetRestoring(true);
            pauseItem.Enabled = false;
            timer.Interval = 1000;
            ClearManagedAppearance();
            ResetDecisions();
            ShowRestoreProgress();

            if (materials == null) { CompleteRestore(null); return; }
            materials.RestoreAsync().ContinueWith(task => Dispatch(delegate {
                CompleteRestore(task.IsFaulted ? task.Exception.InnerException : null);
            }), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        private void CompleteRestore(Exception materialFailure)
        {
            try
            {
                RestoreBoth(materialFailure, delegate { controller.Restore(); });
            }
            catch (Exception error) { restoreFailure = error; }

            if (restoreFailure == null && exitRequested)
            {
                FinishExit();
                return;
            }

            if (restoreFailure == null && pendingMode != null) mode = pendingMode;
            pendingMode = null;
            window.SelectMode(mode);
            restoring = false;
            window.SetRestoring(false);
            pauseItem.Enabled = true;
            SetPaused(paused || restoreFailure != null);
            bool failedExit = exitRequested;
            exitRequested = false;
            if (restoreFailure != null)
            {
                Report(restoreFailure);
                if (failedExit)
                {
                    ShowWindow();
                    window.UpdateStatusText("恢复未完成 · 可重试恢复或重新选择退出");
                }
            }
            else if (paused) window.UpdateStatus(pauseStatus ?? "已暂停 · 已恢复或保留原主题", null, controller.Current.Tone);
            UpdateMaterialStatus();
            WakeSampling();
        }
        private void RetryMaterials()
        {
            if (restoring || exiting) return;
            if (paused || sessionLocked || suspended || SystemInformation.HighContrast)
            {
                BeginRestore(); return;
            }
            if (materials != null) materials.Retry();
            ApplyMaterials(true);
            UpdateMaterialStatus();
        }
        private void CommitTheme(Tone tone)
        {
            MaterialPlan prepared = null;
            if (tone != controller.Current.Tone)
            {
                if (CanApplyAppearance) prepared = PrepareAppearance(tone);
                if (materials != null) materials.InvalidatePending();
            }
            // The old pixels are already on the passive overlay. Queue the matching
            // glass while Explorer processes the theme change; reconcile once it replies.
            if (prepared != null && prepared.Custom && prepared.Scene == MaterialScene.Window &&
                blend.Active) SubmitMaterials(prepared, true);
            controller.Apply(tone, delegate { ApplyMaterials(true, true); });
        }
        private void UpdateMaterialStatus()
        {
            if (restoring) { window.UpdateMaterialStatus("正在恢复系统原生外观…", false, false); return; }
            if (restoreFailure != null) { window.UpdateMaterialStatus("恢复未确认 · 请重试", true, true, "重试恢复"); return; }
            if (mode == "仅检测（不修改）") { window.UpdateMaterialStatus("仅检测 · 不修改材质", false, false); return; }
            if (materials == null) { window.UpdateMaterialStatus("尚未应用 / 系统原生", false); return; }
            MaterialSnapshot state = materials.Snapshot;
            window.UpdateMaterialStatus(state.Message, state.CanRetry, state.CanRetry || (!paused && !sessionLocked && !suspended && !SystemInformation.HighContrast));
        }
        private Tone? DesiredTone(WindowSample sample, Tone current)
        {
            if (!sample.Valid) return null;
            double value = sample.DecisionBrightness;
            if (value <= settings.DarkThreshold) return Tone.Dark;
            if (value >= settings.LightThreshold) return Tone.Light;
            return current;
        }
        private void ShowSettings()
        {
            if (restoring || exiting) return;
            try
            {
                using (PreferencesWindow preferences = new PreferencesWindow(settings, StartupRegistration.Read(), SavePreferences))
                {
                    preferences.GlowPreviewChanged += delegate(bool enabled, int radius, int strength) {
                        previewGlowEnabled = enabled; previewGlowRadius = radius; previewGlowStrength = strength;
                        if (!enabled || strength == 0) glow.Clear();
                    };
                    preferences.AppearancePreview += delegate(GlassSettings glass) { previewGlass = glass; ApplyMaterials(true); };
                    try { preferences.ShowDialog(window); }
                    finally { previewGlowEnabled = null; glow.Clear(); previewGlass = null; engine = new DecisionEngine(settings); visualTransition.Reset(); cadence.Wake(clock.ElapsedMilliseconds); ApplyMaterials(true); }
                }
            }
            catch (Exception error) { Report(error); }
        }
        private void PopulateRules(ToolStripItemCollection items)
        {
            items.Clear();
            string process = lastApplication;
            if (String.IsNullOrEmpty(process) || clock.ElapsedMilliseconds - lastApplicationAt > 30000)
            {
                items.Add(new ToolStripMenuItem("先切到目标应用，再打开此菜单") { Enabled = false });
                return;
            }
            items.Add(new ToolStripMenuItem("目标应用：" + process) { Enabled = false });
            items.Add(new ToolStripSeparator());
            string[] values = { "auto", "light", "dark", "hold" };
            string[] labels = { "自动识别", "此应用使用浅色", "此应用使用深色", "保持进入前的明暗" };
            for (int i = 0; i < values.Length; i++)
            {
                string choice = values[i];
                ToolStripMenuItem item = new ToolStripMenuItem(labels[i]) { Checked = settings.RuleFor(process) == choice };
                item.Click += delegate
                {
                    SavePreferences(delegate(Settings next)
                    {
                        string key = Settings.ProcessKey(process);
                        if (choice == "auto") next.ApplicationRules.Remove(key);
                        else next.ApplicationRules[key] = choice;
                    });
                };
                items.Add(item);
            }
        }
        private void PopulatePace(ToolStripItemCollection items)
        {
            items.Clear();
            foreach (string name in new string[] { "灵敏", "均衡", "舒缓" })
            {
                string choice = name;
                Settings preset = new Settings(); preset.SetPace(choice);
                ToolStripMenuItem item = new ToolStripMenuItem(choice == "均衡" ? "均衡（推荐）" : choice)
                {
                    Checked = settings.PollMilliseconds == preset.PollMilliseconds && settings.StableMilliseconds == preset.StableMilliseconds &&
                        settings.ContentStableMilliseconds == preset.ContentStableMilliseconds && settings.MinimumSwitchMilliseconds == preset.MinimumSwitchMilliseconds &&
                        settings.SourceStableMilliseconds == preset.SourceStableMilliseconds && settings.SourceMinimumSwitchMilliseconds == preset.SourceMinimumSwitchMilliseconds
                };
                item.Click += delegate { SavePreferences(delegate(Settings next) { next.SetPace(choice); }); };
                items.Add(item);
            }
        }
        private void ShowPreferenceMenu(bool rules)
        {
            ContextMenuStrip menu = Ui.Menu();
            if (rules) PopulateRules(menu.Items); else PopulatePace(menu.Items);
            menu.Closed += delegate { menu.Dispose(); };
            menu.Show(Cursor.Position);
        }
        private void Dispatch(Action action, bool duringExit = false)
        {
            if ((!exiting || duringExit) && !window.IsDisposed)
            {
                try { window.BeginInvoke(action); }
                catch (InvalidOperationException) { }
            }
        }
        private void OnSessionSwitch(object sender, SessionSwitchEventArgs args)
        {
            if (args.Reason == SessionSwitchReason.SessionLock)
                Dispatch(delegate { sessionLocked = true; BeginRestore(); });
            else if (args.Reason == SessionSwitchReason.SessionUnlock)
                Dispatch(delegate { sessionLocked = false; ScheduleRecovery("Session unlocked"); });
        }
        private void OnPowerMode(object sender, PowerModeChangedEventArgs args)
        {
            if (args.Mode == PowerModes.Suspend)
                Dispatch(delegate { suspended = true; BeginRestore(); });
            else if (args.Mode == PowerModes.Resume)
                Dispatch(delegate { suspended = false; ScheduleRecovery("System resumed"); });
        }
        private void OnDisplaySettings(object sender, EventArgs args)
        { Dispatch(delegate { ScheduleRecovery("Display settings changed"); }); }
        internal void ScheduleRecovery(string reason)
        {
            if (exiting) return;
            ClearManagedAppearance();
            ResetDecisions();
            activity.Reconnect();
            recoveryGeometry.Start();
            cadence.Wake(clock.ElapsedMilliseconds);
            WallpaperSampler.Invalidate();
            if (materials != null) { materials.InvalidatePending(); materials.Retry(); }
            recoveryAt = clock.ElapsedMilliseconds + 300;
            refreshAfterRecovery = true;
            timer.Interval = 75;
            Files.Log("Appearance recovery scheduled: " + reason);
        }
        private void OnSessionEnding(object sender, SessionEndingEventArgs args)
        {
            // SessionEnding may run on another thread. Marshal synchronously to
            // serialize restoration with timer/theme writes.
            if (!exiting && window.IsHandleCreated)
            {
                try { window.Invoke(new Action(delegate {
                    if (exiting) return;
                    timer.Stop();
                    ClearManagedAppearance();
                    ResetDecisions();
                    // The OS can terminate the message loop once this callback returns.
                    try { RestoreBoth(delegate { if (materials != null) materials.Restore(); }, delegate { controller.Restore(); }); }
                    catch (Exception error) { restoreFailure = error; SetPaused(true); Report(error); }
                })); }
                catch (InvalidOperationException) { }
            }
        }
        private void TogglePause()
        {
            if (restoring || exiting) return;
            if (!paused || restoreFailure != null)
            {
                if (!paused) pauseStatus = null;
                SetPaused(true);
                BeginRestore();
                return;
            }
            pauseStatus = null;
            SetPaused(false);
            ResetDecisions();
            WakeSampling(); Tick();
        }
        private void ChangeMode(string next)
        {
            if (restoring || exiting || next == mode) return;
            pendingMode = next;
            BeginRestore();
        }
        private void Tick()
        {
            if (restoring || exiting) return;
            try
            {
                if (paused || sessionLocked || suspended || SystemInformation.HighContrast)
                {
                    if (SystemInformation.HighContrast && !idleReleased)
                    { idleReleased = true; BeginRestore(); return; }
                    timer.Interval = 1000;
                    engine.Reset();
                    if (restoreFailure == null)
                        window.UpdateStatus(paused ? pauseStatus ?? "已暂停 · 已恢复或保留原主题" : "系统暂停 · 高对比度 / 锁屏 / 休眠", null, controller.Current.Tone);
                    UpdateMaterialStatus();
                    return;
                }
                idleReleased = false;
                if (!controller.OwnsCurrent())
                {
                    SetPaused(true);
                    pauseStatus = "检测到外部主题更改，已暂停";
                    Files.Log("Paused after an external theme change.");
                    BeginRestore(); // Leaves external theme changes in place.
                    return;
                }
                if (recoveryAt >= 0)
                {
                    if (clock.ElapsedMilliseconds < recoveryAt) return;
                    recoveryAt = -1;
                }
                if (refreshAfterRecovery)
                {
                    refreshAfterRecovery = false;
                    if (mode != "仅检测（不修改）") controller.Refresh();
                }
                // Leave the UI timer free to fade at display cadence; thumbnail reads can take 30ms.
                if (blend.Active && !blend.CancelIfForegroundChanged()) { timer.Interval = 40; return; }
                long idleWaitSaved = 0;
                if (recoveryGeometry.Active)
                {
                    IntPtr active = Native.GetForegroundWindow();
                    if (!recoveryGeometry.NeedsSample(active, Native.FrameOf(active), Native.IsZoomed(active), clock.ElapsedMilliseconds)) return;
                    idleWaitSaved = recoveryGeometry.RemainingIdleWait(clock.ElapsedMilliseconds);
                }
                Tone current = controller.Current.Tone;
                Settings samplingSettings = settings;
                if (previewGlass != null)
                {
                    samplingSettings = Files.Json.Deserialize<Settings>(Files.Json.Serialize(settings));
                    samplingSettings.Glass = previewGlass;
                }
                long readAt = clock.ElapsedMilliseconds;
                WindowSample sample = WindowSampler.Read(samplingSettings);
                activity.ReconcileForeground(Native.GetForegroundWindow());
                long now = clock.ElapsedMilliseconds;
                Rectangle sampledFrame = Native.FrameOf(sample.Window);
                if (sample.IsApplication && !String.IsNullOrEmpty(sample.ProcessName))
                { lastApplication = sample.ProcessName; lastApplicationAt = now; }
                bool visualReady = !visualTransition.Waiting;
                if (sample.Scene.HasValue || sample.Valid)
                    visualReady = visualTransition.Observe(SceneFor(sample), sample.Window.ToInt64(), sampledFrame, now);
                Tone? wanted = DesiredTone(sample, current);
                Tone? commit = null;
                bool hasScene = sample.Scene.HasValue || sample.Valid;
                bool restored = false;
                if (hasScene && materialScene == MaterialScene.Maximized && sample.Valid && sample.IsWallpaper &&
                    sample.Scene == MaterialScene.Window && sample.Window == maximizedWindow &&
                    (wanted == current || engine.CanRestoreKnownWallpaper(sample.DecisionContext, sample.DecisionBrightness, current, now)) &&
                    Native.GetForegroundWindow() == sample.Window && !Native.IsIconic(sample.Window) && !sampledFrame.IsEmpty)
                {
                    Screen screen = Screen.FromHandle(sample.Window);
                    restored = !WindowCoverage.Expanded(Native.IsZoomed(sample.Window), sampledFrame, screen.Bounds, screen.WorkingArea);
                }
                if (hasScene) sceneCoordinator.Observe(SceneFor(sample), sample.Window.ToInt64(), now, restored);
                else sceneCoordinator.ResetPending();
                if (hasScene && sceneCoordinator.FirstSeen == now)
                { candidateReadGap = lastReadAt < 0 ? -1 : readAt - lastReadAt; candidateReadCost = now - readAt; candidateSavedWait = idleWaitSaved; }
                lastReadAt = readAt;
                bool sceneChanged = sceneCoordinator.Ready && materialScene != sceneCoordinator.Current;
                bool fixedMode = mode == "固定浅色" || mode == "固定深色";
                if (fixedMode)
                {
                    wanted = mode == "固定浅色" ? Tone.Light : Tone.Dark;
                    if (visualReady || sceneChanged) commit = wanted;
                }
                if (sample.Valid)
                {
                    if (!fixedMode)
                    {
                        Tone? decision = restored ? engine.RestoreKnownWallpaper(sample.DecisionContext, sample.DecisionBrightness, current, now) : null;
                        if (!decision.HasValue) decision = engine.ObserveScene(sample.DecisionContext, sample.DecisionBrightness, current, now, sample.ExplicitRule || sample.IsWallpaper, sample.IsWallpaper, visualReady, sceneChanged);
                        if (decision.HasValue && mode != "仅检测（不修改）") commit = decision;
                    }
                }
                else { engine.Reset(); timer.Interval = settings.PollMilliseconds; }
                if (hasScene)
                {
                    if (sceneCoordinator.Ready && sceneCoordinator.Current == MaterialScene.Maximized) maximizedWindow = sample.Window;
                    if (sceneChanged)
                    {
                        materialScene = sceneCoordinator.Current;
                        if (materials != null) materials.InvalidatePending();
                        sceneSeenAt = sceneCoordinator.FirstSeen;
                        sceneConfirmedAt = now;
                    }
                    if (recoveryGeometry.Active && sceneCoordinator.Ready && sceneCoordinator.Current == MaterialScene.Maximized)
                    {
                        recoveryGeometry.Finish();
                        Files.Log(String.Format("First maximize after recovery: previous_read_gap_ms={0}, first_read_ms={1}, confirm_ms={2}, idle_wait_saved_ms={3}",
                            candidateReadGap, candidateReadCost, now - sceneCoordinator.FirstSeen, candidateSavedWait));
                    }
                    string basis = sample.Valid && !sample.ExplicitRule
                        ? (sample.IsWallpaper ? "壁纸" : "窗口内容") + (sample.Brightness >= .5 ? "偏亮 " : "偏暗 ") + sample.Brightness.ToString("P0")
                        : sample.Reason;
                    window.UpdateSceneStatus(visualTransition.Waiting ? "等待窗口动画稳定" : sceneCoordinator.Ready ? MaterialNames.Scene(materialScene) : "正在确认场景", basis);
                }
                timer.Interval = cadence.Observe(sample,sampledFrame,current,settings,now,
                    (sample.Valid || sample.Scene.HasValue) && (engine.HasPendingDecision || visualTransition.Waiting || !sceneCoordinator.Ready || (mode != "仅检测（不修改）" && wanted.HasValue && wanted.Value != current)), activity.Available);
                if (!sceneCoordinator.Ready && (sample.Scene.HasValue || sample.Valid)) timer.Interval = Math.Min(16, settings.PollMilliseconds);
                else if (visualTransition.Waiting) timer.Interval = Math.Min(40, settings.PollMilliseconds);
                if (recoveryGeometry.Active)
                {
                    recoveryGeometry.Schedule(sample.Window, sampledFrame, Native.IsZoomed(sample.Window), now, timer.Interval);
                    timer.Interval = Math.Min(80, timer.Interval);
                }
                // Confirm the target scene before the taskbar notification callback uses it.
                if (commit.HasValue) CommitTheme(commit.Value);
                window.UpdateStatus(sample.Reason, sample.Valid && !sample.ExplicitRule ? (double?)sample.Brightness : null, controller.Current.Tone, sample.IsWallpaper ? "壁纸" : "窗口");
                ApplyMaterials();
                UpdateMaterialStatus();
                tray.Text = "LumaBar · " + (mode == "仅检测（不修改）" ? "仅检测" : controller.Current.Tone == Tone.Light ? "浅色" : "深色");
            }
            catch (Exception error)
            {
                SetPaused(true);
                pauseStatus = "已暂停 · " + error.Message;
                Report(error);
                BeginRestore();
            }
        }
        internal static MaterialScene SceneFor(WindowSample sample)
        { return sample.Scene ?? (sample.IsWallpaper ? (sample.IsDesktop ? MaterialScene.Desktop : MaterialScene.Window) : MaterialScene.Maximized); }
        private void Report(Exception error)
        {
            Files.Log(error.ToString());
            window.UpdateStatus("错误：" + error.Message, null, Tone.Dark);
            tray.ShowBalloonTip(5000, "LumaBar", error.Message.Length > 200 ? error.Message.Substring(0, 200) : error.Message, ToolTipIcon.Warning);
            UpdateMaterialStatus();
        }
        protected override void ExitThreadCore()
        {
            if (exitRequested || exiting) return;
            exitRequested = true;
            if (restoring) ShowRestoreProgress();
            else BeginRestore();
        }
        private void FinishExit()
        {
            exiting = true;
            timer.Stop();
            Task stopped = materials == null ? null : materials.StopAfterRestore();
            if ((stopped == null || stopped.IsCompleted) && Native.WaitForThemeRefresh(0)) { CloseTray(); return; }
            WaitForExitCleanup(stopped).ContinueWith(task => Dispatch(CloseTray, true), CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        private static async Task WaitForExitCleanup(Task stopped)
        {
            if (stopped != null && !stopped.IsCompleted) await Task.WhenAny(stopped, Task.Delay(1000)).ConfigureAwait(false);
            if (!Native.WaitForThemeRefresh(0)) await Task.Run(delegate { Native.WaitForThemeRefresh(1500); }).ConfigureAwait(false);
        }
        private void CloseTray()
        {
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            SystemEvents.SessionEnding -= OnSessionEnding;
            SystemEvents.PowerModeChanged -= OnPowerMode;
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettings;
            SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
            activity.Dispose();
            activationWait.Unregister(null); shutdownWait.Unregister(null);
            activation.Dispose(); shutdown.Dispose();
            if (startupHealth != null) { startupHealth.Dispose(); startupHealth = null; }
            glow.Dispose(); blend.Dispose();
            tray.Visible = false;
            tray.Dispose();
            timer.Dispose();
            window.AllowClose = true;
            window.Close();
            window.Dispose();
            Files.Log("Stopped; restored owned theme changes.");
            base.ExitThreadCore();
        }
    }

    internal sealed class PreferencesWindow : Form
    {
        internal event Action<GlassSettings> AppearancePreview;
        internal event Action<bool, int, int> GlowPreviewChanged;
        private readonly AppearanceEditor appearance;
        private readonly ComboBox pace;
        private readonly ComboBox transition;
        private readonly CheckBox mouseGlow;
        private readonly ModernSlider glowRadius, glowStrength;
        private readonly CheckBox startup;
        private readonly DataGridView rules;
        private readonly bool originalStartup;
        private readonly Func<Action<Settings>, bool> save;

        internal PreferencesWindow(Settings settings, string startupCommand, Func<Action<Settings>, bool> save)
        {
            this.save = save;
            originalStartup = !String.IsNullOrEmpty(startupCommand);
            SuspendLayout();
            Text = "LumaBar · 设置";
            Ui.Window(this);
            ClientSize = new Size(900, 650);
            FormBorderStyle = FormBorderStyle.None;
            MaximizeBox = false; MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;

            TabControl tabs = new SettingsPages { Name = "SettingsPages", Location = new Point(130, 38), Size = new Size(766, 565),
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right, TabStop = false };
            string[] pageNames = { "常规", "应用规则", "任务栏外观" };
            foreach (string name in pageNames)
            {
                TabPage page = new TabPage(name) { AutoScroll = true };
                tabs.TabPages.Add(page);

            }
            Controls.Add(tabs);
            TabPage general = tabs.TabPages[0], applications = tabs.TabPages[1], visuals = tabs.TabPages[2];

            var rows = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(16, 8, 16, 8), ColumnCount = 2, BackColor = Ui.Canvas };
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65));
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
            general.Controls.Add(rows);
            var title = new Label { Text = "常规", Font = new Font(Ui.BodyFont.FontFamily, 12, FontStyle.Regular),
                AutoSize = true, Margin = new Padding(0, 0, 0, 12) };
            rows.Controls.Add(title, 0, 0);
            rows.SetColumnSpan(title, 2);
            startup = new SettingsSwitch { AccessibleName = "登录 Windows 后自动启动并收起到托盘", Checked = originalStartup };
            string expected = StartupRegistration.Command(Application.ExecutablePath);
            AddGeneralRow(rows, "登录后自动启动", originalStartup && !String.Equals(expected, startupCommand, StringComparison.OrdinalIgnoreCase)
                ? "保存时会将自启路径改为当前程序的位置。"
                : "启动后收起到托盘，可在 Windows 启动应用中管理。", startup);
            pace = new ModernComboBox { Name = "Pace", AccessibleName = "明暗判断速度", DropDownStyle = ComboBoxStyle.DropDownList,
                Anchor = AnchorStyles.Left | AnchorStyles.Right };
            pace.Items.AddRange(new object[] { "灵敏", "均衡", "舒缓", "自定义（保留当前参数）" });
            pace.SelectedIndex = 3;
            for (int i = 0; i < 3; i++)
            {
                Settings preset = new Settings(); preset.SetPace(pace.Items[i].ToString());
                if (settings.PollMilliseconds == preset.PollMilliseconds && settings.StableMilliseconds == preset.StableMilliseconds &&
                    settings.ContentStableMilliseconds == preset.ContentStableMilliseconds && settings.MinimumSwitchMilliseconds == preset.MinimumSwitchMilliseconds &&
                    settings.SourceStableMilliseconds == preset.SourceStableMilliseconds && settings.SourceMinimumSwitchMilliseconds == preset.SourceMinimumSwitchMilliseconds) pace.SelectedIndex = i;
            }
            AddGeneralRow(rows, "切换速度", "窗口或内容变化后，等待多久再切换明暗。", pace);
            transition = new ModernComboBox { Name = "Transition", AccessibleName = "过渡动画",
                DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.Left | AnchorStyles.Right };
            transition.Items.AddRange(new object[] { "标准（当前效果）", "柔和", "关闭" });
            transition.SelectedIndex = settings.Transition == "soft" ? 1 : settings.Transition == "off" ? 2 : 0;
            AddGeneralRow(rows, "过渡动画", "选择明暗切换时的动画效果。", transition);

            var divider = new Panel { BackColor = Ui.Border, Height = 1, Dock = DockStyle.Top, Margin = new Padding(0, 9, 0, 12) };
            int separatorRow = rows.GetRow(transition) + 1;
            rows.Controls.Add(divider, 0, separatorRow);
            rows.SetColumnSpan(divider, 2);
            mouseGlow = new SettingsSwitch { Name = "MouseGlow", AccessibleName = "任务栏鼠标光效", Checked = settings.MouseGlow };
            AddGeneralRow(rows, "任务栏鼠标光效", "光晕跟随任务栏上的指针，移开后淡出。", mouseGlow);
            glowRadius = new ModernSlider { Name = "MouseGlowRadius", AccessibleName = "光晕半径（百分比）",
                Minimum = 5, Maximum = 200, SmallChange = 1, LargeChange = 10, Value = settings.MouseGlowRadius };
            glowStrength = new ModernSlider { Name = "MouseGlowStrength", AccessibleName = "光效强度（百分比）",
                Minimum = 0, Maximum = 100, SmallChange = 1, LargeChange = 10, Value = settings.MouseGlowStrength };

            GlowPreview glowPreview = new GlowPreview { Name = "MouseGlowPreview", Height = 58, Dock = DockStyle.Top,
                Margin = new Padding(0, 10, 0, 4) };
            rows.Controls.Add(glowPreview, 0, rows.GetRow(mouseGlow) + 1);
            rows.SetColumnSpan(glowPreview, 2);
            Label radiusValue = AddGlowSlider(rows, "光晕半径", glowRadius);
            Label strengthValue = AddGlowSlider(rows, "光效强度", glowStrength);
            ModernButton resetGlow = new ModernButton { Shape = SettingsButtonShape.Capsule, Name = "ResetMouseGlow", Text = "恢复光效默认值",
                MinimumSize = new Size(132, 32), Size = new Size(132, 32), Anchor = AnchorStyles.Right, Margin = new Padding(0, 6, 0, 0) };
            resetGlow.Click += delegate { glowRadius.Value = Settings.DefaultGlowRadius; glowStrength.Value = Settings.DefaultGlowStrength; };
            int noteRow = rows.GetRow(glowStrength) + 1;
            rows.Controls.Add(new Label { Text = "拖动可实时预览，强度为 0% 时关闭光效。", AutoSize = true,
                ForeColor = Color.DimGray, Font = new Font(Ui.BodyFont.FontFamily, 9), Anchor = AnchorStyles.Left }, 0, noteRow);
            rows.Controls.Add(resetGlow, 1, noteRow);

            Action updateGlow = delegate {
                glowRadius.Enabled = glowStrength.Enabled = mouseGlow.Checked;
                radiusValue.Text = glowRadius.Value + "%"; strengthValue.Text = glowStrength.Value + "%";
                glowRadius.AccessibleDescription = "当前半径 " + radiusValue.Text;
                glowStrength.AccessibleDescription = "当前强度 " + strengthValue.Text;
                glowPreview.UpdateEffect(glowRadius.Value, glowStrength.Value, mouseGlow.Checked && glowStrength.Value > 0);
                if (GlowPreviewChanged != null) GlowPreviewChanged(mouseGlow.Checked, glowRadius.Value, glowStrength.Value);
            };
            glowRadius.ValueChanged += delegate { updateGlow(); };
            glowStrength.ValueChanged += delegate { updateGlow(); };
            mouseGlow.CheckedChanged += delegate { updateGlow(); };
            updateGlow();
            LinkLabel license = new LinkLabel { Text = "关于与开源许可", AccessibleDescription = "含 TranslucentTB", Location = new Point(12, 609), Size = new Size(120, 26), Anchor = AnchorStyles.Bottom | AnchorStyles.Left };
            license.LinkClicked += delegate { try { Ui.Message(this, File.ReadAllText(Path.Combine(Files.Root, "THIRD_PARTY_NOTICES.md")), "关于与开源许可"); } catch (Exception error) { Ui.Message(this, error.Message, "LumaBar"); } };
            Controls.Add(license);

            var rulePage = SettingsBody(applications);
            rulePage.Controls.Add(new Label { Text = "在空白行填写进程名，例如 Code.exe。规则在最大化或全屏时生效，删除后恢复自动识别。",
                AutoSize = true, Dock = DockStyle.Top, ForeColor = Color.DimGray, Margin = new Padding(0, 0, 0, 12) });
            rules = new DataGridView { Name = "ApplicationRules", AccessibleName = "应用规则列表", Dock = DockStyle.Top, Margin = Padding.Empty,
                AutoGenerateColumns = false, AllowUserToAddRows = true, AllowUserToDeleteRows = true,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false };
            rules.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
            rules.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
            rules.Columns.Add(new DataGridViewTextBoxColumn { Name = "Process", HeaderText = "进程名", FillWeight = 55 });
            DataGridViewComboBoxColumn choice = new DataGridViewComboBoxColumn { Name = "Rule", HeaderText = "使用规则", FillWeight = 45,
                DisplayMember = "Label", ValueMember = "Value", DataSource = new RuleChoice[] {
                    new RuleChoice("auto", "自动识别"), new RuleChoice("light", "固定浅色"),
                    new RuleChoice("dark", "固定深色"), new RuleChoice("hold", "保持进入前的明暗") } };
            rules.Columns.Add(choice);
            rules.CellPainting += Ui.PaintRuleChoice;
            rules.DefaultValuesNeeded += delegate(object sender, DataGridViewRowEventArgs args) { args.Row.Cells[1].Value = "auto"; };
            foreach (System.Collections.Generic.KeyValuePair<string, string> entry in settings.ApplicationRules) rules.Rows.Add(entry.Key, entry.Value);
            rulePage.Controls.Add(rules);
            var remove = new ModernButton { Shape = SettingsButtonShape.Capsule, Text = "删除选中规则",
                Size = new Size(122, 32), Margin = new Padding(0, 12, 0, 0), Anchor = AnchorStyles.Left };
            remove.Click += delegate { if (rules.CurrentRow != null && !rules.CurrentRow.IsNewRow) rules.Rows.Remove(rules.CurrentRow); };
            rulePage.Controls.Add(remove);
            Action fitRules = delegate {
                rules.Height = rules.ColumnHeadersHeight + Math.Min(rules.Rows.GetRowsHeight(DataGridViewElementStates.Visible),
                    Math.Max(rules.RowTemplate.Height, applications.ClientSize.Height * 2 / 3)) + 2;
                remove.Enabled = rules.CurrentRow != null && !rules.CurrentRow.IsNewRow;
            };
            rules.RowsAdded += delegate { fitRules(); };
            rules.RowsRemoved += delegate { fitRules(); };
            rules.SelectionChanged += delegate { remove.Enabled = rules.CurrentRow != null && !rules.CurrentRow.IsNewRow; };
            rules.RowHeightChanged += delegate { fitRules(); };
            applications.SizeChanged += delegate { fitRules(); };
            applications.VisibleChanged += delegate { if (applications.Visible) fitRules(); };

            var appearancePage = SettingsBody(visuals);
            appearance = new AppearanceEditor(settings.Glass) { Dock = DockStyle.Top, Margin = Padding.Empty };
            appearance.PreviewRequested += delegate(GlassSettings glass) { if (AppearancePreview != null) AppearancePreview(glass); };
            appearancePage.Controls.Add(appearance);

            Controls.Add(new Panel { BackColor = Ui.Border, Location = new Point(129, 38), Size = new Size(1, 605),
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left });
            ModernButton[] navigation = new ModernButton[pageNames.Length];
            for (int index = 0; index < navigation.Length; index++)
            {
                int target = index;
                navigation[index] = new ModernButton { Name = "SettingsNavigation" + index, Navigation = true, Text = pageNames[index], AccessibleName = pageNames[index],
                    Location = new Point(4, 42 + index*40), Size = new Size(120, 36), TabIndex = index };
                navigation[index].Click += delegate { tabs.SelectedIndex = target; };
                Controls.Add(navigation[index]);
            }

            Button cancel = new ModernButton { Shape = SettingsButtonShape.Capsule, Text = "取消", Location = new Point(754, 609), Size = new Size(52, 32),
                DialogResult = DialogResult.Cancel, Anchor = AnchorStyles.Bottom | AnchorStyles.Right, TabIndex = 4 };
            Button apply = new ModernButton { Shape = SettingsButtonShape.Capsule, Text = "保存并应用", Primary = true, Location = new Point(813, 609), Size = new Size(79, 32),
                Anchor = AnchorStyles.Bottom | AnchorStyles.Right, TabIndex = 5 };
            apply.Click += delegate { ApplySettings(startupCommand, expected); };
            Controls.Add(cancel); Controls.Add(apply); AcceptButton = apply; CancelButton = cancel;
            var back = CaptionAction(SettingsButtonShape.Back, "返回主窗口", 796);
            SettingsGlass backdrop = null;
            var pin = CaptionAction(SettingsButtonShape.Pin, "置顶", 830);
            var close = CaptionAction(SettingsButtonShape.Close, "关闭设置", 864);
            back.DialogResult = close.DialogResult = DialogResult.Cancel;
            pin.Click += delegate {
                TopMost = !TopMost;
                if (backdrop != null) backdrop.MatchStack();
                pin.Selected = TopMost;
                pin.AccessibleName = TopMost ? "取消置顶" : "置顶";
                pin.Invalidate();
            };
            MouseDown += delegate(object sender, MouseEventArgs e) {
                if (e.Button == MouseButtons.Left && e.Y < tabs.Top) SettingsGlass.Drag(this);
            };
            tabs.TabIndex = 3;
            Ui.Apply(this);
            foreach (ModernButton item in navigation) item.BackColor = Ui.Canvas;
            foreach (Control section in new Control[] { general, rows, applications, rulePage }) Ui.OrderTabStops(section);
            Action updateNavigation = delegate {
                for (int index = 0; index < navigation.Length; index++)
                {
                    ModernButton item = navigation[index];
                    item.Selected = index == tabs.SelectedIndex;
                    item.AccessibleDescription = item.Selected ? "当前页面" : "";
                    item.Invalidate();
                }
            };
            tabs.SelectedIndexChanged += delegate { updateNavigation(); };
            tabs.SelectedIndex = 0;
            updateNavigation();
            AutoScaleDimensions = new SizeF(96F, 96F); AutoScaleMode = AutoScaleMode.Dpi;
            ResumeLayout(true);
            Shown += delegate {
                backdrop = SettingsGlass.Attach(this);
                updateNavigation();
                Rectangle work = Screen.FromControl(this).WorkingArea;
                if (Height > work.Height - 24) Height = Math.Max(300, work.Height - 24);
                if (Width > work.Width - 24) Width = Math.Max(320, work.Width - 24);
                Top = Math.Max(work.Top, Math.Min(Top, work.Bottom - Height));
                Left = Math.Max(work.Left, Math.Min(Left, work.Right - Width));
            };
        }

        private static void AddGeneralRow(TableLayoutPanel rows, string title, string hint, Control editor)
        {
            var words = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, AutoSize = true,
                Margin = new Padding(0, 4, 12, 5) };
            words.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            words.Controls.Add(new Label { Text = title, Font = Ui.BodyFont,
                AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty });
            words.Controls.Add(new Label { Text = hint, ForeColor = Color.DimGray, Font = new Font(Ui.BodyFont.FontFamily, 9),
                AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 3, 0, 0) });
            int row = rows.GetRow(rows.Controls[rows.Controls.Count - 1]) + 1;
            rows.Controls.Add(words, 0, row);
            editor.Margin = Padding.Empty;
            if (editor is ModernComboBox)
            {
                ((ModernComboBox)editor).Pill = true;
                rows.SetColumnSpan(words, 2);
                rows.Controls.Add(editor, 0, row + 1);
                rows.SetColumnSpan(editor, 2);
            }
            else rows.Controls.Add(editor, 1, row);
        }

        private static Label AddGlowSlider(TableLayoutPanel rows, string title, ModernSlider slider)
        {
            int row = rows.GetRow(rows.Controls[rows.Controls.Count - 1]) + 1;
            rows.Controls.Add(new Label { Text = title, AutoSize = true, Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 6, 0, 0) }, 0, row);
            var value = new Label { Name = slider.Name + "Value", AutoSize = true, Anchor = AnchorStyles.Right,
                ForeColor = Color.DimGray, Margin = new Padding(0, 6, 0, 0) };
            rows.Controls.Add(value, 1, row);
            slider.HaloStyle = true;
            slider.Height = 30;
            slider.Dock = DockStyle.Top;
            slider.Margin = Padding.Empty;
            rows.Controls.Add(slider, 0, row + 1);
            rows.SetColumnSpan(slider, 2);
            return value;
        }

                private ModernButton CaptionAction(SettingsButtonShape shape, string label, int x)
        {
            var button = new ModernButton { Shape = shape, AccessibleName = label, Location = new Point(x, 5),
                Size = new Size(30, 30), Anchor = AnchorStyles.Top | AnchorStyles.Right };
            Controls.Add(button);
            return button;
        }

        private static TableLayoutPanel SettingsBody(TabPage page)
        {
            var body = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1, Padding = new Padding(16, 8, 16, 8), BackColor = Ui.Canvas };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            page.Controls.Add(body);
            body.Controls.Add(new Label { Text = page.Text, AutoSize = true, Font = new Font(Ui.BodyFont.FontFamily, 12),
                Margin = new Padding(0, 0, 0, 12) });
            return body;
        }

        private void ApplySettings(string previousCommand, string expected)
        {
            try
            {
                if (!rules.EndEdit()) throw new ArgumentException("请先完成正在编辑的规则。");
                Settings edited = new Settings();
                foreach (DataGridViewRow row in rules.Rows)
                {
                    if (row.IsNewRow) continue;
                    string process = Settings.ProcessKey(Convert.ToString(row.Cells[0].Value));
                    if (String.IsNullOrWhiteSpace(process)) throw new ArgumentException("规则中的进程名不能为空。请填写或删除该行。");
                    if (edited.ApplicationRules.ContainsKey(process)) throw new ArgumentException("进程名重复：" + process);
                    edited.ApplicationRules.Add(process, Convert.ToString(row.Cells[1].Value));
                }
                edited.Validate();
                string selectedPace = pace.SelectedIndex < 3 ? pace.SelectedItem.ToString() : null;
                bool startupChanged = startup.Checked != originalStartup || (startup.Checked && previousCommand != expected);
                if (startupChanged) StartupRegistration.Set(startup.Checked);
                bool saved = save(delegate(Settings next) {
                    if (selectedPace != null) next.SetPace(selectedPace);
                    next.MouseGlow = mouseGlow.Checked;
                    next.MouseGlowRadius = glowRadius.Value; next.MouseGlowStrength = glowStrength.Value;
                    next.Transition = transition.SelectedIndex == 1 ? "soft" : transition.SelectedIndex == 2 ? "off" : "standard";
                    next.ApplicationRules = edited.ApplicationRules;
                    next.Glass = appearance.Value;
                });
                if (!saved)
                {
                    if (startupChanged)
                    {
                        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                            StartupRegistration.Write(key, previousCommand);
                    }
                    Ui.Message(this, "保存未完成，请检查主界面错误信息后重试。", "LumaBar");
                    return;
                }
                DialogResult = DialogResult.OK; Close();
            }
            catch (Exception error) { Ui.Message(this, error.Message, "无法保存设置"); }
        }
        private sealed class RuleChoice
        {
            public string Value { get; private set; }
            public string Label { get; private set; }
            internal RuleChoice(string value, string label) { Value = value; Label = label; }
        }
    }

    internal sealed class StatusWindow : Form
    {
        private static readonly uint taskbarCreated = Native.RegisterWindowMessage("TaskbarCreated");
        internal event Action ShellRestarted;
        protected override void WndProc(ref Message message)
        {
            base.WndProc(ref message);
            if (taskbarCreated != 0 && message.Msg == taskbarCreated && ShellRestarted != null) ShellRestarted();
        }
        internal event Action HideRequested;
        internal event Action ExitRequested;
        internal event Action PauseRequested;
        internal event Action<string> ModeChanged;
        internal event Action RulesRequested;
        internal event Action PaceRequested;
        internal event Action SettingsRequested;
        internal event Action RetryRequested;
        internal bool AllowClose;
        private readonly Label status, brightness, theme, sceneValue, basisValue, materialValue;
        private readonly Button retry, pause;
        private readonly ToolTip details = new ToolTip();
        private readonly ProgressBar meter;
        private readonly ComboBox modes;

        internal StatusWindow()
        {
            SuspendLayout();
            Text = "LumaBar";
            Ui.Window(this);
            FormBorderStyle = FormBorderStyle.None;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(568, 588);

            Controls.Add(new PictureBox { Image = Ui.BrandImage, Location = new Point(20,18), Size = new Size(36,36), SizeMode = PictureBoxSizeMode.Zoom });
            AddLabel(this, "LumaBar", 68, 12, 260, 34, 17, FontStyle.Bold);
            Version version = typeof(Program).Assembly.GetName().Version;
            AddLabel(this, version.ToString(version.Revision > 0 ? 4 : 3), 70, 47, 170, 20, 9, muted: true);
            var minimize = new ModernButton { Shape = SettingsButtonShape.Minimize, AccessibleName = "最小化",
                Location = new Point(494, 12), Size = new Size(30, 30) };
            minimize.Click += delegate { WindowState = FormWindowState.Minimized; };
            var close = new ModernButton { Shape = SettingsButtonShape.Close, AccessibleName = "关闭并收起到托盘",
                Location = new Point(530, 12), Size = new Size(30, 30) };
            close.Click += delegate { Close(); };
            Controls.Add(minimize); Controls.Add(close);
            MouseEventHandler dragHeader = delegate(object sender, MouseEventArgs e) {
                if (e.Button == MouseButtons.Left) SettingsGlass.Drag(this);
            };
            foreach (Control item in Controls)
                if (item is PictureBox || item is Label) item.MouseDown += dragHeader;
            MouseDown += delegate(object sender, MouseEventArgs e) {
                if (e.Y < minimize.Bottom) dragHeader(sender, e);
            };
            AddButton(this, "HomeSettings", "设置…", 396, 12, 84, delegate { if (SettingsRequested != null) SettingsRequested(); });

            Panel detection = AddSection(80, 139);
            AddLabel(detection, "明暗检测", 16, 12, 180, 28, 12, FontStyle.Bold);
            UiCard badge = new UiCard { BackColor = Ui.AccentSoft, Location = new Point(355, 12), Size = new Size(157, 30) };
            detection.Controls.Add(badge);
            theme = AddLabel(badge, "等待取样", 7, 3, 143, 24, 9);
            theme.TextAlign = ContentAlignment.MiddleCenter;
            status = AddLabel(detection, "切换到其他应用后开始检测", 16, 48, 496, 43, 10);
            status.Name = "DetectionStatus";
            brightness = AddLabel(detection, "亮度 —", 16, 94, 496, 23, 9, muted: true);
            brightness.Name = "DetectionBrightness";
            meter = new ModernMeter { Name = "BrightnessMeter", AccessibleName = "当前取样亮度", Location = new Point(16, 121), Size = new Size(496, 5), Maximum = 100 };
            detection.Controls.Add(meter);

            Panel operation = AddSection(231, 126);
            AddLabel(operation, "运行模式", 16, 9, 180, 25, 12, FontStyle.Bold);
            modes = new ModernComboBox { Pill = true, Name = "HomeMode", AccessibleName = "运行模式", Location = new Point(16, 44), Size = new Size(248, 32), DropDownStyle = ComboBoxStyle.DropDownList };
            modes.Items.AddRange(new object[] { "自动适应", "固定浅色", "固定深色", "仅检测（不修改）" });
            modes.SelectedIndex = 0;
            modes.SelectedIndexChanged += delegate { if (ModeChanged != null && modes.SelectedItem != null) ModeChanged(modes.SelectedItem.ToString()); };
            operation.Controls.Add(modes);
            pause = AddButton(operation, "HomePause", "暂停并恢复", 276, 39, 236, delegate { if (PauseRequested != null) PauseRequested(); });
            AddButton(operation, "HomeRules", "应用纠正…", 16, 79, 248, delegate { if (RulesRequested != null) RulesRequested(); });
            AddButton(operation, "HomePace", "切换节奏…", 276, 79, 236, delegate { if (PaceRequested != null) PaceRequested(); });

            Panel appearance = AddSection(369, 151);
            AddLabel(appearance, "任务栏外观", 16, 13, 180, 28, 12, FontStyle.Bold);
            retry = AddButton(appearance, "HomeRetry", "重新应用任务栏外观", 328, 10, 184, delegate { if (RetryRequested != null) RetryRequested(); });
            sceneValue = AddDetail(appearance, "场景", "等待场景", 50, 24);
            basisValue = AddDetail(appearance, "依据", "等待取样", 77, 24);
            materialValue = AddDetail(appearance, "材质", "尚未应用", 104, 36);

            Controls.Add(new Panel { BackColor = Ui.Border, Location = new Point(20, 532), Size = new Size(528, 1) });
            AddButton(this, "HomeHide", "收起到托盘", 276, 544, 130, delegate { if (HideRequested != null) HideRequested(); });
            AddButton(this, "HomeExit", "退出并恢复", 418, 544, 130, delegate { if (ExitRequested != null) ExitRequested(); });
            Ui.Apply(this);
            theme.ForeColor = Ui.SelectionText(true);
            Ui.OrderTabStops(this);
            Disposed += delegate { details.Dispose(); };
            FormClosing += delegate(object sender, FormClosingEventArgs args)
            {
                if (!AllowClose && args.CloseReason == CloseReason.UserClosing)
                { args.Cancel = true; if (HideRequested != null) HideRequested(); }
            };
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            ResumeLayout(true);
            Shown += delegate {
                SettingsGlass.Attach(this);
                Rectangle work = Screen.FromControl(this).WorkingArea;
                if (Height > work.Height - 24 || Width > work.Width - 24)
                {
                    AutoScroll = true;
                    Height = Math.Min(Height, Math.Max(300, work.Height - 24));
                    Width = Math.Min(Width, Math.Max(320, work.Width - 24));
                    Top = Math.Max(work.Top, Math.Min(Top, work.Bottom - Height));
                    Left = Math.Max(work.Left, Math.Min(Left, work.Right - Width));
                }
            };
        }
        private Panel AddSection(int y, int height)
        {
            Panel card = new Panel { Location = new Point(20, y), Size = new Size(528, height) };
            Controls.Add(card);
            return card;
        }
        private static Label AddLabel(Control parent, string text, int x, int y, int width, int height, float size, FontStyle style = FontStyle.Regular, bool muted = false)
        {
            Label label = new Label { Text = text, Location = new Point(x, y), Size = new Size(width, height),
                Font = new Font(Ui.BodyFont.FontFamily, size, style), ForeColor = muted ? Color.DimGray : Ui.Text,
                AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
            parent.Controls.Add(label);
            return label;
        }
        private static Label AddDetail(Control parent, string caption, string value, int y, int height)
        {
            AddLabel(parent, caption, 16, y, 47, 24, 9, muted: true);
            Label detail = AddLabel(parent, value, 68, y, 444, height, 9);
            detail.TextAlign = ContentAlignment.TopLeft;
            detail.Padding = new Padding(0,3,0,0);
            return detail;
        }
        private static Button AddButton(Control parent, string name, string text, int x, int y, int width, Action action)
        {
            Button button = new ModernButton { Shape = SettingsButtonShape.Capsule, Name = name, Text = text, Location = new Point(x, y), Size = new Size(width, 32) };
            button.Click += delegate { action(); };
            parent.Controls.Add(button);
            return button;
        }
        private void SetDetail(Label label, string value, string suffix = "")
        {
            if (label.Text == value) return;
            label.Text = value;
            details.SetToolTip(label, value + suffix);
        }
        internal void UpdateSceneStatus(string scene, string basis)
        {
            SetDetail(sceneValue, scene);
            SetDetail(basisValue, basis);
        }
        internal void UpdateMaterialStatus(string text, bool canRetry = false, bool allowAction = true, string actionText = null)
        {
            SetDetail(materialValue, text, "\n图标与文字明暗由 Windows 统一控制。");
            retry.Visible = allowAction;
            retry.Text = actionText ?? (canRetry ? "重试玻璃效果" : "重新应用任务栏外观");
        }
        internal void SetPaused(bool value, bool retryRestore)
        { pause.Text = value ? "继续适应" : "暂停并恢复"; pause.Enabled = !retryRestore; }
        internal void SetRestoring(bool value) { pause.Enabled = modes.Enabled = !value; }
        internal void SelectMode(string value) { modes.SelectedItem = value; }
        internal void UpdateStatusText(string text) { SetDetail(status, text); }
        internal void UpdateStatus(string text, double? value, Tone current, string source = "窗口")
        {
            UpdateStatusText(text);
            theme.Text = "系统模式 · " + (current == Tone.Light ? "浅色" : "深色");
            brightness.Text = value.HasValue ? source + "亮度 " + value.Value.ToString("P0") + "  · 稳定后切换" : "亮度 —";
            meter.Value = value.HasValue ? Math.Max(0, Math.Min(100, (int)(value.Value * 100))) : 0;
        }
    }
}
