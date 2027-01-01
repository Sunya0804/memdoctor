using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace MemDoctor
{
    // 하드웨어 한눈에: CPU·그래픽·네트워크·디스크를 같은 60초 축에 나란히 놓는다. 줄을 누르면 자세한 화면으로 간다.
    class HardwareOverview : HardwareView
    {
        readonly CoreGrid cores = new CoreGrid(false);
        readonly UiFactGrid gpuFacts = Facts(), netFacts = Facts(), diskFacts = Facts();
        readonly OverviewRow cpu, gpu, network, disk;
        readonly HardwareSeries cpuSeries = new HardwareSeries(), gpuSeries = new HardwareSeries(), netSeries = new HardwareSeries(), diskSeries = new HardwareSeries();
        readonly UiHead topHead = new UiHead("지금 많이 쓰는 프로그램");
        readonly UiGrid topGrid = new UiGrid(180, 12, 5);
        readonly ProgramTopCell topCpu = new ProgramTopCell("CPU"), topMemory = new ProgramTopCell("메모리"), topGpu = new ProgramTopCell("그래픽"), topDisk = new ProgramTopCell("디스크"), topNetwork = new ProgramTopCell("네트워크");
        UiButton pause; bool running = true; string health = "하드웨어를 확인하고 있습니다";
        public event Action<string> Navigate, ProgramRequested;
        static UiFactGrid Facts() { return new UiFactGrid(116, 14, 4, 8); }
        public HardwareOverview()
        {
            var topCells = new[] { topCpu, topMemory, topGpu, topDisk, topNetwork };
            topGrid.Controls.AddRange(topCells);
            foreach (var cell in topCells) cell.Activated += name => { if (ProgramRequested != null) ProgramRequested(name); };
            Controls.Add(Gap(topHead, 0, 8)); Controls.Add(Gap(topGrid, 0, 28));
            cpu = Row("CPU", cores, NavSections.Cpu, UiPeaks.Percent); gpu = Row("그래픽", gpuFacts, NavSections.Gpu, UiPeaks.Percent);
            network = Row("네트워크", netFacts, NavSections.Network, v => HardwareText.Rate(v)); disk = Row("디스크", diskFacts, NavSections.Storage, UiPeaks.Percent); Controls.Add(new OverviewAxis());
        }
        OverviewRow Row(string title, Control detail, string id, Func<double, string> format) { var row = new OverviewRow(title, detail, format); row.Open += () => { if (Navigate != null) Navigate(id); }; Controls.Add(row); return row; }
        // 자동 새로고침을 켜고 끄는 단추. 상태는 MainForm의 자동 새로고침 체크가 갖고 있다.
        public void AttachPause(UiPage page, CheckBox auto)
        {
            var tip = new ToolTip(); pause = page.Header.AddAction("기록 멈추기", (s, e) => auto.Checked = !auto.Checked); Disposed += (s, e) => tip.Dispose();
            tip.SetToolTip(pause, "모든 화면의 자동 새로고침을 켜고 끕니다. 설정의 자동 새로고침과 같습니다."); auto.CheckedChanged += (s, e) => SetRunning(auto.Checked); SetRunning(auto.Checked);
        }
        void SetRunning(bool on) { running = on; pause.Text = on ? "기록 멈추기" : "기록 다시 시작"; ShowTitle(); }
        void ShowTitle()
        {
            if (Page == null) return; Page.Header.Title = running ? health : "기록을 멈췄습니다";
            Page.Header.Subtitle = running ? "CPU, 그래픽, 네트워크, 디스크를 같은 60초 축에 나란히 놓았습니다. 무엇이 먼저 튀었는지 바로 보입니다." : "화면의 숫자와 그래프는 멈춘 때의 값입니다. 다시 시작하면 이어서 그립니다.";
        }
        internal static GpuInfo MainGpu(HardwareSnapshot s) { return s.Gpus.OrderBy(g => g.IsIntegrated).FirstOrDefault(); }
        static PhysicalDiskInfo SystemDisk(HardwareSnapshot s) { string letter = Environment.SystemDirectory.Substring(0, 2); return s.Storage.Disks.FirstOrDefault(d => d.DriveLetters.Contains(letter)) ?? s.Storage.Disks.FirstOrDefault(); }
        protected override void Record(HardwareSnapshot s)
        {
            var g = MainGpu(s); var d = SystemDisk(s); cpuSeries.Push(s.Time, s.Cpu.UsagePercent); gpuSeries.Push(s.Time, g == null ? null : g.UsagePercent);
            netSeries.Push(s.Time, s.IntervalSeconds > 0 ? s.Network.TotalReceiveBps : (double?)null); diskSeries.Push(s.Time, d == null ? null : d.ActivePercent);
        }
        // 상태 문장은 실제로 읽은 값으로만 만든다.
        internal static string Health(HardwareSnapshot s)
        {
            var sick = s.Storage.Disks.FirstOrDefault(d => d.Health == "비정상" || d.Health == "경고"); if (sick != null) return "디스크 " + sick.Number + "의 상태를 확인하세요";
            if (s.Gpus.Any(g => g.TemperatureC.HasValue && g.TemperatureWarningC.HasValue && g.TemperatureC >= g.TemperatureWarningC)) return "그래픽 온도가 경고 기준을 넘었습니다";
            if (s.Errors.Count > 0) return "일부 하드웨어를 읽지 못했습니다";
            if (s.Cpu.UsagePercent >= 95) return "CPU를 거의 다 쓰고 있습니다";
            return s.Storage.Disks.Count > 0 && s.Storage.Disks.All(d => d.Health == "정상") ? "하드웨어는 모두 정상입니다" : "눈에 띄는 하드웨어 이상이 없습니다";
        }
        static string ShortModel(string name) { return Regex.Replace(HardwareText.Text(name), @"\((R|TM)\)|NVIDIA GeForce |\s+\d+-Core Processor|\s+CPU @.*$", "").Trim(); }
        static string Percent(double? v) { return v.HasValue ? v.Value.ToString("0") : "-"; }
        string PeakText(string key, Func<double, string> format) { var p = Peak(key, format); return p.Value.HasValue ? "앱을 켠 뒤 " + p.ValueText : ""; }
        static string Sentence(string text) { return text.Length == 0 ? "" : text + "."; }
        protected override void Render(HardwareSnapshot s)
        {
            health = Health(s); ShowTitle(); RenderPrograms(s); RenderCpu(s.Cpu); RenderGpu(s); RenderNetwork(s.Network); RenderDisk(s);
            cpuSeries.Show(cpu.Chart, 60, 100); gpuSeries.Show(gpu.Chart, 60, 100); netSeries.Show(network.Chart, 60, 0, 102400); diskSeries.Show(disk.Chart, 60, 100);
        }
        const double TopPercent = 0.1, TopRate = 1024;
        const string NoPrograms = "지금 많이 쓰는 프로그램이 없습니다";
        sealed class TopAgg { public string Name = ""; public double Value, Receive, Send; public int Count, Links; public readonly HashSet<int> Pids = new HashSet<int>(); }
        static ProgramTopEntry Entry(string name, string value, string target, int count, string detail)
        {
            return new ProgramTopEntry { Name = name, Value = value, Target = target, Tip = name + "\n프로세스 " + count + "개\n" + detail };
        }
        void RenderPrograms(HardwareSnapshot s)
        {
            string message = s.Programs == null ? "측정 중" : NoPrograms;
            var cpu = new List<ProgramTopEntry>(); var memory = new List<ProgramTopEntry>(); var disk = new List<ProgramTopEntry>();
            if (s.Programs != null)
            {
                cpu = s.Programs.Where(p => p.CpuPercent >= TopPercent).OrderByDescending(p => p.CpuPercent).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Take(5)
                    .Select(p => Entry(p.Name, HardwareText.Number(p.CpuPercent, "%"), p.Name, p.Count, "CPU " + HardwareText.Number(p.CpuPercent, "%"))).ToList();
                memory = s.Programs.Where(p => p.PrivateBytes > 0).OrderByDescending(p => p.PrivateBytes).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Take(5)
                    .Select(p => Entry(p.Name, Fmt.Size(p.PrivateBytes), p.Name, p.Count, "메모리 " + Fmt.Size(p.PrivateBytes))).ToList();
                disk = s.Programs.Select(p => new { p = p, Total = (p.ReadBps ?? 0) + (p.WriteBps ?? 0), Has = p.ReadBps.HasValue || p.WriteBps.HasValue })
                    .Where(x => x.Has && x.Total >= TopRate).OrderByDescending(x => x.Total).ThenBy(x => x.p.Name, StringComparer.OrdinalIgnoreCase).Take(5)
                    .Select(x => Entry(x.p.Name, HardwareText.Rate(x.Total), x.p.Name, x.p.Count, "디스크 " + HardwareText.Rate(x.Total) + "\n읽기 " + HardwareText.Rate(x.p.ReadBps) + ", 쓰기 " + HardwareText.Rate(x.p.WriteBps))).ToList();
            }
            topCpu.Set("", message, cpu); topMemory.Set("", message, memory); topDisk.Set("", message, disk);
            RenderTopGpu(s, s.IntervalSeconds <= 0 ? "측정 중" : NoPrograms);
            RenderTopNetwork(s, s.IntervalSeconds <= 0 ? "측정 중" : NoPrograms);
        }
        void RenderTopGpu(HardwareSnapshot s, string message)
        {
            var groups = new Dictionary<string, TopAgg>(StringComparer.OrdinalIgnoreCase);
            if (s.IntervalSeconds > 0)
                foreach (var g in s.Gpus)
                    foreach (var p in g.TopProcesses)
                    {
                        if (p.UsagePercent < TopPercent) continue;
                        string exe = string.IsNullOrEmpty(p.Name) ? ProcessNames.Get(p.Pid) : p.Name;
                        string display = AppInfo.Describe(exe, ProcessNames.PathOf(p.Pid));
                        TopAgg a; if (!groups.TryGetValue(display, out a)) groups[display] = a = new TopAgg { Name = display };
                        if (a.Pids.Add(p.Pid)) a.Count++;
                        if (p.UsagePercent > a.Value) a.Value = p.UsagePercent;
                    }
            var top = groups.Values.Where(a => a.Value >= TopPercent).OrderByDescending(a => a.Value).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase).Take(5)
                .Select(a => Entry(a.Name, HardwareText.Number(a.Value, "%"), a.Name, a.Count, "그래픽 " + HardwareText.Number(a.Value, "%"))).ToList();
            topGpu.Set("", message, top);
        }
        void RenderTopNetwork(HardwareSnapshot s, string message)
        {
            var n = s.Network; bool bytes = n.PerProcessBytesAvailable;
            var groups = new Dictionary<string, TopAgg>(StringComparer.OrdinalIgnoreCase);
            if (s.IntervalSeconds > 0)
                foreach (var p in n.TopProcesses)
                {
                    string exe = string.IsNullOrEmpty(p.Name) ? ProcessNames.Get(p.Pid) : p.Name;
                    string display = AppInfo.Describe(exe, ProcessNames.PathOf(p.Pid));
                    TopAgg a; if (!groups.TryGetValue(display, out a)) groups[display] = a = new TopAgg { Name = display };
                    if (a.Pids.Add(p.Pid)) a.Count++;
                    a.Value += bytes ? p.ReceiveBps + p.SendBps : p.Connections;
                    a.Receive += p.ReceiveBps; a.Send += p.SendBps; a.Links += p.Connections;
                }
            List<ProgramTopEntry> top;
            if (bytes) top = groups.Values.Where(a => a.Value >= TopRate).OrderByDescending(a => a.Value).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase).Take(5)
                .Select(a => Entry(a.Name, HardwareText.Rate(a.Value), a.Name, a.Count, "네트워크 " + HardwareText.Rate(a.Value) + "\n받기 " + HardwareText.Rate(a.Receive) + ", 보내기 " + HardwareText.Rate(a.Send))).ToList();
            else top = groups.Values.Where(a => a.Links > 0).OrderByDescending(a => a.Links).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase).Take(5)
                .Select(a => Entry(a.Name, "연결 " + a.Links + "개", a.Name, a.Count, "연결 " + a.Links + "개")).ToList();
            topNetwork.Set(bytes ? "" : "연결 수", message, top);
        }
        void RenderCpu(CpuInfo c)
        {
            cpu.Set(ShortModel(c.Name), c.Name, Percent(c.UsagePercent), "%" + (c.EffectiveMhz.HasValue ? ", " + (c.EffectiveMhz.Value / 1000).ToString("0.00") + " GHz" : ""),
                (Sentence(PeakText(PeakKeys.CpuUsage, UiPeaks.Percent)) + (c.TemperatureC.HasValue ? " 온도는 " + Celsius(c.TemperatureC) + "입니다." : " 온도는 LibreHardwareMonitor를 켜면 보입니다.")).Trim());
            cores.Set(c.PerCore, null);
        }
        void RenderGpu(HardwareSnapshot s)
        {
            var g = MainGpu(s); if (g == null) { gpu.Set("장치 없음", "", "-", "", "사용 가능한 그래픽 장치 정보가 없습니다."); gpuFacts.Set(); return; }
            var heat = Peak(PeakKeys.Gpu(g.Luid, "temp"), v => Celsius(v)); string peak = PeakText(PeakKeys.Gpu(g.Luid, "usage"), UiPeaks.Percent);
            gpu.Set(ShortModel(g.Name) + (s.Gpus.Count > 1 ? " 외 " + (s.Gpus.Count - 1) + "개" : ""), g.Name, Percent(g.UsagePercent), "%" + (g.TemperatureC.HasValue ? ", " + g.TemperatureC.Value.ToString("0") + "°C" : ""),
                (Sentence(peak + (peak.Length > 0 && heat.Value.HasValue ? ", " + Celsius(heat.Value) : "")) + (g.TemperatureWarningC.HasValue ? " 경고 온도는 " + Celsius(g.TemperatureWarningC) + "입니다." : "")).Trim());
            gpuFacts.Set(new Fact("전용 메모리", HardwareText.BytesPair(g.DedicatedUsedBytes, g.DedicatedTotalBytes)),
                new Fact("전력", g.PowerW.HasValue ? g.PowerW.Value.ToString("0") + (g.PowerLimitW.HasValue ? " / " + g.PowerLimitW.Value.ToString("0") : "") + " W" : HardwareText.Number(g.PowerPercent, "%")),
                new Fact("코어 클럭", Mhz(g.CoreClockMhz)), new Fact("팬", g.FanRpm.HasValue ? g.FanRpm.Value.ToString("N0") + " rpm" + (g.FanRpm.Value == 0 ? ", 정지" : "") : HardwareText.Number(g.FanPercent, "%")));
        }
        void RenderNetwork(NetworkInfo n)
        {
            var link = n.Adapters.OrderByDescending(a => a.ReceiveBps + a.SendBps).FirstOrDefault(); var rate = HardwareText.Rate(n.TotalReceiveBps).Split(' ');
            network.Set(link == null ? "연결된 어댑터 없음" : link.Name + ", " + HardwareText.Link(link.LinkSpeedBps), link == null ? "" : link.Description, rate[0], rate[1] + " 받기", Sentence(PeakText(PeakKeys.NetReceive, v => HardwareText.Rate(v))));
            bool bytes = n.PerProcessBytesAvailable; // 관리자가 아니면 프로그램별 전송량 대신 연결 수만 안다
            var top = n.TopProcesses.GroupBy(p => p.Name).Select(p => new { Name = p.Key, Bytes = p.Sum(x => x.ReceiveBps), Links = p.Sum(x => x.Connections) }).OrderByDescending(p => bytes ? p.Bytes : p.Links).Take(3);
            netFacts.Set(top.Select(p => new Fact(p.Name, bytes ? HardwareText.Rate(p.Bytes) : "연결 " + p.Links + "개")).Concat(new[] { new Fact("보내기 합계", HardwareText.Rate(n.TotalSendBps)) }).ToArray());
        }
        void RenderDisk(HardwareSnapshot s)
        {
            var d = SystemDisk(s); if (d == null) { disk.Set("장치 없음", "", "-", "", "디스크 정보를 읽지 못했습니다."); diskFacts.Set(); return; }
            string letter = d.DriveLetters.Count > 0 ? d.DriveLetters[0].TrimEnd(':') : d.Number.ToString(); int count = s.Storage.Disks.Count; bool sensor = d.TemperatureC.HasValue || d.WearPercent.HasValue;
            disk.Set(letter + " 드라이브" + (count > 1 ? ", 전체 " + count + "개" : ""), d.Model, Percent(d.ActivePercent), "% 사용 중", Sentence(PeakText(PeakKeys.Disk(d.Number, "active"), UiPeaks.Percent)));
            diskFacts.Set(new Fact(letter + " 읽기", HardwareText.Rate(d.ReadBps)), new Fact(letter + " 쓰기", HardwareText.Rate(d.WriteBps)), sensor ? new Fact("온도", Celsius(d.TemperatureC)) : new Fact("상태", HardwareText.Text(d.Health)),
                sensor ? new Fact("남은 수명", d.WearPercent.HasValue ? HardwareText.Number(Math.Max(0, 100 - d.WearPercent.Value), "%") : "-") : new Fact("연결 방식", HardwareText.Text(d.BusType)));
        }
    }

    class ProgramTopEntry
    {
        public string Name = "", Value = "", Target = "", Tip = "";
    }

    // 한눈에 화면 맨 위 다섯 칸 중 하나. 다섯 줄 높이를 늘 같게 잡아 새로고침 때 자리가 바뀌지 않는다.
    class ProgramTopCell : UiPaint, IFlow
    {
        const int Pad = 12, TitleHeight = 24, RowHeight = 22, RowGap = 4, Lines = 5;
        readonly string title; readonly ToolTip tip = new ToolTip { AutoPopDelay = 30000 };
        List<ProgramTopEntry> items = new List<ProgramTopEntry>(); string note = "", empty = "측정 중", shownTip;
        int hover = -1, selected = -1;
        public event Action<string> Activated;
        public ProgramTopCell(string title)
        {
            this.title = title; TabStop = true; SetStyle(ControlStyles.Selectable, true); AccessibleRole = AccessibleRole.List;
        }
        public int HeightFor(int width) { return S(Pad * 2 + TitleHeight + RowGap + RowHeight * Lines); }
        public void Set(string note, string empty, List<ProgramTopEntry> entries)
        {
            string chosen = selected >= 0 && selected < items.Count ? items[selected].Target : null;
            this.note = note ?? ""; this.empty = empty ?? ""; items = entries ?? new List<ProgramTopEntry>();
            if (chosen != null) selected = items.FindIndex(i => i.Target == chosen); // 순위가 바뀌어도 고른 프로그램을 따라간다
            if (hover >= items.Count) hover = -1;
            if (Focused && selected < 0 && items.Count > 0) selected = 0;
            if (hover < 0 && shownTip != null) { tip.SetToolTip(this, null); shownTip = null; Cursor = Cursors.Default; }
            AccessibleName = title + ": " + (items.Count == 0 ? this.empty : string.Join(", ", items.Select(i => i.Name + " " + i.Value)));
            Invalidate();
        }
        int RowsTop { get { return S(Pad + TitleHeight + RowGap); } }
        int Hit(Point p)
        {
            int y = p.Y - RowsTop; if (y < 0) return -1; int i = y / S(RowHeight);
            return i >= 0 && i < items.Count && i < Lines ? i : -1;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; var c = Palette.Current; g.SmoothingMode = SmoothingMode.AntiAlias;
            UiDrawing.Round(g, new RectangleF(0.5f, 0.5f, Width - 2f, Height - 2f), S(8), c.Inset, c.Border, UiScale.Factor);
            int x = S(Pad), y = S(Pad), w = Math.Max(1, Width - S(Pad * 2));
            var head = UiFonts.Get(14, true); var small = UiFonts.Get(13); var noteFont = UiFonts.Get(12);
            UiType.One(g, title, head, new Rectangle(x, y, w, S(TitleHeight)), c.Text);
            if (note.Length > 0)
            {
                int tx = x + Math.Min(w, UiType.Width(title, head)) + S(6), nw = UiType.Width(note, noteFont) + S(2);
                if (tx + nw <= x + w) UiType.One(g, note, noteFont, new Rectangle(tx, y + S(3), nw, S(TitleHeight)), c.Muted);
            }
            y += S(TitleHeight + RowGap);
            if (items.Count == 0) { UiType.Draw(g, empty, small, new Rectangle(x, y, w, S(RowHeight * Lines)), c.Muted); return; }
            for (int i = 0; i < items.Count && i < Lines; i++)
            {
                var row = new Rectangle(x, y + i * S(RowHeight), w, S(RowHeight)); bool on = Focused && i == selected;
                if (on || i == hover) { g.SmoothingMode = SmoothingMode.AntiAlias; UiDrawing.Round(g, new RectangleF(row.X - S(4), row.Y, row.Width + S(8), row.Height), S(4), on ? c.Selection : c.Hover); }
                var item = items[i]; int vw = Math.Max(S(20), Math.Min(row.Width - S(48), UiType.Width(item.Value, small) + S(2)));
                if (row.Width - vw - S(8) > 0) UiType.One(g, item.Name, small, new Rectangle(row.X, row.Y, row.Width - vw - S(8), row.Height), c.Text);
                UiType.One(g, item.Value, small, new Rectangle(row.X + row.Width - vw, row.Y, vw, row.Height), c.Text, TextFormatFlags.Right);
            }
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -S(3), -S(3)));
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e); int hit = Hit(e.Location);
            if (hit != hover) { hover = hit; Cursor = hit >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
            string text = hit >= 0 ? items[hit].Tip : null;
            if (text != shownTip) { shownTip = text; tip.SetToolTip(this, text); }
        }
        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e); if (hover != -1) { hover = -1; Cursor = Cursors.Default; Invalidate(); }
            if (shownTip != null) { shownTip = null; tip.SetToolTip(this, null); }
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e); if (e.Button != MouseButtons.Left) return;
            Focus(); int hit = Hit(e.Location); if (hit >= 0 && hit != selected) { selected = hit; Invalidate(); }
        }
        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e); if (e.Button != MouseButtons.Left) return;
            int hit = Hit(e.Location); Activate(hit >= 0 ? hit : selected);
        }
        void Activate(int index)
        {
            if (index < 0 || index >= items.Count) return;
            var a = Activated; if (a != null) a(items[index].Target);
        }
        protected override bool IsInputKey(Keys keyData) { var k = keyData & Keys.KeyCode; return k == Keys.Up || k == Keys.Down || k == Keys.Enter || base.IsInputKey(keyData); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e); if (items.Count == 0) return;
            if (e.KeyCode == Keys.Up || e.KeyCode == Keys.Down)
            {
                int start = selected < 0 ? 0 : selected;
                selected = Math.Max(0, Math.Min(items.Count - 1, start + (e.KeyCode == Keys.Up ? -1 : 1)));
                Invalidate(); e.Handled = true;
            }
            else if (e.KeyCode == Keys.Enter) { Activate(selected < 0 ? 0 : selected); e.Handled = e.SuppressKeyPress = true; }
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); if (selected < 0 && items.Count > 0) selected = 0; Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void Dispose(bool disposing) { if (disposing) tip.Dispose(); base.Dispose(disposing); }
    }

    // 왼쪽 이름과 숫자(단추) · 가운데 그래프와 설명 · 오른쪽 세부 값
    class OverviewRow : Panel, IFlow
    {
        readonly OverviewTitle title; readonly UiText caption = UiText.Muted("", 13); readonly Control detail; public readonly UiLineChart Chart;
        public event Action Open;
        static int S(int v) { return UiScale.Pixels(v); }
        public OverviewRow(string name, Control detail, Func<double, string> format)
        {
            DoubleBuffered = true; ResizeRedraw = true; Margin = Padding.Empty; Cursor = Cursors.Hand; this.detail = detail; title = new OverviewTitle(name);
            Chart = new UiLineChart(96) { VerticalGrid = 6, Format = format, Empty = "측정 중", AccessibleName = name + " 최근 60초" };
            Controls.Add(title); Controls.Add(Chart); Controls.Add(caption); Controls.Add(detail); foreach (var c in new Control[] { this, title, Chart, caption, detail }) c.Click += (s, e) => { if (Open != null) Open(); };
        }
        public void Set(string model, string full, string number, string unit, string text) { title.Set(model, full, number, unit); if (caption.Text != text) caption.Text = text; }
        // 그래프 칸의 시작과 너비. 아래 시간축도 같은 값을 쓴다. 좁으면 세부 값이 그래프 아래로 내려간다.
        static bool Wide(int width) { return width >= S(844); }
        internal static Rectangle Middle(int width) { int x = S(190 + 32); return new Rectangle(x, 0, Wide(width) ? S(320) + (width - S(844)) * 3 / 4 : Math.Max(1, width - x), 0); }
        int TextBottom(int width) { return S(20 + 96 + 6) + Math.Max(S(19), caption.HeightFor(Middle(width).Width)); }
        public int HeightFor(int width) { var m = Middle(width); int h = TextBottom(width) + S(20); return Wide(width) ? Math.Max(h, S(40) + UiFlow.Height(detail, width - m.Right - S(32))) : h + S(8) + UiFlow.Height(detail, m.Width); }
        protected override void OnLayout(LayoutEventArgs e)
        {
            if (caption == null || Width < 2) return; var m = Middle(Width); int bottom = TextBottom(Width); Chart.SetBounds(m.X, S(20), m.Width, S(96)); caption.SetBounds(m.X, S(20 + 96 + 6), m.Width, bottom - S(20 + 96 + 6));
            title.SetBounds(0, S(20) + (bottom - S(20 + 96)) / 2, S(190), S(96));
            if (Wide(Width)) { int x = m.Right + S(32), h = UiFlow.Height(detail, Width - x); detail.SetBounds(x, Math.Max(S(20), (Height - h) / 2), Width - x, h); } else detail.SetBounds(m.X, bottom + S(8), m.Width, UiFlow.Height(detail, m.Width));
        }
        protected override void OnPaint(PaintEventArgs e) { base.OnPaint(e); using (var p = new Pen(Palette.Current.RowLine, UiScale.Factor)) e.Graphics.DrawLine(p, 0, 0, Width, 0); }
    }

    class OverviewTitle : Button
    {
        string model = "", full, number = "-", unit = ""; bool hover; readonly ToolTip tip = new ToolTip();
        static int S(int v) { return UiScale.Pixels(v); }
        public OverviewTitle(string name) { Text = name; SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0; Cursor = Cursors.Hand; }
        public void Set(string model, string full, string number, string unit)
        {
            if (this.model == model && this.number == number && this.unit == unit && this.full == full) return; this.model = model; this.number = number; this.unit = unit; AccessibleName = Text + " " + number + unit + ", " + model + ". 자세히 보기";
            if (this.full != full) { this.full = full; tip.SetToolTip(this, (full.Length > 0 ? full + "\n" : "") + "누르면 자세히 봅니다"); }
            Invalidate();
        }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; var c = Palette.Current; g.Clear(Parent == null ? c.Surface : Parent.BackColor); var name = UiFonts.Get(18, true); var big = UiFonts.Get(34, true); int top = S(26), y = top + S(20), w = UiType.Width(number, big);
            UiType.One(g, Text, name, new Rectangle(0, 0, Width, top), c.Text);
            if (hover || Focused) { int x = UiType.Width(Text, name) + S(10); g.SmoothingMode = SmoothingMode.AntiAlias; using (var p = new Pen(c.Muted, 1.6f * UiScale.Factor)) g.DrawLines(p, new[] { new Point(x, S(9)), new Point(x + S(4), S(13)), new Point(x, S(17)) }); }
            UiType.One(g, model, UiFonts.Get(13), new Rectangle(0, top, Width, S(20)), c.Muted); UiType.One(g, number, big, new Rectangle(-S(1), y, w + S(3), S(48)), c.Text); UiType.One(g, unit, UiFonts.Get(16, true), new Rectangle(w + S(6), y + S(8), Width - w - S(6), S(36)), c.Muted);
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, ClientRectangle);
        }
        protected override void Dispose(bool disposing) { if (disposing) tip.Dispose(); base.Dispose(disposing); }
    }

    class OverviewAxis : UiPaint, IFlow
    {
        public int HeightFor(int width) { return S(32); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var m = OverviewRow.Middle(Width); var f = UiFonts.Get(13); using (var p = new Pen(Palette.Current.RowLine, UiScale.Factor)) e.Graphics.DrawLine(p, 0, 0, Width, 0); var r = new Rectangle(m.X, S(8), m.Width, S(20));
            UiType.One(e.Graphics, "60초 전", f, r, Palette.Muted); UiType.One(e.Graphics, "30초 전", f, r, Palette.Muted, TextFormatFlags.HorizontalCenter); UiType.One(e.Graphics, "지금", f, r, Palette.Muted, TextFormatFlags.Right);
        }
    }

    // 논리 프로세서 격자. 색이 진할수록 바쁘다. detailed면 클럭과 최고값도 적는다.
    class CoreGrid : UiPaint, IFlow
    {
        readonly bool detailed; List<CpuCoreSample> cores = new List<CpuCoreSample>(); Func<int, PeakHint> peak; int hover = -1; readonly ToolTip tip = new ToolTip { AutoPopDelay = 30000 };
        public CoreGrid(bool detailed) { this.detailed = detailed; AccessibleRole = AccessibleRole.Table; }
        int Cols(int width) { return Math.Max(1, detailed ? UiGrid.Columns(width, cores.Count, S(110), S(6), 8) : Math.Min(cores.Count, cores.Count <= 32 ? 8 : 12)); }
        int CellHeight { get { return S(detailed ? 86 : 28); } }
        int Gap { get { return S(detailed ? 6 : 3); } }
        public int HeightFor(int width) { int cols = Cols(width), rows = (cores.Count + cols - 1) / cols; return rows == 0 ? 0 : rows * (CellHeight + Gap) - Gap; }
        public void Set(List<CpuCoreSample> next, Func<int, PeakHint> peak)
        {
            bool reflow = next.Count != cores.Count; cores = next; this.peak = peak; AccessibleName = "코어별 사용률: " + string.Join(", ", cores.Select(c => c.Index + "번 " + HardwareText.Number(c.UsagePercent, "%"))); if (reflow) UiFlow.Reflow(this); Invalidate();
        }
        IEnumerable<Rectangle> Cells() { int cols = Cols(Width); for (int i = 0; i < cores.Count; i++) { int k = i % cols, x = k * (Width + Gap) / cols; yield return new Rectangle(x, i / cols * (CellHeight + Gap), (k + 1) * (Width + Gap) / cols - Gap - x, CellHeight); } }
        internal static int Heat(double? v) { return !v.HasValue ? 3 : v >= 50 ? 0 : v >= 30 ? 1 : v >= 18 ? 2 : 3; }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; int i = 0; g.SmoothingMode = SmoothingMode.AntiAlias;
            foreach (var r in Cells())
            {
                var core = cores[i++]; Color fill = Palette.Current.Heat[Heat(core.UsagePercent)], ink = ThemePalette.InkOn(fill); UiDrawing.Round(g, new RectangleF(r.X, r.Y, r.Width - 1, r.Height - 1), S(detailed ? 6 : 3), fill);
                string value = core.UsagePercent.HasValue ? core.UsagePercent.Value.ToString("0") : "-"; if (!detailed) { UiType.One(g, value, UiFonts.Get(12, true), r, ink, TextFormatFlags.HorizontalCenter); continue; }
                int x = r.X + S(10), w = r.Width - S(18); var p = peak(core.Index); UiType.One(g, core.Index + "번", UiFonts.Get(13), new Rectangle(x, r.Y + S(8), w, S(24)), ink);
                UiType.One(g, value + (core.UsagePercent.HasValue ? "%" : ""), UiFonts.Get(18, true), new Rectangle(x, r.Y + S(6), w, S(26)), ink, TextFormatFlags.Right);
                UiType.One(g, core.EffectiveMhz.HasValue ? core.EffectiveMhz.Value.ToString("N0") + " MHz" : "-", UiFonts.Get(13), new Rectangle(x, r.Y + S(36), w, S(20)), ink);
                if (p.Value.HasValue) UiType.One(g, "최고 " + p.Value.Value.ToString("0") + "%, " + p.TimeText, UiFonts.Get(12), new Rectangle(x, r.Y + S(57), w, S(20)), ink);
            }
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e); int hit = Cells().ToList().FindIndex(r => r.Contains(e.Location)); if (hit == hover) return; hover = hit; if (hit < 0) { tip.SetToolTip(this, null); return; }
            var c = cores[hit]; var p = peak == null ? null : peak(c.Index); tip.SetToolTip(this, "논리 프로세서 " + c.Index + "  " + HardwareText.Number(c.UsagePercent, "%") + ", " + HardwareText.Number(c.EffectiveMhz, " MHz") + (p == null || !p.Value.HasValue ? "" : "\n" + p.ValueText + ", " + p.TimeText + "\n" + p.ToolTip));
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = -1; }
        protected override void Dispose(bool disposing) { if (disposing) tip.Dispose(); base.Dispose(disposing); }
    }
}
