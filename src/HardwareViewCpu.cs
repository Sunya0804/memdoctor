using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace MemDoctor
{
    // 줄을 두 번 누르거나 Enter를 누르면 그 프로그램을 연다.
    class ProgramUsageTable : UiFlowTable
    {
        public event Action<ListViewItem> Activated;
        public ProgramUsageTable(int flex, int maxRows, params string[] columns) : base(flex, maxRows, columns) { }
        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button != MouseButtons.Left || Activated == null) return;
            var hit = HitTest(e.Location); var item = hit.Item ?? (SelectedItems.Count > 0 ? SelectedItems[0] : null);
            if (item != null) Activated(item);
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Handled || e.KeyCode != Keys.Enter || Activated == null || SelectedItems.Count == 0) return;
            e.Handled = e.SuppressKeyPress = true; Activated(SelectedItems[0]);
        }
        protected override bool IsInputKey(Keys keyData) { return (keyData & Keys.KeyCode) == Keys.Enter || base.IsInputKey(keyData); }
    }

    class HardwareViewCpu : HardwareView
    {
        static readonly Func<double, string> Clock = v => Mhz(v);
        readonly UiFactGrid now = new UiFactGrid(150, 22, 5, 20); readonly CoreGrid cores = new CoreGrid(true); readonly UiFacts machine = new UiFacts(), chip = new UiFacts(); readonly UiText note = UiText.Muted("", 13);
        readonly HardwareTrend usage = new HardwareTrend("사용률", 100, 0, UiPeaks.Percent), average = new HardwareTrend("평균 클럭", 0, 1000, Clock), fastest = new HardwareTrend("가장 빠른 코어", 0, 1000, Clock);
        readonly UiHead programsHead = new UiHead("CPU를 쓰는 프로그램");
        readonly ProgramUsageTable programs = new ProgramUsageTable(0, 10, "프로그램:260", "프로세스 수:100:r", "CPU:100:r", "메모리:110:r") { AccessibleName = "CPU를 쓰는 프로그램" };
        public event Action<string> ProgramRequested;
        public HardwareViewCpu()
        {
            programs.Activated += item => { var p = item.Tag as ProgramUsage; if (p != null && ProgramRequested != null) ProgramRequested(p.Name); };
            Controls.Add(now); Controls.Add(Gap(note, 10)); Controls.Add(Gap(new UiGrid(280, 32) { Controls = { usage, average, fastest } }, 32)); Controls.Add(Gap(new UiHead("코어별 사용률", "색이 진할수록 바쁩니다"), 32)); Controls.Add(cores);
            Controls.Add(Gap(programsHead, 32)); Controls.Add(programs);
            Controls.Add(Gap(new UiColumns(new UiStack(new UiHead("이 PC"), machine), new UiStack(new UiHead("프로세서"), chip), 0.6f, 760, 40), 32));
        }
        protected override void Record(HardwareSnapshot s) { usage.Push(s.Time, s.Cpu.UsagePercent); average.Push(s.Time, s.Cpu.EffectiveMhz); fastest.Push(s.Time, s.Cpu.MaxCoreMhz); }
        protected override void Render(HardwareSnapshot snapshot)
        {
            var c = snapshot.Cpu; var s = snapshot.System; Page.Header.Title = c.UsagePercent.HasValue ? "CPU를 " + c.UsagePercent.Value.ToString("0") + "% 쓰고 있습니다" : "CPU를 확인하고 있습니다"; Page.Header.Subtitle = HardwareText.Text(c.Name);
            var facts = new List<Fact>
            {
                Measure("사용률", c.UsagePercent.HasValue ? HardwareText.Number(c.UsagePercent, "%") : "측정 대기", PeakKeys.CpuUsage, UiPeaks.Percent),
                Measure("평균 클럭", c.EffectiveMhz.HasValue ? Mhz(c.EffectiveMhz) : "측정 대기", PeakKeys.CpuMhz, Clock), Measure("가장 빠른 코어", Mhz(c.MaxCoreMhz), PeakKeys.CpuMaxCoreMhz, Clock),
                Measure("온도", c.TemperatureC.HasValue ? Celsius(c.TemperatureC) : "센서 없음", PeakKeys.CpuTemp, v => Celsius(v), c.TemperatureC.HasValue ? c.TemperatureSource : "")
            };
            if (c.PackagePowerW.HasValue) facts.Add(Measure("CPU 전체 전력", HardwareText.Number(c.PackagePowerW, " W"), PeakKeys.CpuPower, UiPeaks.Unit(" W"))); // 값을 주는 센서가 있을 때만 보인다
            now.Set(facts.ToArray()); note.Visible = c.TemperatureNote.Length > 0; if (note.Text != c.TemperatureNote) note.Text = c.TemperatureNote;
            usage.Show("사용률", HardwareText.Number(c.UsagePercent, "%"), PeakCaption(Peak(PeakKeys.CpuUsage, UiPeaks.Percent))); average.Show("평균 클럭", Mhz(c.EffectiveMhz), PeakCaption(Peak(PeakKeys.CpuMhz, Clock))); fastest.Show("가장 빠른 코어", Mhz(c.MaxCoreMhz), PeakCaption(Peak(PeakKeys.CpuMaxCoreMhz, Clock)));
            cores.Set(c.PerCore, i => Peak(PeakKeys.CpuCore(i), UiPeaks.Percent));
            var list = snapshot.Programs; programsHead.Note = list == null ? "측정 중" : "";
            if (list == null) programs.UpdateRows(new HardwareRow[0]);
            else programs.UpdateRows(list.Where(p => p.CpuPercent >= 0.1).OrderByDescending(p => p.CpuPercent).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Take(10)
                .Select(p => new HardwareRow(p.Name + ":" + p.Pid, p.Name, p.Count.ToString("N0"), HardwareText.Number(p.CpuPercent, "%"), Fmt.Size(p.PrivateBytes)) { Tag = p }));
            machine.Set("PC 이름", HardwareText.Text(s.ComputerName), "Windows", HardwareText.Text(s.OsName) + " " + s.OsVersion, "메인보드", HardwareText.Text(s.Motherboard), "BIOS", HardwareText.Text(s.Bios));
            chip.Set("코어와 스레드", c.PhysicalCores + "코어, " + c.LogicalProcessors + "스레드", "기본 클럭", c.BaseMhz.ToString("N0") + " MHz", "켜 둔 시간", s.Uptime.Days + "일 " + s.Uptime.Hours + "시간 " + s.Uptime.Minutes + "분", "실행 권한", s.IsAdmin ? "관리자" : "일반 사용자");
        }
    }
}
