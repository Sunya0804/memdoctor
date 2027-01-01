using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace MemDoctor
{
    // UI-only formatting. Missing measurements stay missing, including in graphs.
    static class HardwareText
    {
        public static string Brief(string note){return string.IsNullOrWhiteSpace(note)?"측정값을 제공하지 않습니다":note.Length>48?note.Substring(0,48)+"…":note;}
        public static string Number(double? value, string unit) { return value.HasValue ? value.Value.ToString("0.#") + unit : "-"; }
        public static string Size(long? value) { return value.HasValue ? Fmt.Size(value.Value) : "-"; }
        public static string Rate(double? value)
        {
            if (!value.HasValue) return "-";
            double v = value.Value;
            return v >= 1048576 ? (v / 1048576).ToString("0.##") + " MB/s" : (v / 1024).ToString("0.##") + " KB/s";
        }
        public static string Link(long bits) { return bits >= 1000000000 ? (bits / 1000000000.0).ToString("0.#") + " Gbps" : (bits / 1000000.0).ToString("0.#") + " Mbps"; }
        public static string Text(string value) { return string.IsNullOrWhiteSpace(value) ? "-" : value; }
        public static string Pair(double? a, double? b, string unit) { return Number(a, unit) + " / " + Number(b, unit); }
        public static string BytesPair(long? a, long? b) { return Size(a) + " / " + Size(b); }
    }

    // 하드웨어 화면의 바탕. 기록은 늘 쌓고, 그리기는 화면이 보일 때만 한다.
    abstract class HardwareView : UiStack
    {
        protected SessionPeaks Peaks; HardwareSnapshot latest; bool dirty; readonly ToolTip resetTip = new ToolTip(); UiButton reset;
        protected static int S(int v) { return UiScale.Pixels(v); }
        protected UiPage Page { get { return Parent as UiPage; } }
        public void Attach(UiPage page, SessionPeaks peaks, Action resetPeaks) { Peaks = peaks; reset = page.Header.AddAction("최댓값 초기화", (s, e) => resetPeaks()); }
        public void Apply(HardwareSnapshot sample, bool record = true, bool render = true) { if (record) Record(sample); latest = sample; dirty = true; if (render) Flush(); }
        void Flush()
        {
            if (!dirty || latest == null || !Visible) return; dirty = false;
            if (reset != null) resetTip.SetToolTip(reset, "앱을 켠 뒤 기록한 최고값을 지웁니다 (기록 시작 " + Peaks.Since.ToString("M/d HH:mm") + ")");
            Render(latest);
        }
        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); Flush(); }
        protected virtual void Record(HardwareSnapshot sample) { }
        protected abstract void Render(HardwareSnapshot sample);
        protected override void Dispose(bool disposing) { if (disposing) resetTip.Dispose(); base.Dispose(disposing); }

        protected PeakHint Peak(string key, Func<double, string> format) { return UiPeaks.Read(Peaks, key, null, format); }
        protected static string PeakNote(PeakHint p) { return p.Value.HasValue ? p.ValueText + ", " + p.TimeText : ""; }
        protected static string PeakCaption(PeakHint p) { return p.Value.HasValue ? "앱을 켠 뒤 " + p.ValueText + ", " + p.TimeText : "아직 최고값이 없습니다"; }
        // 이름·값·최고값과 시각. extra는 최고값 위에 붙는 설명 줄.
        protected Fact Measure(string label, string value, string key, Func<double, string> format, string extra = "", int level = 0) { var p = Peak(key, format); return new Fact(label, value, string.Join("\n", new[] { extra, PeakNote(p) }.Where(t => t.Length > 0)), p.ToolTip, level); }
        protected static T Gap<T>(T c, int top, int bottom = 0) where T : Control { c.Margin = new Padding(0, S(top), 0, S(bottom)); return c; }
        protected static string Mhz(double? v) { return v.HasValue ? v.Value.ToString("N0") + " MHz" : "-"; }
        protected static string Celsius(double? v) { return HardwareText.Number(v, "°C"); }
    }

    // 최근 2분 측정값. 값이 없던 때는 점을 찍지 않는다.
    class HardwareSeries
    {
        readonly List<KeyValuePair<DateTime, double>> points = new List<KeyValuePair<DateTime, double>>(); DateTime last;
        public void Push(DateTime time, double? value) { last = time; if (value.HasValue) points.Add(new KeyValuePair<DateTime, double>(time, value.Value)); points.RemoveAll(p => p.Key < time.AddMinutes(-2)); }
        // floor: 값이 아주 작을 때 잡음이 크게 보이지 않게 하는 눈금의 최소 높이
        public void Show(UiLineChart chart, int seconds, double max, double floor = 0)
        {
            chart.To = last; chart.From = last.AddSeconds(-seconds); chart.Gap = TimeSpan.FromSeconds(15); chart.Points = points.Where(p => p.Key >= chart.From).ToList();
            chart.Max = max > 0 ? max : Math.Max(floor, chart.Points.Select(p => p.Value).DefaultIfEmpty(0).Max() * 1.15); chart.Empty = "측정 중"; chart.Invalidate();
        }
    }

    // 제목 · 최근 2분 그래프 · 최고값 설명
    class HardwareTrend : UiStack
    {
        readonly HardwareSeries series = new HardwareSeries(); readonly UiHead head; readonly UiLineChart chart; readonly UiText caption = UiText.Muted("", 13); readonly double max, floor;
        public HardwareTrend(string title, double max, double floor, Func<double, string> format, int height = 120)
        {
            this.max = max; this.floor = floor; head = new UiHead(title); chart = new UiLineChart(height) { VerticalGrid = 4, Axis = new[] { "2분 전", "1분 전", "지금" }, Format = format, AccessibleName = title + " 최근 2분" };
            caption.Margin = new Padding(0, UiScale.Pixels(6), 0, 0); Controls.Add(head); Controls.Add(chart); Controls.Add(caption);
        }
        public void Push(DateTime time, double? value) { series.Push(time, value); }
        public void Show(string title, string note, string text) { head.Text = title; head.Note = note; if (caption.Text != text) caption.Text = text; series.Show(chart, 120, max, floor); }
    }

    class HardwareTable : UiListView
    {
        readonly Dictionary<string, ListViewItem> items = new Dictionary<string, ListViewItem>();
        readonly Dictionary<string, string> rowTips = new Dictionary<string, string>();
        readonly int[] widths;
        bool fitQueued;
        public Func<ListViewItem,int,PeakHint> PeakCell;
        public void ReservePeakRows(){SmallImageList.ImageSize=new Size(SmallImageList.ImageSize.Width,Font.Height+UiFonts.Get(12).Height*2+UiScale.Pixels(14));CellTip=(item,col)=>{var h=PeakCell==null?null:PeakCell(item,col);return h==null?item.ToolTipText:string.Join("\n",new[]{item.SubItems[col].Text,h.Text,h.ToolTip});};}
        protected override bool DrawCustomCell(DrawListViewSubItemEventArgs e){var h=PeakCell==null?null:PeakCell(e.Item,e.ColumnIndex);if(h==null)return false;var r=Rectangle.Inflate(e.Bounds,-UiScale.Pixels(6),-UiScale.Pixels(5));var align=Columns[e.ColumnIndex].TextAlign==HorizontalAlignment.Right?TextFormatFlags.Right:TextFormatFlags.Left;TextRenderer.DrawText(e.Graphics,e.SubItem.Text,Font,new Rectangle(r.X,r.Y,r.Width,Font.Height),Palette.Text,TextFormatFlags.NoPadding|TextFormatFlags.EndEllipsis|align);if(!string.IsNullOrEmpty(h.Text)){int y=r.Y+Font.Height+UiScale.Pixels(2),line=UiFonts.Get(12).Height;TextRenderer.DrawText(e.Graphics,h.ValueText,UiFonts.Get(12),new Rectangle(r.X,y,r.Width,line),Palette.Muted,TextFormatFlags.NoPadding|TextFormatFlags.EndEllipsis|align);TextRenderer.DrawText(e.Graphics,h.TimeText,UiFonts.Get(12),new Rectangle(r.X,y+line,r.Width,line),Palette.Muted,TextFormatFlags.NoPadding|TextFormatFlags.EndEllipsis|align);}return true;}
        public HardwareTable(Func<int, int> scale, params string[] columns)
        {
            View = View.Details;
            FullRowSelect = true;
            HideSelection = false;
            BorderStyle = BorderStyle.FixedSingle;
            DoubleBuffered = true;
            widths = new int[columns.Length];
            for (int i = 0; i < columns.Length; i++)
            {
                var parts = columns[i].Split(':');
                widths[i] = scale(int.Parse(parts[1]));
                Columns.Add(parts[0], widths[i], parts.Length > 2 ? HorizontalAlignment.Right : HorizontalAlignment.Left);
            }
            ShowItemToolTips = true; // set before the handle exists; changing it later recreates the handle
            // Fit after the resize message has finished instead of inside it.
            Resize += (s, e) =>
            {
                if (!IsHandleCreated) { FitColumns(); return; }
                if (fitQueued) return;
                fitQueued = true;
                BeginInvoke((Action)(() => { fitQueued = false; FitColumns(); }));
            };
        }
        protected virtual bool AutoFitContentColumns {get{return true;}}
        protected virtual void FitColumns()
        {
            if(AutoFitContentColumns)UiScale.FitColumns(this);
            foreach (var pair in rowTips)
                if (items.ContainsKey(pair.Key)) items[pair.Key].ToolTipText = pair.Value;
        }
        public void UpdateRows(IEnumerable<HardwareRow> rows)
        {
            var data = rows.ToList();
            BeginUpdate();
            try
            {
                var seen = new HashSet<string>();
                int index = 0;
                foreach (var row in data)
                {
                    if (!seen.Add(row.Key)) continue;
                    ListViewItem item;
                    if (!items.TryGetValue(row.Key, out item))
                    {
                        item = new ListViewItem(row.Cells);
                        items.Add(row.Key, item);
                        Items.Insert(index, item);
                    }
                    else
                    {
                        for (int i = 0; i < row.Cells.Length; i++)
                            if (item.SubItems[i].Text != row.Cells[i]) item.SubItems[i].Text = row.Cells[i];
                        if (item.Index != index) { Items.Remove(item); Items.Insert(index, item); }
                    }
                    var color = row.Color ?? Palette.Text;
                    if (item.ForeColor != color) item.ForeColor = color;
                    item.Tag = row.Tag;
                    if (row.ToolTip != null) rowTips[row.Key] = row.ToolTip + "\n" + string.Join(" | ", row.Cells);
                    else rowTips.Remove(row.Key);
                    if (row.Checked.HasValue && item.Checked != row.Checked.Value) item.Checked = row.Checked.Value;
                    index++;
                }
                foreach (var key in items.Keys.Where(k => !seen.Contains(k)).ToList())
                {
                    Items.Remove(items[key]);
                    items.Remove(key);
                    rowTips.Remove(key);
                }
            }
            finally { EndUpdate(); }
            FitColumns();
        }
    }

    class HardwareRow
    {
        public string Key;
        public string[] Cells;
        public Color? Color;
        public object Tag;
        public bool? Checked;
        public string ToolTip;
        public HardwareRow(string key, params string[] cells) { Key = key; Cells = cells; }
    }
}
