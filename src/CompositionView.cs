using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace MemDoctor
{
    // 전체 구성: RAM과 할당을 같은 자로 그린 막대 둘, 항목 설명, 지금 값과 최고값, 많이 쓰는 프로그램
    class CompositionView : UiStack
    {
        class Part { public string Name, Text, Tip; public long Bytes; public Func<Color> Fill; }
        class State { public string Name, Now, Peak = "-", PeakTip, Note; public int Level; }
        class Share { public Row Row; public string Name, Detail; public long Bytes, Max; }
        readonly UiStrip real = new UiStrip(), promised = new UiStrip();
        readonly UiHead realHead = new UiHead("실제 공간"), promisedHead = new UiHead("할당");
        readonly UiTable<Part> parts; readonly UiTable<State> states; readonly UiTable<Share> ramApps, commitApps;
        const int TopApps = 7;
        public string Title = "전체 구성", Subtitle = "";
        public event Action ResetPeaksRequested; public event Action<string> ProgramRequested;
        static int S(int v) { return UiScale.Pixels(v); }
        public CompositionView()
        {
            parts = new UiTable<Part>(p => p.Name, 41,
                new UiColumn<Part> { Title = "항목", Width = 150, Grow = .22f, Text = p => p.Name, Bold = p => true, Swatch = p => p.Fill() },
                new UiColumn<Part> { Title = "크기", Width = 96, Grow = .06f, Right = true, Text = p => Fmt.GB(p.Bytes) },
                new UiColumn<Part> { Title = "뜻", Width = 260, Grow = .72f, Text = p => p.Text, Ink = p => Palette.Muted }) { Tip = (p, i) => p.Tip, AccessibleName = "실제 공간에 들어 있는 것" };
            states = new UiTable<State>(s => s.Name, 41,
                new UiColumn<State> { Title = "항목", Width = 150, Grow = .14f, Text = s => s.Name, Bold = s => true },
                new UiColumn<State> { Title = "지금", Width = 150, Grow = .06f, Right = true, Text = s => s.Now, Bold = s => s.Level > 0, Ink = s => s.Level == 2 ? (Color?)Palette.Current.BadText : s.Level == 1 ? (Color?)Palette.Current.WarnText : null },
                new UiColumn<State> { Title = "켠 뒤 최고", Width = 170, Grow = .1f, Right = true, Text = s => s.Peak },
                new UiColumn<State> { Title = "참고", Width = 220, Grow = .7f, Text = s => s.Note, Ink = s => Palette.Muted, From = 700 }) { Tip = (s, i) => i == 2 ? s.PeakTip : null, AccessibleName = "지금 값과 최고값" };
            ramApps = Shares("RAM"); commitApps = Shares("할당");
            var reset = UiActions.Button("최고값 초기화", () => { if (ResetPeaksRequested != null) ResetPeaksRequested(); }); reset.Margin = new Padding(0, S(12), 0, 0);
            promisedHead.Margin = new Padding(0, S(20), 0, 0); int section = S(32);
            var partsHead = new UiHead("실제 공간에 들어 있는 것"); var statesHead = new UiHead("지금 값과 최고값", "최고값은 앱을 켠 뒤부터 셉니다"); foreach (var h in new[] { partsHead, statesHead }) h.Margin = new Padding(0, section, 0, 0);
            var apps = new UiColumns(new UiStack(new UiHead("RAM을 많이 쓰는 프로그램"), ramApps), new UiStack(new UiHead("할당이 많은 프로그램"), commitApps), .5f, 720) { Margin = new Padding(0, section, 0, 0) };
            Controls.AddRange(new Control[] { realHead, real, promisedHead, promised, partsHead, parts, statesHead, states, reset, apps });
        }
        UiTable<Share> Shares(string what)
        {
            var table = new UiTable<Share>(a => a.Name, 41,
                new UiColumn<Share> { Title = "프로그램", Width = 150, Grow = .5f, Text = a => a.Name, Bold = a => a.Row != null, Ink = a => a.Row == null ? (Color?)Palette.Muted : null },
                new UiColumn<Share> { Title = what, Width = 150, Grow = .5f, Right = true, Text = a => Fmt.Size(a.Bytes), Bold = a => true, Bar = a => a.Max > 0 ? (double)a.Bytes / a.Max : 0, BarInk = a => a.Row == null ? Palette.Current.Segments[4] : Palette.Current.Line })
            { Tip = (a, i) => a.Detail, AccessibleName = what + " 상위 프로그램" };
            table.Activated += a => { if (a.Row != null && ProgramRequested != null) ProgramRequested(a.Row.Display); }; return table;
        }
        static List<Share> Biggest(List<Row> groups, Func<Row, long> value)
        {
            var sorted = HomeView.ByName(groups).OrderByDescending(value).ToList(); long max = sorted.Count == 0 ? 0 : value(sorted[0]);
            var list = sorted.Take(TopApps).Select(r => new Share { Row = r, Name = r.Display, Bytes = value(r), Max = max, Detail = r.Display + "\n" + r.Exe + ", 프로세스 " + r.Count + "개\n" + r.Info + "\n두 번 누르면 실행 중 화면에서 봅니다" }).ToList();
            if (sorted.Count > TopApps) list.Add(new Share { Name = "그 외 " + (sorted.Count - TopApps) + "개", Bytes = sorted.Skip(TopApps).Sum(value), Max = 0, Detail = "나머지 프로그램을 모두 더한 양" });
            return list;
        }
        public void Apply(Snapshot s, List<Row> groups, ZombieReport zombies, PagefileInfo pagefile, SessionPeaks peaks)
        {
            long commitFree = Math.Max(0, s.CommitLimit - s.CommitTotal), page = Math.Max(0, s.CommitLimit - s.PhysTotal), used = s.PhysTotal - s.PhysAvail;
            Title = "RAM은 " + Fmt.GB(s.PhysAvail) + ", 할당은 " + Fmt.GB(commitFree) + " 남았습니다";
            Subtitle = "할당은 프로그램이 예약한 양이고, RAM은 실제로 쓰는 양입니다. 지금은 " + (commitFree <= s.PhysAvail ? "할당이 먼저 한도에 닿습니다." : "RAM이 먼저 찹니다.");
            long programs = s.Procs.Sum(p => p.PrivateWS), cache = Math.Max(0, s.FileCacheWS), kernel = s.KernelNonpaged + s.KernelPaged + cache, modified = s.HasLists ? s.Modified + s.ModifiedNoWrite : 0, standby = s.HasLists ? s.Standby : s.PhysAvail, free = s.HasLists ? s.Free + s.Zero : 0;
            long shared = Math.Max(0, s.PhysTotal - free - standby - modified - programs - kernel);
            var list = new List<Part>
            {
                Item("프로그램", programs, 0, "실행 중인 프로그램이 RAM에 올려 둔 양입니다"),
                Item("공유 메모리 등", shared, 1, "여러 프로그램이 함께 쓰거나 드라이버가 잠근 양입니다", "프로세스 목록에 잡히지 않는 RAM입니다.\n함께 쓰는 DLL과 공유 메모리, 드라이버가 잠근 메모리, 페이지 테이블,\nGPU 드라이버와 가상 머신이 예약한 메모리가 여기에 들어갑니다."),
                Item("커널", kernel, 5, "논페이지드 풀 " + Fmt.GB(s.KernelNonpaged) + ", 페이지드 풀 " + Fmt.GB(s.KernelPaged) + ", 파일 캐시 " + Fmt.GB(cache), "Windows와 드라이버가 씁니다.\n논페이지드 풀은 항상 RAM에 있고 보통 1 GB 미만입니다.\n페이지드 풀은 디스크로 내보낼 수 있습니다.\n파일 캐시는 Windows가 파일을 읽고 쓰려고 잡아 둔 양입니다."),
            };
            if (s.HasLists) { list.Add(Item("쓰기 대기", modified, 3, "디스크에 저장한 뒤 비워집니다")); list.Add(Item("대기", standby, 2, "최근에 쓴 파일입니다. 필요하면 바로 비워집니다")); list.Add(new Part { Name = "비어 있음", Bytes = free, Text = "아무도 쓰지 않는 RAM입니다", Fill = () => Palette.Current.Border.ToArgb() == Palette.Current.Segments[2].ToArgb() ? Palette.Current.Inset : Palette.Current.Border }); }
            else list.Add(Item("사용 가능", standby, 2, "대기와 빈 RAM을 더한 양입니다. 관리자 권한으로 실행하면 나눠서 보입니다"));
            list.Add(Item("페이지 파일", page, 4, "디스크에 마련한 공간입니다. " + (pagefile == null ? "설정을 확인하는 중입니다" : pagefile.Error != null ? "설정을 읽지 못했습니다" : pagefile.Auto ? "Windows가 크기를 정합니다" : "크기가 고정돼 있습니다")));
            parts.SetRows(list); realHead.Note = "RAM " + Fmt.GB(s.PhysTotal) + " + 페이지 파일 " + Fmt.GB(page);
            real.Set(list.Select(p => p.Name == "비어 있음" ? StripItem.Free(p.Name, p.Bytes, p.Text) : StripItem.Bytes(p.Name, p.Bytes, p.Fill, p.Tip ?? p.Text)));

            long unknown = MemoryMath.UnknownCommit(s); bool many = zombies != null && zombies.Count > 5000;
            promisedHead.Note = "같은 " + Fmt.GB(s.CommitLimit) + "를 기준으로 그렸습니다";
            promised.Set(new[]
            {
                StripItem.Bytes("프로그램", s.Procs.Sum(p => p.Commit), () => Palette.Current.Segments[0], "프로그램이 예약한 전용 메모리입니다"),
                StripItem.Bytes("시스템", s.KernelNonpaged + s.KernelPaged, () => Palette.Current.Segments[5], "논페이지드 풀 " + Fmt.GB(s.KernelNonpaged) + ", 페이지드 풀 " + Fmt.GB(s.KernelPaged)),
                StripItem.Unknown(unknown, "어느 프로그램에도 속하지 않는 할당입니다.\n공유 메모리, 드라이버가 잠근 메모리, 커널 스택과 페이지 테이블, 좀비 프로세스가 여기에 들어갑니다." + (many ? "\n좀비 프로세스 " + zombies.Count.ToString("N0") + "개로 나누면 하나에 약 " + Fmt.Size(unknown / zombies.Count) + "입니다." : "")),
                StripItem.Free("남음", commitFree, "0에 가까워지면 '메모리 부족' 경고가 뜹니다"),
            });

            double ram = MemoryMath.RamRatio(s), commit = MemoryMath.CommitRatio(s), ratio = MemoryMath.UnknownRatio(s); var top = s.Pools == null ? null : s.Pools.OrderByDescending(p => p.NonPaged).FirstOrDefault(); bool small = pagefile != null && pagefile.Error == null && !pagefile.Auto && commit > 0.85;
            states.SetRows(new[]
            {
                Row(peaks, PeakKeys.RamUsed, "RAM 사용", Fmt.GB(used) + ", " + (ram * 100).ToString("0") + "%", "전체 " + Fmt.GB(s.PhysTotal), ram > 0.92 ? 2 : ram > 0.82 ? 1 : 0),
                Row(peaks, PeakKeys.CommitTotal, "할당", Fmt.GB(s.CommitTotal) + ", " + (commit * 100).ToString("0") + "%", "한도 " + Fmt.GB(s.CommitLimit) + ". 메모리 부족을 판단하는 기준입니다", commit > 0.9 ? 2 : commit > 0.8 ? 1 : 0),
                Row(peaks, PeakKeys.UnknownCommit, "출처 불명", Fmt.GB(unknown), "할당의 " + (ratio * 100).ToString("0") + "%. 작업 관리자에 보이지 않는 메모리입니다", ratio > 0.3 ? 2 : ratio > 0.15 ? 1 : 0),
                Row(peaks, PeakKeys.Nonpaged, "논페이지드 풀", Fmt.GB(s.KernelNonpaged), "보통 1 GB 미만입니다" + (top == null ? "" : ". 가장 큰 태그는 " + top.Tag.Trim() + " " + Fmt.Size(top.NonPaged)), s.KernelNonpaged > 2L << 30 ? 2 : s.KernelNonpaged > 1L << 30 ? 1 : 0),
                Row(peaks, PeakKeys.Paged, "페이지드 풀", Fmt.GB(s.KernelPaged), "디스크로 내보낼 수 있는 커널 메모리입니다", 0),
                Row(null, null, "좀비 프로세스", zombies == null ? "검사 중" : zombies.Count.ToString("N0") + "개", zombies == null ? "프로세스 번호 전체를 훑는 중입니다" : "최근 1분 +" + zombies.LastMinute.ToString("N0") + ". 보통 수백 개 이하입니다", zombies == null ? 0 : zombies.Count > 20000 ? 2 : zombies.Count > 3000 ? 1 : 0),
                Row(null, null, "페이지 파일", pagefile == null ? "확인 중" : pagefile.Error != null ? "-" : Fmt.GB(pagefile.AllocatedMB * 1048576), pagefile == null ? "" : pagefile.Error != null ? "설정을 읽지 못했습니다: " + pagefile.Error : pagefile.Auto ? "Windows가 관리합니다. 필요하면 스스로 늘어납니다" : "크기를 직접 정해 두었습니다" + (small ? ". 늘리는 것이 좋습니다" : ""), small ? 2 : 0),
            });
            ramApps.SetRows(Biggest(groups, r => r.PrivWS)); commitApps.SetRows(Biggest(groups, r => r.Commit));
        }
        static Part Item(string name, long bytes, int segment, string text, string tip = null) { return new Part { Name = name, Bytes = bytes, Text = text, Tip = tip, Fill = () => Palette.Current.Segments[segment] }; }
        static State Row(SessionPeaks peaks, string key, string name, string now, string note, int level)
        {
            var row = new State { Name = name, Now = now, Note = note, Level = level }; var hint = key == null ? null : UiPeaks.Read(peaks, key, null, v => Fmt.GB((long)v));
            if (hint != null && hint.Value.HasValue) { row.Peak = Fmt.GB((long)hint.Value.Value) + ", " + hint.TimeText; row.PeakTip = hint.ToolTip; }
            return row;
        }
    }
}
