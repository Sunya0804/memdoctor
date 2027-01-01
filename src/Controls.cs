using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Windows.Forms;

namespace MemDoctor
{
    static class UiScale
    {
        public static readonly float Dpi = ReadDpi();
        public static readonly float Factor = Dpi / 96f;
        static float ReadDpi()
        {
            using (var graphics = Graphics.FromHwnd(IntPtr.Zero)) return graphics.DpiX;
        }
        public static int Pixels(int value) { return (int)Math.Round(value * Factor); }
        public static int LineHeight(Font font) { return Math.Max(font.Height, (int)Math.Ceiling(font.GetHeight(Dpi))); }
        public static int MeterHeight(Font font) { return LineHeight(font) * 2 + Pixels(22); }
        static readonly HashSet<ListView> fitting = new HashSet<ListView>();
        public static void FitColumns(ListView list)
        {
            // Changing column widths can resize the list and re-enter through Resize. While the native handle is
            // being (re)created, the item collection can also hand back null entries, so skip until it settles.
            if (list.IsDisposed || list.RecreatingHandle || !fitting.Add(list)) return;
            try { FitColumnsCore(list); }
            finally { fitting.Remove(list); }
        }
        static void FitColumnsCore(ListView list)
        {
            if (!list.ShowItemToolTips) list.ShowItemToolTips = true;
            var items = new List<ListViewItem>();
            foreach (ListViewItem item in list.Items) if (item != null) items.Add(item);
            foreach (var item in items)
            {
                string tip = string.Join(" | ", item.SubItems.Cast<ListViewItem.ListViewSubItem>().Select(cell => cell == null ? "" : cell.Text));
                if (item.ToolTipText != tip) item.ToolTipText = tip;
            }
            // Horizontal scrolling is preferable to truncating a numeric measurement.
            foreach (ColumnHeader column in list.Columns)
            {
                var themed=list as UiListView;if(themed!=null&&themed.ColumnHidden(column.Index))continue;
                int width = TextRenderer.MeasureText(column.Text, list.Font).Width + Pixels(24);
                foreach (var item in items)
                    if (column.Index < item.SubItems.Count && item.SubItems[column.Index] != null)
                        width = Math.Max(width, TextRenderer.MeasureText(item.SubItems[column.Index].Text, list.Font).Width + Pixels(18));
                int cap = column.TextAlign == HorizontalAlignment.Right ? int.MaxValue : Pixels(520);
                int limit;if(themed!=null&&themed.ColumnCaps.TryGetValue(column.Index,out limit))cap=Math.Min(cap,limit);
                column.Width = Math.Min(cap,Math.Max(column.Width, Math.Min(cap, width)));
            }
        }
    }

    // Width-constrained labels keep their full text and let their parent allocate wrapped height.
    class WrappingLabel : Label
    {
        Control observedParent;
        public WrappingLabel() { AutoSize = true; AutoEllipsis = false; }
        protected override void OnParentChanged(EventArgs e)
        {
            if (observedParent != null) observedParent.SizeChanged -= ParentResized;
            base.OnParentChanged(e);
            observedParent = Parent;
            if (observedParent != null) observedParent.SizeChanged += ParentResized;
            ParentResized(this, EventArgs.Empty);
        }
        void ParentResized(object sender, EventArgs e)
        {
            if (Parent == null) return;
            int width = Math.Max(1, Parent.ClientSize.Width - Parent.Padding.Horizontal - Margin.Horizontal);
            if (MaximumSize.Width != width) MaximumSize = new Size(width, 0);
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing && observedParent != null) observedParent.SizeChanged -= ParentResized;
            base.Dispose(disposing);
        }
    }

    static class Palette
    {
        public static ThemePalette Current = ThemePalettes.Light;
        public static bool Dark {get{return Current.IsDark;}}
        public static bool HighContrast {get{return Current.Id=="contrast";}}
        public static void Configure(ThemePalette palette){Current=palette;}
        public static Color Background {get{return Current.Background;}}
        public static Color Surface {get{return Current.Surface;}}
        public static Color Border {get{return Current.Border;}}
        public static Color Text {get{return Current.Text;}}
        public static Color Muted {get{return Current.Muted;}}
        public static Color Accent {get{return Current.Accent;}}
        public static Color AccentText {get{return Current.AccentText;}}
        public static Color Sidebar {get{return Current.Sidebar;}}
        public static Color Selection {get{return Current.Selection;}}
        public static Color Stripe {get{return Current.Stripe;}}
        public static Color Hover {get{return Current.Hover;}}
        public static Color Input {get{return Current.Button;}}
        public static Color WarningSurface {get{return Current.WarnSoft;}}
        public static Color Ok {get{return Current.Ok;}}
        public static Color Warn {get{return Current.Warn;}}
        public static Color Bad {get{return Current.Bad;}}
        public static Color Standby {get{return Current.Standby;}}
        public static Color Free {get{return Current.Free;}}
        public static Color OtherApps {get{return Current.Faint;}}
        public static Color Unknown {get{return Current.Bad;}}
        public static Color NonPaged {get{return Current.Warn;}}
        public static Color Paged {get{return Current.WarnText;}}
        public static Color FileCache {get{return Current.Link;}}
        public static Color ModifiedPages {get{return Current.Accent;}}
        public static Color[] Apps {get{return new[]{Current.Accent,Current.Ok,Current.Warn,Current.Link,Current.InfoBadgeText,Current.Bad,Current.TextSecondary};}}
        public static Color Blend(Color a,Color b,float weight){return ThemePalette.Mix(a,b,weight);}
        public static Color ForLevel(int level){return Current.ForLevel(level);}

        public static Func<Color> ChartInk(Color value)
        {
            if(value==Standby)return ()=>Standby;if(value==Free)return ()=>Free;
            for(int i=0;i<Apps.Length;i++)if(value==Apps[i]){int index=i;return ()=>Apps[index];}
            foreach(string name in new[]{"OtherApps","Unknown","NonPaged","Paged","FileCache","ModifiedPages"}){var property=typeof(Palette).GetProperty(name);if((Color)property.GetValue(null,null)==value)return ()=>(Color)property.GetValue(null,null);}
            return ()=>value;
        }

        public static GraphicsPath Rounded(RectangleF r, float radius)
        {
            var p = new GraphicsPath();
            float d = radius * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    class Slice
    {
        public string Name, Detail;
        public long Value;
        readonly Func<Color> ink;
        public Color Color {get{return ink();}}
        public Slice(string name, long value, Color color, string detail) { Name = name; Value = value; ink = Palette.ChartInk(color); Detail = detail; }
    }

    class Card : Control
    {
        string title = "", value = "", sub = "";
        double ratio = -1;
        int level;
        PeakHint peak=new PeakHint();
        public bool PeakSlot;
        public void SetPeak(PeakHint value){peak=value??new PeakHint();UpdateTip();Invalidate();}
        void UpdateTip(){tip.SetToolTip(this,title+"\n"+value+"\n"+sub+"\n"+peak.Text+"\n"+peak.ToolTip);}
        readonly ToolTip tip = new ToolTip { AutoPopDelay = 30000 };

        public Card(string title)
        {
            this.title = title;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        public void Set(string value, string sub, double ratio, int level)
        {
            if (value == this.value && sub == this.sub && Math.Abs(ratio - this.ratio) < 0.001 && level == this.level) return;
            this.value = value; this.sub = sub; this.ratio = ratio; this.level = level;
            UpdateTip();
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) tip.Dispose();
            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            float k = UiScale.Factor;
            g.Clear(Parent != null ? Parent.BackColor : Palette.Background);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            var accent = Palette.ForLevel(level);
            using (var path = Palette.Rounded(rect, 12 * k))
            {
                using(var surface=new SolidBrush(Palette.Surface)) g.FillPath(surface, path);
                using (var pen = new Pen(level > 0 ? Color.FromArgb(120, accent) : Palette.Border, level > 0 ? 1.5f * k : 1f)) g.DrawPath(pen, path);
            }
            float x = 16 * k, w = Width - 32 * k;
            using (var tf = new Font(Font.FontFamily, 9f))
            using (var vf = new Font(Font.FontFamily, 15f, FontStyle.Bold))
            using (var sf = new Font(Font.FontFamily, 8.5f))
            using (var muted = new SolidBrush(Palette.Muted))
            using (var valueBrush = new SolidBrush(level >= 2 ? Palette.Bad : Palette.Text))
            {
                using (var fmt = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                {
                    float y = 10 * k;
                    float th = tf.GetHeight(g) + 2 * k, vh = vf.GetHeight(g) + 2 * k;
                    g.DrawString(title, tf, muted, new RectangleF(x, y, w, th), fmt);
                    y += th + 4 * k;
                    g.DrawString(value, vf, valueBrush, new RectangleF(x, y, w, vh), fmt);
                    y += vh + 4 * k;
                    float sh = sf.GetHeight(g) + 2 * k;
                    foreach (string line in sub.Split('\n').Take(2))
                    {
                        g.DrawString(line, sf, muted, new RectangleF(x, y, w, sh), fmt);
                        y += sh;
                    }
                }
            }
            if(PeakSlot)UiPeaks.Draw(g,peak,new Rectangle((int)x,Height-UiScale.Pixels(49),(int)w,UiFonts.Get(12).Height*2),2);
            if (ratio >= 0)
            {
                var bar = new RectangleF(x, Height - 13 * k, w, 5 * k);
                using (var bg = new SolidBrush(Palette.Stripe)) using (var bp = Palette.Rounded(bar, 3 * k)) g.FillPath(bg, bp);
                float fw = (float)(w * Math.Min(1, ratio));
                if (fw > 6 * k)
                    using (var fb = new SolidBrush(accent)) using (var fp = Palette.Rounded(new RectangleF(bar.X, bar.Y, fw, bar.Height), 3 * k)) g.FillPath(fb, fp);
            }
        }
    }

    class DonutChart : Control
    {
        public string Title = "";
        List<Slice> slices = new List<Slice>();
        List<Slice> shownSlices = new List<Slice>();
        string big = "", small = "";
        int hover = -1;
        float[] angles;
        RectangleF ring;
        float legendNameWidth;
        readonly List<RectangleF> legendRows = new List<RectangleF>();
        readonly ToolTip tip = new ToolTip { InitialDelay = 150, ReshowDelay = 50, AutoPopDelay = 30000 };
        const float StartAngle = -90f, InnerRatio = 0.6f;

        public DonutChart()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Palette.Surface;
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) tip.Dispose();
            base.Dispose(disposing);
        }
        protected override void OnResize(EventArgs e)
        {
            hover = -1;
            if (tip != null) tip.Hide(this);
            base.OnResize(e);
        }
        public void SetData(List<Slice> data, string bigText, string smallText)
        {
            slices = data.Where(s => s.Value > 0).ToList();
            big = bigText; small = smallText;
            hover = -1;
            Invalidate();
        }
        double Total { get { return slices.Sum(s => (double)s.Value); } }

        // Retain every measurement when it fits. Compact legends retain the largest
        // allocations and conserve the total by grouping only the smallest ones.
        internal List<Slice> LegendSlices(int capacity)
        {
            if (slices.Count <= capacity) return new List<Slice>(slices);
            capacity = Math.Max(1, capacity);
            var sorted = slices.OrderByDescending(s => s.Value).ToList();
            var keep = sorted.Take(capacity - 1).ToList();
            var rest = sorted.Skip(capacity - 1).ToList();
            keep.Add(new Slice("기타", rest.Sum(s => s.Value), Palette.OtherApps,
                string.Join("\n", rest.Select(s => s.Name + " · " + Fmt.Size(s.Value) + " (" + (s.Value / Total * 100).ToString("0.0") + "%)"))));
            return keep;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            float k = UiScale.Factor, pad = 16 * k;
            g.Clear(Parent != null ? Parent.BackColor : Palette.Background);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            using (var card = Palette.Rounded(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 12 * k))
            using (var pen = new Pen(Palette.Border))
            {
                using(var surface=new SolidBrush(Palette.Surface)) g.FillPath(surface, card);
                g.DrawPath(pen, card);
            }
            float top;
            using (var tf = new Font(Font.FontFamily, 11f, FontStyle.Bold))
            using (var tb = new SolidBrush(Palette.Text))
            {
                g.DrawString(Title, tf, tb, pad, pad * 0.75f);
                top = pad * 0.75f + tf.GetHeight(g) + 8 * k;
            }
            float availH = Height - top - 10 * k, availW = Width - 2 * pad;
            float d = Math.Min(availH, availW * 0.36f);
            legendRows.Clear();
            angles = null;
            if (d < 60 * k || slices.Count == 0) return;
            using (var lf = new Font(Font.FontFamily, 9f))
            using (var lfb = new Font(Font.FontFamily, 9f, FontStyle.Bold))
            {
                float rowH = (float)Math.Ceiling(Math.Max(lf.GetHeight(g), lfb.GetHeight(g))) + 2 * k;
                shownSlices = LegendSlices(Math.Max(1, (int)(availH / rowH)));
                if (hover >= shownSlices.Count) hover = -1;
                float valW = shownSlices.Max(s => g.MeasureString(Fmt.Size(s.Value), lfb).Width) + 4 * k;
                float pctW = g.MeasureString("100.0%", lf).Width + 2 * k;
                // At narrow widths reserve room for at least eight Korean glyphs before trimming.
                // Keep the existing ring/legend proportions on the default-sized memory screen.
                if(Width<UiScale.Pixels(480))
                {
                    float minName=g.MeasureString("가나다라마바사아",lf).Width;
                    d=Math.Min(d,Math.Max(60*k,availW-valW-pctW-minName-45*k));
                }
                ring = new RectangleF(pad + 4 * k, top + (availH - d) / 2, d, d);
                DrawRing(g, k);
                DrawCenter(g, k);
                float lx = ring.Right + 24 * k, lw = Math.Min(Width - lx - pad, 520 * k); // 너무 넓으면 이름과 값이 멀어진다
                float legendTop = top + Math.Max(0, (availH - shownSlices.Count * rowH) / 2); // 넓은 창에서도 도넛 옆 가운데에 둔다
                using (var left = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap, LineAlignment = StringAlignment.Center })
                using (var right = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                using (var tb = new SolidBrush(Palette.Text))
                using (var mb = new SolidBrush(Palette.Muted))
                using (var hb = new SolidBrush(Palette.Hover))
                {
                    for (int i = 0; i < shownSlices.Count; i++)
                    {
                        var s = shownSlices[i];
                        var row = new RectangleF(lx, legendTop + i * rowH, lw, rowH);
                        legendRows.Add(row);
                        if (i == hover) using (var hp = Palette.Rounded(row, 4 * k)) g.FillPath(hb, hp);
                        float sq = 9 * k;
                        using (var cb = new SolidBrush(s.Color))
                        using (var sp = Palette.Rounded(new RectangleF(row.X + 4 * k, row.Y + (rowH - sq) / 2, sq, sq), 2 * k))
                            g.FillPath(cb, sp);
                        float nameX = row.X + sq + 10 * k;
                        float nameW = row.Right - nameX - valW - pctW - 6 * k;
                        legendNameWidth=nameW;
                        var font = s.Color == Palette.Unknown ? lfb : lf;
                        if (nameW > 0) g.DrawString(s.Name, font, tb, new RectangleF(nameX, row.Y, nameW, rowH), left);
                        g.DrawString(Fmt.Size(s.Value), font, tb, new RectangleF(row.Right - valW - pctW - 4 * k, row.Y, valW, rowH), right);
                        g.DrawString((s.Value / Total * 100).ToString("0.0") + "%", lf, mb, new RectangleF(row.Right - pctW - 4 * k, row.Y, pctW, rowH), right);
                    }
                }
            }
        }
        void DrawRing(Graphics g, float k)
        {
            float a = StartAngle;
            angles = new float[shownSlices.Count + 1];
            angles[0] = a;
            for (int i = 0; i < shownSlices.Count; i++)
            {
                float sweep = (float)(shownSlices[i].Value / Total * 360);
                if (sweep >= 0.3f)
                {
                    var outer = ring;
                    if (i == hover)
                    {
                        double mid = (a + sweep / 2) * Math.PI / 180;
                        outer.Offset((float)Math.Cos(mid) * 7 * k, (float)Math.Sin(mid) * 7 * k);
                    }
                    var inner = RectangleF.Inflate(outer, -ring.Width * (1 - InnerRatio) / 2, -ring.Height * (1 - InnerRatio) / 2);
                    using (var path = new GraphicsPath())
                    using (var brush = new SolidBrush(shownSlices[i].Color))
                    using (var pen = new Pen(Palette.Surface, 1.5f * k))
                    {
                        path.AddArc(outer, a, sweep);
                        path.AddArc(inner, a + sweep, -sweep);
                        path.CloseFigure();
                        g.FillPath(brush, path);
                        g.DrawPath(pen, path);
                    }
                }
                a += sweep;
                angles[i + 1] = a;
            }
        }
        Font FitFont(Graphics g, string[] lines, float size, FontStyle style, float width, float height)
        {
            while (true)
            {
                var font = new Font(Font.FontFamily, size, style);
                if ((lines.All(line => g.MeasureString(line, font).Width <= width) && font.GetHeight(g) * lines.Length <= height) || size <= 3.5f)
                    return font;
                font.Dispose();
                size -= 0.25f;
            }
        }
        void DrawCenter(Graphics g, float k)
        {
            float innerD = ring.Width * InnerRatio;
            bool compact=ring.Width<UiScale.Pixels(140);
            float holeW = innerD * (compact?0.72f:0.88f);
            string[] lines = compact?new string[0]:new[]{small};
            using (var probe = new Font(Font.FontFamily, 8.5f))
                if (!compact&&g.MeasureString(small, probe).Width > holeW)
                {
                    int usage = small.IndexOf(" 사용", StringComparison.Ordinal);
                    if (usage >= 0) lines = new[] { small.Substring(0, usage), small.Substring(usage + 1) };
                    else if (small.StartsWith("한도 ", StringComparison.Ordinal)) lines = new[] { "한도", small.Substring(3) };
                }
            using (var bf = FitFont(g, new[] { big }, 17f, FontStyle.Bold, holeW, innerD * 0.4f))
            using (var sf = FitFont(g, lines, 8.5f, FontStyle.Regular, holeW, innerD * 0.5f))
            using (var tb = new SolidBrush(Palette.Text))
            using (var mb = new SolidBrush(Palette.Muted))
            using (var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            {
                float bh = bf.GetHeight(g), sh = sf.GetHeight(g);
                float y = ring.Top + ring.Height / 2 - (bh + sh * lines.Length + 2 * k) / 2;
                float x = ring.Left + (ring.Width - holeW) / 2;
                g.DrawString(big, bf, tb, new RectangleF(x, y, holeW, bh + 1), center);
                y += bh + 2 * k;
                foreach (string line in lines)
                {
                    g.DrawString(line, sf, mb, new RectangleF(x, y, holeW, sh + 1), center);
                    y += sh;
                }
            }
        }
        int HitTest(Point p)
        {
            for (int i = 0; i < legendRows.Count; i++) if (legendRows[i].Contains(p)) return i;
            if (angles == null) return -1;
            float cx = ring.X + ring.Width / 2, cy = ring.Y + ring.Height / 2;
            double dx = p.X - cx, dy = p.Y - cy, r = Math.Sqrt(dx * dx + dy * dy);
            double outerR = ring.Width / 2;
            if (r < outerR * InnerRatio) return -3;
            if (r > outerR + UiScale.Pixels(10)) return -1;
            double deg = Math.Atan2(dy, dx) * 180 / Math.PI;
            while (deg < StartAngle) deg += 360;
            while (deg >= StartAngle + 360) deg -= 360;
            for (int i = 0; i < shownSlices.Count; i++) if (deg >= angles[i] && deg < angles[i + 1]) return i;
            return -1;
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = HitTest(e.Location);
            if (h == hover) return;
            hover = h;
            Invalidate();
            if (h == -3) tip.Show(Title + "\n" + big + "\n" + small, this, e.X + 18, e.Y + 18);
            else if (h >= 0 && h < shownSlices.Count)
            {
                var s = shownSlices[h];
                string text = s.Name + "\n" + Fmt.Size(s.Value) + " (" + (s.Value / Total * 100).ToString("0.0") + "%)";
                if (!string.IsNullOrEmpty(s.Detail)) text += "\n\n" + s.Detail;
                tip.Show(text, this, e.X + 18, e.Y + 18);
            }
            else tip.Hide(this);
        }
        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hover = -1;
            tip.Hide(this);
            Invalidate();
        }
    }

    class RowSorter : System.Collections.IComparer
    {
        public int Column;
        public bool Descending;
        public Func<object,int,bool> IsMissing;
        public Func<object,object> Parent;   // 펼친 행이면 그 부모. 자식은 정렬과 상관없이 부모 바로 아래에 온다.
        readonly Func<object, int, IComparable> key;
        readonly Func<int, bool> isNumeric;

        public RowSorter(int column, Func<object, int, IComparable> key, Func<int, bool> isNumeric)
        {
            Column = column; Descending = true; this.key = key; this.isNumeric = isNumeric;
        }

        public void Toggle(int column)
        {
            if (column == Column) Descending = !Descending;
            else { Column = column; Descending = isNumeric(column); }
        }

        public int Compare(object a, object b)
        {
            object x = ((ListViewItem)a).Tag, y = ((ListViewItem)b).Tag;
            if (Parent == null) return CompareTags(x, y);
            object px = Parent(x) ?? x, py = Parent(y) ?? y;
            if (px == py) return px == x ? (py == y ? 0 : -1) : py == y ? 1 : CompareTags(x, y);
            int order = CompareTags(px, py); return order != 0 ? order : string.CompareOrdinal(((Row)px).Key, ((Row)py).Key); // 값이 같은 두 묶음의 자식이 섞이지 않게
        }

        int CompareTags(object a, object b)
        {
            if(IsMissing!=null){bool am=IsMissing(a,Column),bm=IsMissing(b,Column);if(am!=bm)return am?1:-1;}
            var x = key(a, Column);
            var y = key(b, Column);
            int r = x == null ? (y == null ? 0 : -1) : y == null ? 1 : x.CompareTo(y);
            return Descending ? -r : r;
        }
    }
}
