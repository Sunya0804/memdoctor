using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace MemDoctor
{
    class StripItem
    {
        public string Label = "", Big = "", Unit = "", Tip = "";
        public double Value;
        public Func<Color> Fill = () => Palette.Current.Segments[0];
        public bool Hatch, Rest;            // Hatch = 출처 불명 빗금, Rest = 남은 칸(옅은 바탕·보조 글자)
        public Action Click;
        // "6.80 GB" → 큰 숫자와 단위로 나눠 담는다
        public static StripItem Bytes(string label, long bytes, Func<Color> fill, string tip = "")
        {
            string text = bytes >= 1L << 30 ? Fmt.GB(bytes) : Fmt.Size(bytes); int space = text.LastIndexOf(' ');
            return new StripItem { Label = label, Value = Math.Max(0, bytes), Big = text.Substring(0, space), Unit = text.Substring(space + 1), Fill = fill, Tip = label + "  " + text + (tip.Length > 0 ? "\n" + tip : "") };
        }
        public static StripItem Unknown(long bytes, string tip) { var i = Bytes("출처 불명", bytes, () => Palette.Current.Segments[6], tip); i.Hatch = true; return i; }
        public static StripItem Free(string label, long bytes, string tip) { var i = Bytes(label, bytes, () => Palette.Current.Inset, tip); i.Rest = true; return i; }
    }

    // 가로 구획 막대: 진단·전체 구성·좀비 화면이 함께 쓴다
    class UiStrip : UiPaint, IFlow
    {
        List<StripItem> items = new List<StripItem>(); readonly List<RectangleF> rects = new List<RectangleF>(); int hover = -1; readonly ToolTip tip = new ToolTip { AutoPopDelay = 30000 };
        readonly int bar; public string StartText = "", EndText = "", TickText = ""; public double TickRatio = -1;
        public UiStrip(int barHeight = 88) { bar = barHeight; Height = HeightFor(0); AccessibleRole = AccessibleRole.Chart; }
        bool Axis { get { return StartText.Length + EndText.Length + TickText.Length > 0; } }
        public int HeightFor(int width) { return S(bar) + (Axis ? S(28) : 0); }
        public void Set(IEnumerable<StripItem> values) { items = values.Where(i => i.Value > 0).ToList(); hover = -1; AccessibleName = string.Join(", ", items.Select(i => i.Label + " " + i.Big + " " + i.Unit)); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; var c = Palette.Current; g.SmoothingMode = SmoothingMode.AntiAlias; rects.Clear(); int h = S(bar); double total = items.Sum(i => i.Value);
            var small = UiFonts.Get(13);
            if (total <= 0) { UiDrawing.Round(g, new RectangleF(0, 0, Width - 1, h - 1), S(8), c.Inset); UiType.One(g, "확인하는 중", small, new Rectangle(S(16), 0, Width - S(32), h), c.Muted); return; }
            var saved = g.Save(); using (var clip = Palette.Rounded(new RectangleF(0, 0, Width, h), S(8))) g.SetClip(clip, CombineMode.Intersect);
            float gap = 2 * UiScale.Factor, x = 0, room = Width - gap * (items.Count - 1); var label = UiFonts.Get(14, true); var big = UiFonts.Get(bar >= 120 ? 22 : bar < 80 ? 14 : 18, true); var unit = UiFonts.Get(13, true);
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i]; float w = i == items.Count - 1 ? Width - x : (float)(room * item.Value / total); var r = new RectangleF(x, 0, Math.Max(1, w), h); rects.Add(r); x += w + gap;
                Color fill = item.Fill(); if (hover == i && item.Click != null) fill = Palette.Blend(fill, Palette.Text, 0.08f);
                using (var b = new SolidBrush(fill)) g.FillRectangle(b, r);
                if (item.Hatch)
                {
                    var inner = g.Save(); g.SetClip(r, CombineMode.Intersect); float step = 16 * UiScale.Factor;
                    using (var p = new Pen(c.Hatch, step / 2 * 0.72f)) for (float hx = r.Left - h; hx < r.Right + h; hx += step) g.DrawLine(p, hx, h + 2, hx + h + 4, -2);
                    g.Restore(inner);
                }
                Color ink = item.Rest ? c.Muted : item.Hatch ? ThemePalette.InkOn(Palette.Blend(fill, c.Hatch, 0.5f)) : ThemePalette.InkOn(item.Fill());
                int pad = S(10), tx = (int)r.X + pad, tw = (int)r.Width - pad - S(4); if (tw < S(26)) continue;
                int numberWidth = UiType.Width(item.Big, big), unitWidth = UiType.Width(item.Unit, unit);
                var name = label; int labelWidth = UiType.Width(item.Label, name); if (labelWidth > tw) { name = UiFonts.Get(12, true); labelWidth = UiType.Width(item.Label, name); }
                if (labelWidth <= tw || tw >= S(38)) UiType.One(g, item.Label, name, new Rectangle(tx, S(bar >= 120 ? 12 : 10), tw, S(20)), ink);
                if (numberWidth > tw) continue;
                int line = UiType.Line(big, 1.3f), by = h - S(bar >= 120 ? 12 : 10) - line;
                UiType.One(g, item.Big, big, new Rectangle(tx, by, numberWidth + S(2), line), ink);
                if (numberWidth + S(4) + unitWidth <= tw) UiType.One(g, item.Unit, unit, new Rectangle(tx + numberWidth + S(4), by + S(2), unitWidth + S(2), line), ink);
            }
            g.Restore(saved);
            if (!Axis) return;
            int ay = h + S(7), ah = S(20); UiType.One(g, StartText, small, new Rectangle(0, ay, Width / 3, ah), c.Muted);
            int endWidth = UiType.Width(EndText, small); UiType.One(g, EndText, small, new Rectangle(Width - endWidth - 1, ay, endWidth + 1, ah), c.Muted);
            if (TickRatio >= 0 && TickRatio <= 1)
            {
                int tickX = (int)(Width * TickRatio), tickWidth = UiType.Width(TickText, small); using (var p = new Pen(c.Text, 2 * UiScale.Factor)) g.DrawLine(p, tickX, h, tickX, h + S(8));
                int left = Math.Max(S(24), Math.Min(Width - endWidth - S(14) - tickWidth, tickX - tickWidth / 2)); UiType.One(g, TickText, small, new Rectangle(left, ay, tickWidth + 1, ah), c.Muted);
            }
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e); int hit = e.Y > S(bar) ? -1 : rects.FindIndex(r => e.X >= r.Left && e.X < r.Right); if (hit == hover) return;
            hover = hit; Cursor = hit >= 0 && items[hit].Click != null ? Cursors.Hand : Cursors.Default; tip.SetToolTip(this, hit >= 0 ? items[hit].Tip : null); Invalidate();
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = -1; Invalidate(); }
        protected override void OnMouseClick(MouseEventArgs e) { base.OnMouseClick(e); if (e.Button == MouseButtons.Left && hover >= 0 && hover < items.Count && items[hover].Click != null) items[hover].Click(); }
        protected override void Dispose(bool disposing) { if (disposing) tip.Dispose(); base.Dispose(disposing); }
    }

    // 선 하나 + 옅은 면. 기준선·세로 눈금·빈 구간을 지원한다.
    class UiLineChart : UiPaint, IFlow
    {
        public List<KeyValuePair<DateTime, double>> Points = new List<KeyValuePair<DateTime, double>>();
        public DateTime From, To; public double Max = double.NaN, Min = 0; public double? Threshold; public string ThresholdText = "";
        public string[] Axis = new string[0]; public int VerticalGrid; public bool Warn; public TimeSpan Gap = TimeSpan.FromMinutes(10);
        public Func<double, string> Format = v => v.ToString("0.#"); public string Empty = "기록을 모으는 중"; readonly int plot; int hover = -1; readonly ToolTip tip = new ToolTip { AutoPopDelay = 30000 };
        public UiLineChart(int plotHeight = 150) { plot = plotHeight; Height = HeightFor(0); AccessibleRole = AccessibleRole.Chart; }
        int Bottom0 { get { return Axis.Length > 0 ? S(26) : 0; } }
        int Top0 { get { return Threshold.HasValue ? S(22) : 0; } }
        public int HeightFor(int width) { return S(plot) + Bottom0 + Top0; }
        double Ceiling { get { double top = double.IsNaN(Max) ? Points.Select(p => p.Value).DefaultIfEmpty(1).Max() * 1.15 : Max; return Math.Max(top, Min + 1e-9); } }
        RectangleF Plot { get { return new RectangleF(0, Top0, Width - 1, Math.Max(1, Height - Bottom0 - Top0)); } }
        PointF At(KeyValuePair<DateTime, double> p, RectangleF r, double top) { double span = Math.Max(1, (To - From).TotalMilliseconds), v = Math.Max(Min, Math.Min(top, p.Value)); return new PointF(r.Left + (float)((p.Key - From).TotalMilliseconds / span) * r.Width, r.Bottom - (float)((v - Min) / (top - Min)) * r.Height); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; var c = Palette.Current; g.SmoothingMode = SmoothingMode.AntiAlias; var r = Plot; var small = UiFonts.Get(13); double top = Ceiling; Color ink = Warn ? c.Warn : c.Line;
            if (VerticalGrid > 0) using (var p = new Pen(c.RowLine, UiScale.Factor)) for (int i = 0; i <= VerticalGrid; i++) { float x = r.Left + r.Width * i / VerticalGrid; g.DrawLine(p, x, r.Top, x, r.Bottom); }
            if (Points.Count < 2) UiType.One(g, Empty, small, Rectangle.Round(new RectangleF(r.X + S(8), r.Y, r.Width - S(16), r.Height)), c.Muted);
            else
            {
                int start = 0;
                for (int i = 1; i <= Points.Count; i++)
                {
                    if (i < Points.Count && Points[i].Key - Points[i - 1].Key <= Gap) continue;
                    if (i - start > 1)
                    {
                        var line = Points.GetRange(start, i - start).Select(p => At(p, r, top)).ToArray();
                        using (var area = new GraphicsPath()) { area.AddLines(line); area.AddLine(line[line.Length - 1].X, r.Bottom, line[0].X, r.Bottom); area.CloseFigure(); using (var b = new SolidBrush(Color.FromArgb(36, ink))) g.FillPath(b, area); }
                        using (var p = new Pen(ink, 1.8f * UiScale.Factor) { LineJoin = LineJoin.Round }) g.DrawLines(p, line);
                    }
                    start = i;
                }
                if (hover >= 0 && hover < Points.Count) { var dot = At(Points[hover], r, top); using (var b = new SolidBrush(ink)) g.FillEllipse(b, dot.X - S(3), dot.Y - S(3), S(6), S(6)); }
            }
            if (Threshold.HasValue)
            {
                float y = r.Bottom - (float)((Math.Min(top, Threshold.Value) - Min) / (top - Min)) * r.Height; using (var p = new Pen(c.WarnText, UiScale.Factor) { DashStyle = DashStyle.Dash }) g.DrawLine(p, r.Left, y, r.Right, y);
                UiType.One(g, ThresholdText, small, new Rectangle(0, (int)y - S(21), Width, S(19)), c.WarnText);
            }
            for (int i = 0; i < Axis.Length; i++) { int w = UiType.Width(Axis[i], small) + 1, x = i == 0 ? 0 : i == Axis.Length - 1 ? Width - w : (int)(r.Width * i / (Axis.Length - 1)) - w / 2; UiType.One(g, Axis[i], small, new Rectangle(x, Height - S(20), w, S(20)), c.Muted); }
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e); if (Points.Count < 2) return; var r = Plot; double top = Ceiling; int best = 0; float near = float.MaxValue;
            for (int i = 0; i < Points.Count; i++) { float d = Math.Abs(At(Points[i], r, top).X - e.X); if (d < near) { near = d; best = i; } }
            if (near > S(24)) best = -1; if (best == hover) return; hover = best;
            tip.SetToolTip(this, best < 0 ? null : Points[best].Key.ToString((To - From).TotalHours > 24 ? "M월 d일 HH:mm" : (To - From).TotalMinutes < 5 ? "HH:mm:ss" : "HH:mm") + "  " + Format(Points[best].Value)); Invalidate();
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = -1; tip.SetToolTip(this, null); Invalidate(); }
        protected override void Dispose(bool disposing) { if (disposing) tip.Dispose(); base.Dispose(disposing); }
    }

    // 이름–값 줄 목록 (구분선 포함)
    class UiFacts : UiPaint, IFlow
    {
        List<KeyValuePair<string, string>> rows = new List<KeyValuePair<string, string>>();
        public UiFacts() { AccessibleRole = AccessibleRole.Table; }
        const int RowPx = 41;
        public int HeightFor(int width) { return rows.Count * S(RowPx) + 1; }
        public void Set(params string[] pairs)
        {
            var next = new List<KeyValuePair<string, string>>(); for (int i = 0; i + 1 < pairs.Length; i += 2) next.Add(new KeyValuePair<string, string>(pairs[i], pairs[i + 1]));
            if (next.SequenceEqual(rows)) return; bool reflow = next.Count != rows.Count; rows = next; AccessibleName = string.Join(", ", rows.Select(r => r.Key + " " + r.Value)); if (reflow) UiFlow.Reflow(this); Invalidate();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            int h = S(RowPx); var name = UiFonts.Get(14); var value = UiFonts.Get(14, true);
            using (var p = new Pen(Palette.Current.RowLine, UiScale.Factor)) for (int i = 0; i < rows.Count; i++)
                {
                    g(e).DrawLine(p, 0, i * h, Width, i * h); int nameWidth = Math.Min((int)(Width * .55), UiType.Width(rows[i].Key, name) + S(2));
                    UiType.One(g(e), rows[i].Key, name, new Rectangle(0, i * h, nameWidth, h), Palette.Muted); UiType.One(g(e), rows[i].Value, value, new Rectangle(nameWidth + S(12), i * h, Width - nameWidth - S(12), h), Palette.Text, TextFormatFlags.Right);
                }
        }
        static Graphics g(PaintEventArgs e) { return e.Graphics; }
    }

    // 작은 가로 막대 (표·목록)
    static class UiBars
    {
        public static void Draw(Graphics g, RectangleF r, double ratio, Color fill)
        {
            float radius = Math.Min(2 * UiScale.Factor, r.Height / 2); UiDrawing.Round(g, r, radius, Palette.HighContrast ? Palette.Current.Chip : Palette.Current.Inset);
            float w = (float)(r.Width * Math.Max(0, Math.Min(1, ratio))); if (w >= 1) UiDrawing.Round(g, new RectangleF(r.X, r.Y, w, r.Height), Math.Min(radius, w / 2), fill);
        }
        // 주의 삼각형
        public static void Warning(Graphics g, Rectangle r, int level)
        {
            var c = Palette.Current; Color fill = level == 2 ? c.Bad : level == 1 ? c.Warn : c.Muted; g.SmoothingMode = SmoothingMode.AntiAlias;
            if (level == 0) { using (var p = new Pen(fill, 1.4f * UiScale.Factor)) { g.DrawEllipse(p, r.X + 1, r.Y + 1, r.Width - 3, r.Height - 3); float ix = r.X + r.Width / 2f - .5f; g.DrawLine(p, ix, r.Y + r.Height * .45f, ix, r.Y + r.Height * .72f); g.DrawLine(p, ix, r.Y + r.Height * .26f, ix, r.Y + r.Height * .33f); } return; }
            using (var b = new SolidBrush(fill)) g.FillPolygon(b, new[] { new PointF(r.X + r.Width / 2f, r.Y), new PointF(r.Right, r.Bottom - 1), new PointF(r.X, r.Bottom - 1) });
            using (var p = new Pen(ThemePalette.InkOn(fill), 1.5f * UiScale.Factor)) { float ix = r.X + r.Width / 2f; g.DrawLine(p, ix, r.Y + r.Height * .36f, ix, r.Y + r.Height * .66f); g.DrawLine(p, ix, r.Y + r.Height * .76f, ix, r.Y + r.Height * .86f); }
        }
    }
}
