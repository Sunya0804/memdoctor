using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MemDoctor
{
    // 설정: 왼쪽 묶음 이름, 오른쪽 줄마다 설명과 조작 부품. 바꾸면 바로 저장한다.
    class SettingsView : UiStack
    {
        static int S(int n) { return UiScale.Pixels(n); }
        readonly AppSettings settings; public readonly ThemePicker ThemeTiles = new ThemePicker();
        readonly UiToggle auto = new UiToggle(), autostart = new UiToggle { Enabled = false }, alerts = new UiToggle(), critical = new UiToggle(); readonly UiSlider commit = new UiSlider(50, 99, "%"), ram = new UiSlider(50, 99, "%");
        readonly ChoiceBar refresh = new ChoiceBar(SettingKeys.RefreshChoices.Select(x => x + "초").ToArray()), keep = new ChoiceBar(KeepDays.Select(x => x + "일").ToArray()); static readonly int[] KeepDays = { 7, 30, 90 };
        readonly UiNumber days = new UiNumber { Minimum = 1, Maximum = 90, AccessibleName = "보관 기간 (일)" }; readonly UiButton reregister = Button("다시 등록"), checkUpdates = Button("지금 확인");
        readonly SettingRow themeRow, autostartRow, updateRow; bool syncing, loaded, busy;
        public event Action<string> ThemeSelected, SettingChanged; public event Action UpdateCheckRequested, OpenHistoryFolder;
        public bool IsBusy { get { return busy; } }

        public SettingsView(AppSettings settings)
        {
            this.settings = settings; reregister.Visible = false; reregister.Margin = new Padding(0, 0, S(12), 0); var folder = Button("폴더 열기"); folder.Click += (s, e) => { if (OpenHistoryFolder != null) OpenHistoryFolder(); };
            foreach (var bar in new[] { refresh, keep }) foreach (var b in bar.Buttons) b.Font = UiFonts.Get(13); keep.Margin = new Padding(0, 0, S(12), 0);
            themeRow = new SettingRow("테마", "", ThemeTiles) { Below = true }; autostartRow = new SettingRow("Windows를 켤 때 함께 실행", "", Pair(reregister, autostart), autostart); updateRow = new SettingRow("메모리 닥터 " + AppUpdater.Current.ToString(3), "새 버전을 확인할 수 있습니다.", checkUpdates);
            Add("화면", themeRow, new SettingRow("자동 새로 고침", "끄면 F5를 누를 때만 값이 바뀝니다", auto), new SettingRow("새로 고치는 간격", "짧을수록 이 앱이 CPU를 조금 더 씁니다", refresh));
            Add("실행", autostartRow, new SettingRow("닫아도 트레이에 남기기", "창을 닫아도 기록과 알림이 이어집니다", Toggle(SettingKeys.TrayCloseToTray, false)), new SettingRow("최소화하면 트레이로 보내기", "작업 표시줄에서 사라집니다", Toggle(SettingKeys.TrayMinimizeToTray, false)));
            Add("알림", new SettingRow("알림 받기", "기준을 15초 넘게 유지할 때만 알리고, 같은 알림은 30분 동안 쉽니다", alerts), new SettingRow("할당 기준", "한도의 이만큼을 쓰면 알립니다", commit), new SettingRow("RAM 기준", "RAM의 이만큼을 쓰면 알립니다", ram), new SettingRow("위험 진단도 알리기", "진단에서 위험 항목이 나오면 알립니다", critical));
            Add("기록과 보고서", new SettingRow("메모리 기록 남기기", "1분에 한 번 이 PC에만 저장합니다", Toggle(SettingKeys.HistoryEnabled, true)), new SettingRow("보관 기간", "지난 기록은 자동으로 지웁니다. 1일부터 90일까지 고를 수 있습니다", Pair(keep, days), keep), new SettingRow("기록 폴더", "하루에 CSV 파일 하나씩 저장합니다", folder), new SettingRow("보고서에서 이름 가리기", "사용자 이름과 PC 이름을 빼고 저장합니다", Toggle(SettingKeys.ReportMaskUser, true)));
            Add("업데이트", new SettingRow("새 버전 자동 확인", "서명을 확인한 파일만 설치합니다", Toggle(SettingKeys.UpdateAutoCheck, true)), updateRow);

            ThemeTiles.Picked += id => { if (ThemeSelected != null) ThemeSelected(id); }; SelectTheme(ThemePalettes.Normalize(settings.GetString(SettingKeys.Theme, "system"))); SyncRefresh(); ReloadAlerts(); SyncDays(settings.GetInt(SettingKeys.HistoryRetentionDays, 7, 1, 90)); AutostartNote(AppElevation.IsAdmin ? "화면을 열면 등록 상태를 확인합니다." : "등록 상태는 읽기만 합니다.");
            auto.CheckedChanged += (s, e) => { if (!syncing) Set(SettingKeys.AutoRefresh, auto.Checked); }; refresh.Changed += i => { if (!syncing) Set(SettingKeys.RefreshSeconds, SettingKeys.RefreshChoices[i]); };
            autostart.CheckedChanged += (s, e) => { if (!syncing) ChangeAutostart(autostart.Checked); }; reregister.Click += (s, e) => ChangeAutostart(true); checkUpdates.Click += (s, e) => { if (UpdateCheckRequested != null) UpdateCheckRequested(); };
            alerts.CheckedChanged += (s, e) => { if (!syncing) Set(SettingKeys.AlertsEnabled, alerts.Checked); }; critical.CheckedChanged += (s, e) => { if (!syncing) Set(SettingKeys.AlertCriticalFindings, critical.Checked); };
            commit.ValueChanged += (s, e) => { if (!syncing) Set(SettingKeys.AlertCommitPercent, commit.Value); }; ram.ValueChanged += (s, e) => { if (!syncing) Set(SettingKeys.AlertRamPercent, ram.Value); };
            days.ValueChanged += (s, e) => { if (!syncing) { Set(SettingKeys.HistoryRetentionDays, (int)days.Value); SyncDays((int)days.Value); } }; keep.Changed += i => { if (!syncing && i >= 0) days.Value = KeepDays[i]; };
        }
        static UiButton Button(string text) { return new UiButton { Text = text, Font = UiFonts.Get(14, true), DesignHeight = 36, AutoSize = true, Margin = Padding.Empty }; }
        static FlowLayoutPanel Pair(params Control[] parts) { var p = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = Padding.Empty }; foreach (var c in parts) { if (c != parts[0]) c.Margin = Padding.Empty; c.Anchor = AnchorStyles.Left; p.Controls.Add(c); } return p; }
        void Add(string title, params SettingRow[] rows) { Controls.Add(new SettingSection(title, rows) { Margin = new Padding(0, Controls.Count == 0 ? 0 : S(32), 0, 0) }); }
        UiToggle Toggle(string key, bool fallback) { var control = new UiToggle { Checked = settings.GetBool(key, fallback) }; control.CheckedChanged += (s, e) => Set(key, control.Checked); return control; }
        void Set(string key, bool value) { settings.Set(key, value); Changed(key); }
        void Set(string key, int value) { settings.Set(key, value); Changed(key); }
        void Changed(string key) { if (SettingChanged != null) SettingChanged(key); }

        public void SelectTheme(string id) { ThemeTiles.SelectTheme(id); themeRow.Note = "시스템 설정을 고르면 Windows 설정을 따라갑니다. 지금은 " + ThemePalettes.Resolve(id, AppTheme.SystemPrefersDark(), AppTheme.HighContrast).Name + " 테마입니다."; }
        public void SetUpdateState(string message, bool checking) { updateRow.Note = message; checkUpdates.Enabled = !checking; }
        public void SyncRefresh() { Quietly(() => { auto.Checked = settings.GetBool(SettingKeys.AutoRefresh, true); refresh.SelectedIndex = Array.IndexOf(SettingKeys.RefreshChoices, settings.GetChoice(SettingKeys.RefreshSeconds, 3, SettingKeys.RefreshChoices)); }); }
        public void ReloadAlerts() { Quietly(() => { alerts.Checked = settings.GetBool(SettingKeys.AlertsEnabled, true); critical.Checked = settings.GetBool(SettingKeys.AlertCriticalFindings, true); commit.Value = settings.GetInt(SettingKeys.AlertCommitPercent, 90, 50, 99); ram.Value = settings.GetInt(SettingKeys.AlertRamPercent, 95, 50, 99); }); }
        void SyncDays(int value) { Quietly(() => { days.Value = value; keep.SelectedIndex = Array.IndexOf(KeepDays, value); }); }
        void Quietly(Action change) { bool before = syncing; syncing = true; try { change(); } finally { syncing = before; } }

        public void EnsureLoaded() { if (!loaded && !busy) QueryAutostart(); }
        void AutostartNote(string state) { autostartRow.Note = "작업 표시줄 오른쪽 트레이에서 조용히 시작합니다\n" + (AppElevation.IsAdmin ? "" : "바꾸려면 관리자 권한이 필요합니다. ") + state; }
        async void QueryAutostart()
        {
            busy = true; autostart.Enabled = false; AutostartNote("등록 상태를 확인하고 있습니다…");
            try { var state = await Task.Run(() => AppAutostart.Query()); if (IsDisposed || Disposing) return; ApplyAutostart(state); loaded = true; }
            catch (Exception ex) { if (!IsDisposed) AutostartNote("조회 실패: " + ex.Message); }
            finally { busy = false; if (!IsDisposed) { autostart.Enabled = AppElevation.IsAdmin; reregister.Enabled = AppElevation.IsAdmin; } }
        }
        void ApplyAutostart(AppAutostart.Status state)
        {
            Quietly(() => autostart.Checked = state.Registered && state.Enabled); bool elsewhere = state.Registered && !state.PointsToThisExe && !state.SafePath; if (reregister.Visible != elsewhere) { reregister.Visible = elsewhere; UiFlow.Reflow(autostartRow); }
            AutostartNote(state.Error != null ? "조회 실패: " + state.Error : elsewhere ? "다른 위치의 exe가 등록돼 있습니다: " + state.Command : state.Registered ? "로그온하고 30초 뒤에 실행됩니다." : "아직 등록하지 않았습니다.");
        }
        async void ChangeAutostart(bool enabled)
        {
            if (busy || !AppElevation.IsAdmin) return; busy = true; autostart.Enabled = false; reregister.Enabled = false;
            try
            {
                var result = await Task.Run(() => { string error; bool ok = AppAutostart.Set(enabled, out error); return Tuple.Create(ok, error, AppAutostart.Query()); });
                if (IsDisposed || Disposing) return; ApplyAutostart(result.Item3); if (!result.Item1) AutostartNote("등록 변경 실패: " + result.Item2);
            }
            catch (Exception ex) { if (!IsDisposed) { Quietly(() => autostart.Checked = !enabled); AutostartNote("등록 변경 실패: " + ex.Message); } }
            finally { busy = false; if (!IsDisposed) { autostart.Enabled = AppElevation.IsAdmin; reregister.Enabled = AppElevation.IsAdmin; } }
        }
    }

    // 묶음 이름 150px + 줄 목록. 좁으면 이름을 위로 올린다.
    class SettingSection : UiPaint, IFlow
    {
        readonly SettingRow[] rows;
        public SettingSection(string title, SettingRow[] rows) { this.rows = rows; Text = title; AccessibleName = title; AccessibleRole = AccessibleRole.Grouping; Controls.AddRange(rows); }
        static int Limit(int width) { return Math.Min(width, S(960)); }
        static bool Wide(int width) { return width >= S(680); }
        int Place(int width, bool apply)
        {
            int w = Limit(width), x = Wide(w) ? S(190) : 0, y = Wide(w) ? 0 : S(36);
            foreach (var row in rows) { int h = row.HeightFor(w - x); if (apply) row.SetBounds(x, y, w - x, h); y += h; }
            return y + 1;
        }
        public int HeightFor(int width) { return Place(width, false); }
        protected override void OnLayout(LayoutEventArgs e) { Place(Width, true); }
        protected override void OnPaint(PaintEventArgs e)
        {
            int w = Limit(Width); bool wide = Wide(w); UiType.One(e.Graphics, Text, UiFonts.Get(18, true), new Rectangle(0, wide ? S(14) : 0, wide ? S(170) : w, S(26)), Palette.Text);
            using (var p = new Pen(Palette.Current.RowLine, UiScale.Factor)) e.Graphics.DrawLine(p, wide ? S(190) : 0, Height - 1, w, Height - 1);
        }
    }

    // 설정 한 줄: 이름과 설명, 오른쪽 조작 부품. 부품이 넓거나 창이 좁으면 아래로 내린다.
    class SettingRow : UiPaint, IFlow
    {
        readonly Control part; string note; public bool Below;
        public SettingRow(string title, string note, Control part, Control named = null) { Text = title; this.note = note; this.part = part; (named ?? part).AccessibleName = title; Describe(named ?? part); Controls.Add(part); }
        Control target; void Describe(Control c) { target = c; c.AccessibleDescription = note; }
        public string Note { get { return note; } set { value = value ?? ""; if (note == value) return; note = value; target.AccessibleDescription = value; UiFlow.Reflow(this); Invalidate(); } }
        Size PartSize(int width) { return part is UiToggle || part is UiSlider ? part.Size : part.GetPreferredSize(new Size(width, 0)); }
        bool Under(int width) { return Below || width - PartSize(width).Width - S(24) < S(210); }
        int TextWidth(int width) { return Under(width) ? width : width - PartSize(width).Width - S(24); }
        int TextHeight(int width) { return S(23) + (note.Length == 0 ? 0 : S(2) + UiType.Height(note, UiFonts.Get(13), TextWidth(width), 1.45f)); }
        public int HeightFor(int width) { int text = TextHeight(width), h = PartSize(width).Height; return S(28) + (Under(width) ? text + S(12) + h : Math.Max(text, h)); }
        protected override void OnLayout(LayoutEventArgs e)
        {
            var size = PartSize(Width); if (Under(Width)) { part.SetBounds(0, S(14) + TextHeight(Width) + S(12), Below ? Width : size.Width, size.Height); return; }
            part.SetBounds(Width - size.Width, (Height - size.Height) / 2, size.Width, size.Height);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; var c = Palette.Current; using (var p = new Pen(c.RowLine, UiScale.Factor)) g.DrawLine(p, 0, 0, Width, 0); int w = TextWidth(Width), text = TextHeight(Width), y = Under(Width) ? S(14) : (Height - text) / 2;
            UiType.One(g, Text, UiFonts.Get(15, true), new Rectangle(0, y, w, S(23)), c.Text); UiType.Draw(g, note, UiFonts.Get(13), new Rectangle(0, y + S(25), w, Height), c.Muted, 1.45f);
        }
    }

    // 값이 함께 보이는 가로 슬라이더. 끌기, 화살표, PageUp/PageDown, Home/End.
    class UiSlider : Control
    {
        readonly int min, max; readonly string unit; int current; public event EventHandler ValueChanged;
        public UiSlider(int min, int max, string unit)
        {
            this.min = min; this.max = max; this.unit = unit; current = min; SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true); TabStop = true; Cursor = Cursors.Hand; AccessibleRole = AccessibleRole.Slider; Size = new Size(S(268), S(30)); Margin = Padding.Empty;
        }
        static int S(int v) { return UiScale.Pixels(v); }
        public int Value { get { return current; } set { int next = Math.Max(min, Math.Min(max, value)); if (next == current) return; current = next; Invalidate(); AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1); if (ValueChanged != null) ValueChanged(this, EventArgs.Empty); } }
        int Left0 { get { return S(10); } } int Span { get { return Math.Max(1, Width - S(48) - S(20)); } }
        void Drag(int x) { Value = min + (int)Math.Round((x - Left0) * (double)(max - min) / Span); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; var c = Palette.Current; g.Clear(Parent == null ? c.Surface : Parent.BackColor); g.SmoothingMode = SmoothingMode.AntiAlias; float mid = Height / 2f, at = Left0 + Span * (current - min) / (float)(max - min); Color ink = Enabled ? c.Accent : c.Muted;
            UiDrawing.Round(g, new RectangleF(Left0, mid - S(3), Span, S(6)), S(3), c.Chip, c.Border, UiScale.Factor); if (at - Left0 >= S(6)) UiDrawing.Round(g, new RectangleF(Left0, mid - S(3), at - Left0, S(6)), S(3), ink); using (var b = new SolidBrush(ink)) g.FillEllipse(b, at - S(8), mid - S(8), S(16), S(16));
            UiType.One(g, current + unit, UiFonts.Get(15, true), new Rectangle(Width - S(46), 0, S(46), Height), c.Text, TextFormatFlags.Right); if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, ClientRectangle);
        }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Focus(); if (e.Button == MouseButtons.Left && e.X < Width - S(46)) Drag(e.X); }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (e.Button == MouseButtons.Left && Capture) Drag(e.X); }
        protected override bool IsInputKey(Keys k) { var key = k & Keys.KeyCode; return key == Keys.Left || key == Keys.Right || key == Keys.Up || key == Keys.Down || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e); switch (e.KeyCode) { case Keys.Left: case Keys.Down: Value--; break; case Keys.Right: case Keys.Up: Value++; break; case Keys.PageDown: Value -= 10; break; case Keys.PageUp: Value += 10; break; case Keys.Home: Value = min; break; case Keys.End: Value = max; break; default: return; }
            e.Handled = true;
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override AccessibleObject CreateAccessibilityInstance() { return new SliderAccess(this); }
        class SliderAccess : ControlAccessibleObject { readonly UiSlider owner; public SliderAccess(UiSlider s) : base(s) { owner = s; } public override string Value { get { return owner.current + owner.unit; } set { int n; if (int.TryParse((value ?? "").TrimEnd('%'), out n)) owner.Value = n; } } }
    }
}
