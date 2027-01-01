using System;
using System.Linq;
using System.Windows.Forms;

namespace MemDoctor
{
    class HardwareViewNetwork : HardwareView
    {
        static readonly Func<double, string> Rate = v => HardwareText.Rate(v);
        readonly HardwareTrend receive = new HardwareTrend("받기", 0, 102400, Rate), send = new HardwareTrend("보내기", 0, 102400, Rate);
        readonly UiFlowTable adapters = new UiFlowTable(0, 12, "이름:180", "종류:90", "IPv4:150", "링크 속도:90:r", "보내기:100:r", "받기:100:r") { AccessibleName = "연결된 어댑터" };
        readonly UiFlowTable processes = new UiFlowTable(0, 15, "프로그램:260", "PID:80:r", "보내기:135:r", "받기:135:r", "누적 보냄:115:r", "누적 받음:115:r", "연결 수:90:r") { AccessibleName = "네트워크를 쓰는 프로그램" };
        readonly UiText source = UiText.Muted("", 13);
        public HardwareViewNetwork()
        {
            adapters.PeakCell = AdapterPeak; adapters.ReservePeakRows();
            Controls.Add(new UiGrid(300, 40) { Controls = { receive, send } }); Controls.Add(Gap(new UiHead("연결된 어댑터"), 32)); Controls.Add(adapters); Controls.Add(Gap(UiText.Muted("가상 어댑터나 VPN을 거친 양은 합계에 두 번 더해질 수 있습니다.", 13), 10));
            Controls.Add(Gap(new UiHead("네트워크를 쓰는 프로그램"), 32)); Controls.Add(processes); Controls.Add(Gap(source, 10));
        }
        protected override void Record(HardwareSnapshot s) { bool rates = s.IntervalSeconds > 0; receive.Push(s.Time, rates ? s.Network.TotalReceiveBps : (double?)null); send.Push(s.Time, rates ? s.Network.TotalSendBps : (double?)null); }
        protected override void Render(HardwareSnapshot s)
        {
            var n = s.Network; Page.Header.Title = "지금 " + Rate(n.TotalReceiveBps) + "로 받고 있습니다"; Page.Header.Subtitle = "보내기는 " + Rate(n.TotalSendBps) + "입니다. 연결된 어댑터 " + n.Adapters.Count + "개를 더한 값입니다.";
            receive.Show("받기", Rate(n.TotalReceiveBps), PeakCaption(Peak(PeakKeys.NetReceive, Rate))); send.Show("보내기", Rate(n.TotalSendBps), PeakCaption(Peak(PeakKeys.NetSend, Rate)));
            adapters.UpdateRows(n.Adapters.Select(a => new HardwareRow(a.Id, a.Name, a.Type, HardwareText.Text(a.IPv4), HardwareText.Link(a.LinkSpeedBps), Rate(a.SendBps), Rate(a.ReceiveBps)) { Tag = a, ToolTip = a.Description }));
            bool bytes = n.PerProcessBytesAvailable && n.TopProcesses.Count > 0; for (int i = 2; i <= 5; i++) processes.SetColumnVisible(i, bytes);
            processes.UpdateRows(n.TopProcesses.Select(p => new HardwareRow(p.Pid.ToString(), p.Name, p.Pid.ToString(), Rate(p.SendBps), Rate(p.ReceiveBps), HardwareText.Size(p.TotalSentBytes), HardwareText.Size(p.TotalReceivedBytes), p.Connections.ToString("N0"))));
            string text = "출처: " + HardwareText.Text(n.PerProcessSource) + (string.IsNullOrWhiteSpace(n.PerProcessNote) ? "" : "\n" + n.PerProcessNote); if (source.Text != text) source.Text = text;
        }
        PeakHint AdapterPeak(ListViewItem item, int column) { var a = item.Tag as NetAdapterInfo; return a == null || column < 4 ? null : UiPeaks.Read(Peaks, PeakKeys.Adapter(a.Id, column == 4), column == 4 ? a.SendBps : a.ReceiveBps, Rate); }
    }
}
