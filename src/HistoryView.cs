using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace MemDoctor
{
    // 기록 화면에서 고를 수 있는 값
    class HistoryMetric
    {
        public string Label, Title; public Func<MemorySample, double> Read; public Func<double, string> Format = v => Fmt.Size((long)v); public bool Unknown, Commit, Count;
        public static readonly HistoryMetric[] All =
        {
            new HistoryMetric { Label = "출처 불명", Title = "출처 불명 메모리", Read = s => s.UnknownCommit, Unknown = true },
            new HistoryMetric { Label = "할당", Title = "할당한 메모리", Read = s => s.CommitTotal, Commit = true },
            new HistoryMetric { Label = "RAM", Title = "RAM 사용량", Read = s => s.PhysUsed },
            new HistoryMetric { Label = "커널 메모리", Title = "커널 메모리", Read = s => s.KernelNonpaged + s.KernelPaged },
            new HistoryMetric { Label = "좀비 프로세스", Title = "좀비 프로세스", Read = s => s.Zombies < 0 ? double.NaN : s.Zombies, Format = v => v.ToString("N0") + "개", Count = true }
        };
    }

    class HistoryView : UiStack
    {
        static int S(int v) { return UiScale.Pixels(v); }
        static readonly string[] PeriodNames = { "1시간", "6시간", "24시간", "3일", "7일" }; static readonly int[] Hours = { 1, 6, 24, 72, 168 };
        readonly MemoryHistory memory; readonly HistoryChart chart = new HistoryChart(); readonly HistoryCard[] cards = HistoryMetric.All.Select(m => new HistoryCard(m)).ToArray();
        readonly ChoiceBar period = new ChoiceBar(PeriodNames) { AccessibleName = "기간" }; readonly UiHead chartHead = new UiHead("");
        readonly UiFlowTable days = new UiFlowTable(0, 7, "날짜:110", "할당 최고:100:r", "RAM 최고:100:r", "출처 불명 변화:120:r", "좀비 최고:90:r") { AccessibleName = "날짜별 기록" };
        readonly UiText noDays = UiText.Muted("아직 저장된 날이 없습니다.", 14); readonly UiFacts facts = new UiFacts(); readonly UiText error = new UiText("") { Ink = () => Palette.Current.BadText, Visible = false };
        readonly UiHead appsHead = new UiHead("이때 할당이 많은 프로그램");
        readonly UiFlowTable apps = new UiFlowTable(0, 10, "프로그램:180", "할당:100:r", "1시간 전보다:120:r") { AccessibleName = "이때 할당이 많은 프로그램" };
        readonly UiText appsEmpty = UiText.Muted("아직 표본이 없습니다.", 14); readonly UiText appsHint = UiText.Muted("그래프를 누르면 그 시점의 프로그램으로 바뀝니다.", 13);
        HistoryReport report; bool recording = true; AppUsage appsUsage; bool appsLoading;
        public event Action PeriodChanged, OpenFolder, ChangeRetention;
        public event Action<DateTime?> SelectedTimeChanged;
        public int PeriodHours { get { return Hours[period.SelectedIndex]; } }
        public int GraphPoints { get { return Math.Max(1200, chart.Width); } }

        public HistoryView(MemoryHistory memory)
        {
            this.memory = memory; var grid = new UiGrid(150, 12, 5); grid.Controls.AddRange(cards); foreach (var card in cards) { var c = card; card.Click += (s, e) => Pick(c); }
            chartHead.Margin = new Padding(0, S(32), 0, 0); days.CellInk = (item, i) => i == 3 && Rising(item) ? Palette.Current.WarnText : (Color?)null; days.CellFont = (item, i) => i == 0 || i == 3 && Rising(item) ? UiFonts.Get(13, true) : null;
            var buttons = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, S(16), 0, 0) }; buttons.Controls.Add(Button("폴더 열기", () => OpenFolder)); buttons.Controls.Add(Button("보관 기간 바꾸기", () => ChangeRetention)); error.Margin = new Padding(0, S(10), 0, 0);
            appsHint.Margin = new Padding(0, S(2), 0, S(10)); appsEmpty.Margin = new Padding(0, S(2), 0, 0);
            var appsSection = new UiStack(appsHead, appsHint, apps, appsEmpty) { Margin = new Padding(0, S(28), 0, 0) };
            chart.SelectedTimeChanged += ChartSelectedTimeChanged;
            Controls.Add(grid); Controls.Add(chartHead); Controls.Add(chart); Controls.Add(appsSection); Controls.Add(new UiColumns(new UiStack(new UiHead("날짜별", "최근 7일"), days, noDays), new UiStack(new UiHead("기록 파일"), facts, error, buttons), 0.618f, 760, 48) { Margin = new Padding(0, S(32), 0, 0) });
            ShowAppsEmpty("아직 표본이 없습니다.");
            period.SelectedIndex = 4; period.Changed += i => { chart.ResetSelection(); SetHistory(null, DateTime.Now); if (PeriodChanged != null) PeriodChanged(); }; Pick(cards[0]); SetReport(null, true);
        }
        static UiButton Button(string text, Func<Action> click) { var b = new UiButton { Text = text, Font = UiFonts.Get(14, true), DesignHeight = 36, AutoSize = true, Margin = new Padding(0, 0, S(8), S(8)) }; b.Click += (s, e) => { var run = click(); if (run != null) run(); }; return b; }
        static bool Rising(ListViewItem item) { return item.Tag is HistoryDay && ((HistoryDay)item.Tag).UnknownChange >= 2L << 30; }
        public void Attach(UiPage page) { foreach (var b in period.Buttons) b.Font = UiFonts.Get(13); page.Header.Actions.Controls.Add(period); }
        void Pick(HistoryCard card) { foreach (var c in cards) c.Chosen = c == card; chart.Metric = card.Metric; chartHead.Text = card.Metric.Title; chart.Invalidate(); }

        // samples가 null이면 1시간은 메모리에 든 최근 표본을 쓰고, 더 긴 기간은 파일을 읽는 중이다.
        public void SetHistory(List<MemorySample> samples, DateTime end)
        {
            bool live = PeriodHours == 1; var data = live ? memory.Since(end.AddHours(-1)).ToList() : samples ?? new List<MemorySample>();
            chart.Loading = !live && samples == null;
            chart.Set(data, end.AddHours(-PeriodHours), end, TimeSpan.FromMinutes(Math.Max(10, PeriodHours * 60.0 / GraphPoints * 2.5))); chartHead.Note = "";
            foreach (var card in cards) card.Set(data, memory.Last, PeriodNames[period.SelectedIndex], report == null ? 0 : report.GrowthPerDay); Headline(data);
            if (!chart.SelectedTime.HasValue) ShowAppsEmpty(chart.Loading ? "기록을 읽고 있습니다." : "아직 표본이 없습니다.");
            UpdateAppsNote();
        }
        void ChartSelectedTimeChanged()
        {
            DateTime? time = chart.SelectedTime;
            if (!time.HasValue)
            {
                appsUsage = null; appsLoading = false; appsHead.Note = "";
                ShowAppsEmpty(chart.Loading ? "기록을 읽고 있습니다." : "아직 표본이 없습니다.");
            }
            if (SelectedTimeChanged != null) SelectedTimeChanged(time);
        }
        void ShowAppsEmpty(string message)
        {
            if (apps.Items.Count > 0) apps.UpdateRows(new HardwareRow[0]);
            if (appsEmpty.Text != message) appsEmpty.Text = message;
            if (apps.Visible || !appsEmpty.Visible) { apps.Visible = false; appsEmpty.Visible = true; UiFlow.Reflow(apps); }
        }
        // 고른 시점의 프로그램 기록을 읽는 동안. 이미 표가 보이면 새 결과가 올 때까지 그대로 둔다.
        public void SetAppsLoading()
        {
            appsLoading = true;
            if (apps.Items.Count > 0) return;
            appsUsage = null; appsHead.Note = "";
            ShowAppsEmpty("기록을 읽고 있습니다.");
        }
        // 고른 시점의 프로그램 기록. usage가 null이거나 비면 그 시점 기록이 없다는 안내를 보여 준다.
        public void SetApps(AppUsage usage)
        {
            appsLoading = false; appsUsage = usage;
            if (usage == null || usage.Apps.Count == 0) ShowAppsEmpty("이 시점의 프로그램 기록이 없습니다.");
            else
            {
                apps.UpdateRows(usage.Apps.Take(10).Select(a => new HardwareRow(a.Key, a.Name, Fmt.Size(a.Commit), a.Change.HasValue ? Fmt.Signed(a.Change.Value) : "-")));
                if (!apps.Visible || appsEmpty.Visible) { apps.Visible = true; appsEmpty.Visible = false; UiFlow.Reflow(apps); }
            }
            UpdateAppsNote();
        }
        public void SetAppsError()
        {
            appsLoading = false; appsUsage = null; appsHead.Note = "";
            ShowAppsEmpty("기록을 읽지 못했습니다.");
        }
        void UpdateAppsNote()
        {
            if (appsLoading) return;  // 읽는 동안에는 이전 표의 메모를 그대로 둔다
            string note = "";
            if (appsUsage != null)
            {
                note = appsUsage.Time.ToString("M월 d일 HH:mm");
                if (chart.SelectedTime.HasValue && chart.SelectedTime.Value == chart.PeakTime) note += ", 할당이 가장 높았던 때";
            }
            appsHead.Note = note;
        }
        public void SetReport(HistoryReport next, bool enabled)
        {
            report = next; recording = enabled; var list = next == null ? new List<HistoryDay>() : next.Days;
            days.UpdateRows(list.Select(d => new HardwareRow(d.Day.ToString("yyyyMMdd"), d.Day.ToString("M월 d일"), Fmt.GB(d.CommitPeak), Fmt.GB(d.RamPeak), Math.Abs(d.UnknownChange) < 50L << 20 ? "0 GB" : (d.UnknownChange < 0 ? "-" : "+") + Fmt.GB(Math.Abs(d.UnknownChange)), d.ZombiePeak < 0 ? "-" : d.ZombiePeak.ToString("N0") + "개") { Tag = d }));
            if (days.Visible != list.Count > 0 || noDays.Visible == list.Count > 0) { days.Visible = list.Count > 0; noDays.Visible = list.Count == 0; UiFlow.Reflow(days); }
            facts.Set("기록 간격", !enabled ? "꺼짐" : next == null ? "-" : next.Interval.TotalMinutes.ToString("0") + "분", "보관 기간", next == null ? "-" : next.RetentionDays + "일", "저장된 날", next == null ? "-" : next.Files + "일치", "차지하는 공간", next == null ? "-" : next.Bytes == 0 ? "0 MB" : next.Bytes < 1 << 20 ? Fmt.Size(next.Bytes) : (next.Bytes / 1048576.0).ToString("0.0") + " MB");
            string message = next == null || string.IsNullOrEmpty(next.Error) ? "" : "기록 오류: " + next.Error; if (error.Text != message) { error.Text = message; error.Visible = message.Length > 0; UiFlow.Reflow(error); }
            chart.Recording = enabled;
        }
        void Headline(List<MemorySample> data)
        {
            var page = Parent as UiPage; if (page == null) return; double growth = report == null ? 0 : report.GrowthPerDay; string name = PeriodNames[period.SelectedIndex];
            page.Header.Title = growth > 0 ? "출처 불명 메모리가 하루에 " + Fmt.GB((long)growth).Replace(' ', '\u00A0') + "씩 쌓입니다" : data.Count < 2 ? "기록을 모으고 있습니다" : "최근 " + name + " 메모리 기록";
            page.Header.Subtitle = !recording ? "기록 남기기가 꺼져 있어 새 기록은 저장하지 않습니다. 설정에서 켤 수 있습니다."
                : growth > 0 ? "끊기지 않은 최근 " + (report.GrowthSpan.TotalHours >= 48 ? report.GrowthSpan.TotalDays.ToString("0") + "일" : report.GrowthSpan.TotalHours.ToString("0") + "시간") + " 기록에서 계속 늘었습니다."
                : data.Count < 2 ? "앱을 켜 두면 1분에 한 번 이 PC에만 저장합니다." : "할당은 최고 " + Fmt.GB(data.Max(s => s.CommitTotal)) + ", RAM은 최고 " + Fmt.GB(data.Max(s => s.PhysUsed)) + "까지 올랐습니다.";
        }
    }

    class HistoryCard : UiCardButton
    {
        public readonly HistoryMetric Metric; string value = "-", note = ""; bool warn;
        public HistoryCard(HistoryMetric metric) { Metric = metric; AccessibleName = metric.Label; }
        public override int HeightFor(int width) { return S(98); }
        public void Set(List<MemorySample> data, MemorySample last, string period, double growthPerDay)
        {
            last = last ?? data.LastOrDefault(); var known = data.Select(Metric.Read).Where(v => !double.IsNaN(v)).ToList(); double now = last == null ? double.NaN : Metric.Read(last);
            value = double.IsNaN(now) ? "-" : Short(now); warn = Metric.Unknown && growthPerDay > 0; note = warn ? "하루 약 " + Short(growthPerDay) + "씩 증가" : known.Count == 0 ? period + " 기록 없음" : period + " 최고 " + Short(double.IsNaN(now) ? known.Max() : Math.Max(now, known.Max()));
            AccessibleName = Metric.Label + " " + value + ", " + note; Invalidate();
        }
        string Short(double v) { return Metric.Count || v < 1L << 30 ? Metric.Format(v) : Fmt.GB((long)v); }
        protected override void PaintContent(Graphics g, ThemePalette c)
        {
            int x = S(16), w = Width - S(28); UiType.One(g, Metric.Label, UiFonts.Get(13), new Rectangle(x, S(13), w, S(20)), c.Muted); UiType.One(g, value, UiFonts.Get(20, true), new Rectangle(x, S(34), w, S(28)), c.Text); UiType.One(g, note, UiFonts.Get(13), new Rectangle(x, S(64), w, S(20)), warn ? c.WarnText : c.Muted);
        }
    }

    // 왼쪽 눈금과 날짜 축이 있는 큰 그래프. 기록이 끊긴 시간은 바탕을 칠해 구분한다.
    class HistoryChart : UiPaint, IFlow
    {
        List<MemorySample> data = new List<MemorySample>(); DateTime from = DateTime.Now.AddHours(-1), to = DateTime.Now; TimeSpan gap = TimeSpan.FromMinutes(10); int hover = -1; readonly ToolTip tip = new ToolTip { AutoPopDelay = 30000 };
        DateTime? chosen, announced; int selected = -1;
        public HistoryMetric Metric = HistoryMetric.All[0]; public bool Loading, Recording = true;
        public event Action SelectedTimeChanged;
        public HistoryChart() { AccessibleRole = AccessibleRole.Chart; AccessibleName = "메모리 기록 그래프"; SetStyle(ControlStyles.Selectable, true); TabStop = true; }
        public int HeightFor(int width) { return S(8 + 240 + 28 + 26); }
        public void Set(List<MemorySample> samples, DateTime start, DateTime end, TimeSpan gap)
        {
            data = samples ?? new List<MemorySample>(); from = start; to = end; this.gap = gap; hover = -1; tip.SetToolTip(this, null);
            ResolveSelection(); Invalidate(); Announce(false);
        }
        // 고른 시각. 직접 고른 적이 없거나 범위를 벗어났으면 그 기간에 할당이 가장 높았던 때다.
        public DateTime? SelectedTime { get { if (data.Count == 0) return null; if (chosen.HasValue) return chosen.Value; return PeakTime; } }
        public DateTime? PeakTime { get { int peak = PeakIndex(); return peak < 0 ? (DateTime?)null : data[peak].Time; } }
        int PeakIndex()
        {
            if (data.Count == 0) return -1;
            int best = 0;
            for (int i = 1; i < data.Count; i++) if (data[i].CommitTotal > data[best].CommitTotal) best = i;
            return best;
        }
        public void ResetSelection() { chosen = null; }
        void ResolveSelection()
        {
            if (chosen.HasValue && (chosen.Value < from || chosen.Value > to)) chosen = null;
            if (data.Count == 0) { selected = -1; return; }
            if (!chosen.HasValue) { selected = PeakIndex(); return; }
            int near = 0; long best = long.MaxValue;
            for (int i = 0; i < data.Count; i++) { long d = Math.Abs(data[i].Time.Ticks - chosen.Value.Ticks); if (d < best) { best = d; near = i; } }
            selected = near;
        }
        void Announce(bool force)
        {
            DateTime? time = SelectedTime;
            UpdateAccessibleDescription();
            if (!force && time == announced) return;
            announced = time;
            if (SelectedTimeChanged != null) SelectedTimeChanged();
        }
        // 화면 낭독기용: 고른 시각과 그때의 할당량
        void UpdateAccessibleDescription()
        {
            if (selected < 0 || selected >= data.Count || !SelectedTime.HasValue) { AccessibleDescription = ""; return; }
            MemorySample s = data[selected];
            AccessibleDescription = "고른 시각 " + SelectedTime.Value.ToString("M월 d일 HH:mm") + ", 할당 " + Fmt.Size(s.CommitTotal);
        }
        void PickIndex(int index)
        {
            if (index < 0 || index >= data.Count) return;
            chosen = data[index].Time; selected = index; Invalidate(); Announce(true);
        }
        RectangleF Plot { get { return new RectangleF(S(62), S(8), Math.Max(1, Width - S(63)), S(240)); } }
        float X(DateTime t, RectangleF r) { return r.Left + (float)((t - from).TotalSeconds / Math.Max(1, (to - from).TotalSeconds)) * r.Width; }
        static double NiceStep(double value) { double power = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(1e-4, value)))), f = value / power; return (f <= 1 ? 1 : f <= 2 ? 2 : f <= 5 ? 5 : 10) * power; }
        double Read(MemorySample s) { return Math.Max(0, Metric.Read(s)); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; var c = Palette.Current; var r = Plot; var small = UiFonts.Get(13); float k = UiScale.Factor; var known = data.Where(s => !double.IsNaN(Metric.Read(s))).ToList();
            if (known.Count < 2) { Blank(g, c, r); FocusMark(g, c); return; }
            double top = known.Max(s => Metric.Commit ? Math.Max(s.CommitTotal, s.CommitLimit) : Read(s)); bool count = Metric.Count; double unit = count ? 1 : top >= 1L << 30 ? 1L << 30 : 1 << 20;
            double step = NiceStep(Math.Max(count ? 1 : 0.1, top / unit) * 1.02 / 5); if (count) step = Math.Max(1, step); int ticks = Math.Max(1, (int)Math.Ceiling(top / unit * 1.02 / step)); double max = ticks * step * unit; Func<double, float> y = v => r.Bottom - (float)(Math.Min(max, v) / max) * r.Height;
            var runs = Runs(known); var off = new List<Tuple<DateTime, DateTime>>(); DateTime edge = from;
            foreach (var run in runs) { if (run[0].Time - edge > gap) off.Add(Tuple.Create(edge, run[0].Time)); edge = run[run.Count - 1].Time; } if (to - edge > gap) off.Add(Tuple.Create(edge, to));
            using (var b = new SolidBrush(c.Inset)) foreach (var o in off) { float x1 = X(o.Item1, r), x2 = X(o.Item2, r); g.FillRectangle(b, x1, r.Top, x2 - x1, r.Height); }
            using (var p = new Pen(c.RowLine, k)) for (int i = 0; i <= ticks; i++)
                { float line = r.Bottom - r.Height * i / ticks; g.DrawLine(p, r.Left, line, r.Right, line); UiType.One(g, (i * step).ToString("#,0.##") + (i == ticks ? count ? "개" : unit > 1 << 20 ? " GB" : " MB" : ""), small, new Rectangle(0, (int)line - S(10), S(52), S(20)), c.Muted, TextFormatFlags.Right); }
            TimeAxis(g, c, r, small); g.SmoothingMode = SmoothingMode.AntiAlias; Color ink = Metric.Unknown ? c.Segments[6] : c.Line;
            foreach (var run in runs)
            {
                var line = run.Select(s => new PointF(X(s.Time, r), y(Read(s)))).ToArray(); if (line.Length == 1) { using (var b = new SolidBrush(ink)) g.FillEllipse(b, line[0].X - S(2), line[0].Y - S(2), S(4), S(4)); continue; }
                using (var area = new GraphicsPath()) { area.AddLines(line); area.AddLine(line[line.Length - 1].X, r.Bottom, line[0].X, r.Bottom); area.CloseFigure(); using (var b = new SolidBrush(Color.FromArgb(40, ink))) g.FillPath(b, area); }
                using (var p = new Pen(ink, 2 * k) { LineJoin = LineJoin.Round }) g.DrawLines(p, line);
                if (Metric.Commit) { using (var p = new Pen(c.Muted, 1.5f * k) { DashStyle = DashStyle.Dash }) g.DrawLines(p, run.Select(s => new PointF(X(s.Time, r), y(s.CommitLimit))).ToArray()); using (var p = new Pen(c.WarnText, 1.2f * k) { DashStyle = DashStyle.Dot }) g.DrawLines(p, run.Select(s => new PointF(X(s.Time, r), y(s.CommitLimit * .75))).ToArray()); }
            }
            if (selected >= 0 && selected < data.Count)
            {
                float sx = X(data[selected].Time, r);
                using (var p = new Pen(c.Accent, 1.5f * k) { DashStyle = DashStyle.Dash }) g.DrawLine(p, sx, r.Top, sx, r.Bottom);
                if (!double.IsNaN(Metric.Read(data[selected]))) { float sy = y(Read(data[selected])); using (var b = new SolidBrush(c.Surface)) g.FillEllipse(b, sx - S(6), sy - S(6), S(12), S(12)); using (var b = new SolidBrush(c.Accent)) g.FillEllipse(b, sx - S(4), sy - S(4), S(8), S(8)); }
            }
            if (hover >= 0 && hover < data.Count && !double.IsNaN(Metric.Read(data[hover]))) { float hx = X(data[hover].Time, r), hy = y(Read(data[hover])); using (var p = new Pen(c.Muted, k)) g.DrawLine(p, hx, r.Top, hx, r.Bottom); using (var b = new SolidBrush(ink)) g.FillEllipse(b, hx - S(4), hy - S(4), S(8), S(8)); }
            Legend(g, c, small, r, off.Count > 0); FocusMark(g, c);
        }
        void FocusMark(Graphics g, ThemePalette c) { if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -S(3), -S(3)), c.Text, c.Surface); }
        void Blank(Graphics g, ThemePalette c, RectangleF r)
        {
            UiDrawing.Round(g, new RectangleF(0, r.Top, Width - 1, r.Height), S(8), c.Inset); int mid = (int)(r.Top + r.Height / 2); if (Loading) { UiType.One(g, "기록을 읽고 있습니다", UiFonts.Get(14), new Rectangle(S(16), mid - S(12), Width - S(32), S(24)), c.Muted, TextFormatFlags.HorizontalCenter); return; }
            UiType.One(g, data.Count >= 2 ? "이 기간에는 좀비 프로세스를 검사하지 않았습니다" : Recording ? "이 기간의 기록이 아직 없습니다" : "기록 남기기가 꺼져 있습니다", UiFonts.Get(15, true), new Rectangle(S(16), mid - S(26), Width - S(32), S(26)), c.Text, TextFormatFlags.HorizontalCenter);
            UiType.One(g, data.Count >= 2 ? "좀비 화면에서 검사하면 다음부터 함께 기록합니다" : Recording ? "앱을 켜 두면 1분에 한 번 저장하고 여기에 그래프로 보여 줍니다" : "설정의 기록과 보고서에서 켤 수 있습니다", UiFonts.Get(14), new Rectangle(S(16), mid + S(2), Width - S(32), S(24)), c.Muted, TextFormatFlags.HorizontalCenter);
        }
        List<List<MemorySample>> Runs(List<MemorySample> known)
        {
            var runs = new List<List<MemorySample>>(); foreach (var s in known) { if (runs.Count == 0 || s.Time - runs[runs.Count - 1].Last().Time > gap) runs.Add(new List<MemorySample>()); runs[runs.Count - 1].Add(s); }
            return runs;
        }
        void TimeAxis(Graphics g, ThemePalette c, RectangleF r, Font small)
        {
            double hours = (to - from).TotalHours; bool dates = hours > 48; var step = dates ? TimeSpan.FromDays(1) : hours > 12 ? TimeSpan.FromHours(3) : hours > 3 ? TimeSpan.FromHours(1) : TimeSpan.FromMinutes(10); int free = (int)r.Left; bool first = true;
            for (var t = dates ? from.Date.AddDays(1) : new DateTime((from.Ticks / step.Ticks + 1) * step.Ticks); t <= to; t = t.Add(step))
            {
                string label = !dates ? t.ToString("HH:mm") : first || t.Day == 1 ? t.ToString("M월 d일") : t.Day + "일"; int w = UiType.Width(label, small) + S(2), x = (int)X(t, r) - (dates ? 0 : w / 2); if (x < free || x + w > Width) continue; UiType.One(g, label, small, new Rectangle(x, (int)r.Bottom + S(6), w, S(20)), c.Muted); free = x + w + S(14); first = false;
            }
        }
        void Legend(Graphics g, ThemePalette c, Font small, RectangleF r, bool gaps)
        {
            int x = Width, top = (int)r.Bottom + S(32);
            Action<string, Action<Rectangle>> add = (text, mark) => { int w = UiType.Width(text, small) + S(2); x -= w; UiType.One(g, text, small, new Rectangle(x, top, w, S(20)), c.Muted); x -= S(24); mark(new Rectangle(x, top + S(4), S(16), S(12))); x -= S(18); };
            if (gaps) add("기록이 없는 시간", m => { UiDrawing.Round(g, m, S(3), c.Inset, c.Border, UiScale.Factor); });
            if (Metric.Commit) { add("한도의 75% (경고)", m => Dash(g, c.WarnText, DashStyle.Dot, m)); add("할당 한도", m => Dash(g, c.Muted, DashStyle.Dash, m)); }
        }
        static void Dash(Graphics g, Color ink, DashStyle style, Rectangle m) { using (var p = new Pen(ink, 1.6f * UiScale.Factor) { DashStyle = style }) g.DrawLine(p, m.Left, m.Top + m.Height / 2, m.Right, m.Top + m.Height / 2); }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e); var r = Plot; int best = -1; float near = S(24); if (data.Count > 1 && r.Contains(e.Location)) for (int i = 0; i < data.Count; i++) { float d = Math.Abs(X(data[i].Time, r) - e.X); if (d < near) { near = d; best = i; } }
            if (best == hover) return; hover = best; Invalidate(); if (best < 0) { tip.SetToolTip(this, null); return; } var s = data[best];
            tip.SetToolTip(this, s.Time.ToString((to - from).TotalHours > 24 ? "M월 d일 HH:mm" : "HH:mm:ss") + "\nRAM 사용 " + Fmt.Size(s.PhysUsed) + "\n할당 " + Fmt.Size(s.CommitTotal) + "\n할당 한도 " + Fmt.Size(s.CommitLimit) + "\n출처 불명 " + Fmt.Size(s.UnknownCommit) + "\n커널 메모리 " + Fmt.Size(s.KernelNonpaged + s.KernelPaged) + (s.Zombies < 0 ? "" : "\n좀비 프로세스 " + s.Zombies.ToString("N0") + "개"));
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (hover < 0) return; hover = -1; tip.SetToolTip(this, null); Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e); if (e.Button != MouseButtons.Left) return;
            Focus(); var r = Plot; if (data.Count == 0 || !r.Contains(e.Location)) return;
            int best = 0; float near = float.MaxValue;
            for (int i = 0; i < data.Count; i++) { float d = Math.Abs(X(data[i].Time, r) - e.X); if (d < near) { near = d; best = i; } }
            PickIndex(best);
        }
        protected override bool IsInputKey(Keys keyData) { Keys key = keyData & Keys.KeyCode; return key == Keys.Left || key == Keys.Right || key == Keys.Home || key == Keys.End || base.IsInputKey(keyData); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e); if (data.Count == 0) return;
            int current = selected < 0 || selected >= data.Count ? PeakIndex() : selected, next = current;
            if (e.KeyCode == Keys.Left) next = Math.Max(0, current - 1);
            else if (e.KeyCode == Keys.Right) next = Math.Min(data.Count - 1, current + 1);
            else if (e.KeyCode == Keys.Home) next = 0;
            else if (e.KeyCode == Keys.End) next = data.Count - 1;
            else return;
            e.Handled = true; PickIndex(next);
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void Dispose(bool disposing) { if (disposing) tip.Dispose(); base.Dispose(disposing); }
    }
}
