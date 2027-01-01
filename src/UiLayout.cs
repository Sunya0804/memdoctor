using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace MemDoctor
{
    // 너비를 받아 높이를 정하는 화면 부품. UiPage가 위에서 아래로 한 번에 배치하므로 AutoSize가 서로 되먹임되지 않는다.
    interface IFlow { int HeightFor(int width); }

    static class UiFlow
    {
        public static int Height(Control c, int width)
        {
            var flow = c as IFlow;
            if (flow != null) return flow.HeightFor(width);
            return c.AutoSize ? c.GetPreferredSize(new Size(width, 0)).Height : c.Height;
        }
        // 글자나 항목 수가 바뀌어 높이가 달라질 수 있을 때 부른다.
        public static void Reflow(Control c)
        {
            var between = new List<Control>(); // 겉 크기가 그대로여도 안쪽 부품의 자리는 바뀔 수 있다
            for (var p = c.Parent; p != null; p = p.Parent) { if (p is UiPage) { ((UiPage)p).QueueLayout(between); return; } between.Add(p); }
            if (c.Parent != null) c.Parent.PerformLayout();
        }
    }

    // 한글을 낱말 단위로 줄바꿈하고 줄 간격을 시안에 맞추는 글자 그리기.
    static class UiType
    {
        static readonly Dictionary<string, List<string>> cache = new Dictionary<string, List<string>>();
        // NoPadding은 장치를 함께 넘길 때만 지켜진다. 화면 스레드에서만 쓴다.
        static readonly Graphics ruler = Graphics.FromHwnd(IntPtr.Zero);
        public static int Width(string text, Font font) { return TextRenderer.MeasureText(ruler, text ?? "", font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width; }
        public static List<string> Wrap(string text, Font font, int width)
        {
            text = text ?? ""; width = Math.Max(1, width);
            string key = font.Size + "/" + font.Bold + "/" + width + "/" + text;
            List<string> lines;
            if (cache.TryGetValue(key, out lines)) return lines;
            if (cache.Count > 600) cache.Clear();
            lines = new List<string>();
            foreach (string paragraph in text.Replace("\r", "").Split('\n'))
            {
                string line = "";
                foreach (string word in paragraph.Split(' '))
                {
                    string next = line.Length == 0 ? word : line + " " + word;
                    if (line.Length > 0 && Width(next, font) > width) { lines.Add(line); line = word; } else line = next;
                    // 띄어쓰기 없는 긴 경로는 글자 단위로 나눈다.
                    while (line.Length > 1 && Width(line, font) > width)
                    {
                        int low = 1, high = line.Length - 1;
                        while (low < high) { int mid = (low + high + 1) / 2; if (Width(line.Substring(0, mid), font) <= width) low = mid; else high = mid - 1; }
                        lines.Add(line.Substring(0, low)); line = line.Substring(low);
                    }
                }
                lines.Add(line);
            }
            cache[key] = lines;
            return lines;
        }
        public static int Line(Font font, float ratio = 1.3f) { return (int)Math.Ceiling(font.SizeInPoints * UiScale.Dpi / 72f * ratio); }
        public static int Height(string text, Font font, int width, float ratio = 1.45f) { return string.IsNullOrEmpty(text) ? 0 : Wrap(text, font, width).Count * Line(font, ratio); }
        public static void Draw(Graphics g, string text, Font font, Rectangle r, Color ink, float ratio = 1.45f)
        {
            if (string.IsNullOrEmpty(text)) return;
            int step = Line(font, ratio), y = r.Y;
            foreach (string line in Wrap(text, font, r.Width)) { One(g, line, font, new Rectangle(r.X, y, r.Width, step), ink); y += step; }
        }
        // 한 줄: 넘치면 말줄임표
        public static void One(Graphics g, string text, Font font, Rectangle r, Color ink, TextFormatFlags align = TextFormatFlags.Left)
        {
            if (r.Width > 0 && r.Height > 0) TextRenderer.DrawText(g, text, font, r, ink, align | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
        }
    }

    // 직접 그리는 부품의 바탕: 부모 색으로 지우고 화면 캡처(WM_PRINT)에서도 같게 그린다.
    abstract class UiPaint : Control
    {
        protected UiPaint() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); TabStop = false; }
        protected static int S(int v) { return UiScale.Pixels(v); }
        protected Color Ground { get { return Parent == null ? Palette.Surface : Parent.BackColor; } }
        protected override void OnPaintBackground(PaintEventArgs e) { e.Graphics.Clear(Ground); }
    }

    // 여러 줄 글자
    class UiText : UiPaint, IFlow
    {
        public Func<Color> Ink = () => Palette.Text;
        public float Ratio = 1.45f;
        public int MaxWidth;
        public UiText(string text, float px = 14, bool bold = false) { Font = UiFonts.Get(px, bold); Text = text; Height = S(20); }
        public static UiText Muted(string text, float px = 14) { return new UiText(text, px) { Ink = () => Palette.Muted }; }
        int Limit(int width) { return MaxWidth > 0 ? Math.Min(width, S(MaxWidth)) : width; }
        public int HeightFor(int width) { return UiType.Height(Text, Font, Limit(width), Ratio); }
        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); UiFlow.Reflow(this); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e) { UiType.Draw(e.Graphics, Text, Font, new Rectangle(0, 0, Limit(Width), Height), Ink(), Ratio); }
    }

    // 구역 제목(18px)과 오른쪽 보조 글자
    class UiHead : UiPaint, IFlow
    {
        string note = "";
        public string Note { get { return note; } set { value = value ?? ""; if (note == value) return; note = value; Invalidate(); } }
        public bool RuleBelow;
        public UiHead(string text, string note = "") { Font = UiFonts.Get(18, true); Text = text; this.note = note; Height = S(36); }
        public int HeightFor(int width) { return S(RuleBelow ? 38 : 36); }
        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var small = UiFonts.Get(13); int h = S(26), noteWidth = Math.Min(Width / 2, UiType.Width(note, small) + S(2));
            UiType.One(e.Graphics, Text, Font, new Rectangle(0, 0, Width - noteWidth - S(12), h), Palette.Text);
            UiType.One(e.Graphics, note, small, new Rectangle(Width - noteWidth, S(1), noteWidth, h), Palette.Muted, TextFormatFlags.Right);
            if (RuleBelow) using (var p = new Pen(Palette.Current.RowLine, UiScale.Factor)) e.Graphics.DrawLine(p, 0, Height - 1, Width, Height - 1);
        }
    }

    // 세로로 쌓기. 간격은 각 부품의 Margin.Top/Bottom.
    class UiStack : Panel, IFlow
    {
        public Func<Color> Fill;            // 지정하면 둥근 바탕 (정리 카드·안내 상자)
        public UiStack(params Control[] children) { DoubleBuffered = true; ResizeRedraw = true; Margin = Padding.Empty; Controls.AddRange(children); }
        static int Gap(int v) { return v; }
        public int HeightFor(int width)
        {
            int inner = Math.Max(1, width - Padding.Horizontal), y = Padding.Vertical;
            foreach (Control c in Controls) if (c.Visible) y += Gap(c.Margin.Top) + UiFlow.Height(c, ChildWidth(c, inner)) + Gap(c.Margin.Bottom);
            return y;
        }
        static bool Natural(Control c) { return c.AutoSize && !(c is IFlow); }
        static int ChildWidth(Control c, int inner) { return Natural(c) ? Math.Min(inner, c.GetPreferredSize(new Size(inner, 0)).Width) : inner; }
        protected override void OnLayout(LayoutEventArgs e)
        {
            int inner = Math.Max(1, Width - Padding.Horizontal), y = Padding.Top;
            foreach (Control c in Controls)
            {
                if (!c.Visible) continue;
                int w = ChildWidth(c, inner), h = UiFlow.Height(c, w);
                y += Gap(c.Margin.Top); c.SetBounds(Padding.Left, y, w, h); y += h + Gap(c.Margin.Bottom);
            }
        }
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (Fill == null) { base.OnPaintBackground(e); return; }
            e.Graphics.Clear(Parent == null ? Palette.Surface : Parent.BackColor); e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            UiDrawing.Round(e.Graphics, new RectangleF(0, 0, Width - 1, Height - 1), S(8), Fill(), Palette.HighContrast ? (Color?)Palette.Border : null, UiScale.Factor);
        }
        static int S(int v) { return UiScale.Pixels(v); }
        // 옅은 회색 안내 상자
        public static UiStack Card(params Control[] children) { var c = new UiStack(children) { Padding = new Padding(S(20)), Fill = () => Palette.Current.Inset }; c.BackColor = Palette.Current.Inset; return c; }
    }

    // 넓으면 두 단, 좁으면 위아래
    class UiColumns : Panel, IFlow
    {
        readonly Control left, right; readonly float share; readonly int breakAt, gap;
        public UiColumns(Control left, Control right, float share = 0.618f, int breakAt = 800, int gap = 48)
        { this.left = left; this.right = right; this.share = share; this.breakAt = breakAt; this.gap = gap; DoubleBuffered = true; Margin = Padding.Empty; Controls.Add(left); Controls.Add(right); }
        int Gap { get { return UiScale.Pixels(gap); } }
        bool Two(int width) { return width >= UiScale.Pixels(breakAt) && right.Visible; }
        int LeftWidth(int width) { return (int)((width - Gap) * share); }
        public int HeightFor(int width)
        {
            if (Two(width)) { int l = LeftWidth(width); return Math.Max(UiFlow.Height(left, l), UiFlow.Height(right, width - Gap - l)); }
            return UiFlow.Height(left, width) + (right.Visible ? UiScale.Pixels(32) + UiFlow.Height(right, width) : 0);
        }
        protected override void OnLayout(LayoutEventArgs e)
        {
            if (Two(Width)) { int l = LeftWidth(Width), r = Width - Gap - l; left.SetBounds(0, 0, l, UiFlow.Height(left, l)); right.SetBounds(l + Gap, 0, r, UiFlow.Height(right, r)); return; }
            int h = UiFlow.Height(left, Width); left.SetBounds(0, 0, Width, h); if (right.Visible) right.SetBounds(0, h + UiScale.Pixels(32), Width, UiFlow.Height(right, Width));
        }
    }

    // 화면 제목·설명과 오른쪽 단추
    class UiPageHeader : Panel, IFlow
    {
        string title = "", subtitle = "";
        public readonly FlowLayoutPanel Actions = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = Padding.Empty };
        public UiPageHeader() { DoubleBuffered = true; ResizeRedraw = true; Margin = Padding.Empty; Controls.Add(Actions); AccessibleRole = AccessibleRole.StaticText; }
        public string Title { get { return title; } set { Change(ref title, value); AccessibleName = title; } }
        public string Subtitle { get { return subtitle; } set { Change(ref subtitle, value); AccessibleDescription = subtitle; } }
        void Change(ref string field, string value) { value = value ?? ""; if (field == value) return; field = value; UiFlow.Reflow(this); Invalidate(); }
        static int S(int v) { return UiScale.Pixels(v); }
        bool Narrow(int width) { return width < S(720); }
        Font TitleFont(int width) { return UiFonts.Get(Narrow(width) ? 26 : 32, true); }
        Size ActionSize { get { return Actions.Controls.Count == 0 ? Size.Empty : Actions.GetPreferredSize(Size.Empty); } }
        bool Below(int width) { return ActionSize.Width > 0 && width - ActionSize.Width - S(24) < S(340); }
        int TextWidth(int width) { var a = ActionSize; return Math.Max(1, a.Width == 0 || Below(width) ? width : width - a.Width - S(24)); }
        int TextHeight(int width)
        {
            int w = TextWidth(width), h = UiType.Height(title, TitleFont(width), w, 1.25f);
            if (subtitle.Length > 0) h += S(6) + UiType.Height(subtitle, UiFonts.Get(15), Math.Min(w, S(660)), 1.5f);
            return h;
        }
        public int HeightFor(int width) { int h = TextHeight(width); return Below(width) ? h + S(14) + ActionSize.Height : Math.Max(h, ActionSize.Height); }
        protected override void OnLayout(LayoutEventArgs e)
        {
            var a = ActionSize; Actions.Visible = a.Width > 0;
            if (a.Width > 0) Actions.SetBounds(Below(Width) ? 0 : Width - a.Width, Height - a.Height, a.Width, a.Height);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            int w = TextWidth(Width); var font = TitleFont(Width); int h = UiType.Height(title, font, w, 1.25f);
            UiType.Draw(e.Graphics, title, font, new Rectangle(-S(1), 0, w, h), Palette.Text, 1.25f);
            UiType.Draw(e.Graphics, subtitle, UiFonts.Get(15), new Rectangle(0, h + S(6), Math.Min(w, S(660)), Height), Palette.Muted, 1.5f);
        }
        public UiButton AddAction(string text, EventHandler click, bool primary = false)
        {
            var b = new UiButton { Text = text, Primary = primary, Font = UiFonts.Get(14, true), DesignHeight = 36, AutoSize = true, Margin = new Padding(Actions.Controls.Count == 0 ? 0 : S(8), 0, 0, 0) };
            b.Click += click; Actions.Controls.Add(b); return b;
        }
    }

    // 밑줄 탭. 화면 ID로 이동만 알리고 내용은 MainForm이 바꾼다.
    class UiTabs : UiPaint, IFlow
    {
        readonly List<string> ids = new List<string>(), titles = new List<string>(); readonly List<int> dots = new List<int>();
        readonly List<Rectangle> rects = new List<Rectangle>(); string selected = ""; int hover = -1;
        public event Action<string> Navigate;
        public UiTabs() { TabStop = true; SetStyle(ControlStyles.Selectable, true); Font = UiFonts.Get(15, true); AccessibleRole = AccessibleRole.PageTabList; Height = S(40); }
        public int Count { get { return ids.Count; } }
        public int HeightFor(int width) { return ids.Count < 2 ? 0 : S(40); }
        public void Set(IEnumerable<KeyValuePair<string, string>> tabs, string selected) { ids.Clear(); titles.Clear(); dots.Clear(); foreach (var t in tabs) { ids.Add(t.Key); titles.Add(t.Value); dots.Add(0); } this.selected = selected; AccessibleName = string.Join(", ", titles); Invalidate(); }
        public void SetTitle(string id, string title) { int i = ids.IndexOf(id); if (i >= 0 && titles[i] != title) { titles[i] = title; Invalidate(); } }
        public void SetLevel(string id, int level) { int i = ids.IndexOf(id); if (i >= 0 && dots[i] != level) { dots[i] = level; Invalidate(); } }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; rects.Clear(); if (ids.Count < 2) return;
            using (var p = new Pen(Palette.Current.RowLine, UiScale.Factor)) g.DrawLine(p, 0, Height - 1, Width, Height - 1);
            var regular = UiFonts.Get(15); int gap = S(24), total = titles.Sum(t => UiType.Width(t, Font)) + gap * (ids.Count - 1); if (total > Width) gap = Math.Max(S(10), gap - (total - Width) / Math.Max(1, ids.Count - 1) - 1);
            int x = 0;
            for (int i = 0; i < ids.Count; i++)
            {
                bool on = ids[i] == selected; int w = UiType.Width(titles[i], Font);
                var r = new Rectangle(x, 0, w + S(2), Height); rects.Add(r);
                UiType.One(g, titles[i], on ? Font : regular, new Rectangle(x, 0, w + S(2), Height - S(8)), on || hover == i ? Palette.Text : Palette.Muted);
                if (on) using (var b = new SolidBrush(Palette.HighContrast ? Palette.Accent : Palette.Text)) g.FillRectangle(b, x, Height - S(2), w, S(2));
                if (dots[i] > 0) using (var b = new SolidBrush(Palette.ForLevel(dots[i]))) g.FillEllipse(b, x + w + S(3), S(8), S(5), S(5));
                if (Focused && ShowFocusCues && on) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(r, S(3), -S(3)));
                x += w + gap;
            }
        }
        int Hit(Point p) { return rects.FindIndex(r => r.Contains(p)); }
        void Go(int i) { if (i >= 0 && i < ids.Count && ids[i] != selected && Navigate != null) Navigate(ids[i]); }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); int h = Hit(e.Location); if (h != hover) { hover = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); } }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = -1; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) { Focus(); Go(Hit(e.Location)); } }
        protected override bool IsInputKey(Keys k) { return k == Keys.Left || k == Keys.Right || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Right) { Go(ids.IndexOf(selected) + (e.KeyCode == Keys.Left ? -1 : 1)); e.Handled = true; } }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    }

    // 화면 한 장: 제목 → 탭 → 내용. fill=false면 전체가 함께 스크롤되고, true면 내용(표)이 남은 높이를 채운다.
    class UiPage : Panel
    {
        public readonly string Id; public readonly UiPageHeader Header = new UiPageHeader(); public readonly UiTabs Tabs = new UiTabs(); public readonly Control Content;
        readonly bool fill; bool queued, arranging; readonly HashSet<Control> stale = new HashSet<Control>();
        public UiPage(string id, Control content, bool fill = false, string title = "", string subtitle = "")
        {
            Id = id; Content = content; this.fill = fill; DoubleBuffered = true; BackColor = Palette.Surface; AutoScroll = !fill; Header.Title = title; Header.Subtitle = subtitle;
            content.Dock = DockStyle.None; content.Visible = true; Controls.Add(Header); Controls.Add(Tabs); Controls.Add(content);
        }
        static int S(int v) { return UiScale.Pixels(v); }
        public int Side { get { return Width < S(900) ? S(28) : S(40); } }
        public void QueueLayout(IEnumerable<Control> changed = null)
        {
            if (changed != null) stale.UnionWith(changed);
            if (queued || arranging || IsDisposed) return;
            if (!IsHandleCreated) { PerformLayout(); return; }
            queued = true; BeginInvoke((Action)(() => { queued = false; if (IsDisposed || !Visible) return; PerformLayout(); var list = stale.ToArray(); stale.Clear(); foreach (var c in list) if (!c.IsDisposed) c.PerformLayout(); }));
        }
        protected override void OnLayout(LayoutEventArgs e)
        {
            if (arranging || Header == null || Content == null || !Visible || Width < 2 || Height < 2) return; arranging = true;
            try
            {
                int side = Side, w = Math.Max(1, Width - side * 2), top = S(20), y = top; Point at = fill ? Point.Empty : AutoScrollPosition;
                int h = Header.HeightFor(w); Header.SetBounds(side + at.X, y + at.Y, w, h); y += h + S(24);
                h = Tabs.HeightFor(w); Tabs.Visible = h > 0; if (h > 0) { y -= S(6); Tabs.SetBounds(side + at.X, y + at.Y, w, h); y += h + S(24); }
                if (fill) { Content.SetBounds(side, y, w, Math.Max(S(160), Height - y - S(20))); return; }
                h = UiFlow.Height(Content, w); Content.SetBounds(side + at.X, y + at.Y, w, h); y += h + S(36);
                var min = new Size(0, y); if (AutoScrollMinSize != min) AutoScrollMinSize = min;
                base.OnLayout(e);
            }
            finally { arranging = false; }
        }
        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (Visible) QueueLayout(); }
        // 포커스가 옮겨질 때 화면이 튀지 않게, 이미 보이는 부품이면 그대로 둔다.
        protected override Point ScrollToControl(Control c)
        {
            var r = RectangleToClient(c.Parent == null ? c.Bounds : c.Parent.RectangleToScreen(c.Bounds));
            return r.Height > ClientSize.Height || (r.Top >= 0 && r.Bottom <= ClientSize.Height) ? AutoScrollPosition : base.ScrollToControl(c);
        }
    }

    // 본문 판: 창 바탕 위에 왼쪽 위 모서리만 둥근 흰 판
    class UiMainPanel : Panel
    {
        public UiMainPanel() { Dock = DockStyle.Fill; DoubleBuffered = true; ResizeRedraw = true; Padding = new Padding(UiScale.Pixels(1), UiScale.Pixels(12), 0, 0); BackColor = Palette.Surface; }
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            var g = e.Graphics; g.Clear(Palette.Sidebar); g.SmoothingMode = SmoothingMode.AntiAlias; float d = 24 * UiScale.Factor;
            using (var path = new GraphicsPath())
            {
                path.AddArc(0, 0, d, d, 180, 90); path.AddLine(d / 2, 0, Width + 2, 0); path.AddLine(Width + 2, 0, Width + 2, Height + 2); path.AddLine(Width + 2, Height + 2, 0, Height + 2); path.CloseFigure();
                using (var b = new SolidBrush(Palette.Surface)) g.FillPath(b, path);
                if (Palette.HighContrast || Palette.Sidebar == Palette.Surface) using (var p = new Pen(Palette.Border, UiScale.Factor)) g.DrawPath(p, path);
            }
        }
    }
}
