using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace MemDoctor
{
    class TreemapItem { public string Name, Note = "", Tip = ""; public long Bytes; public bool Locked, Rest; public Action Open; }

    // 폴더 크기를 넓이로 보여 주는 지도. 누르거나 화살표와 Enter로 안쪽 폴더를 연다.
    class StorageTreemap : UiPaint, IFlow
    {
        List<TreemapItem> items = new List<TreemapItem>(); List<RectangleF> rects = new List<RectangleF>(); int hover = -1, focus; readonly ToolTip tip = new ToolTip { AutoPopDelay = 30000 };
        public StorageTreemap() { SetStyle(ControlStyles.Selectable, true); TabStop = true; AccessibleRole = AccessibleRole.Chart; }
        public int HeightFor(int width) { return S(430); }
        public void Set(IEnumerable<TreemapItem> next) { items = next.Where(i => i.Bytes > 0).ToList(); rects.Clear(); hover = -1; focus = 0; Cursor = Cursors.Default; AccessibleName = "폴더별 디스크 사용량: " + string.Join(", ", items.Select(i => i.Name + " " + Fmt.Size(i.Bytes))); Invalidate(); }
        static Color Fill(TreemapItem item, ref int next) { var t = Palette.Current.Tiles; if (item.Rest) return t[5]; if (item.Locked) return t[3]; int[] order = { 0, 1, 2, 4 }; return t[order[next++ % order.Length]]; }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; var c = Palette.Current; g.SmoothingMode = SmoothingMode.AntiAlias; float gap = 3 * UiScale.Factor; int next = 0;
            if (items.Count == 0) { UiDrawing.Round(g, new RectangleF(0, 0, Width - 1, Height - 1), S(8), c.Inset); UiType.One(g, "이 폴더에는 크기를 잴 파일이 없습니다", UiFonts.Get(14), ClientRectangle, c.Muted, TextFormatFlags.HorizontalCenter); return; }
            rects = TreemapLayout.Arrange(items.Select(i => (double)i.Bytes).ToList(), new RectangleF(0, 0, Width + gap, Height + gap)); var name = UiFonts.Get(15, true); var small = UiFonts.Get(13); var big = UiFonts.Get(22, true);
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i]; Color fill = Fill(item, ref next), ink = ThemePalette.InkOn(fill); var r = new RectangleF(rects[i].X, rects[i].Y, rects[i].Width - gap, rects[i].Height - gap); if (r.Width < 1 || r.Height < 1) continue;
                UiDrawing.Round(g, r, Math.Min(S(4), Math.Min(r.Width, r.Height) / 2), hover == i && item.Open != null ? Palette.Blend(fill, ink, 0.1f) : fill);
                int x = (int)r.X + S(14), w = (int)r.Width - S(26); string size = Fmt.Size(item.Bytes);
                if (w >= S(24) && r.Height >= S(26) && UiType.Width(item.Name.Substring(0, Math.Min(3, item.Name.Length)), name) <= w)
                {
                    if (r.Height < S(86)) // 낮은 칸: 이름과 크기를 한 줄에
                    {
                        int sw = UiType.Width(size, name) + S(2); bool both = w >= sw + S(48); var line = new Rectangle(x, (int)r.Y, w, (int)r.Height); UiType.One(g, item.Name, name, new Rectangle(line.X, line.Y, both ? w - sw - S(8) : w, line.Height), ink); if (both) UiType.One(g, size, name, line, ink, TextFormatFlags.Right);
                    }
                    else
                    {
                        UiType.One(g, item.Name, name, new Rectangle(x, (int)r.Y + S(11), w, S(22)), ink); if (r.Height >= S(104) && UiType.Width(item.Note, small) <= w) UiType.One(g, item.Note, small, new Rectangle(x, (int)r.Y + S(34), w, S(20)), ink);
                        if (UiType.Width(size, name) <= w) UiType.One(g, size, UiType.Width(size, big) <= w ? big : name, new Rectangle(x, (int)r.Bottom - S(46), w, S(36)), ink);
                    }
                }
                if (Focused && focus == i && ShowFocusCues) using (var p = new Pen(ink, 2 * UiScale.Factor) { DashStyle = DashStyle.Dot }) g.DrawRectangle(p, r.X + S(4), r.Y + S(4), r.Width - S(8), r.Height - S(8));
            }
        }
        void Open(int i) { if (i >= 0 && i < items.Count && items[i].Open != null) items[i].Open(); }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e); int hit = items.Count == 0 ? -1 : rects.FindIndex(r => r.Contains(e.Location)); if (hit == hover) return; hover = hit; Cursor = hit >= 0 && items[hit].Open != null ? Cursors.Hand : Cursors.Default;
            tip.SetToolTip(this, hit < 0 ? null : items[hit].Name + "  " + Fmt.Size(items[hit].Bytes) + (items[hit].Tip.Length > 0 ? "\n" + items[hit].Tip : "")); Invalidate();
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = -1; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) { Focus(); Open(rects.FindIndex(r => r.Contains(e.Location))); } }
        protected override bool IsInputKey(Keys k) { return k == Keys.Left || k == Keys.Right || k == Keys.Up || k == Keys.Down || k == Keys.Enter || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e); int step = e.KeyCode == Keys.Left || e.KeyCode == Keys.Up ? -1 : e.KeyCode == Keys.Right || e.KeyCode == Keys.Down ? 1 : 0;
            if (step != 0) { focus = Math.Max(0, Math.Min(items.Count - 1, focus + step)); Invalidate(); e.Handled = true; } else if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) { Open(focus); e.Handled = true; }
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void Dispose(bool disposing) { if (disposing) tip.Dispose(); base.Dispose(disposing); }
    }
}
