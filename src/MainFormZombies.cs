using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MemDoctor
{
    // 좀비 프로세스 화면: 누가 남겼는지, 얼마나 빨리 쌓이는지, 어떤 드라이버를 의심할지
    partial class MainForm
    {
        const int ManyZombies = 3000, FewRows = 6;
        ZombieReport zombies;
        bool zombieScanning, zombieDayLoading, zombieShowAll;
        DateTime lastZombieScan = DateTime.MinValue, zombieDayLoaded = DateTime.MinValue;
        List<MemorySample> zombieDay = new List<MemorySample>();
        UiStrip zStrip; UiTable<ZombieParent> zParents; UiTable<KeyValue> zImages; UiTable<SuspectDriver> zDrivers;
        UiHead zTrendHead, zResultHead, zAdviceHead; UiText zAdvice, zLeakText; UiLineChart zTrend; UiFacts zFacts; UiStack zAdviceCard;
        UiButton btnLeakTest, zOpen, zMore;
        string leakTestResult; bool leakFound;
        class KeyValue { public string Name; public int Count; }

        Control BuildZombieTab()
        {
            zStrip = new UiStrip { Margin = new Padding(0, 0, 0, S(16)) };
            zParents = new UiTable<ZombieParent>(p => p.Pid.ToString(), 62,
                new UiColumn<ZombieParent> { Title = "만든 프로그램", Width = 200, Grow = 1, SubBelow = true, Text = ZombieText.Name, Sub = ZombieText.State, Bold = p => true },
                new UiColumn<ZombieParent> { Title = "개수", Width = 100, Right = true, Text = p => p.Count.ToString("N0") + "개" },
                new UiColumn<ZombieParent> { Title = "최근 1분", Width = 90, Right = true, Text = p => p.RecentCount > 0 ? "+" + p.RecentCount.ToString("N0") : "0", Bold = p => p.Running && p.RecentCount > 0, Ink = p => p.Running && p.RecentCount > 0 ? (Color?)Palette.Current.WarnText : null })
            { Empty = "검사하는 중입니다", AccessibleName = "좀비 프로세스를 만든 프로그램", Tip = (p, i) => i > 0 ? null : ZombieText.FullPath(p).Length > 0 ? ZombieText.FullPath(p) : p.PidReused ? "만든 프로그램이 끝난 뒤 이 PID를 다른 프로세스가 쓰고 있습니다" : p.Image };
            zParents.Activated += p => ShowZombieParent(p);
            zMore = UiActions.Button("", () => { zombieShowAll = !zombieShowAll; UpdateZombieTab(); }); zMore.Margin = new Padding(0, S(8), 0, 0); zMore.Visible = false;
            zAdviceHead = new UiHead(""); zAdvice = UiText.Muted(""); zAdvice.Margin = new Padding(0, 0, 0, S(12)); zOpen = UiActions.Button("", () => { var p = ZombieText.Suspect(zombies); if (p != null) ShowZombieParent(p); });
            zAdviceCard = UiStack.Card(zAdviceHead, zAdvice, zOpen); zAdviceCard.Margin = new Padding(0, S(24), 0, 0); zAdviceCard.Visible = false;

            zTrendHead = new UiHead("최근 24시간"); zTrend = new UiLineChart(104) { Format = v => v.ToString("N0") + "개", Margin = new Padding(0, 0, 0, S(24)) }; zResultHead = new UiHead("검사 결과"); zFacts = new UiFacts { Margin = new Padding(0, 0, 0, S(24)) };
            zImages = new UiTable<KeyValue>(k => k.Name, 41, new UiColumn<KeyValue> { Title = "남은 프로세스", Width = 160, Grow = 1, Text = k => k.Name, Bold = k => true }, new UiColumn<KeyValue> { Title = "개수", Width = 100, Right = true, Text = k => k.Count.ToString("N0") + "개" }) { AccessibleName = "종류별 좀비 프로세스" };

            zDrivers = new UiTable<SuspectDriver>(d => d.Name + d.Path, 41,
                new UiColumn<SuspectDriver> { Title = "드라이버", Width = 130, Grow = .15f, Text = d => d.Name, Bold = d => true },
                new UiColumn<SuspectDriver> { Title = "분류", Width = 190, Grow = .25f, Text = d => d.Category.Replace("·", ", "), Bold = d => d.Priority >= 3, Ink = d => d.Priority >= 2 ? (Color?)Palette.Current.WarnText : null },
                new UiColumn<SuspectDriver> { Title = "제조사", Width = 150, Grow = .2f, Text = d => d.Company },
                new UiColumn<SuspectDriver> { Title = "설명", Width = 180, Grow = .4f, Text = d => d.Description, From = 720, Ink = d => Palette.Muted })
            { Empty = "드라이버를 읽는 중입니다", AccessibleName = "Microsoft가 아닌 드라이버", Tip = (d, i) => i == 0 ? d.Path : null };
            btnLeakTest = UiActions.Button("누수 테스트", RunLeakTest); btnLeakTest.Margin = new Padding(0, S(8), 0, S(4)); zLeakText = new UiText("", 14, true) { Margin = new Padding(0, S(6), 0, 0), Visible = false }; zLeakText.Ink = () => leakFound ? Palette.Current.WarnText : Palette.Text;
            var driverHead = new UiHead("의심해 볼 드라이버", "위쪽일수록 의심") { Margin = new Padding(0, S(32), 0, 0) };
            var driverText = UiText.Muted("만든 프로그램이 원인이 아니라면 드라이버가 끝난 프로세스를 놓아주지 않는 것일 수 있습니다. Microsoft가 아닌 드라이버만 모았습니다. 누수 테스트는 짧은 프로세스 20개를 실행해 제대로 사라지는지 확인합니다."); driverText.MaxWidth = 760;
            var tests = new UiStack(driverHead, driverText, btnLeakTest, zLeakText, zDrivers);
            return new UiStack(new UiColumns(new UiStack(new UiHead("누가 남겼나요", "개수 기준"), zStrip, zParents, zMore, zAdviceCard), new UiStack(zTrendHead, zTrend, zResultHead, zFacts, zImages)), tests);
        }
        void ShowZombieParent(ZombieParent p)
        {
            string path = ZombieText.FullPath(p); if (!p.Running || path.Length == 0) { lblStatus.Text = "지금은 실행 중이 아닙니다."; return; } ShowProgram("g:" + path.ToLowerInvariant());
        }

        bool zombieFailed;
        void ScanZombiesAsync()
        {
            if (zombieScanning || closing || snap == null) return;
            zombieScanning = true; lastZombieScan = DateTime.Now; zResultHead.Note = "검사하는 중"; var s = snap;
            Task.Run(() => Zombies.Scan(s)).ContinueWith(t => UI(() =>
            {
                zombieScanning = false; lastZombieScan = DateTime.Now;
                if (t.Status != TaskStatus.RanToCompletion) { zResultHead.Note = "검사 실패"; if (zombies == null) { zombieFailed = true; zParents.Empty = "검사하지 못했습니다. 다시 검사를 눌러 주세요"; zParents.Invalidate(); UpdateZombieTab(); } lblStatus.Text = "좀비 검사 실패: " + (t.Exception != null ? t.Exception.GetBaseException().Message : ""); return; }
                zombieFailed = false; zombies = t.Result; if (snap != null) UpdateOverview();
            }));
        }
        double ZombieScanInterval { get { return zombies == null || double.IsNaN(zombies.Seconds) || double.IsInfinity(zombies.Seconds) ? 60 : Math.Max(60, zombies.Seconds * 10); } }
        void LoadDriversAsync()
        {
            Task.Run(() => Zombies.ThirdPartyDrivers()).ContinueWith(t => UI(() =>
            {
                if (t.Status == TaskStatus.RanToCompletion) { zDrivers.Empty = "Microsoft가 아닌 드라이버가 없습니다"; zDrivers.SetRows(t.Result); }
                else { zDrivers.Empty = "드라이버 목록을 읽지 못했습니다"; zDrivers.Invalidate(); }
            }));
        }
        void RunLeakTest()
        {
            btnLeakTest.Enabled = false; leakFound = false; zLeakText.Visible = true; zLeakText.Text = "누수 테스트 중입니다. whoami.exe를 20번 실행하고 2.5초 기다립니다.";
            Task.Run(() => Zombies.LeakTest(20)).ContinueWith(t => UI(() =>
            {
                btnLeakTest.Enabled = true; string when = DateTime.Now.ToString("HH:mm:ss"); leakFound = t.Status == TaskStatus.RanToCompletion && t.Result[0] > 0;
                leakTestResult = t.Status != TaskStatus.RanToCompletion ? "누수 테스트 실패: " + (t.Exception != null ? t.Exception.GetBaseException().Message : "")
                    : !leakFound ? when + " 결과: 실행한 " + t.Result[1] + "개가 모두 사라졌습니다. 지금은 새 좀비가 생기지 않습니다."
                    : when + " 결과: 실행한 " + t.Result[1] + "개 중 " + t.Result[0] + "개가 사라지지 않았습니다. 컴퓨터 전체에서 좀비가 쌓이고 있습니다.";
                zLeakText.Text = leakTestResult;
            }));
        }
        // 저장해 둔 기록에서 하루치 개수를 읽는다. 기록을 끄면 앱을 켠 뒤의 값만 쓴다.
        async void LoadZombieDay()
        {
            if (historyStore == null || zombieDayLoading || (DateTime.Now - zombieDayLoaded).TotalMinutes < 5) return; zombieDayLoading = true;
            try { var now = DateTime.Now; var loaded = await Task.Run(() => historyStore.Load(now.AddHours(-24), now, 300)); if (closing || IsDisposed) return; zombieDay = loaded.ToList(); zombieDayLoaded = now; UpdateZombieTrend(); }
            catch (Exception ex) { zombieDayLoaded = DateTime.Now; if (!closing && !IsDisposed) lblStatus.Text = "기록을 읽지 못했습니다: " + ex.Message; }
            finally { zombieDayLoading = false; }
        }
        void UpdateZombieTrend()
        {
            var last = zombieDay.Count == 0 ? DateTime.MinValue : zombieDay[zombieDay.Count - 1].Time; var points = zombieDay.Concat(memoryHistory.Samples.Where(m => m.Time > last)).Where(m => m.Zombies >= 0).Select(m => new KeyValuePair<DateTime, double>(m.Time, m.Zombies)).ToList();
            zTrend.Points = points; zTrend.Warn = zombies != null && zombies.Count > ManyZombies;
            if (points.Count > 1)
            {
                zTrend.From = points[0].Key; zTrend.To = points[points.Count - 1].Key; double change = points[points.Count - 1].Value - points[0].Value; zTrend.Max = points.Max(p => p.Value) * 1.1 + 1; zTrend.Gap = TimeSpan.FromMinutes(15);
                zTrendHead.Text = "최근 " + ((zTrend.To - zTrend.From).TotalHours > 23 ? "24시간" : CauseView.Span(zTrend.To - zTrend.From)); zTrendHead.Note = change == 0 ? "변화 없음" : Math.Abs(change).ToString("N0") + "개 " + (change > 0 ? "증가" : "감소");
                zTrend.Axis = new[] { points[0].Key.ToString("HH:mm") + "에 " + points[0].Value.ToString("N0") + "개", "지금 " + points[points.Count - 1].Value.ToString("N0") + "개" };
            }
            zTrend.AccessibleName = "좀비 프로세스 개수 추세, " + zTrendHead.Text + ", " + zTrendHead.Note; UiFlow.Reflow(zTrend); zTrend.Invalidate();
        }

        void UpdateZombieTab()
        {
            LoadZombieDay(); UpdateZombieTrend(); var z = zombies; if (z == null) { SetHeader(NavSections.Zombies, zombieFailed ? "좀비 프로세스를 검사하지 못했습니다" : "좀비 프로세스를 검사하고 있습니다", "이미 끝났지만 사라지지 못하고 남아 있는 프로세스를 셉니다."); return; }
            bool many = z.Count > ManyZombies; long unknown = MemoryMath.UnknownCommit(snap);
            var names = z.ByParent.GroupBy(ZombieText.Name).Select(g => new KeyValue { Name = g.Key, Count = g.Sum(p => p.Count) }).OrderByDescending(g => g.Count).ToList(); var top = names.FirstOrDefault();
            SetHeader(NavSections.Zombies, z.Count == 0 ? "좀비 프로세스가 없습니다" : !many ? "좀비 프로세스는 " + z.Count.ToString("N0") + "개로 많지 않습니다" : top != null && top.Count > z.Count / 3 ? "좀비 " + z.Count.ToString("N0") + "개 중 " + top.Count.ToString("N0") + "개는 " + top.Name + "에서 나왔습니다" : "좀비 프로세스가 " + z.Count.ToString("N0") + "개 쌓였습니다",
                "이미 끝났지만 누군가 놓아주지 않아 남아 있는 프로세스입니다." + (many ? " 출처 불명 메모리가 모두 좀비 때문이라면 하나에 약 " + Fmt.Size(unknown / z.Count) + "씩입니다." : " 수백 개까지는 흔합니다."));

            var parts = names.Take(4).Select((n, i) => Part(n.Name, n.Count, many && i == 0 ? (Func<Color>)(() => Palette.Current.Segments[6]) : () => Palette.Current.Segments[i])).ToList();
            parts.Add(Part("그 외", z.Count - names.Take(4).Sum(n => n.Count), () => Palette.Current.Segments[4])); zStrip.Set(parts);
            zParents.Empty = "남아 있는 프로세스가 없습니다"; zParents.SetRows(zombieShowAll ? z.ByParent : z.ByParent.Take(FewRows)); zMore.Visible = Math.Max(z.ByParent.Count, z.ByImage.Count) > FewRows; string more = zombieShowAll ? "줄여 보기" : "목록 모두 보기"; if (zMore.Text != more) zMore.Text = more;
            zImages.SetRows((zombieShowAll ? z.ByImage : z.ByImage.Take(FewRows)).Select(k => new KeyValue { Name = k.Key, Count = k.Value }));
            if (!zombieScanning) zResultHead.Note = z.Time.ToString("HH:mm:ss") + "에 확인";
            zFacts.Set("최근 1분에 생긴 것", "+" + z.LastMinute.ToString("N0") + "개", "확인한 PID", z.PidsProbed.ToString("N0") + "개", "권한이 없어 못 연 PID", z.AccessDenied.ToString("N0") + "개", "가장 오래된 것", z.OldestExit.HasValue ? z.OldestExit.Value.ToString("M월 d일 HH:mm") + " 종료" : "-", "걸린 시간", z.Seconds.ToString("0.0") + "초", "자동 검사", ZombieScanInterval.ToString("0") + "초마다");
            UpdateZombieAdvice(z, many);
        }
        static StripItem Part(string name, int count, Func<Color> fill) { return new StripItem { Label = name, Value = Math.Max(0, count), Big = count.ToString("N0"), Unit = "개", Fill = fill, Tip = name + "  " + count.ToString("N0") + "개" }; }
        void UpdateZombieAdvice(ZombieReport z, bool many)
        {
            zAdviceCard.Visible = z.Count > 1000; if (z.Count <= 1000) return; var suspect = ZombieText.Suspect(z); var text = new List<string>(); zOpen.Visible = suspect != null; string name = suspect == null ? "" : ZombieText.Name(suspect);
            zAdviceHead.Text = suspect != null ? name + " 다시 시작해 보기" : "컴퓨터를 다시 시작해 보기"; if (suspect != null && zOpen.Text != name + " 보기") zOpen.Text = name + " 보기";
            if (suspect != null) text.Add("만든 프로그램이 끝나면 그 프로그램이 붙잡고 있던 좀비도 함께 정리될 수 있습니다. 작업을 저장한 뒤 종료하세요.");
            if (z.MaxHandleOwner != null) text.Add(z.MaxHandleCount < z.Count / 2
                ? "핸들을 가장 많이 가진 " + z.MaxHandleOwner + "도 " + z.MaxHandleCount.ToString("N0") + "개뿐이라 좀비 수에 훨씬 못 미칩니다. 프로그램이 아니라 드라이버가 놓아주지 않는 것으로 보입니다."
                : z.MaxHandleOwner + "에 핸들이 " + z.MaxHandleCount.ToString("N0") + "개 있어 좀비를 붙잡고 있을 수 있습니다. 이 프로그램을 종료하면 사라질 수 있습니다.");
            if (many) text.Add("그래도 남으면 컴퓨터를 '다시 시작'하세요. 빠른 시작이 켜져 있으면 '시스템 종료'로는 좀비가 남습니다. 다시 쌓이면 아래 드라이버의 프로그램을 위에서부터 하나씩 멈추고 누수 테스트로 확인하세요.");
            zAdvice.Text = string.Join("\n", text);
        }
    }
}
