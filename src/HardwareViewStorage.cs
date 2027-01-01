using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace MemDoctor
{
    // 저장 공간: 드라이브 카드 → 폴더 지도와 안전하게 비우기 → 자세한 목록 → 물리 디스크
    class HardwareViewStorage : HardwareView
    {
        static readonly Func<double, string> Rate = v => HardwareText.Rate(v);
        readonly UiGrid drives = new UiGrid(220, 12, 4); readonly Dictionary<string, DriveCard> cards = new Dictionary<string, DriveCard>();
        readonly UiHead diskHead = new UiHead("물리 디스크");
        readonly UiFlowTable disks = new UiFlowTable(1, 12, "번호:45:r", "모델:180", "종류:90", "상태:70", "크기:90:r", "드라이브:70", "읽기:95:r", "쓰기:95:r", "활성:65:r", "온도:65:r", "수명 소모:80:r") { AccessibleName = "물리 디스크" };
        readonly UiText note = UiText.Muted("", 13); readonly UiGrid graphs = new UiGrid(280, 32, 2); readonly Dictionary<int, HardwareTrend[]> trends = new Dictionary<int, HardwareTrend[]>();
        readonly UiHead programsHead = new UiHead("디스크를 쓰는 프로그램");
        readonly ProgramUsageTable programs = new ProgramUsageTable(0, 10, "프로그램:260", "프로세스 수:100:r", "읽기:115:r", "쓰기:115:r") { AccessibleName = "디스크를 쓰는 프로그램" };
        public event Action<string> ProgramRequested;
        List<DriveVolumeInfo> volumes = new List<DriveVolumeInfo>();
        internal readonly StorageAnalysisView Analysis = new StorageAnalysisView();
        internal readonly StorageCleanupView Cleanup = new StorageCleanupView();
        public HardwareViewStorage()
        {
            disks.PeakCell = DiskPeak; disks.ReservePeakRows(); disks.FlexMin = 90;
            programs.Activated += item => { var p = item.Tag as ProgramUsage; if (p != null && ProgramRequested != null) ProgramRequested(p.Name); };
            var safe = new UiStack(new UiHead("안전하게 비우기"), new CleanupList(Cleanup, false), Gap(Cleanup.NewCleanButton(), 16), Gap(Cleanup.NewStatus(), 12));
            Controls.Add(drives); Controls.Add(Gap(new UiColumns(Analysis.Map, safe, 0.61f, 800, 40), 28)); Controls.Add(Gap(Analysis, 32));
            Controls.Add(Gap(diskHead, 32)); Controls.Add(disks); Controls.Add(Gap(note, 10)); Controls.Add(Gap(graphs, 28));
            Controls.Add(Gap(programsHead, 32)); Controls.Add(programs);
            Analysis.TargetChanged += ShowChosen; Cleanup.Changed += ShowTitle;
        }
        internal void CancelWork() { Analysis.CancelWork(); Cleanup.CancelWork(); }
        PeakHint DiskPeak(ListViewItem item, int column)
        {
            var d = item.Tag as PhysicalDiskInfo; if (d == null || column < 6 || column > 9) return null;
            string field = new[] { "read", "write", "active", "temp" }[column - 6]; double? value = new[] { d.ReadBps, d.WriteBps, d.ActivePercent, d.TemperatureC }[column - 6];
            return UiPeaks.Read(Peaks, PeakKeys.Disk(d.Number, field), value, column < 8 ? Rate : UiPeaks.Unit(column == 8 ? "%" : "°C"));
        }
        static string DiskName(PhysicalDiskInfo d) { return "디스크 " + d.Number + (d.DriveLetters.Count > 0 ? " (" + string.Join(", ", d.DriveLetters) + ")" : ""); }
        protected override void Record(HardwareSnapshot s)
        {
            var found = s.Storage.Disks; bool changed = false;
            foreach (int gone in trends.Keys.Where(k => found.All(d => d.Number != k)).ToList()) { foreach (var t in trends[gone]) t.Dispose(); trends.Remove(gone); changed = true; }
            foreach (var d in found.OrderBy(d => d.Number))
            {
                HardwareTrend[] pair; if (!trends.TryGetValue(d.Number, out pair)) { pair = new[] { new HardwareTrend("읽기", 0, 1048576, Rate, 80), new HardwareTrend("쓰기", 0, 1048576, Rate, 80) }; trends.Add(d.Number, pair); graphs.Controls.AddRange(pair); changed = true; }
                pair[0].Push(s.Time, d.ReadBps); pair[1].Push(s.Time, d.WriteBps);
            }
            if (changed) UiFlow.Reflow(graphs);
        }
        protected override void Render(HardwareSnapshot s)
        {
            var storage = s.Storage; volumes = storage.Drives; RenderDrives(); Analysis.UpdateDrives(volumes); ShowChosen();
            disks.UpdateRows(storage.Disks.Select(d => new HardwareRow(d.Number.ToString(), d.Number.ToString(), d.Model, (d.BusType + " " + d.MediaType).Trim(), d.Health, HardwareText.Size(d.SizeBytes), string.Join(", ", d.DriveLetters),
                HardwareText.Rate(d.ReadBps), HardwareText.Rate(d.WriteBps), HardwareText.Number(d.ActivePercent, "%"), Celsius(d.TemperatureC), HardwareText.Number(d.WearPercent, "%")) { Tag = d, Color = d.Health == "경고" || d.Health == "비정상" ? (Color?)Palette.Bad : null }));
            disks.SetColumnVisible(9, storage.Disks.Any(d => d.TemperatureC.HasValue)); bool wear = storage.Disks.Any(d => d.WearPercent.HasValue); disks.SetColumnVisible(10, wear); diskHead.Note = wear ? "수명 소모는 0%가 새것입니다" : ""; if (note.Text != storage.Note) note.Text = storage.Note; note.Visible = storage.Note.Length > 0;
            var programsList = s.Programs; programsHead.Note = programsList == null ? "측정 중" : "";
            if (programsList == null) programs.UpdateRows(new HardwareRow[0]);
            else programs.UpdateRows(programsList.Select(p => new { p = p, Total = (p.ReadBps ?? 0) + (p.WriteBps ?? 0), Has = p.ReadBps.HasValue || p.WriteBps.HasValue })
                .Where(x => x.Has && x.Total >= 1024).OrderByDescending(x => x.Total).ThenBy(x => x.p.Name, StringComparer.OrdinalIgnoreCase).Take(10)
                .Select(x => new HardwareRow(x.p.Name + ":" + x.p.Pid, x.p.Name, x.p.Count.ToString("N0"), HardwareText.Rate(x.p.ReadBps), HardwareText.Rate(x.p.WriteBps)) { Tag = x.p }));
            foreach (var d in storage.Disks)
            {
                HardwareTrend[] pair; if (!trends.TryGetValue(d.Number, out pair)) continue;
                pair[0].Show(DiskName(d) + " 읽기", HardwareText.Rate(d.ReadBps), PeakCaption(Peak(PeakKeys.Disk(d.Number, "read"), Rate))); pair[1].Show(DiskName(d) + " 쓰기", HardwareText.Rate(d.WriteBps), PeakCaption(Peak(PeakKeys.Disk(d.Number, "write"), Rate)));
            }
        }
        void RenderDrives()
        {
            bool changed = false; foreach (string gone in cards.Keys.Where(k => volumes.All(d => d.Name != k)).ToList()) { cards[gone].Dispose(); cards.Remove(gone); changed = true; }
            foreach (var d in volumes)
            {
                DriveCard card; if (!cards.TryGetValue(d.Name, out card)) { card = new DriveCard(); string name = d.Name; card.Click += (s, e) => Analysis.Target = name; cards.Add(name, card); drives.Controls.Add(card); changed = true; }
                card.Set(d);
            }
            if (!changed) return; int i = 0; foreach (var card in cards.OrderBy(c => c.Key)) drives.Controls.SetChildIndex(card.Value, i++); UiFlow.Reflow(drives);
        }
        void ShowChosen() { foreach (var card in cards) card.Value.Chosen = string.Equals(card.Key, Analysis.TargetDrive, StringComparison.OrdinalIgnoreCase); ShowTitle(); }
        void ShowTitle()
        {
            if (Page == null) return; var d = volumes.FirstOrDefault(v => string.Equals(v.Name, Analysis.TargetDrive, StringComparison.OrdinalIgnoreCase)) ?? volumes.FirstOrDefault(v => v.Ready); long bytes = Cleanup.AvailableBytes;
            Page.Header.Title = d == null ? "저장 공간" : !d.Ready ? StorageNames.Place(d.Name) + "를 읽을 수 없습니다" : StorageNames.Place(d.Name) + "에 " + Fmt.Size(d.FreeBytes) + " 남았습니다";
            Page.Header.Subtitle = Cleanup.Failed ? "지울 수 있는 용량을 계산하지 못했습니다." : !Cleanup.Loaded ? "지울 수 있는 캐시와 임시 파일을 계산하고 있습니다." : bytes > 0 ? "캐시와 임시 파일만 지워도 " + Fmt.Size(bytes) + "를 비울 수 있습니다." : "지금 지울 만한 캐시와 임시 파일이 없습니다.";
        }
    }

    static class StorageNames
    {
        // "C:\" → "C 드라이브", 그 밖의 경로는 마지막 폴더 이름
        public static string Place(string path) { string p = (path ?? "").TrimEnd('\\'); return p.Length == 2 && p[1] == ':' ? p.Substring(0, 1).ToUpperInvariant() + " 드라이브" : p.Substring(p.LastIndexOf('\\') + 1); }
        // 진단 화면의 공간 부족 기준과 같다 (Diagnosis의 disk.*)
        public static int Level(DriveVolumeInfo d) { double free = d.TotalBytes > 0 ? (double)d.FreeBytes / d.TotalBytes : 1; return !d.Ready || d.DriveType != "고정" ? 0 : free < 0.05 || d.FreeBytes < (2L << 30) ? 2 : free < 0.10 || d.FreeBytes < (10L << 30) ? 1 : 0; }
    }

    class DriveCard : UiCardButton
    {
        DriveVolumeInfo d = new DriveVolumeInfo(); readonly ToolTip tip = new ToolTip();
        public override int HeightFor(int width) { return S(90); }
        string Free { get { return d.Ready ? Fmt.Size(d.FreeBytes) + " 남음" : "준비되지 않음"; } }
        string Usage { get { return d.Ready ? HardwareText.BytesPair(d.UsedBytes, d.TotalBytes) + " (" + d.UsedPercent.ToString("0.#") + "%)" : d.DriveType; } }
        public void Set(DriveVolumeInfo next)
        {
            if (AccessibleName != null && d.Label == next.Label && d.Ready == next.Ready && d.FreeBytes == next.FreeBytes && d.TotalBytes == next.TotalBytes) return; d = next; string name = StorageNames.Place(d.Name) + " " + d.Label;
            AccessibleName = name + ", " + Free + ", " + Usage; tip.SetToolTip(this, name + "\n" + Usage + "\n" + d.DriveType + (d.Format.Length > 0 ? ", " + d.Format : "") + "\n누르면 이 드라이브를 분석 대상으로 고릅니다"); Invalidate();
        }
        protected override void PaintContent(Graphics g, ThemePalette c)
        {
            int level = StorageNames.Level(d), pad = S(16), w = Width - pad * 2; var bold = UiFonts.Get(15, true); var right = UiFonts.Get(14, level > 0); string name = StorageNames.Place(d.Name); int rw = UiType.Width(Free, right) + S(2), nw = Math.Min(w - rw - S(8), UiType.Width(name, bold) + S(2));
            UiType.One(g, name, bold, new Rectangle(pad, S(11), nw, S(24)), c.Text); if (w - nw - rw > S(56)) UiType.One(g, d.Label, UiFonts.Get(14), new Rectangle(pad + nw + S(4), S(11), w - nw - rw - S(12), S(24)), c.Muted);
            UiType.One(g, Free, right, new Rectangle(pad + w - rw, S(11), rw, S(24)), level == 2 ? c.BadText : level == 1 ? c.WarnText : c.Muted, TextFormatFlags.Right);
            UiBars.Draw(g, new RectangleF(pad, S(42), w, S(8)), d.Ready ? d.UsedPercent / 100 : 0, level == 2 ? c.Bad : level == 1 ? c.Warn : c.Line); UiType.One(g, UiType.Width(Usage, UiFonts.Get(13)) <= w ? Usage : d.UsedPercent.ToString("0.#") + "% 사용", UiFonts.Get(13), new Rectangle(pad, S(58), w, S(20)), c.Muted);
        }
        protected override void Dispose(bool disposing) { if (disposing) tip.Dispose(); base.Dispose(disposing); }
    }
}
