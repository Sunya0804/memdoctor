using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace MemDoctor
{
    // 같은 너비의 칸으로 나눠 담는다. 너비가 모자라면 줄을 바꾸고, 마지막 줄에 하나만 남지 않게 칸 수를 줄인다.
    class UiGrid : Panel, IFlow
    {
        readonly int minCell, gap, most;
        public UiGrid(int minCell, int gap = 12, int most = 12) { this.minCell = minCell; this.gap = gap; this.most = most; DoubleBuffered = true; Margin = Padding.Empty; }
        internal static int Columns(int width, int count, int cell, int gap, int most)
        {
            int n = Math.Max(1, Math.Min(Math.Min(count, most), (width + gap) / Math.Max(1, cell + gap)));
            for (int m = n; count > n && m >= Math.Max(2, (n + 1) / 2); m--) if (count % m == 0) return m; // 줄마다 꽉 차는 쪽을 먼저 고른다
            return n > 2 && count > n && count % n == 1 ? n - 1 : n;
        }
        int Place(int width, bool apply)
        {
            var cells = Controls.Cast<Control>().Where(c => c.Visible).ToList(); if (cells.Count == 0) return 0;
            int g = UiScale.Pixels(gap), n = Columns(width, cells.Count, UiScale.Pixels(minCell), g, most), w = Math.Max(1, (width - g * (n - 1)) / n), y = 0;
            for (int i = 0; i < cells.Count; i += n)
            {
                var row = cells.Skip(i).Take(n).ToList(); int h = row.Max(c => UiFlow.Height(c, w));
                if (apply) for (int k = 0; k < row.Count; k++) row[k].SetBounds(k * (w + g), y, w, h);
                y += h + g;
            }
            return y - g;
        }
        public int HeightFor(int width) { return Place(width, false); }
        protected override void OnLayout(LayoutEventArgs e) { Place(Width, true); }
    }

    // 남는 너비를 채우는 칸 하나와 오른쪽 단추들
    class UiFillRow : Panel, IFlow
    {
        readonly Control fill; readonly Control[] right;
        public UiFillRow(Control fill, params Control[] right) { this.fill = fill; this.right = right; DoubleBuffered = true; Margin = Padding.Empty; Controls.Add(fill); Controls.AddRange(right); }
        static int S(int v) { return UiScale.Pixels(v); }
        public int HeightFor(int width) { return S(36); }
        protected override void OnLayout(LayoutEventArgs e)
        {
            int x = Width;
            foreach (var c in right.Reverse()) { if (!c.Visible) continue; var size = c.GetPreferredSize(Size.Empty); x -= size.Width; c.SetBounds(x, (Height - size.Height) / 2, size.Width, size.Height); x -= S(8); }
            int h = fill is TextBox ? fill.Height : UiFlow.Height(fill, Math.Max(1, x)); fill.SetBounds(0, (Height - h) / 2, Math.Max(1, x), h);
        }
    }

    // 이름·값·보조 글자 한 칸
    class Fact
    {
        public string Label, Value, Note, Tip; public int Level;
        public Fact(string label, string value, string note = "", string tip = "", int level = 0) { Label = label; Value = value; Note = note ?? ""; Tip = tip ?? ""; Level = level; }
        public bool Same(Fact o) { return Label == o.Label && Value == o.Value && Note == o.Note && Tip == o.Tip && Level == o.Level; }
    }

    // 이름 아래 값이 놓이는 격자
    class UiFactGrid : UiPaint, IFlow
    {
        readonly int minCell, most, rowGap; readonly float px; List<Fact> facts = new List<Fact>(); int hover = -1; readonly ToolTip tip = new ToolTip { AutoPopDelay = 30000 };
        public UiFactGrid(int minCell, float valuePx, int most, int rowGap) { this.minCell = minCell; px = valuePx; this.most = most; this.rowGap = rowGap; AccessibleRole = AccessibleRole.Table; }
        int ValueLine { get { return UiType.Line(UiFonts.Get(px, true), 1.5f); } }
        int Cols(int width) { return UiGrid.Columns(width, facts.Count, S(minCell), S(20), most); }
        static int NoteLines(Fact f) { return f.Note.Length == 0 ? 0 : f.Note.Split('\n').Length; }
        int RowHeight(int row, int cols) { return S(20) + ValueLine + facts.Skip(row * cols).Take(cols).Max(f => NoteLines(f)) * S(19); }
        public int HeightFor(int width) { if (facts.Count == 0) return 0; int cols = Cols(width), rows = (facts.Count + cols - 1) / cols; return Enumerable.Range(0, rows).Sum(r => RowHeight(r, cols)) + (rows - 1) * S(rowGap); }
        public void Set(params Fact[] next)
        {
            if (next.Length == facts.Count && next.Zip(facts, (a, b) => a.Same(b)).All(x => x)) return;
            bool reflow = next.Length != facts.Count || next.Zip(facts, (a, b) => NoteLines(a) != NoteLines(b)).Any(x => x); facts = next.ToList();
            AccessibleName = string.Join(", ", facts.Select(f => f.Label + " " + f.Value + " " + f.Note.Replace('\n', ' '))); if (reflow) UiFlow.Reflow(this); Invalidate();
        }
        IEnumerable<Rectangle> Cells()
        {
            if (facts.Count == 0) yield break;
            int cols = Cols(Width), g = S(20), w = (Width - g * (cols - 1)) / cols, y = 0;
            for (int i = 0; i < facts.Count; i++) { int h = RowHeight(i / cols, cols); yield return new Rectangle(i % cols * (w + g), y, w, h); if (i % cols == cols - 1) y += h + S(rowGap); }
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; var c = Palette.Current; int i = 0; var small = UiFonts.Get(13); var value = UiFonts.Get(px, true);
            foreach (var r in Cells())
            {
                var f = facts[i++]; UiType.One(g, f.Label, small, new Rectangle(r.X, r.Y, r.Width, S(20)), c.Muted);
                UiType.One(g, f.Value, value, new Rectangle(r.X, r.Y + S(20), r.Width, ValueLine), f.Level == 2 ? c.BadText : f.Level == 1 ? c.WarnText : c.Text);
                int y = r.Y + S(20) + ValueLine; if (f.Note.Length > 0) foreach (string line in f.Note.Split('\n')) { UiType.One(g, line, small, new Rectangle(r.X, y, r.Width, S(19)), c.Muted); y += S(19); }
            }
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e); int hit = Cells().ToList().FindIndex(r => r.Contains(e.Location)); if (hit == hover) return; hover = hit;
            tip.SetToolTip(this, hit < 0 ? null : string.Join("\n", new[] { facts[hit].Label + "  " + facts[hit].Value, facts[hit].Note, facts[hit].Tip }.Where(t => t.Length > 0)));
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = -1; }
        protected override void Dispose(bool disposing) { if (disposing) tip.Dispose(); base.Dispose(disposing); }
    }

    // 이름·값과 가로 막대. 앱을 켠 뒤 최댓값 자리에 세로 표시를 남긴다.
    class UiMeter : UiPaint, IFlow
    {
        string value = "-", note = ""; double? ratio, peak; readonly ToolTip tip = new ToolTip { AutoPopDelay = 30000 };
        public UiMeter(string title) { Text = title; AccessibleRole = AccessibleRole.ProgressBar; }
        public int HeightFor(int width) { return S(62); }
        public void Set(string value, double? ratio, string note, double? peak, string tipText)
        {
            if (this.value == value && this.ratio == ratio && this.note == note && this.peak == peak) return;
            this.value = value; this.ratio = ratio; this.note = note; this.peak = peak; AccessibleName = Text + " " + value + " " + note; tip.SetToolTip(this, tipText); Invalidate();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; var c = Palette.Current; g.SmoothingMode = SmoothingMode.AntiAlias; var bold = UiFonts.Get(14, true); int w = UiType.Width(value, bold) + S(2);
            UiType.One(g, Text, UiFonts.Get(14), new Rectangle(0, 0, Width - w - S(8), S(22)), c.Muted); UiType.One(g, value, bold, new Rectangle(Width - w, 0, w, S(22)), c.Text);
            var bar = new RectangleF(0, S(28), Width - 1, S(8)); UiBars.Draw(g, bar, ratio ?? 0, c.Line);
            if (peak.HasValue) { float x = bar.X + bar.Width * (float)Math.Max(0, Math.Min(1, peak.Value)); using (var p = new Pen(c.Text, 2 * UiScale.Factor)) g.DrawLine(p, x, bar.Top - S(3), x, bar.Bottom + S(3)); }
            UiType.One(g, note, UiFonts.Get(13), new Rectangle(0, S(42), Width, S(20)), c.Muted);
        }
        protected override void Dispose(bool disposing) { if (disposing) tip.Dispose(); base.Dispose(disposing); }
    }

    // 테두리 카드 단추. 고른 카드는 굵은 테두리.
    abstract class UiCardButton : Button, IFlow
    {
        bool hover, chosen;
        protected UiCardButton() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0; Cursor = Cursors.Hand; Margin = Padding.Empty; AccessibleRole = AccessibleRole.RadioButton; }
        protected static int S(int v) { return UiScale.Pixels(v); }
        public bool Chosen { get { return chosen; } set { if (chosen == value) return; chosen = value; Invalidate(); } }
        public abstract int HeightFor(int width);
        protected abstract void PaintContent(Graphics g, ThemePalette c);
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }
        protected override AccessibleObject CreateAccessibilityInstance() { return new CardAccess(this); }
        class CardAccess : ButtonBaseAccessibleObject { readonly UiCardButton card; public CardAccess(UiCardButton c) : base(c) { card = c; } public override AccessibleStates State { get { return base.State | (card.chosen ? AccessibleStates.Checked : 0); } } }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; var c = Palette.Current; g.Clear(Parent == null ? c.Surface : Parent.BackColor); g.SmoothingMode = SmoothingMode.AntiAlias; float edge = (chosen ? 2 : 1) * UiScale.Factor;
            UiDrawing.Round(g, new RectangleF(edge / 2, edge / 2, Width - edge - 1, Height - edge - 1), S(8), hover && Enabled ? c.Hover : c.Surface, chosen ? (Palette.HighContrast ? c.Accent : c.Text) : c.Border, edge);
            PaintContent(g, c); if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -S(4), -S(4)));
        }
    }

    // 스크롤 화면 안의 표: 줄 수만큼 높이를 잡고(최대 maxRows), 남는 너비는 flex 열이 가진다.
    class UiFlowTable : HardwareTable, IFlow
    {
        readonly int flex, maxRows; int headerHeight, rowHeight, laidHeight; bool fitting;
        public int FlexMin = 110;
        public UiFlowTable(int flex, int maxRows, params string[] columns) : base(UiScale.Pixels, columns)
        {
            this.flex = flex; this.maxRows = maxRows; DesignRows = true; BorderStyle = BorderStyle.None; Font = UiFonts.Get(13); SetRowPadding(10); Margin = Padding.Empty; headerHeight = Font.Height + UiScale.Pixels(9);
            HandleCreated += (s, e) => FitColumns();
        }
        protected override bool AutoFitContentColumns { get { return false; } }
        int ColumnTotal { get { return Columns.Cast<ColumnHeader>().Sum(c => c.Width); } }
        public int HeightFor(int width)
        {
            if (IsHandleCreated && Items.Count > 0 && TopItem != null && TopItem.Index == 0) { var first = GetItemRect(0); headerHeight = Math.Max(1, first.Top); rowHeight = first.Height; }
            return laidHeight = headerHeight + (rowHeight > 0 ? rowHeight : RowHeight) * Math.Max(1, Math.Min(maxRows, Items.Count)) + 1 + (ColumnTotal > ClientSize.Width ? SystemInformation.HorizontalScrollBarHeight : 0);
        }
        protected override void FitColumns()
        {
            if (fitting || IsDisposed || Columns.Count == 0 || ClientSize.Width < 10) return; fitting = true;
            try
            {
                foreach (ListViewItem item in Items) item.ToolTipText = string.Join(", ", item.SubItems.Cast<ListViewItem.ListViewSubItem>().Select(cell => cell.Text).Where(t => t.Length > 0));
                base.FitColumns(); int used = 0, content = 0, pad = UiScale.Pixels(20), small = UiScale.Pixels(16);
                foreach (ColumnHeader column in Columns)
                {
                    int i = column.Index; if (ColumnHidden(i)) continue; int w = TextRenderer.MeasureText(column.Text, Font, Size.Empty, TextFormatFlags.NoPadding).Width + small + (SortColumn == i ? small : 0);
                    foreach (ListViewItem item in Items)
                    {
                        w = Math.Max(w, TextRenderer.MeasureText(item.SubItems[i].Text, CellFont == null ? Font : CellFont(item, i) ?? Font, Size.Empty, TextFormatFlags.NoPadding).Width + pad + (i == 0 && CheckBoxes ? pad : 0));
                        var peak = PeakCell == null ? null : PeakCell(item, i); if (peak != null) w = Math.Max(w, TextRenderer.MeasureText(peak.ValueText, UiFonts.Get(12), Size.Empty, TextFormatFlags.NoPadding).Width + pad);
                    }
                    int cap; if (ColumnCaps.TryGetValue(i, out cap)) w = Math.Min(w, cap);
                    if (i == InlineBarColumn) w = Math.Max(w, UiScale.Pixels(142)); if (i == flex) content = w; else { used += w; if (column.Width != w) column.Width = w; }
                }
                int rest = Math.Max(Math.Min(content, UiScale.Pixels(FlexMin)), ClientSize.Width - used); if (Columns[flex].Width != rest) Columns[flex].Width = rest;
            }
            finally { fitting = false; }
            int before = laidHeight; if (HeightFor(Width) != before) UiFlow.Reflow(this);
        }
        protected override void WndProc(ref Message m)
        {
            // 표 안에서 더 굴릴 것이 없으면 화면 전체를 굴린다.
            if (m.Msg == 0x20A && Items.Count <= maxRows)
            {
                Control p = Parent; while (p != null && !(p is UiPage)) p = p.Parent; var page = (UiPage)p;
                if (page != null) { int delta = (short)((long)m.WParam >> 16); page.AutoScrollPosition = new Point(0, -page.AutoScrollPosition.Y - delta * SystemInformation.MouseWheelScrollLines * UiScale.Pixels(16) / 120); return; }
            }
            base.WndProc(ref m);
        }
    }

    // 이름 · 막대 · 값 목록
    class UiBarList : UiPaint, IFlow
    {
        public class Item { public string Name, Value, Note; public double Ratio; }
        List<Item> items = new List<Item>();
        public UiBarList() { AccessibleRole = AccessibleRole.Table; }
        public int HeightFor(int width) { return Math.Max(1, items.Count) * S(44) + 1; }
        public void Set(IEnumerable<Item> next) { items = next.ToList(); AccessibleName = string.Join(", ", items.Select(i => i.Name + " " + i.Value)); UiFlow.Reflow(this); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; var c = Palette.Current; int h = S(44), name = Math.Min(S(170), Width / 4), value = S(90), note = Math.Min(S(260), Width / 3);
            using (var line = new Pen(c.RowLine, UiScale.Factor)) for (int i = 0; i < items.Count; i++)
                {
                    var it = items[i]; int y = i * h; g.SmoothingMode = SmoothingMode.None; g.DrawLine(line, 0, y, Width, y); g.SmoothingMode = SmoothingMode.AntiAlias;
                    UiType.One(g, it.Name, UiFonts.Get(14, true), new Rectangle(0, y, name, h), c.Text); int x = name + S(12), w = Width - x - value - note - S(24);
                    if (w > S(20)) UiBars.Draw(g, new RectangleF(x, y + (h - S(8)) / 2, w, S(8)), it.Ratio, c.Line);
                    UiType.One(g, it.Value, UiFonts.Get(14, true), new Rectangle(Width - note - S(12) - value, y, value, h), c.Text, TextFormatFlags.Right); UiType.One(g, it.Note, UiFonts.Get(13), new Rectangle(Width - note, y, note, h), c.Muted, TextFormatFlags.Right);
                }
        }
    }
}
