using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace MemDoctor
{
    // 진단 화면: 할당 막대 → 먼저 볼 것 → 바로 할 수 있는 정리·최근 2시간
    class HomeView : UiStack
    {
        readonly MemoryHistory history;
        readonly UiStrip strip = new UiStrip(132) { StartText = "0" };
        readonly UiHead findingHead = new UiHead("먼저 볼 것") { RuleBelow = false }, chartHead = new UiHead("최근 2시간");
        readonly UiStack findings = new UiStack();
        readonly UiText calm = UiText.Muted("지금 살펴볼 항목이 없습니다.");
        readonly ActionCard game = new ActionCard("게임 전 정리"), storage = new ActionCard("저장 공간 비우기");
        readonly UiLineChart chart = new UiLineChart(150) { Max = 100, Axis = new[] { "2시간 전", "1시간 전", "지금" }, Format = v => v.ToString("0.#") + "%" };
        readonly Dictionary<string, FindingRow> rows = new Dictionary<string, FindingRow>();
        public SessionPeaks Peaks;
        public bool AdminBannerVisible;
        public string Headline = "메모리를 확인하고 있습니다", Subtitle = "";
        public event Action<Finding> ActionRequested;
        public event Action<string> Navigate;
        public HomeView(MemoryHistory memory)
        {
            history = memory; int gap = UiScale.Pixels(12); strip.Margin = new Padding(0, 0, 0, UiScale.Pixels(24)); storage.Margin = new Padding(0, gap, 0, UiScale.Pixels(32));
            calm.Margin = new Padding(0, UiScale.Pixels(8), 0, 0);
            var left = new UiStack(findingHead, calm, findings); var right = new UiStack(new UiHead("바로 할 수 있는 정리"), game, storage, chartHead, chart);
            Controls.Add(strip); Controls.Add(new UiColumns(left, right));
            game.Click += (s, e) => Go(UiSections.Preset); storage.Click += (s, e) => Go(NavSections.StorageCleanup);
        }
        void Go(string id) { if (Navigate != null) Navigate(id); }
        public void Apply(DiagnosisResult result, Snapshot snap, ZombieReport zombies, List<Row> groups, double? alertPercent)
        {
            var visible = result.Findings.Where(f => !AdminBannerVisible || f.Id != "admin").ToList(); int bad = visible.Count(f => f.Level == FindingLevel.Critical), warn = visible.Count(f => f.Level == FindingLevel.Warning);
            Subtitle = bad > 0 ? "바로 확인할 위험 항목이 " + bad + "건 있습니다." + (warn > 0 ? " 주의할 항목은 " + warn + "건입니다." : "") : warn > 0 ? "주의할 항목이 " + warn + "건 있습니다. 지금 당장 위험한 문제는 없습니다." : "주의할 항목이 없습니다.";
            if (snap != null && snap.PerfOk)
            {
                Headline = "메모리를 " + Fmt.GB(Math.Max(0, snap.CommitLimit - snap.CommitTotal)) + " 더 쓰면 한도에 닿습니다";
                ApplyStrip(snap, groups ?? Grouping.Groups(snap), zombies);
                findingHead.Note = snap.Time.ToString("HH:mm:ss") + " 확인";
            }
            else if (snap != null) Headline = "메모리 정보를 읽지 못했습니다";
            ApplyFindings(visible); ApplyChart(alertPercent);
        }
        // 같은 이름이 여러 경로로 나뉜 프로그램(버전별 폴더)은 하나로 합친다
        internal static IEnumerable<Row> ByName(List<Row> groups) { return groups.GroupBy(r => r.Display).Select(g => new Row { Display = g.Key, Exe = g.First().Exe, Info = g.First().Info, Commit = g.Sum(r => r.Commit), PrivWS = g.Sum(r => r.PrivWS), Count = g.Sum(r => r.Count) }); }
        void ApplyStrip(Snapshot s, List<Row> groups, ZombieReport zombies)
        {
            const int top = 4; var sorted = ByName(groups).OrderByDescending(r => r.Commit).ToList(); var items = new List<StripItem>();
            for (int i = 0; i < Math.Min(top, sorted.Count); i++) { int index = i; var r = sorted[i]; var item = StripItem.Bytes(r.Display, r.Commit, () => Palette.Current.Segments[index], r.Exe + ", 프로세스 " + r.Count + "개"); item.Click = () => Go(NavSections.Processes); items.Add(item); }
            var rest = StripItem.Bytes("그 외 " + Math.Max(0, sorted.Count - top) + "개", sorted.Skip(top).Sum(r => r.Commit), () => Palette.Current.Segments[4], "나머지 프로그램을 모두 더한 양"); rest.Click = () => Go(NavSections.Processes); items.Add(rest);
            var system = StripItem.Bytes("시스템", s.KernelPaged + s.KernelNonpaged, () => Palette.Current.Segments[5], "Windows 커널과 드라이버가 쓰는 메모리" + PeakTip(PeakKeys.Nonpaged, "논페이지드 풀 최댓값")); system.Click = () => Go(NavSections.KernelPool); items.Add(system);
            var unknown = StripItem.Unknown(MemoryMath.UnknownCommit(s), "어느 프로그램에도 속하지 않는 메모리" + (zombies == null ? "" : ". 좀비 프로세스 " + zombies.Count.ToString("N0") + "개") + PeakTip(PeakKeys.UnknownCommit, "최댓값")); unknown.Click = () => Go(UiSections.Cause); items.Add(unknown);
            items.Add(StripItem.Free("남음", s.CommitLimit - s.CommitTotal, "한도까지 더 쓸 수 있는 양" + PeakTip(PeakKeys.CommitTotal, "앱을 켠 뒤 할당 최댓값")));
            strip.TickRatio = s.CommitLimit > 0 ? (double)s.PhysTotal / s.CommitLimit : -1; strip.TickText = "실제 RAM " + Fmt.GB(s.PhysTotal); strip.EndText = "한도 " + Fmt.GB(s.CommitLimit); strip.Set(items);
        }
        string PeakTip(string key, string name) { if (Peaks == null) return ""; var hint = UiPeaks.Read(Peaks, key, null, UiPeaks.Size); return hint == null || string.IsNullOrEmpty(hint.Text) ? "" : "\n" + name + ": " + hint.Text; }
        void ApplyFindings(List<Finding> visible)
        {
            var ids = visible.Select(f => f.Id).ToList(); bool changed = false; findings.SuspendLayout();
            foreach (string id in rows.Keys.Where(k => !ids.Contains(k)).ToList()) { rows[id].Dispose(); rows.Remove(id); changed = true; }
            for (int i = 0; i < visible.Count; i++)
            {
                FindingRow row; if (!rows.TryGetValue(visible[i].Id, out row)) { row = new FindingRow(); row.ActionRequested += f => { if (ActionRequested != null) ActionRequested(f); }; rows.Add(visible[i].Id, row); findings.Controls.Add(row); changed = true; }
                if (findings.Controls.IndexOf(row) != i) { findings.Controls.SetChildIndex(row, i); changed = true; }
                row.Apply(visible[i]);
            }
            findings.ResumeLayout(false); calm.Visible = visible.Count == 0; if (changed) UiFlow.Reflow(findings);
        }
        void ApplyChart(double? alertPercent)
        {
            var now = DateTime.Now; var samples = history.Since(now.AddHours(-2)).Where(x => x.CommitLimit > 0).ToList(); int step = Math.Max(1, samples.Count / 300);
            chart.From = now.AddHours(-2); chart.To = now; chart.Points = samples.Where((x, i) => i % step == 0 || i == samples.Count - 1).Select(x => new KeyValuePair<DateTime, double>(x.Time, 100.0 * x.CommitTotal / x.CommitLimit)).ToList();
            double? before = chart.Threshold; bool reflow = before.HasValue != alertPercent.HasValue; chart.Threshold = alertPercent; chart.ThresholdText = alertPercent.HasValue ? "알림 기준 " + alertPercent.Value.ToString("0") + "%" : "";
            chartHead.Note = samples.Count == 0 ? "" : "지금 할당 " + chart.Points[chart.Points.Count - 1].Value.ToString("0") + "%"; if (reflow) UiFlow.Reflow(chart); chart.Invalidate();
        }
        // plan이 null이면 아직 고른 프로그램이 없는 상태, storageBytes가 null이면 크기를 재기 전
        public void ApplyActions(KillPresets.Plan plan, bool configured, long? storageBytes, string storageDetail)
        {
            if (!configured) game.Set("자주 끄는 프로그램을 골라 두세요", "");
            else if (plan == null || plan.Targets.Count == 0) game.Set("고른 프로그램이 지금 모두 꺼져 있습니다", "");
            else game.Set(string.Join(", ", plan.Targets.OrderByDescending(t => t.Commit).Take(2).Select(t => t.Display)) + (plan.Targets.Count > 2 ? " 등 " : " ") + plan.Targets.Count + "개 종료", "−" + Fmt.GB(plan.Commit));
            storage.Set(storageDetail, storageBytes.HasValue && storageBytes.Value > 0 ? "−" + Fmt.GB(storageBytes.Value) : "");
        }
    }

    // 한 줄: 큰 숫자 · 제목과 설명 · 단추
    class FindingRow : UiPaint, IFlow
    {
        readonly UiButton action = new UiButton { Font = UiFonts.Get(14, true), DesignHeight = 36 }; Finding current;
        public event Action<Finding> ActionRequested;
        public FindingRow() { Controls.Add(action); action.Click += (s, e) => { if (ActionRequested != null) ActionRequested(current); }; AccessibleRole = AccessibleRole.ListItem; }
        static int ValueWidth(int w) { return S(w < S(520) ? 96 : 116); }
        int ButtonWidth { get { return current == null || current.Action == FindingAction.None ? 0 : action.GetPreferredSize(Size.Empty).Width; } }
        bool Below(int w) { return w < S(440); }
        Rectangle TextBox(int w) { int x = ValueWidth(w) + S(8), b = ButtonWidth; return new Rectangle(x, S(16), Math.Max(1, w - x - (b > 0 && !Below(w) ? b + S(20) : 0)), 0); }
        public int HeightFor(int width) { if (current == null) return S(60); var r = TextBox(width); int h = S(16) + S(22) + S(4) + UiType.Height(current.Detail, UiFonts.Get(14), r.Width, 1.5f) + S(16); return Below(width) && ButtonWidth > 0 ? h + S(44) : Math.Max(h, S(68)); }
        public void Apply(Finding f)
        {
            bool reflow = current == null || current.Detail != f.Detail || current.ActionText != f.ActionText; bool repaint = reflow || current.Title != f.Title || current.Value != f.Value || current.Level != f.Level; current = f;
            if (action.Text != f.ActionText) action.Text = f.ActionText; action.Visible = f.Action != FindingAction.None; AccessibleName = f.Title + " " + f.Value + ". " + f.Detail; if (reflow) UiFlow.Reflow(this); if (repaint) { PerformLayout(); Invalidate(); }
        }
        protected override void OnLayout(LayoutEventArgs e) { base.OnLayout(e); int b = ButtonWidth; if (b == 0) return; if (Below(Width)) action.SetBounds(TextBox(Width).X, Height - S(16) - S(36), b, S(36)); else action.SetBounds(Width - b, (Height - S(36)) / 2, b, S(36)); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; var c = Palette.Current; using (var p = new Pen(c.RowLine, UiScale.Factor)) g.DrawLine(p, 0, 0, Width, 0); if (current == null) return; int level = (int)current.Level; var r = TextBox(Width);
            var font = UiFonts.Get(22, true); if (UiType.Width(current.Value, font) > ValueWidth(Width)) font = UiFonts.Get(17, true);
            UiType.One(g, current.Value, font, Below(Width) ? new Rectangle(0, S(12), ValueWidth(Width), S(30)) : new Rectangle(0, 0, ValueWidth(Width), Height), level == 2 ? c.BadText : c.Text);
            UiBars.Warning(g, new Rectangle(r.X, r.Y + S(4), S(15), S(14)), level); UiType.One(g, current.Title, UiFonts.Get(15, true), new Rectangle(r.X + S(23), r.Y, r.Width - S(23), S(22)), c.Text);
            UiType.Draw(g, current.Detail, UiFonts.Get(14), new Rectangle(r.X, r.Y + S(26), r.Width, Height), c.Muted, 1.5f);
        }
    }

    // 옅은 회색 카드 전체가 단추
    class ActionCard : Button, IFlow
    {
        string detail = "", value = ""; bool hover;
        public ActionCard(string title) { Text = title; SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0; Cursor = Cursors.Hand; Margin = Padding.Empty; }
        static int S(int v) { return UiScale.Pixels(v); }
        public int HeightFor(int width) { return S(71); }
        public void Set(string detail, string value) { if (this.detail == detail && this.value == value) return; this.detail = detail; this.value = value; AccessibleName = Text + ". " + detail + " " + value; Invalidate(); }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; var c = Palette.Current; g.Clear(Parent == null ? c.Surface : Parent.BackColor); g.SmoothingMode = SmoothingMode.AntiAlias;
            UiDrawing.Round(g, new RectangleF(0, 0, Width - 1, Height - 1), S(8), hover ? Palette.Blend(c.Inset, c.Text, 0.05f) : c.Inset, Palette.HighContrast ? (Color?)c.Border : null, UiScale.Factor);
            var number = UiFonts.Get(18, true); int vw = value.Length == 0 ? 0 : UiType.Width(value, number) + S(2), w = Width - S(32) - (vw > 0 ? vw + S(12) : 0);
            UiType.One(g, Text, UiFonts.Get(15, true), new Rectangle(S(16), S(13), w, S(23)), c.Text); UiType.One(g, detail, UiFonts.Get(14), new Rectangle(S(16), S(36), w, S(22)), c.Muted);
            if (vw > 0) UiType.One(g, value, number, new Rectangle(Width - S(16) - vw, 0, vw, Height), c.Text); if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -S(3), -S(3)));
        }
    }
}
