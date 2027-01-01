using System;
using System.Collections.Generic;
using System.Linq;

namespace MemDoctor
{
    class HardwareViewGpu : HardwareView
    {
        readonly Dictionary<string, GpuPanel> devices = new Dictionary<string, GpuPanel>(); readonly UiText empty = UiText.Muted("그래픽 장치를 확인하고 있습니다…");
        public HardwareViewGpu() { Controls.Add(empty); }
        static string Key(GpuInfo g, int i) { return string.IsNullOrWhiteSpace(g.Luid) ? g.Name + ":" + i : g.Luid; }
        // 화면을 보지 않을 때도 사용률 그래프가 이어지게, 장치별 판은 측정할 때 만든다.
        protected override void Record(HardwareSnapshot s)
        {
            var keys = s.Gpus.Select(Key).ToList(); bool changed = false;
            foreach (string gone in devices.Keys.Where(k => !keys.Contains(k)).ToList()) { devices[gone].Dispose(); devices.Remove(gone); changed = true; }
            for (int i = 0; i < keys.Count; i++)
            {
                GpuPanel panel; if (!devices.TryGetValue(keys[i], out panel)) { panel = Gap(new GpuPanel(), 0, 40); devices.Add(keys[i], panel); Controls.Add(panel); changed = true; }
                panel.Usage.Push(s.Time, s.Gpus[i].UsagePercent);
            }
            if (changed) UiFlow.Reflow(this);
        }
        protected override void Render(HardwareSnapshot s)
        {
            var main = HardwareOverview.MainGpu(s); Page.Header.Title = main == null ? "그래픽" : main.UsagePercent.HasValue ? "그래픽을 " + main.UsagePercent.Value.ToString("0") + "% 쓰고 있습니다" : "그래픽 사용률을 읽지 못했습니다";
            Page.Header.Subtitle = main == null ? "" : main.Name + (s.Gpus.Count > 1 ? " 기준입니다. 장치 " + s.Gpus.Count + "개를 아래에 따로 보여 줍니다." : ""); empty.Text = "사용 가능한 그래픽 장치 정보가 없습니다."; empty.Visible = s.Gpus.Count == 0;
            for (int i = 0; i < s.Gpus.Count; i++) { GpuPanel panel; if (devices.TryGetValue(Key(s.Gpus[i], i), out panel)) Show(panel, s.Gpus[i]); }
        }
        static string Lines(params string[] parts) { return string.Join(", ", parts.Where(t => !string.IsNullOrWhiteSpace(t))); }
        static string Limit(string name, double? v, string unit) { return v.HasValue ? name + " " + v.Value.ToString("N0") + unit : ""; }
        static string Or(string value) { return value == "-" ? "정보 없음" : value; }
        void Show(GpuPanel p, GpuInfo g)
        {
            Func<string, string> key = f => PeakKeys.Gpu(g.Luid, f); Func<double, string> clock = v => Mhz(v), rpm = v => v.ToString("N0") + " rpm";
            int hot = !g.TemperatureC.HasValue || !g.TemperatureWarningC.HasValue ? 0 : g.TemperatureC >= g.TemperatureWarningC ? 2 : g.TemperatureC >= g.TemperatureWarningC - 10 ? 1 : 0;
            bool turns = g.FanRpm.HasValue, watts = g.PowerW.HasValue; string fanPeak = PeakNote(Peak(key("fanpct"), UiPeaks.Percent));
            p.Head.Text = g.Name; p.Head.Note = Lines(g.Vendor, g.IsIntegrated ? "내장 그래픽" : "");
            p.Now.Set(
                Measure("사용률", Or(HardwareText.Number(g.UsagePercent, "%")), key("usage"), UiPeaks.Percent, "가장 바쁜 엔진"),
                Measure("온도", g.TemperatureC.HasValue ? Celsius(g.TemperatureC) : "센서 없음", key("temp"), v => Celsius(v), Limit("경고", g.TemperatureWarningC, "°C"), hot),
                Measure("코어 클럭", Or(Mhz(g.CoreClockMhz)), key("clock"), clock, Limit("한도", g.MaxCoreClockMhz, " MHz")),
                Measure("메모리 클럭", Or(Mhz(g.MemoryClockMhz)), key("memclock"), clock),
                Measure("팬", turns ? rpm(g.FanRpm.Value) : Or(HardwareText.Number(g.FanPercent, "%")), key(turns ? "fan" : "fanpct"), turns ? rpm : UiPeaks.Percent, turns && g.FanPercent.HasValue ? HardwareText.Number(g.FanPercent, "%") + (fanPeak.Length > 0 ? " (" + fanPeak + ")" : "") : ""),
                Measure("전력", Or(watts ? HardwareText.Number(g.PowerW, " W") : HardwareText.Number(g.PowerPercent, "%")), key(watts ? "power" : "powerpct"), UiPeaks.Unit(watts ? " W" : "%"), Lines(Limit("한도", g.PowerLimitW, " W"), watts && g.PowerPercent.HasValue ? HardwareText.Number(g.PowerPercent, "%") : "")));
            p.Usage.Show("사용률", HardwareText.Number(g.UsagePercent, "%"), PeakCaption(Peak(key("usage"), UiPeaks.Percent)));
            Memory(p.Dedicated, g.DedicatedUsedBytes, g.DedicatedTotalBytes, key("dedicated")); Memory(p.Shared, g.SharedUsedBytes, g.SharedTotalBytes, key("shared"));
            p.Engines.UpdateRows(g.Engines.Select(x => new HardwareRow(x.EngineType, x.EngineType, HardwareText.Number(x.UsagePercent, "%"))));
            p.Processes.UpdateRows(g.TopProcesses.Select(x => new HardwareRow(x.Pid.ToString(), x.Name, x.Pid.ToString(), HardwareText.Number(x.UsagePercent, "%"), HardwareText.Size(x.DedicatedBytes))));
            string text = "출처: " + HardwareText.Text(g.Source) + (string.IsNullOrWhiteSpace(g.Note) ? "" : "\n" + g.Note); if (p.Source.Text != text) p.Source.Text = text;
        }
        void Memory(UiMeter meter, long? used, long? total, string key)
        {
            var p = Peak(key, UiPeaks.Size); meter.Set(HardwareText.BytesPair(used, total), used.HasValue && total > 0 ? (double)used.Value / total.Value : (double?)null, PeakNote(p), p.Value.HasValue && total > 0 ? p.Value / total : null, p.ToolTip);
        }

        class GpuPanel : UiStack
        {
            public readonly UiHead Head = new UiHead(""); public readonly UiFactGrid Now = new UiFactGrid(140, 20, 6, 20); public readonly HardwareTrend Usage = new HardwareTrend("사용률", 100, 0, UiPeaks.Percent);
            public readonly UiMeter Dedicated = new UiMeter("전용 메모리 (VRAM)"), Shared = new UiMeter("공유 메모리"); public readonly UiText Source = UiText.Muted("", 13);
            public readonly UiFlowTable Engines = new UiFlowTable(0, 10, "엔진:145", "사용률:85:r") { AccessibleName = "엔진별 사용률" };
            public readonly UiFlowTable Processes = new UiFlowTable(0, 10, "프로그램:220", "PID:75:r", "사용률:100:r", "전용 메모리:130:r") { AccessibleName = "그래픽을 쓰는 프로그램" };
            public GpuPanel()
            {
                Controls.Add(Head); Controls.Add(Gap(Now, 4)); Controls.Add(Gap(new UiColumns(Usage, new UiStack(new UiHead("메모리"), Gap(Dedicated, 4), Gap(Shared, 14)), 0.6f, 700, 40), 32));
                Controls.Add(Gap(new UiColumns(new UiStack(new UiHead("그래픽을 쓰는 프로그램"), Processes), new UiStack(new UiHead("엔진별 사용률"), Engines), 0.6f, 700, 40), 32)); Controls.Add(Gap(Source, 16));
            }
        }
    }
}
