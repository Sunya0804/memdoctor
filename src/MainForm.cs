using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MemDoctor
{
    partial class MainForm : Form
    {
        readonly string screenshotDir;
        readonly bool isAdmin;
        readonly Collector collector = new Collector();
        readonly object collectorGate = new object();
        readonly Dictionary<string, Font> ownedFonts = new Dictionary<string, Font>();
        Snapshot snap;
        PagefileInfo pagefile;
        TempResult tempEstimate;
        readonly Timer timer = new Timer { Interval = 3000 };
        bool refreshing;
        TaskCompletionSource<bool> refreshCompletion;
        volatile bool closing;
        Timer screenshotTimer;
        readonly HardwareMonitor hardwareMonitor = new HardwareMonitor();
        readonly Timer hardwareTimer = new Timer { Interval = 2000 };
        readonly ToolTip hardwareStatusTip = new ToolTip();
        bool hardwareSampling;
        int hardwareUpdates;
        Label lblHardwareStatus;
        HardwareViewCpu hardwareCpu;
        HardwareViewGpu hardwareGpu;
        HardwareViewNetwork hardwareNetwork;
        HardwareViewStorage hardwareStorage;


        CheckBox chkAuto;
        Label lblStatus;

        static readonly string[] DevToolHints = { "claude", "codex", "chatgpt", "node", "idea64", "code", "cursor", "windsurf", "rustc", "cargo", "java", "python", "copilot", "gradle", "kotlin" };

        public MainForm(string screenshotDir)
        {
            this.screenshotDir = screenshotDir;
            isAdmin = AppElevation.IsAdmin;
            settings = screenshotDir == null ? AppSettings.Load(AppSettings.DefaultPath) : AppSettings.InMemory();
            leakTracker = new LeakTracker(screenshotDir==null?LeakTracker.DefaultFolder:null,settings.GetInt(SettingKeys.HistoryRetentionDays,7,1,90));
            Text = "메모리 닥터" + (isAdmin ? " - 관리자 권한으로 실행 중" : " - 제한 모드");
            Font = CachedFont("Malgun Gothic", 9f, FontStyle.Regular);
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Palette.Background;
            var workArea = Screen.FromPoint(Cursor.Position).WorkingArea;
            MinimumSize = new Size(Math.Min(S(980), workArea.Width), Math.Min(S(660), workArea.Height));
            Size = new Size(Math.Min(S(1320), workArea.Width), Math.Min(S(880), workArea.Height));
            StartPosition = FormStartPosition.Manual;
            Location = new Point(workArea.Left + (workArea.Width - Width) / 2, workArea.Top + (workArea.Height - Height) / 2);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            if (screenshotDir != null)
            {
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.Manual;
                Location = new Point(-S(4000), 0);
                // 개발용: MEMDOCTOR_SHOT_SIZE=2560x1392 이면 그 크기(전체화면 확인용)로 찍는다
                var shot = (Environment.GetEnvironmentVariable("MEMDOCTOR_SHOT_SIZE") ?? "").Split('x');
                int sw, sh;
                if (shot.Length == 2 && int.TryParse(shot[0], out sw) && int.TryParse(shot[1], out sh)) Size = new Size(sw, sh);
            }
            InitializeTheme();
            BuildUi();
            RestoreSettings();
            BindTheme();
            InstallContextMenus();
            InitializeRuntime();
            hardwareTimer.Tick += (s, e) => { if (chkAuto.Checked || !ShouldRender) RefreshHardware(); };
            timer.Tick += (s, e) =>
            {
                if (!chkAuto.Checked && ShouldRender) return;
                RefreshAll();
                if ((DateTime.Now - lastZombieScan).TotalSeconds >= ZombieScanInterval) ScanZombiesAsync();
            };
        }

        int S(int v) { return UiScale.Pixels(v); }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            StartCollectors();
        }

        async void StartCollectors()
        {
            if(collectorsStarted||closing)return;collectorsStarted=true;
            LoadInitialHistory();
            var initialRefresh = RefreshAll();
            RefreshPagefileAsync();
            ScheduleInitialTempEstimate();
            ConfigureUpdateChecks();
            LoadDriversAsync();
            timer.Start();
            RefreshHardware();
            hardwareTimer.Start();
            if (screenshotDir != null) StartScreenshots();
            await initialRefresh;
            if (!closing && !IsDisposed) ScanZombiesAsync();
        }

        Font CachedFont(string family, float size, FontStyle style)
        {
            string key = family + ":" + size.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + (int)style;
            Font value;
            if (!ownedFonts.TryGetValue(key, out value))
            {
                value = new Font(family, size, style);
                ownedFonts.Add(key, value);
            }
            return value;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if(screenshotDir==null&&!exitRequested&&e.CloseReason==CloseReason.UserClosing&&settings.GetBool(SettingKeys.TrayCloseToTray,false))
            {
                e.Cancel=true;HideToTray(true);base.OnFormClosing(e);return;
            }
            base.OnFormClosing(e);
            if (!e.Cancel) { SaveSettings(); if (hardwareStorage != null) hardwareStorage.CancelWork(); }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Microsoft.Win32.SystemEvents.UserPreferenceChanged -= SystemThemeChanged;
                closing = true;
                DisposeUpdateChecks();
                DisposeRuntime();
                if (hardwareStorage != null) hardwareStorage.CancelWork();
                timer.Dispose();
                hardwareTimer.Dispose();
                if (statusTimer != null) statusTimer.Dispose();
                DisposeStartupTimers();
                hardwareMonitor.Dispose();
                hardwareStatusTip.Dispose();
                if (screenshotTimer != null) screenshotTimer.Dispose();
                if (refreshCompletion != null) refreshCompletion.TrySetResult(false);
            }
            base.Dispose(disposing);
            if (disposing)
            {
                foreach (var font in ownedFonts.Values) font.Dispose();
                ownedFonts.Clear();
            }
        }

        // ───────────────────────── UI 구성 ─────────────────────────

        UiMainPanel mainPanel;
        FlowLayoutPanel statusBar;
        Timer statusTimer;

        void BuildUi()
        {
            // 자동 새로고침 상태. 조작은 설정 화면과 하드웨어 화면에서 한다.
            chkAuto = new UiCheckBox { Text = "자동 새로고침", Checked = true };
            refreshSeconds = new UiComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            foreach (int value in SettingKeys.RefreshChoices) refreshSeconds.Items.Add(value);
            BuildNavigation();

            // 알릴 것이 있을 때만 보이는 아래 줄
            statusBar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(S(40), S(6), S(24), S(10)), BackColor = Palette.Surface, WrapContents = true, Visible = false };
            lblStatus = new WrappingLabel { AutoSize = true, ForeColor = Palette.Muted, Font = UiFonts.Get(13), Margin = new Padding(0, S(8), 0, 0) };
            lblHardwareStatus = new Label { AutoSize = true, MaximumSize = new Size(S(480), S(24)), AutoEllipsis = true, ForeColor = Palette.Current.WarnText, Font = UiFonts.Get(13), Margin = new Padding(S(12), S(8), 0, 0) };
            statusBar.Controls.Add(lblStatus);
            statusBar.Controls.Add(lblHardwareStatus);
            InitializeUpdateUi(statusBar);
            statusTimer = new Timer { Interval = 20000 };
            statusTimer.Tick += (s, e) => { statusTimer.Stop(); lblStatus.Text = ""; };
            lblStatus.TextChanged += (s, e) => { statusTimer.Stop(); if (lblStatus.Text.Length > 0 && !KeepStatus(lblStatus.Text)) statusTimer.Start(); SyncStatusBar(); };
            lblHardwareStatus.TextChanged += (s, e) => SyncStatusBar();

            mainPanel = new UiMainPanel();
            mainPanel.Controls.Add(pageHost);
            if (!isAdmin) mainPanel.Controls.Add(BuildAdminBanner());
            mainPanel.Controls.Add(statusBar);
            Controls.Add(mainPanel);
            Controls.Add(navigation);
        }

        // 오류와 보고서 링크는 다음 안내가 나올 때까지 남긴다.
        static bool KeepStatus(string text) { return text == ReportSavedText || text.Contains("오류") || text.Contains("실패") || text.Contains("못했"); }
        void SyncStatusBar()
        {
            foreach (string name in new[] { "reportOpen", "reportFolder" }) if (statusBar.Controls.ContainsKey(name)) statusBar.Controls[name].Visible = reportPath != null && lblStatus.Text == ReportSavedText;
            statusBar.Visible = lblStatus.Text.Length > 0 || lblHardwareStatus.Text.Length > 0 || updateInstalling || availableUpdate != null;
        }

        void RefreshHardware()
        {
            if (hardwareSampling || closing || IsDisposed) return;
            hardwareSampling = true;
            Task.Run(() => hardwareMonitor.Sample()).ContinueWith(t =>
            {
                var error = t.Exception; // Observe faults even when the form has already closed.
                UI(() =>
                {
                    try
                    {
                        if (t.Status != TaskStatus.RanToCompletion)
                            throw error != null ? error.GetBaseException() : new InvalidOperationException("하드웨어 수집이 취소되었습니다.");
                        var data = t.Result;
                        ApplyHardwareSample(data);
                        ScheduleHardwareWarmup();
                    }
                    catch (Exception ex)
                    {
                        lblHardwareStatus.Text = "하드웨어 오류: " + ex.Message;
                        hardwareStatusTip.SetToolTip(lblHardwareStatus, ex.ToString());
                    }
                    finally { hardwareSampling = false; }
                });
            });
        }

        // ───────────────────────── 갱신 ─────────────────────────

        Snapshot TakeSnapshot(bool withPools)
        {
            lock (collectorGate) return collector.Take(withPools);
        }

        // UI callers share the in-flight refresh; action results request a new sample afterwards.
        Task<bool> RefreshAll()
        {
            if (closing || IsDisposed) return Task.FromResult(false);
            if (refreshing) return refreshCompletion.Task;
            refreshing = true;
            var completion = new TaskCompletionSource<bool>();
            refreshCompletion = completion;
            Task.Run(() => TakeSnapshot(true)).ContinueWith(t =>
            {
                var error = t.Exception;
                UI(() =>
                {
                    bool success = false;
                    try
                    {
                        if (t.Status != TaskStatus.RanToCompletion)
                            throw error != null ? error.GetBaseException() : new InvalidOperationException("수집이 취소되었습니다.");
                        snap = t.Result;
                        memoryHistory.Push(snap,zombies);
                        peaks.Observe(snap);
                        AppendHistory();
                        if (snap.Pools != null && poolBaseline.Count == 0)
                            foreach (var p in snap.Pools) poolBaseline[p.Tag] = p.Total;
                        var groups=Grouping.Groups(snap);
                        leakTracker.Add(snap,groups);
                        UpdateOverview(groups);
                        EvaluateAlerts();
                        if (lblStatus.Text.StartsWith("갱신 오류")) lblStatus.Text = "";
                        if (ShouldRender) ApplyNavStats();
                        success = true;
                    }
                    catch (Exception ex)
                    {
                        lblStatus.Text = "갱신 오류: " + ex.Message;
                    }
                    finally { refreshing = false; }
                    completion.TrySetResult(success);
                });
            });
            return completion.Task;
        }

        async Task<bool> RefreshAfterAction()
        {
            if (refreshing) await refreshCompletion.Task;
            return await RefreshAll();
        }

        void RefreshPagefileAsync()
        {
            Task.Run(() => SystemInfo.GetPagefile()).ContinueWith(t => UI(() =>
            {
                pagefile = t.Result;
                if (pagefile.Error != null) { optPagefile.Note = "페이지 파일 정보를 읽지 못했습니다: " + pagefile.Error; return; }
                string current = pagefile.Auto
                    ? "현재: Windows 자동 관리 (" + Fmt.Size(pagefile.AllocatedMB * 1048576) + ")"
                    : "현재: 고정 크기 " + Fmt.Size(pagefile.AllocatedMB * 1048576) + " (" + pagefile.Files + ")";
                optPagefile.Note = current + ". 할당 한도는 RAM과 페이지 파일을 더한 크기입니다. 한도가 늘어나 '메모리 부족' 경고를 줄이는 가장 확실한 방법이며, 그만큼 디스크 공간을 씁니다.";
                optPagefile.Enabled = !pagefile.Auto;
                if (pagefile.Auto) optPagefile.Checked = false;
                if (snap != null) UpdateOverview();
            }));
        }

        void RefreshTempEstimateAsync()
        {
            if (closing || IsDisposed) return;
            initialTempEstimateStarted = true;
            DisposeStartupTimer(ref initialTempEstimateTimer);
            optTemp.Note = TempEstimateDescription(null);
            Task.Run(() => Cleaner.CleanTemp(true)).ContinueWith(t => UI(() =>
            {
                tempEstimate = t.Result;
                optTemp.Note = TempEstimateDescription(tempEstimate);
            }));
        }

        void UI(Action a)
        {
            if (closing || IsDisposed) return;
            try { BeginInvoke(new Action(() => { if (!closing && !IsDisposed) a(); })); } catch (InvalidOperationException) { }
        }

        void UpdateOverview(List<Row> groups = null)
        {
            UpdateDiagnosis(groups ?? Grouping.Groups(snap));
            RenderSection();
        }

        // ───────────────────────── 자체 확인용 스크린샷 ─────────────────────────

        // MEMDOCTOR_SHOT_THEMES=light,dark  _SIZES=1264x900,980x660 (96DPI 기준 px)  _ONLY=home,pool 로 범위를 좁힌다.
        // 이 값들을 하나도 주지 않으면 예전처럼 nav-<화면>.png 한 벌만 남긴다.
        static string[] ShotList(string name) { return (Environment.GetEnvironmentVariable("MEMDOCTOR_SHOT_" + name) ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries); }
        void StartScreenshots()
        {
            string[] themes = ShotList("THEMES"), sizes = ShotList("SIZES"), only = ShotList("ONLY"); bool named = themes.Length + sizes.Length > 0;
            var jobs = new List<string[]>();
            foreach (string id in UiSections.All.Where(pages.ContainsKey).Where(x => only.Length == 0 || only.Contains(x)))
                foreach (string size in sizes.Length == 0 ? new[] { "" } : sizes)
                    foreach (string theme in themes.Length == 0 ? new[] { "" } : themes) jobs.Add(new[] { id, size, theme });
            int step = 0, settled = -1, stale = 0, hardwareAtSelection = 0;
            DateTime selectionTime = DateTime.Now;
            var t = new Timer { Interval = 1200 };
            screenshotTimer = t;
            t.Tick += (s, e) =>
            {
                try
                {
                    int index = step / 2;
                    if (index >= jobs.Count) { t.Stop(); Close(); return; }
                    string id = jobs[index][0], size = jobs[index][1], theme = jobs[index][2];
                    if (step % 2 == 0)
                    {
                        bool same = index > 0 && jobs[index - 1][0] == id;
                        if (theme.Length > 0 && theme != themeId) SelectTheme(theme);
                        if (size.Length > 0) { var wh = size.Split('x'); Size = new Size(S(int.Parse(wh[0])), S(int.Parse(wh[1]))); }
                        if (!same) { Navigate(id); hardwareAtSelection = hardwareUpdates; selectionTime = DateTime.Now; }
                        t.Interval = same ? 350 : 1200;
                    }
                    else
                    {
                        // 처음에는 표본 두 개와 좀비 검사를 기다리고, 하드웨어 화면은 새 표본을 두 번 받은 뒤 찍는다.
                        bool hardware = new[] { UiSections.Hardware, NavSections.Cpu, NavSections.Gpu, NavSections.Network, NavSections.Storage }.Contains(id);
                        if (snap == null || memoryHistory.Samples.Count < 2 || zombies == null || hardwareUpdates < 2 || (hardware && hardwareUpdates < hardwareAtSelection + 2) ||
                            (id == NavSections.StorageCleanup && hardwareStorage.Cleanup.IsBusy) || (id == UiSections.Startup && startupView.IsBusy) || (id == UiSections.Settings && settingsView.IsBusy) ||
                            (id == UiSections.Snapshots && (snapshotView.IsBusy || snapshotView.IsComparing)))
                        {
                            if ((DateTime.Now - selectionTime).TotalSeconds > 180) throw new TimeoutException("화면 준비 시간 초과: " + id);
                            return;
                        }
                        // 바쁜 PC에서는 그리기와 화면 합성이 밀려 이전 테마가 찍힌다. 모두 다시 그리게 하고 다음 차례에 찍는다.
                        if (settled != step) { settled = step; mainPanel.Refresh(); navigation.Refresh(); foreach (Control child in navigation.Controls) child.Refresh(); Native.DwmFlush(); t.Interval = 500; return; }
                        using (var bmp = new Bitmap(Width, Height))
                        {
                            using (var g = Graphics.FromImage(bmp)) { IntPtr hdc = g.GetHdc(); Native.PrintWindow(Handle, hdc, 2); g.ReleaseHdc(hdc); }
                            var probe = navigation.PointToScreen(new Point(3, navigation.Height / 2)); probe.Offset(-Left, -Top); var seen = bmp.GetPixel(probe.X, probe.Y); var want = Palette.Sidebar;
                            if (Math.Abs(seen.R - want.R) + Math.Abs(seen.G - want.G) + Math.Abs(seen.B - want.B) > 6) { if (++stale > 40) throw new InvalidOperationException("왼쪽 메뉴가 테마 색으로 바뀌지 않음: " + id + " " + themeId); return; }
                            stale = 0;
                            bmp.Save(Path.Combine(screenshotDir, named ? id.Replace('.', '-') + "-" + (theme.Length > 0 ? theme : themeId) + (size.Length > 0 ? "-" + size : "") + ".png" : "nav-" + id.Replace('.', '-') + ".png"), ImageFormat.Png);
                        }
                        t.Interval = 200;
                    }
                    step++;
                }
                catch (Exception ex)
                {
                    File.WriteAllText(Path.Combine(screenshotDir, "error.txt"), ex.ToString());
                    t.Stop();
                    Close();
                }
            };
            t.Start();
        }
    }
}
