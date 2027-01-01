using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MemDoctor
{
    // 표의 열 하나. 너비는 96DPI 기준 px, Grow가 있는 열이 남는 너비를 나눠 갖는다.
    class UiColumn<T>
    {
        public string Title = ""; public int Width = 80, From; public float Grow; public bool Right, SubBelow;
        public bool On = true;                       // 사용자가 켜고 끄는 열. From은 표가 이 너비보다 좁으면 숨긴다는 뜻이다.
        public Func<T, string> Text = r => "", Sub; public Func<T, bool> Bold; public Func<T, Color?> Ink; public Func<T, Color> Swatch;
        public Func<T, double> Bar; public Func<T, Color> BarInk; public Action<Graphics, Rectangle, T> Paint;
    }

    // 기본 머리글은 글자 높이에 붙어 있어 시안의 여백을 줄 수 없다. 배치를 물을 때 높이만 바꿔 답한다.
    class TallHeader : NativeWindow
    {
        [StructLayout(LayoutKind.Sequential)] struct HeaderLayout { public IntPtr Rect, Position; }
        [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr window, int message, IntPtr w, IntPtr l);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] public static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] public static extern int SetWindowLong(IntPtr window, int index, int value);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, int flags);
        public int Height;
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m); if (m.Msg != 0x1205 || m.LParam == IntPtr.Zero) return;
            var layout = (HeaderLayout)Marshal.PtrToStructure(m.LParam, typeof(HeaderLayout));
            Marshal.WriteInt32(layout.Position, IntPtr.Size * 2 + 12, Height); Marshal.WriteInt32(layout.Rect, 4, Height);
        }
    }

    // B안 표: 굵은 머리글, 행 구분선, 막대·색 점·두 줄 칸. 행을 고쳐 쓰므로 새로 고침 뒤에도 선택과 스크롤이 남는다.
    // 흐르는 화면에서는 IFlow로 전체 높이를 차지하고, 채우는 화면에서는 안에서 스크롤한다.
    class UiTable<T> : UiListView, IFlow where T : class
    {
        const int Pad = 12, HeaderPx = 38;
        readonly List<UiColumn<T>> columns = new List<UiColumn<T>>(); readonly Dictionary<string, ListViewItem> rows = new Dictionary<string, ListViewItem>();
        readonly TallHeader header = new TallHeader(); readonly Func<T, string> key; readonly int rowPx; readonly ImageList sizer = new ImageList(); bool fitting, dragged; public bool Overflow;            // 열을 많이 켜면 줄이지 않고 가로로 스크롤한다
        int fittedWidth = -1; string fittedSet = "";
        public string Empty = ""; public Func<T, int, string> Tip;
        public event Action<T, int> CellClicked; public event Action<T> Activated; public event Action SpacePressed;
        static int S(int v) { return UiScale.Pixels(v); }
        public UiTable(Func<T, string> key, int rowHeight, params UiColumn<T>[] list)
        {
            this.key = key; rowPx = rowHeight; Font = UiFonts.Get(13); BorderStyle = BorderStyle.None; MultiSelect = false; ShowItemToolTips = false; Margin = Padding.Empty; HeaderStyle = ColumnHeaderStyle.Nonclickable;
            sizer.ImageSize = new Size(1, Math.Min(256, S(rowHeight) - 1)); SmallImageList = sizer; CellTip = TipAt; SetColumns(list);
        }
        bool moving; // 새로고침이 행을 옮기는 동안에는 화면이 고른 행을 따라가지 않는다
        public IList<UiColumn<T>> Specs { get { return columns; } }
        public T Selected { get { return SelectedItems.Count == 0 ? null : (T)SelectedItems[0].Tag; } }
        public bool Flows { get { return Dock == DockStyle.None && Parent is UiStack; } }
        int HeaderHeight { get { return HeaderStyle == ColumnHeaderStyle.None ? 0 : S(HeaderPx); } }
        int RowPixels { get { return IsHandleCreated && Items.Count > 0 ? Math.Max(1, GetItemRect(0).Height) : S(rowPx); } }
        public int HeightFor(int width) { return HeaderHeight + Math.Max(Items.Count == 0 && Empty.Length > 0 ? 1 : 0, Items.Count) * RowPixels + S(2); }

        public void SetColumns(params UiColumn<T>[] list)
        {
            BeginUpdate(); Items.Clear(); rows.Clear(); for (int i = 0; i < Columns.Count; i++) if (ColumnHidden(i)) SetColumnVisible(i, true); // 숨긴 열 기록을 비운다
            Columns.Clear(); columns.Clear(); columns.AddRange(list);
            foreach (var c in list) Columns.Add(c.Title, S(c.Width), c.Right ? HorizontalAlignment.Right : HorizontalAlignment.Left);
            fittedWidth = -1; EndUpdate(); Fit();
        }
        // 순서는 정렬 규칙(ListViewItemSorter)이 있으면 그것을, 없으면 받은 순서를 따른다.
        public void SetRows(IEnumerable<T> values)
        {
            var sorter = ListViewItemSorter; int count = Items.Count, index = 0; var seen = new HashSet<string>(); BeginUpdate();
            try
            {
                if (sorter != null) ListViewItemSorter = null;
                foreach (T value in values)
                {
                    string id = key(value); if (!seen.Add(id)) continue; ListViewItem item; var cells = columns.Select(c => Plain(c, value)).ToArray();
                    if (!rows.TryGetValue(id, out item)) { item = new ListViewItem(cells) { Name = id, Tag = value }; rows.Add(id, item); if (sorter == null) Items.Insert(index, item); else Items.Add(item); }
                    else
                    {
                        item.Tag = value; for (int i = 0; i < cells.Length; i++) if (item.SubItems[i].Text != cells[i]) item.SubItems[i].Text = cells[i];
                        if (sorter == null && item.Index != index) { bool on = item.Selected, focus = item.Focused; moving = true; try { Items.Remove(item); Items.Insert(index, item); item.Selected = on; item.Focused = focus; } finally { moving = false; } }
                    }
                    index++;
                }
                foreach (string id in rows.Keys.Where(k => !seen.Contains(k)).ToList()) { Items.Remove(rows[id]); rows.Remove(id); }
                if (sorter != null) ListViewItemSorter = sorter;
            }
            finally { EndUpdate(); }
            if (count != Items.Count && Flows) UiFlow.Reflow(this); Invalidate();
        }
        public bool Select(string id) { ListViewItem item; if (!rows.TryGetValue(id, out item)) return false; SelectedItems.Clear(); item.Selected = true; item.Focused = true; item.EnsureVisible(); return true; }
        static string Plain(UiColumn<T> c, T row) { string text = c.Text(row) ?? "", sub = c.Sub == null ? "" : c.Sub(row) ?? ""; return sub.Length == 0 ? text : text + ", " + sub; }

        // 너비는 표 크기나 보이는 열이 바뀔 때만 다시 나눈다. 사용자가 끌어서 바꾼 너비는 그대로 둔다.
        public void Fit()
        {
            int width = Flows ? Width : ClientSize.Width; if (fitting || columns.Count == 0 || columns.Count != Columns.Count || width < 2 || RecreatingHandle) return;
            var shown = columns.Where(c => c.On && width >= S(c.From)).ToList(); string set = string.Join(",", shown.Select(c => columns.IndexOf(c)));
            if (width == fittedWidth && set == fittedSet) return; fitting = true; dragged = false; int extra = width - shown.Sum(c => S(c.Width));
            try
            {
                fittedWidth = width; fittedSet = set; int fixedWidth = shown.Sum(c => S(c.Width)), used = 0; float grow = shown.Sum(c => c.Grow); var last = shown.LastOrDefault();
                for (int i = 0; i < columns.Count; i++) SetColumnVisible(i, shown.Contains(columns[i]));
                var targets = new List<KeyValuePair<ColumnHeader, int>>();
                foreach (var c in shown)
                {
                    int w = extra < 0 && Overflow ? S(c.Width) : extra < 0 ? S(c.Width) * width / fixedWidth : S(c.Width) + (grow > 0 ? (int)(extra * c.Grow / grow) : 0);
                    if (c == last && (extra >= 0 || !Overflow)) w = width - used; used += w; targets.Add(new KeyValuePair<ColumnHeader, int>(Columns[columns.IndexOf(c)], w));
                }
                // 좁아지는 열부터 바꿔야 가로 스크롤 막대가 잠깐 나타나지 않는다.
                foreach (var t in targets.OrderBy(t => t.Value - t.Key.Width)) if (t.Key.Width != t.Value) t.Key.Width = t.Value;
            }
            finally { fitting = false; }
            if (extra < 0 && Overflow) { dragged = true; if (IsHandleCreated) TallHeader.SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, 0x37); }
        }
        protected override void OnColumnWidthChanged(ColumnWidthChangedEventArgs e) { base.OnColumnWidthChanged(e); if (!fitting && fittedWidth > 0) dragged = Columns.Cast<ColumnHeader>().Sum(c => c.Width) > ClientSize.Width; }
        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); Fit(); }
        protected override void OnClientSizeChanged(EventArgs e) { base.OnClientSizeChanged(e); Fit(); if (Items.Count == 0) Invalidate(); }
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e); header.ReleaseHandle(); IntPtr handle = TallHeader.SendMessage(Handle, 0x101f, IntPtr.Zero, IntPtr.Zero);
            if (handle != IntPtr.Zero) { header.Height = HeaderHeight; header.AssignHandle(handle); }
            fittedWidth = -1; Fit(); if (Flows) UiFlow.Reflow(this);
        }
        protected override void OnHandleDestroyed(EventArgs e) { header.ReleaseHandle(); base.OnHandleDestroyed(e); }

        protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
        {
            using (var b = new SolidBrush(Palette.Surface)) e.Graphics.FillRectangle(b, e.Bounds); var sorter = ListViewItemSorter as RowSorter;
            string text = columns[e.ColumnIndex].Title; if (sorter != null && sorter.Column == e.ColumnIndex && HeaderStyle == ColumnHeaderStyle.Clickable) text += sorter.Descending ? " ↓" : " ↑";
            UiType.One(e.Graphics, text, UiFonts.Get(13, true), Rectangle.Inflate(e.Bounds, -S(Pad), 0), Palette.Muted, columns[e.ColumnIndex].Right ? TextFormatFlags.Right : TextFormatFlags.Left);
            using (var p = new Pen(Palette.Current.RowLine, UiScale.Factor)) e.Graphics.DrawLine(p, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
        }
        protected override void OnDrawItem(DrawListViewItemEventArgs e) { }
        protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
        {
            if (e.ColumnIndex >= columns.Count || ColumnHidden(e.ColumnIndex)) return; var column = columns[e.ColumnIndex]; var row = (T)e.Item.Tag; var g = e.Graphics; var c = Palette.Current;
            using (var b = new SolidBrush(e.Item.Selected ? Palette.Selection : HoverIndex == e.ItemIndex ? Palette.Hover : Palette.Surface)) g.FillRectangle(b, e.Bounds);
            using (var p = new Pen(c.RowLine, UiScale.Factor)) { g.DrawLine(p, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1); if (e.ItemIndex == 0 && HeaderStyle == ColumnHeaderStyle.None) g.DrawLine(p, e.Bounds.Left, e.Bounds.Top, e.Bounds.Right, e.Bounds.Top); }
            if (Focused && e.Item.Focused && Columns[e.ColumnIndex].DisplayIndex == 0) using (var b = new SolidBrush(Palette.Accent)) g.FillRectangle(b, e.Bounds.Left, e.Bounds.Top, S(3), e.Bounds.Height);
            var r = Rectangle.Inflate(e.Bounds, -S(Pad), 0); if (r.Width < 2) return; if (column.Paint != null) { column.Paint(g, r, row); return; }
            if (column.Swatch != null) { g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias; UiDrawing.Round(g, new RectangleF(r.X, r.Y + (r.Height - S(12)) / 2, S(12), S(12)), S(3), column.Swatch(row), Palette.HighContrast ? (Color?)c.Border : null, UiScale.Factor); r.X += S(22); r.Width -= S(22); }
            string text = column.Text(row) ?? "", sub = column.Sub == null ? "" : column.Sub(row) ?? ""; var ink = (column.Ink == null ? null : column.Ink(row)) ?? (Enabled ? Palette.Text : Palette.Muted);
            var font = UiFonts.Get(14, column.Bold != null && column.Bold(row)); var align = column.Right ? TextFormatFlags.Right : TextFormatFlags.Left;
            if (column.Bar != null)
            {
                int number = Math.Min(r.Width, Math.Max(S(58), UiType.Width(text, font) + S(2))), track = r.Width - number - S(12); g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                if (track > S(16)) UiBars.Draw(g, new RectangleF(r.X, r.Y + (r.Height - S(8)) / 2f, track, S(8)), column.Bar(row), column.BarInk == null ? Palette.Current.Line : column.BarInk(row));
                UiType.One(g, text, font, new Rectangle(r.Right - number, r.Y, number, r.Height), ink, TextFormatFlags.Right); return;
            }
            if (sub.Length == 0) { UiType.One(g, text, font, r, ink, align); return; }
            var small = UiFonts.Get(13);
            if (column.SubBelow) { int top = r.Y + (r.Height - S(42)) / 2; UiType.One(g, text, font, new Rectangle(r.X, top, r.Width, S(22)), ink, align); UiType.One(g, sub, small, new Rectangle(r.X, top + S(22), r.Width, S(20)), Palette.Muted, align); return; }
            int used = Math.Min(r.Width, UiType.Width(text, font) + S(2)); UiType.One(g, text, font, new Rectangle(r.X, r.Y, used, r.Height), ink); UiType.One(g, sub, small, new Rectangle(r.X + used + S(8), r.Y, r.Width - used - S(8), r.Height), Palette.Muted);
        }
        string TipAt(ListViewItem item, int index)
        {
            if (item == null || index < 0 || index >= columns.Count) return null; string tip = Tip == null ? null : Tip((T)item.Tag, index); if (!string.IsNullOrEmpty(tip)) return tip;
            var c = columns[index]; if (c.Paint != null) return null; string text = Plain(c, (T)item.Tag); int room = Columns[index].Width - S(Pad * 2) - (c.Swatch != null ? S(22) : 0);
            int need = c.SubBelow && c.Sub != null ? Math.Max(UiType.Width(c.Text((T)item.Tag), UiFonts.Get(14, true)), UiType.Width(c.Sub((T)item.Tag), UiFonts.Get(13))) : UiType.Width(text, UiFonts.Get(14, c.Bold != null)); return need > room ? text : null;
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e); if (e.Button != MouseButtons.Left || CellClicked == null) return; var hit = HitTest(e.Location); if (hit.Item != null && hit.SubItem != null) CellClicked((T)hit.Item.Tag, hit.Item.SubItems.IndexOf(hit.SubItem));
        }
        protected override void OnMouseDoubleClick(MouseEventArgs e) { base.OnMouseDoubleClick(e); if (e.Button == MouseButtons.Left && Activated != null && Selected != null) Activated(Selected); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e); if (e.Handled || Selected == null) return;
            if (e.KeyCode == Keys.Space && SpacePressed != null) { e.Handled = e.SuppressKeyPress = true; SpacePressed(); }
            else if (e.KeyCode == Keys.Enter && Activated != null) { e.Handled = e.SuppressKeyPress = true; Activated(Selected); }
        }
        // 흐르는 화면에서는 안쪽 스크롤이 없으므로 고른 행을 화면이 따라가고, 휠도 화면에 넘긴다.
        protected override void OnItemSelectionChanged(ListViewItemSelectionChangedEventArgs e)
        {
            base.OnItemSelectionChanged(e); if (moving || !e.IsSelected || !Focused || !Flows) return; Control p = Parent; while (p != null && !(p is UiPage)) p = p.Parent; var page = p as UiPage; if (page == null) return;
            var r = page.RectangleToClient(RectangleToScreen(e.Item.Bounds)); int move = r.Top < 0 ? r.Top : Math.Max(0, r.Bottom - page.ClientSize.Height); if (move != 0) page.AutoScrollPosition = new Point(0, move - page.AutoScrollPosition.Y);
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x20a && Flows) { Control p = Parent; while (p != null && !(p is UiPage)) p = p.Parent; if (p != null) { TallHeader.SendMessage(p.Handle, m.Msg, m.WParam, m.LParam); return; } }
            // 창이 좁아지는 순간 생긴 스크롤 막대가 남는 일을 막는다. 가로 막대는 사용자가 열을 넓혔을 때만, 세로 막대는 채우는 화면에서만 쓴다.
            if (m.Msg == 0x83) { int bars = (dragged ? 0 : 0x100000) | (Flows ? 0x300000 : 0), style = TallHeader.GetWindowLong(Handle, -16); if ((style & bars) != 0) TallHeader.SetWindowLong(Handle, -16, style & ~bars); }
            base.WndProc(ref m);
            if (m.Msg != 0x204e || m.LParam == IntPtr.Zero || Marshal.ReadInt32(m.LParam, IntPtr.Size * 2) != -12) return; // 되돌아온 NM_CUSTOMDRAW
            int stage = Marshal.ReadInt32(m.LParam, IntPtr.Size * 3); if (stage == 1) m.Result = (IntPtr)((long)m.Result | 0x10); // 다 그린 뒤에도 알려 달라
            if (stage == 2) using (var g = Graphics.FromHdc(Marshal.ReadIntPtr(m.LParam, IntPtr.Size * 4))) PaintBelow(g);
        }
        // 탐색기 테마가 빈 자리에 긋는 세로줄을 지우고, 행이 없으면 안내 글자를 쓴다.
        void PaintBelow(Graphics g)
        {
            int y = Items.Count == 0 ? HeaderHeight : GetItemRect(Items.Count - 1).Bottom; if (y >= ClientSize.Height) return;
            using (var b = new SolidBrush(Palette.Surface)) g.FillRectangle(b, 0, y, ClientSize.Width, ClientSize.Height - y);
            if (Items.Count == 0) UiType.One(g, Empty, UiFonts.Get(14), new Rectangle(S(Pad), y, ClientSize.Width - S(Pad * 2), S(rowPx)), Palette.Muted);
        }
        protected override void Dispose(bool disposing) { base.Dispose(disposing); if (disposing) sizer.Dispose(); }
    }

    // 이름–값 묶음을 가로로 늘어놓는다. 좁으면 다음 줄로 넘긴다.
    class UiFigures : UiPaint, IFlow
    {
        public class Figure { public string Label = "", Value = "", Note = ""; public Func<Color> Ink; }
        List<Figure> items = new List<Figure>(); readonly int minimum; bool Notes { get { return items.Any(i => i.Note.Length > 0); } }
        public UiFigures(int minimumWidth = 150) { minimum = minimumWidth; AccessibleRole = AccessibleRole.Table; }
        int PerRow(int width) { return Math.Max(1, Math.Min(Math.Max(1, items.Count), width / S(minimum))); }
        int RowHeight { get { return S(Notes ? 82 : 60); } }
        public int HeightFor(int width) { int n = PerRow(width); return (items.Count + n - 1) / n * RowHeight; }
        public void Set(params Figure[] next)
        {
            bool reflow = next.Length != items.Count || next.Any(i => i.Note.Length > 0) != Notes; items = next.ToList(); AccessibleName = string.Join(", ", items.Select(i => i.Label + " " + i.Value + (i.Note.Length > 0 ? " " + i.Note : ""))); if (reflow) UiFlow.Reflow(this); Invalidate();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            int n = PerRow(Width), w = Width / n;
            for (int i = 0; i < items.Count; i++)
            {
                int x = i % n * w, y = i / n * RowHeight + S(12), room = w - S(16); UiType.One(e.Graphics, items[i].Label, UiFonts.Get(13), new Rectangle(x, y, room, S(20)), Palette.Muted);
                UiType.One(e.Graphics, items[i].Value, new[] { 20, 16, 14 }.Select(px => UiFonts.Get(px, true)).First(font => font.SizeInPoints < 11 || UiType.Width(items[i].Value, font) <= room), new Rectangle(x, y + S(20), room, S(28)), items[i].Ink == null ? Palette.Text : items[i].Ink());
                UiType.One(e.Graphics, items[i].Note, UiFonts.Get(13), new Rectangle(x, y + S(48), room, S(20)), Palette.Muted);
            }
        }
    }

    // 채우는 화면: 위아래 부품은 제 높이만큼, 가운데는 나머지
    class UiFill : Panel
    {
        readonly Control top, middle, bottom; readonly int gap;
        public UiFill(Control top, Control middle, Control bottom = null, int gap = 16) { this.top = top; this.middle = middle; this.bottom = bottom; this.gap = gap; DoubleBuffered = true; foreach (var c in new[] { top, middle, bottom }) if (c != null) { c.Dock = DockStyle.None; Controls.Add(c); } }
        protected override void OnLayout(LayoutEventArgs e)
        {
            if (middle == null || Width < 2) return; int g = UiScale.Pixels(gap), y = 0, end = Height;
            if (top != null && top.Visible) { int h = UiFlow.Height(top, Width); if (h > 0) { top.SetBounds(0, 0, Width, h); y = h + g; } }
            if (bottom != null && bottom.Visible) { int h = UiFlow.Height(bottom, Width); if (h > 0) { bottom.SetBounds(0, end - h, Width, h); end -= h + g; } }
            middle.SetBounds(0, y, Width, Math.Max(UiScale.Pixels(80), end - y));
        }
    }

    // 흐르는 내용 하나를 담아 따로 스크롤하는 칸
    class UiScroller : Panel
    {
        readonly Control content; bool arranging;
        public UiScroller(Control content) { this.content = content; DoubleBuffered = true; AutoScroll = true; content.Dock = DockStyle.None; Controls.Add(content); }
        protected override void OnLayout(LayoutEventArgs e)
        {
            if (arranging || content == null || Width < 2) return; arranging = true;
            try
            {
                int w = Math.Max(1, ClientSize.Width - (VerticalScroll.Visible ? UiScale.Pixels(8) : 0)), h = UiFlow.Height(content, w); if (h > ClientSize.Height && !VerticalScroll.Visible) { w = Math.Max(1, ClientSize.Width - SystemInformation.VerticalScrollBarWidth - UiScale.Pixels(8)); h = UiFlow.Height(content, w); }
                content.SetBounds(0, AutoScrollPosition.Y, w, h); var min = new Size(0, h); if (AutoScrollMinSize != min) AutoScrollMinSize = min; base.OnLayout(e);
            }
            finally { arranging = false; }
        }
        protected override Point ScrollToControl(Control c) { var r = RectangleToClient(c.Parent.RectangleToScreen(c.Bounds)); return r.Height > ClientSize.Height || (r.Top >= 0 && r.Bottom <= ClientSize.Height) ? AutoScrollPosition : base.ScrollToControl(c); }
    }

    // 채우는 화면의 좌우 두 칸
    class UiSplit : Panel
    {
        readonly Control left, right; readonly float share; readonly int minimumRight;
        public UiSplit(Control left, Control right, float share, int minimumRight) { this.left = left; this.right = right; this.share = share; this.minimumRight = minimumRight; DoubleBuffered = true; left.Dock = right.Dock = DockStyle.None; Controls.Add(left); Controls.Add(right); }
        protected override void OnLayout(LayoutEventArgs e)
        {
            if (right == null || Width < 2) return; int gap = UiScale.Pixels(Width < UiScale.Pixels(860) ? 24 : 48), r = Math.Max(UiScale.Pixels(minimumRight), (int)((Width - gap) * (1 - share)));
            left.SetBounds(0, 0, Math.Max(1, Width - gap - r), Height); right.SetBounds(Width - r, 0, r, Height);
        }
    }

    // 하나만 고르는 단추 줄. 고른 것은 검은 단추로 보인다.
    class UiChips : UiActions
    {
        int selected; readonly List<UiButton> chips = new List<UiButton>(); public event Action<int> Changed;
        public UiChips(params string[] titles)
        {
            AccessibleRole = AccessibleRole.PageTabList;
            for (int i = 0; i < titles.Length; i++) { int index = i; var b = Button(titles[i], () => SelectedIndex = index, i == 0); chips.Add(b); Controls.Add(b); }
        }
        public int SelectedIndex { get { return selected; } set { if (selected == value) return; selected = value; for (int i = 0; i < chips.Count; i++) { chips[i].Primary = i == value; chips[i].Invalidate(); } if (Changed != null) Changed(value); } }
        public void SetTexts(params string[] titles) { for (int i = 0; i < chips.Count; i++) if (chips[i].Text != titles[i]) chips[i].Text = titles[i]; }
    }

    // 채우는 화면 아래의 회색 띠: 왼쪽은 글, 오른쪽은 단추. 좁으면 단추가 아래로 내려간다.
    class UiBottomBar : UiStack, IFlow
    {
        readonly UiText text = new UiText(""); UiButton[] shown = new UiButton[0];
        public UiBottomBar(params UiButton[] buttons)
        {
            int side = UiScale.Pixels(20), edge = UiScale.Pixels(14); Padding = new Padding(side, edge, edge, edge); Fill = () => Palette.Current.Inset; BackColor = Palette.Current.Inset; Controls.Add(text); foreach (var b in buttons) { b.Margin = Padding.Empty; b.Visible = false; Controls.Add(b); }
        }
        public void Set(string value, params UiButton[] next)
        {
            text.Text = value; if (!next.SequenceEqual(shown)) { foreach (var b in shown.Except(next)) b.Visible = false; shown = next; foreach (var b in next) b.Visible = true; }
            if (Parent != null) Parent.PerformLayout(); PerformLayout();
        }
        static int Gap { get { return UiScale.Pixels(8); } }
        int ButtonsWidth { get { return shown.Sum(b => b.GetPreferredSize(Size.Empty).Width + Gap); } }
        bool Below(int inner) { return shown.Length > 0 && inner - ButtonsWidth < UiScale.Pixels(300); }
        int TextWidth(int inner) { return Math.Max(1, shown.Length == 0 || Below(inner) ? inner : inner - ButtonsWidth - Gap); }
        int IFlow.HeightFor(int width)
        {
            int inner = Math.Max(1, width - Padding.Horizontal), line = UiScale.Pixels(36), h = text.HeightFor(TextWidth(inner)); return Padding.Vertical + (Below(inner) ? h + Gap + line : Math.Max(line, h));
        }
        protected override void OnLayout(LayoutEventArgs e)
        {
            if (shown == null) return; int inner = Math.Max(1, Width - Padding.Horizontal), line = UiScale.Pixels(36), w = TextWidth(inner), h = text.HeightFor(w); bool below = Below(inner);
            text.SetBounds(Padding.Left, below ? Padding.Top : (Height - h) / 2, w, h); int x = below ? Padding.Left : Width - Padding.Right - ButtonsWidth + Gap, y = below ? Padding.Top + h + Gap : (Height - line) / 2;
            foreach (var b in shown) { int bw = b.GetPreferredSize(Size.Empty).Width; b.SetBounds(x, y, bw, line); x += bw + Gap; }
        }
    }

    // 단추 줄. 넘치면 다음 줄로.
    class UiActions : FlowLayoutPanel
    {
        public UiActions(params Control[] buttons) { AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink; WrapContents = true; Margin = Padding.Empty; Controls.AddRange(buttons); }
        public static UiButton Button(string text, Action click, bool primary = false)
        {
            var b = new UiButton { Text = text, Primary = primary, Font = UiFonts.Get(14, true), DesignHeight = 36, AutoSize = true, Margin = new Padding(0, 0, UiScale.Pixels(8), UiScale.Pixels(4)) }; b.Click += (s, e) => click(); return b;
        }
    }
}
