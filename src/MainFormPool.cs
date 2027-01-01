using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MemDoctor
{
    // 커널 풀 화면: 왼쪽은 태그 표, 오른쪽은 고른 태그의 추세와 드라이버 후보
    partial class MainForm
    {
        UiTable<PoolTag> poolList;
        RowSorter poolSorter;
        readonly Dictionary<string, long> poolBaseline = new Dictionary<string, long>();
        Dictionary<string, string> poolCandidates = new Dictionary<string, string>(), poolDriverPaths = new Dictionary<string, string>();
        readonly Dictionary<string, string> poolDescriptions = PoolTagDb.Load();
        readonly Dictionary<string, GrowthItem> poolGrowth = new Dictionary<string, GrowthItem>();
        readonly HashSet<string> poolLeaks = new HashSet<string>();
        readonly Dictionary<string, int> poolResourceLevels = new Dictionary<string, int>(StringComparer.Ordinal);
        string focusedPoolTag;
        long poolMax;
        UiButton btnScan, poolDriverButton;
        UiHead poolHead, poolTitle;
        UiText poolSize, poolTotals, poolAdvice, poolScanText;
        UiLineChart poolChart;
        UiFacts poolFacts;
        UiStack poolDetail;

        Control BuildPoolTab()
        {
            poolList = new UiTable<PoolTag>(p => p.Tag, 41,
                new UiColumn<PoolTag> { Title = "태그", Width = 68, Text = p => p.Tag, Bold = p => true },
                new UiColumn<PoolTag> { Title = "종류", Width = 96, From = 540, Text = PoolKind, Ink = p => Palette.Muted },
                new UiColumn<PoolTag> { Title = "쓰는 곳", Width = 100, Grow = 1, Text = p => PoolUse(p.Tag), Ink = p => PoolDescription(p.Tag).Length == 0 ? (System.Drawing.Color?)Palette.Muted : null },
                new UiColumn<PoolTag> { Title = "크기", Width = 136, Text = p => Fmt.Size(p.Total), Bold = p => true, Bar = p => poolMax > 0 ? (double)p.Total / poolMax : 0, BarInk = p => PoolResourceSeverity(p.Tag) > 0 ? Palette.Current.Warn : Palette.Current.Line },
                new UiColumn<PoolTag> { Title = "시간당 변화", Width = 98, Right = true, Text = p => CauseView.Rate(poolGrowth, p.Tag), Bold = p => poolLeaks.Contains(p.Tag.Trim()), Ink = p => poolLeaks.Contains(p.Tag.Trim()) ? (System.Drawing.Color?)Palette.Current.WarnText : null })
            { HeaderStyle = ColumnHeaderStyle.Clickable, AccessibleName = "크기가 큰 커널 풀 태그", Tip = PoolTip };
            poolSorter = new RowSorter(3, PoolSortKey, c => c >= 3); poolList.ListViewItemSorter = poolSorter;
            poolList.ColumnClick += (s, e) => { poolSorter.Toggle(e.Column); poolList.Sort(); poolList.Invalidate(true); };
            poolList.SelectedIndexChanged += (s, e) => UpdatePoolDetail();

            poolHead = new UiHead("크기가 큰 태그"); poolTotals = UiText.Muted("", 13); poolTitle = new UiHead("", "최근 3시간"); poolSize = new UiText("", 28, true) { Ratio = 1.25f }; poolChart = new UiLineChart(100) { Margin = new Padding(0, S(12), 0, S(8)), Format = v => Fmt.Size((long)v) }; poolFacts = new UiFacts();
            btnScan = UiActions.Button("드라이버 후보 찾기", ScanDrivers); poolDriverButton = UiActions.Button("드라이버 파일 위치", () => { string path; var tag = poolList.Selected; if (tag != null && poolDriverPaths.TryGetValue(tag.Tag, out path)) Explore(path); });
            poolAdvice = UiText.Muted(""); poolAdvice.Margin = new Padding(0, 0, 0, S(12)); poolScanText = UiText.Muted("", 13); poolScanText.Visible = false;
            var card = UiStack.Card(new UiHead("이렇게 해 보세요"), poolAdvice, new UiActions(btnScan, poolDriverButton, UiActions.Button("지금 상태 저장", SaveSnapshotNow), UiActions.Button("프로그램 보기", () => Navigate(NavSections.Processes)), UiActions.Button("지금 크기를 기준점으로", SavePoolBaseline)), poolScanText);
            card.Margin = new Padding(0, S(20), 0, S(12)); poolDetail = new UiStack(poolTitle, poolSize, poolChart, poolFacts, card) { Visible = false };
            return new UiSplit(new UiFill(poolHead, poolList, poolTotals, 8), new UiScroller(poolDetail), .652f, 256);
        }
        static string PoolKind(PoolTag p) { return p.NonPaged > 0 && p.Paged > 0 ? "둘 다" : p.NonPaged > 0 ? "논페이지드" : "페이지드"; }
        string PoolTip(PoolTag p, int column)
        {
            if (column == 1) return "논페이지드 " + Fmt.Size(p.NonPaged) + ", 페이지드 " + Fmt.Size(p.Paged) + "\n논페이지드는 디스크로 내보낼 수 없어 항상 RAM을 차지합니다";
            return column == 3 && p.Total >= Diagnosis.LargePoolTag ? "보통 이렇게 커지지 않습니다. 드라이버가 메모리를 돌려주지 않는지 확인하세요" : null;
        }
        IComparable PoolSortKey(object tag, int column)
        {
            var p = tag as PoolTag; if (p == null) return null; GrowthItem growth;
            return column == 0 ? p.Tag : column == 1 ? PoolKind(p) : column == 2 ? PoolUse(p.Tag) : column == 3 ? (IComparable)p.Total : poolGrowth.TryGetValue(p.Tag.Trim(), out growth) ? growth.PerHour : double.MinValue;
        }
        long PoolDelta(PoolTag p) { long b; return poolBaseline.TryGetValue(p.Tag, out b) ? p.Total - b : p.Total; }
        string PoolDescription(string tag) { string d; return poolDescriptions.TryGetValue(tag, out d) ? d : ""; }
        // 태그를 쓰는 곳: 알려진 설명, 없으면 찾아 둔 드라이버 후보
        string PoolUse(string tag)
        {
            string text = PoolDescription(tag), driver; if (text.Length == 0 && poolCandidates.TryGetValue(tag, out driver)) text = "후보: " + driver; return text.Length == 0 ? "알려진 설명이 없습니다" : text.Replace("·", ", ");
        }
        void SavePoolBaseline()
        {
            if (snap == null || snap.Pools == null) return; poolBaseline.Clear(); foreach (var p in snap.Pools) poolBaseline[p.Tag] = p.Total; UpdatePoolDetail(); lblStatus.Text = "지금 크기를 기준점으로 저장했습니다. 이제부터 달라진 양을 셉니다.";
        }

        void RefreshPoolStatuses()
        {
            poolGrowth.Clear(); poolLeaks.Clear(); poolResourceLevels.Clear();
            foreach (var item in leakTracker.Pools.Growth("pool", LeakTracker.Window, TimeSpan.FromMinutes(10))) poolGrowth[item.Key.Trim()] = item;
            foreach (var item in leakTracker.Leaks().Where(g => g.Kind == "pool")) poolLeaks.Add(item.Key.Trim());
            if (snap != null && snap.Pools != null) foreach (var p in snap.Pools) poolResourceLevels[p.Tag.Trim()] = ResourceLevel(p.Total, Diagnosis.LargePoolTag, Diagnosis.HugePoolTag);
            foreach (string key in poolLeaks) { int level; poolResourceLevels.TryGetValue(key, out level); poolResourceLevels[key] = Math.Max(level, 1); }
        }
        int PoolResourceSeverity(string tag) { int level; return tag != null && poolResourceLevels.TryGetValue(tag.Trim(), out level) ? level : 0; }

        void UpdatePoolList()
        {
            RefreshPoolStatuses(); bool readable = snap.Pools != null; const string about = "커널 풀은 드라이버와 Windows가 직접 쓰는 메모리라 작업 관리자에는 나오지 않습니다.";
            btnScan.Enabled = readable && !poolScanning; poolHead.Note = readable ? "커널 메모리 " + Fmt.GB(snap.KernelNonpaged + snap.KernelPaged) : "";
            poolTotals.Text = "논페이지드 " + Fmt.Size(snap.KernelNonpaged) + PoolPeak(PeakKeys.Nonpaged) + ", 페이지드 " + Fmt.Size(snap.KernelPaged) + PoolPeak(PeakKeys.Paged) + ". 논페이지드가 1 GB를 넘으면 드라이버를 의심해 볼 만합니다.";
            if (!readable)
            {
                poolList.Empty = "읽지 못했습니다"; poolList.SetRows(new PoolTag[0]); SetHeader(NavSections.KernelPool, "커널 풀을 읽지 못했습니다", "관리자 권한으로 다시 실행하면 볼 수 있습니다. 상태 코드는 0x" + snap.PoolStatus.ToString("X8") + "입니다."); UpdatePoolDetail(); return;
            }
            var rows = snap.Pools.OrderByDescending(p => p.Total).Take(80).ToList(); poolMax = rows.Count == 0 ? 0 : rows[0].Total;
            // 작아도 계속 늘고 있거나 다른 화면에서 찾아온 태그는 함께 보여 준다.
            var extra = poolLeaks.Concat(poolGrowth.Values.Where(g => g.PerHour > 0).OrderByDescending(g => g.PerHour).Take(10).Select(g => g.Key.Trim())).Concat(new[] { focusedPoolTag });
            foreach (string tag in extra) { var target = snap.Pools.FirstOrDefault(p => p.Tag.Trim() == tag); if (target != null && !rows.Contains(target)) rows.Add(target); }
            poolList.SetRows(rows);
            var worst = poolLeaks.Where(poolGrowth.ContainsKey).Select(k => poolGrowth[k]).OrderByDescending(g => g.PerHour).FirstOrDefault(); var large = rows.FirstOrDefault(p => p.Total >= Diagnosis.LargePoolTag);
            SetHeader(NavSections.KernelPool, worst != null ? worst.Key.Trim() + " 태그가 시간당 " + Fmt.Size((long)worst.PerHour) + "씩 늘고 있습니다" : large != null ? large.Tag.Trim() + " 태그 하나가 " + Fmt.Size(large.Total) + "를 쓰고 있습니다" : poolGrowth.Count == 0 ? "커널 풀이 " + Fmt.GB(snap.KernelNonpaged + snap.KernelPaged) + "를 쓰고 있습니다" : "계속 커지는 태그가 없습니다",
                about + (worst != null || large != null ? " 돌려주지 않는 드라이버가 있으면 태그 하나가 계속 커집니다." : ""));
            EnsurePoolSelection(); UpdatePoolDetail();
        }
        string PoolPeak(string key) { var p = UiPeaks.Read(peaks, key, null, UiPeaks.Size); return string.IsNullOrEmpty(p.ValueText) ? "" : "(" + p.ValueText + ", " + p.TimeText + ")"; }
        void EnsurePoolSelection()
        {
            if (poolList.Selected != null || poolList.Items.Count == 0) return; var rows = poolList.Items.Cast<ListViewItem>().Select(i => (PoolTag)i.Tag).ToList();
            poolList.Select((rows.FirstOrDefault(p => poolLeaks.Contains(p.Tag.Trim())) ?? rows.FirstOrDefault(p => p.Total >= Diagnosis.LargePoolTag) ?? rows[0]).Tag);
        }
        static DateTime? LargestRise(List<SeriesPoint> series) { long largest = 0; DateTime? time = null; for (int i = 1; i < series.Count; i++) { long delta = series[i].Value - series[i - 1].Value; if (delta > largest) { largest = delta; time = series[i].Time; } } return time; }
        void UpdatePoolDetail()
        {
            var tag = poolList.Selected; poolDetail.Visible = tag != null; if (tag == null || snap == null) return; string key = tag.Tag.Trim(); bool leak = poolLeaks.Contains(key);
            var series = leakTracker.Pools.Series(tag.Tag).Where(p => p.Time >= snap.Time - LeakTracker.Window).ToList(); poolTitle.Text = key; poolSize.Text = Fmt.Size(tag.Total);
            poolChart.Warn = leak; SetSeries(poolChart, series); poolTitle.Note = series.Count > 1 ? "최근 " + CauseView.Span(poolChart.To - poolChart.From) : ""; poolChart.AccessibleName = key + " 크기 추세"; var rise = LargestRise(series);
            string driver; bool scanned = poolCandidates.TryGetValue(tag.Tag, out driver) && !string.IsNullOrEmpty(driver); poolDriverButton.Visible = poolDriverPaths.ContainsKey(tag.Tag);
            poolFacts.Set("종류", PoolKind(tag), "논페이지드", Fmt.Size(tag.NonPaged), "페이지드", Fmt.Size(tag.Paged), "돌려주지 않은 횟수", tag.Outstanding.ToString("N0"), "기록하는 동안 변화", series.Count > 1 ? Fmt.Signed(series.Last().Value - series[0].Value) : "기록을 모으는 중", "가장 크게 늘어난 때", rise.HasValue ? rise.Value.ToString("HH:mm") : "-", "기준점 뒤 변화", Fmt.Signed(PoolDelta(tag)), "후보 드라이버", !scanned ? "아직 찾지 않음" : driver);
            string text = !scanned ? "이 태그를 어느 드라이버가 쓰는지 찾아보세요. 드라이버 파일을 모두 읽으므로 수십 초 걸릴 수 있습니다."
                : driver == "찾지 못함" ? "이 태그가 들어 있는 드라이버 파일을 찾지 못했습니다. Windows 자체에서 쓰는 태그일 수 있습니다."
                : "후보는 " + driver + "입니다. " + (leak || tag.Total >= Diagnosis.LargePoolTag ? "최신 버전으로 바꾼 뒤 하루 동안 지켜보세요. 이미 쌓인 양은 컴퓨터를 다시 시작해야 사라집니다. " : "") + "글자가 우연히 일치한 파일일 수도 있습니다.";
            var together = rise.HasValue ? leakTracker.Top("handles", 30).Where(g => { var at = LargestRise(leakTracker.Handles.Series(g.Key)); return at.HasValue && Math.Abs((at.Value - rise.Value).TotalMinutes) <= 30; }).Take(3).Select(g => g.Label).ToArray() : new string[0];
            if (together.Length > 0) text += "\n비슷한 때에 핸들이 늘어난 프로그램은 " + string.Join(", ", together) + "입니다. 함께 늘었을 뿐 원인이라는 뜻은 아닙니다.";
            poolAdvice.Text = text;
        }

        bool poolScanning;
        void ScanDrivers()
        {
            if (poolScanning || snap == null || snap.Pools == null) return; poolScanning = true; btnScan.Enabled = false; poolScanText.Visible = true; PoolScanMessage("드라이버를 찾는 중입니다");
            var top = snap.Pools.OrderByDescending(p => p.Total).Take(40).Concat(snap.Pools.OrderByDescending(p => p.NonPaged).Take(20)).Concat(poolList.Selected == null ? new PoolTag[0] : new[] { poolList.Selected }).GroupBy(p => p.Tag).Select(g => g.First()).ToList();
            var started = DateTime.Now;
            Task.Run(() => DriverScan.Scan(top, msg => UI(() => { if (poolScanning) PoolScanMessage(msg); }))).ContinueWith(t => UI(() =>
            {
                poolScanning = false; btnScan.Enabled = true;
                if (t.Status != TaskStatus.RanToCompletion) { PoolScanMessage("찾지 못했습니다: " + (t.Exception != null ? t.Exception.GetBaseException().Message : "알 수 없음")); return; }
                poolCandidates = t.Result.ToDictionary(p => p.Key, p => DriverScan.Describe(p.Value));
                poolDriverPaths = t.Result.Where(p => p.Value.Count > 0 && p.Value.Count <= 5).ToDictionary(p => p.Key, p => p.Value.OrderBy(f => DriverScan.IsMicrosoft(AppInfo.Company(f)) ? 1 : 0).First());
                PoolScanMessage("다 찾았습니다(" + (DateTime.Now - started).TotalSeconds.ToString("0") + "초). 후보가 여러 개면 Microsoft가 아닌 회사의 드라이버를 먼저 의심하세요."); UpdateOverview();
            }));
        }
        void PoolScanMessage(string text) { poolScanText.Text = text; }
    }
}
