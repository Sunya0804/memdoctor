using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

// 누수 추적·편의 기능 검증: 핸들·GDI 수집, 증가 추적(풀 태그·프로그램·핸들), 스냅샷 비교, 보고서, 게임 전 정리 프리셋, 작업 스케줄러 시작 항목.
// 파일은 결과 폴더 안에만 만든다. 작업 스케줄러는 실제로 바꾸지 않는다 (가짜 XML·가짜 schtasks).
namespace MemDoctor.Tests
{
    static class Stage4Tests
    {
        public static IEnumerable<KeyValuePair<string, Action>> All(string outDir)
        {
            yield return T("핸들·GDI·USER 수집과 묶음 합계", GuiResourcesReal);
            yield return T("증가 추적: 간격·끊김·0 처리·기울기", SeriesBasics);
            yield return T("증가 추적: 파일 기록·이어 붙이기", () => SeriesStoreRoundTrip(outDir));
            yield return T("프로그램 기록: 가장 가까운 시점·1시간 전 차이·자정", () => AppUsageLookup(outDir));
            yield return T("누수 판정: 풀 태그·프로그램·핸들 → 진단·알림", LeakDetection);
            yield return T("자식 프로세스 누수: 꾸준히 쌓임 → 진단·알림", ChildLeakDetection);
            yield return T("자식 프로세스 누수: 제외 규칙과 끊김·정리", ChildLeakRules);
            yield return T("크기 판정: 큰 풀 태그·핸들·GDI (증가 없이)", LargeStatic);
            yield return T("테마 6종: 색·대비·설정값", Palettes);
            yield return T("최댓값: 메모리·CPU·GPU·네트워크·디스크", Peaks);
            yield return T("스냅샷: 저장·목록·불러오기·비교", () => SnapshotCompare(outDir));
            yield return T("보고서: 내용·가리기·그래프", () => ReportBuild(outDir));
            yield return T("게임 전 정리 프리셋", Presets);
            yield return T("작업 스케줄러 시작 항목 (가짜 XML)", TasksFake);
            yield return T("작업 스케줄러 시작 항목 (실제, 읽기만)", TasksReal);
        }

        static KeyValuePair<string, Action> T(string n, Action a) { return new KeyValuePair<string, Action>(n, a); }
        static void Check(bool c, string m) { if (!c) throw new Exception(m); }
        static void Equal<TV>(TV e, TV a, string w) { if (!EqualityComparer<TV>.Default.Equals(e, a)) throw new Exception(w + ": expected " + e + ", actual " + a); }
        const long GB = 1L << 30, MB = 1L << 20;

        static void GuiResourcesReal()
        {
            var s = new Collector().Take(false);
            int self = System.Diagnostics.Process.GetCurrentProcess().Id;
            var me = s.Procs.First(p => p.Pid == self);
            Check(me.GdiObjects >= 0 && me.UserObjects >= 0 && me.HandleCount > 0, "자기 프로세스 GDI/USER/핸들");
            var groups = Grouping.Groups(s);
            var g = groups.First(r => r.Targets.Any(t => t.Key == self) || r.Exe.Equals(me.Name, StringComparison.OrdinalIgnoreCase));
            Check(g.Handles >= me.HandleCount, "묶음 핸들 합계");
            Check(groups.Sum(r => r.Handles) == s.Procs.Where(p => p.Pid != 0).Sum(p => (long)p.HandleCount), "전체 핸들 합계 일치");
            Check(s.Procs.Count(p => p.GdiObjects >= 0) > 10, "여러 프로세스 GDI 수집");
            var off = new Collector { CollectGuiResources = false }.Take(false);
            Check(off.Procs.All(p => p.GdiObjects == -1), "끄면 수집 안 함");
            Console.WriteLine("      GDI 수집 " + s.Procs.Count(p => p.GdiObjects >= 0) + "/" + s.Procs.Count + "개, 자기 GDI " + me.GdiObjects + " USER " + me.UserObjects);
        }

        static List<KeyValuePair<string, long>> KV(params object[] pairs)
        {
            var l = new List<KeyValuePair<string, long>>();
            for (int i = 0; i < pairs.Length; i += 2) l.Add(new KeyValuePair<string, long>((string)pairs[i], Convert.ToInt64(pairs[i + 1])));
            return l;
        }

        static void SeriesBasics()
        {
            var t0 = new DateTime(2026, 10, 20, 9, 0, 0);
            var z = new SeriesTracker(TimeSpan.FromMinutes(1), TimeSpan.FromHours(1), true);
            Check(z.Add(t0, KV("A", 10, "B", 5)), "첫 기록");
            Check(!z.Add(t0.AddSeconds(30), KV("A", 11)), "간격 미만 무시");
            Check(z.Add(t0.AddMinutes(1), KV("A", 12)), "1분 뒤");
            Equal(0L, z.Series("B").Last().Value, "없어진 풀 태그는 0");
            z.Add(t0.AddMinutes(2), KV("A", 13));
            z.Add(t0.AddMinutes(70), KV("A", 20));
            Equal(0, z.Series("B").Count, "보관 기간이 지나고 0만 남으면 삭제");
            Equal(1, z.Series("A").Count, "1시간 넘은 기록은 잘림 (0·1·2분 → 70분만 남음)");

            var b = new SeriesTracker(TimeSpan.FromMinutes(1), TimeSpan.FromHours(6), false);
            b.Add(t0, KV("app", 100)); b.Add(t0.AddMinutes(1), KV("other", 1));
            Equal(0, b.Series("app").Count, "프로그램이 사라지면 기록을 끊음");
            Check(!b.Add(t0, KV("app", 1)), "시각이 거꾸로 가면 무시");

            var g = new SeriesTracker(TimeSpan.FromMinutes(1), TimeSpan.FromHours(6), true);
            var rnd = new Random(1);
            for (int i = 0; i <= 60; i++) g.Add(t0.AddMinutes(i), KV("lin", 1000 * MB + i * MB, "noise", 500 * MB + rnd.Next(0, 200) * MB, "down", 900 * MB - i * MB));
            var growth = g.Growth("pool", TimeSpan.FromHours(3), TimeSpan.FromMinutes(30));
            var lin = growth.Single(x => x.Key == "lin");
            Check(Math.Abs(lin.PerHour - 60 * MB) < MB && lin.Fit > 0.99 && lin.Change == 60 * MB && lin.Current == 1060 * MB, "직선 증가: " + lin.PerHour / MB + " MB/h, fit " + lin.Fit);
            Check(growth.Single(x => x.Key == "noise").Fit < 0.3, "들쭉날쭉하면 꾸준함 낮음");
            Equal("lin", growth[0].Key, "증가 큰 순");
            Check(growth.Last().Key == "down" && growth.Last().PerHour < 0, "감소는 맨 뒤");
            Equal(0, g.Growth("pool", TimeSpan.FromHours(3), TimeSpan.FromHours(2)).Count, "기간 부족이면 판정 안 함");
        }

        static void SeriesStoreRoundTrip(string outDir)
        {
            string folder = Path.Combine(outDir, "series-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            var store = new SeriesStore(folder, "apps", TimeSpan.FromMinutes(5), 2);
            var t0 = new DateTime(2026, 10, 20, 23, 50, 0);
            int written = 0;
            for (int i = 0; i < 30; i++)
                if (store.Append(t0.AddMinutes(i), KV("g:c:\\a,b.exe", 100 + i), new Dictionary<string, string> { { "g:c:\\a,b.exe", "이름, 쉼표" } })) written++;
            Equal(6, written, "5분 간격");
            var names = new Dictionary<string, string>();
            var map = store.Load(t0, t0.AddHours(1), names);
            Equal(1, map.Count, "키 하나");
            var key = map.Keys.Single();
            Equal("g:c:\\a b.exe", key, "쉼표는 공백으로");
            Equal("이름  쉼표", names[key], "이름");
            Equal(6, map[key].Count, "자정 넘어 두 파일에서 읽기");
            File.AppendAllText(store.FileFor(t0), "깨진,줄\n");
            Equal(6, store.Load(t0, t0.AddHours(1))[key].Count, "깨진 줄 무시");
            Equal(1, store.Prune(t0.AddDays(2)), "2일 보관 → 첫날 파일 삭제");

            var lt = new LeakTracker(folder);
            var s = Snap(t0.AddHours(3), 100 * MB, 2 * GB, 1000);
            lt.Add(s, Grouping.Groups(s));
            var past = lt.ReadPast(t0.AddHours(3));
            Check(past.Pools != null && past.Pools.ContainsKey("PCM1"), "지난 기록 읽기 (방금 쓴 것)");
            var fresh = new LeakTracker(null);
            Check(fresh.ReadPast(DateTime.Now).Pools == null && fresh.Prune(DateTime.Now) == 0, "폴더 없으면 파일 작업 없음");
            var seeded = new LeakTracker(null);
            seeded.Seed(past);
            Equal(1, seeded.Pools.Series("PCM1").Count, "Seed");
        }

        static void AppUsageLookup(string outDir)
        {
            string folder = Path.Combine(outDir, "usage-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            var store = new SeriesStore(folder, "apps", TimeSpan.FromMinutes(5), 7);
            var names = new Dictionary<string, string> { { "a", "Alpha" }, { "b", "Beta" }, { "c", "Gamma" }, { "d", "Delta" } };
            var day = new DateTime(2026, 10, 20);
            var t0 = day.AddHours(9); var t1 = day.AddHours(10); var t2 = day.AddHours(10).AddMinutes(6); var t3 = day.AddHours(11).AddMinutes(6);
            Check(store.Append(t0, KV("a", 100 * MB, "b", 300 * MB), names), "09:00 기록");
            Check(store.Append(t1, KV("a", 200 * MB, "b", 100 * MB, "c", 50 * MB), names), "10:00 기록");
            Check(store.Append(t2, KV("a", 260 * MB, "d", 40 * MB, "e", 30 * MB), names), "10:06 기록");
            Check(store.Append(t3, KV("a", 500 * MB, "b", 150 * MB, "d", 60 * MB), names), "11:06 기록");
            File.AppendAllText(store.FileFor(day), "깨진,줄\n" + t1.ToString("yyyy-MM-dd'T'HH:mm:ss") + ",bad,숫자아님,깨짐\n" + day.AddHours(10).AddMinutes(20).ToString("yyyy-MM-dd'T'HH:mm:ss") + ",ghost,숫자아님,유령\n");
            var lt = new LeakTracker(folder);

            // 가장 가까운 기록: 10:00. 1시간 전(09:00)과의 차이. 09:00 목록에 없는 c는 모름.
            var u1 = lt.AppsAt(t1);
            Check(u1 != null, "10:00 기록");
            Equal(t1, u1.Time, "실제 기록 시각");
            CollectionsEqual(new[] { "a", "b", "c" }, u1.Apps.Select(x => x.Key), "할당 많은 순");
            Equal("Alpha", u1.Apps[0].Name, "이름");
            Equal(100 * MB, u1.Apps[0].Change.Value, "a 1시간 전보다");
            Equal(-200 * MB, u1.Apps[1].Change.Value, "b 1시간 전보다");
            Check(u1.Apps[2].Change == null, "1시간 전 목록에 없으면 모름");

            // 가까운 쪽 고르기, 같은 거리면 앞 시각, 이름이 없으면 키
            Equal(t1, lt.AppsAt(t1.AddMinutes(2).AddSeconds(30)).Time, "10:02:30 → 10:00");
            Equal(t1, lt.AppsAt(t1.AddMinutes(3)).Time, "같은 거리면 앞 시각");
            var u3 = lt.AppsAt(t1.AddMinutes(4));
            Equal(t2, u3.Time, "10:04 → 10:06");
            Check(u3.Apps.All(x => x.Change == null), "1시간 전(09:06) 기록이 없으면 모두 모름");
            Equal("e", u3.Apps.Last().Name, "이름이 비면 키");

            // 11:06: 1시간 전(10:06) 기록이 있고, 그때 없던 b만 모름
            var u4 = lt.AppsAt(t3.AddMinutes(2));
            Equal(t3, u4.Time, "11:06");
            Equal(240 * MB, u4.Apps.Single(x => x.Key == "a").Change.Value, "a 10:06 대비");
            Check(u4.Apps.Single(x => x.Key == "b").Change == null, "10:06 목록에 없던 b는 모름");
            Equal(20 * MB, u4.Apps.Single(x => x.Key == "d").Change.Value, "d 10:06 대비");

            // 허용 차이 ±5분: 꼭 5분은 포함, 5분 1초는 밖. 깨진 줄은 건너뛴다.
            var edge = lt.AppsAt(t2.AddMinutes(5));
            Check(edge != null && edge.Time == t2, "꼭 5분 차이는 포함");
            Check(lt.AppsAt(t2.AddMinutes(5).AddSeconds(1)) == null, "5분 1초 밖은 null");
            Check(lt.AppsAt(t2.AddMinutes(15)) == null, "깨진 줄뿐이면 기록 없음");

            // 파일 없음, 폴더 없음
            var none = new LeakTracker(Path.Combine(outDir, "usage-none-" + Guid.NewGuid().ToString("N").Substring(0, 8)));
            Check(none.AppsAt(t1) == null, "파일이 없으면 null");
            Check(new LeakTracker(null).AppsAt(t1) == null, "폴더가 없으면 null");
            Check(new SeriesStore(Path.Combine(outDir, "usage-nofile-" + Guid.NewGuid().ToString("N").Substring(0, 8)), "apps", TimeSpan.FromMinutes(5), 7).Nearest(t1, TimeSpan.FromMinutes(5)) == null, "SeriesStore: 파일 없음");

            // 자정 경계: 00:01 → 전날 23:57 파일에서 찾기
            string mid1 = Path.Combine(outDir, "usage-mid1-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            var s1 = new SeriesStore(mid1, "apps", TimeSpan.FromMinutes(5), 7);
            var day1 = day; var day2 = day.AddDays(1);
            Check(s1.Append(day1.AddHours(23).AddMinutes(57), KV("a", 100 * MB), names), "23:57 기록");
            var m1 = new LeakTracker(mid1).AppsAt(day2.AddMinutes(1));
            Check(m1 != null && m1.Time == day1.AddHours(23).AddMinutes(57) && m1.Apps.Single().Commit == 100 * MB && m1.Apps.Single().Change == null, "자정 직후 → 전날 파일");

            // 자정 경계: 23:59 → 다음 날 00:02 파일에서 찾기
            string mid2 = Path.Combine(outDir, "usage-mid2-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            var s2 = new SeriesStore(mid2, "apps", TimeSpan.FromMinutes(5), 7);
            var next = day2.AddMinutes(2);
            Check(s2.Append(next, KV("a", 200 * MB), names), "00:02 기록");
            var m2 = new LeakTracker(mid2).AppsAt(day1.AddHours(23).AddMinutes(59));
            Check(m2 != null && m2.Time == next && m2.Apps.Single().Commit == 200 * MB, "자정 직전 → 다음 날 파일");

            // 자정을 넘는 1시간 전 차이: 00:57 → 1시간 전 23:57
            string mid3 = Path.Combine(outDir, "usage-mid3-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            var s3 = new SeriesStore(mid3, "apps", TimeSpan.FromMinutes(5), 7);
            var late = day1.AddHours(23).AddMinutes(57);
            Check(s3.Append(late, KV("a", 100 * MB, "b", 50 * MB), names), "23:57 기록");
            Check(s3.Append(late.AddHours(1), KV("a", 160 * MB, "c", 10 * MB), names), "00:57 기록");
            var m3 = new LeakTracker(mid3).AppsAt(late.AddHours(1).AddMinutes(3));
            Check(m3 != null && m3.Time == late.AddHours(1), "00:57 기록");
            Equal(60 * MB, m3.Apps.Single(x => x.Key == "a").Change.Value, "자정 넘는 1시간 전 차이");
            Check(m3.Apps.Single(x => x.Key == "c").Change == null, "전날 23:57 목록에 없던 c는 모름");
        }

        static Snapshot Snap(DateTime t, long pcm1, long appCommit, int handles)
        {
            var s = new Snapshot { PerfOk = true, ProcsOk = true, Time = t, PhysTotal = 64 * GB, PhysAvail = 32 * GB, CommitTotal = 40 * GB, CommitLimit = 80 * GB, KernelNonpaged = 2 * GB, KernelPaged = 1 * GB };
            s.Procs.Add(new ProcInfo { Pid = 100, Name = "leaky.exe", Commit = appCommit, HandleCount = handles, GdiObjects = 10, UserObjects = 5 });
            s.Procs.Add(new ProcInfo { Pid = 101, Name = "steady.exe", Commit = 1 * GB, HandleCount = 300, GdiObjects = 10, UserObjects = 5 });
            s.Pools = new List<PoolTag> { new PoolTag { Tag = "PCM1", NonPaged = pcm1 }, new PoolTag { Tag = "Ok  ", NonPaged = 300 * MB } };
            return s;
        }

        static void Palettes()
        {
            Equal(6, ThemePalettes.All.Count, "테마 수");
            Check(ThemePalettes.All.Select(p => p.Id).SequenceEqual(ThemePalettes.Ids), "Id 순서");
            foreach (var p in ThemePalettes.All)
            {
                Check(ThemePalettes.Contrast(p.Text, p.Background) >= 7, p.Id + " 본문 대비");
                Check(ThemePalettes.Contrast(p.Text, p.Surface) >= 7, p.Id + " 카드 글자 대비");
                Check(ThemePalettes.Contrast(p.Muted, p.Surface) >= 4.5, p.Id + " 보조 글자 대비 " + ThemePalettes.Contrast(p.Muted, p.Surface).ToString("0.0"));
                Check(ThemePalettes.Contrast(p.Faint, p.Sidebar) >= 4.5, p.Id + " 메뉴 묶음 제목 대비 " + ThemePalettes.Contrast(p.Faint, p.Sidebar).ToString("0.0"));
                Check(ThemePalettes.Contrast(p.AccentText, p.Accent) >= 4.5, p.Id + " 주 버튼 글자 대비 " + ThemePalettes.Contrast(p.AccentText, p.Accent).ToString("0.0"));
                Check(ThemePalettes.Contrast(p.WarnBadgeText, p.WarnBadge) >= 4.5 && ThemePalettes.Contrast(p.BadBadgeText, p.BadBadge) >= 4.5 && ThemePalettes.Contrast(p.InfoBadgeText, p.InfoBadge) >= 4.5, p.Id + " 칩 대비");
                Check(ThemePalettes.Contrast(p.WarnText, p.Surface) >= 3 && ThemePalettes.Contrast(p.BadText, p.Surface) >= 3, p.Id + " 큰 수치 대비");
                Check(p.IsDark == (ThemePalettes.Contrast(p.Background, System.Drawing.Color.Black) < ThemePalettes.Contrast(p.Background, System.Drawing.Color.White)), p.Id + " IsDark");
            }
            Equal("system", ThemePalettes.Normalize(null), "빈 값");
            Equal("system", ThemePalettes.Normalize("sepia"), "모르는 값");
            Equal("midnight", ThemePalettes.Normalize(" Midnight "), "대소문자·공백");
            Equal("dark", ThemePalettes.Resolve("system", true, false).Id, "시스템 어두움");
            Equal("light", ThemePalettes.Resolve("system", false, false).Id, "시스템 밝음");
            Equal("light", ThemePalettes.Resolve("light", true, false).Id, "예전 설정값 light");
            Equal("nord", ThemePalettes.Resolve("nord", true, false).Id, "노르딕");
            Equal("contrast", ThemePalettes.Resolve("nord", false, true).Id, "Windows 고대비 우선");
            Equal(7, ThemePalettes.Choices().Count, "선택지 = 시스템 + 6");
            Equal(ThemeMode.System, AppTheme.Parse("graphite"), "예전 Parse는 모르는 값을 System으로");
        }

        static HardwareSnapshot Hw(DateTime t, double interval, double? cpu, double? gpu, double? gpuTemp, double recv, double? diskRead)
        {
            var h = new HardwareSnapshot { Time = t, IntervalSeconds = interval };
            h.Cpu.UsagePercent = cpu;
            h.Cpu.PerCore.Add(new CpuCoreSample { Index = 3, UsagePercent = cpu });
            h.Gpus.Add(new GpuInfo { Luid = "L1", UsagePercent = gpu, TemperatureC = gpuTemp, DedicatedUsedBytes = 2 * GB });
            h.Network.TotalReceiveBps = recv;
            h.Network.Adapters.Add(new NetAdapterInfo { Id = "eth", ReceiveBps = recv });
            h.Storage.Disks.Add(new PhysicalDiskInfo { Number = 0, ReadBps = diskRead, TemperatureC = 40 });
            return h;
        }

        static void Peaks()
        {
            var t0 = new DateTime(2026, 10, 22, 12, 0, 0);
            var p = new SessionPeaks();
            Check(p.Get(PeakKeys.CpuUsage) == null && p.Count == 0, "처음엔 없음");

            // 첫 표본(간격 0)의 사용률·속도는 믿을 수 없어 건너뛰고, 온도·메모리 같은 순간값은 받는다.
            p.Observe(Hw(t0, 0, 100, 100, 60, 999 * MB, 999 * MB));
            Check(p.Get(PeakKeys.CpuUsage) == null && p.Get(PeakKeys.Gpu("L1", "usage")) == null && p.Get(PeakKeys.NetReceive) == null, "첫 표본 사용률 제외");
            Equal(60.0, p.Get(PeakKeys.Gpu("L1", "temp")).Value.Value, "첫 표본 온도는 기록");

            p.Observe(Hw(t0.AddSeconds(3), 3, 40, 70, 72, 5 * MB, 10 * MB));
            p.Observe(Hw(t0.AddSeconds(6), 3, 85, 30, null, 1 * MB, null));
            p.Observe(Hw(t0.AddSeconds(9), 3, 85, double.NaN, 65, -1, 20 * MB));
            var cpu = p.Get(PeakKeys.CpuUsage).Value;
            Check(cpu.Value == 85 && cpu.Time == t0.AddSeconds(6), "같은 값이면 처음 찍은 시각 유지");
            Equal(85.0, p.Get(PeakKeys.CpuCore(3)).Value.Value, "코어별");
            Equal(70.0, p.Get(PeakKeys.Gpu("L1", "usage")).Value.Value, "NaN 무시");
            Equal(72.0, p.Get(PeakKeys.Gpu("L1", "temp")).Value.Value, "null 무시");
            Equal((double)(2 * GB), p.Get(PeakKeys.Gpu("L1", "dedicated")).Value.Value, "GPU 메모리");
            Equal((double)(5 * MB), p.Get(PeakKeys.NetReceive).Value.Value, "음수 무시");
            Equal((double)(5 * MB), p.Get(PeakKeys.Adapter("eth", false)).Value.Value, "어댑터별");
            Equal((double)(20 * MB), p.Get(PeakKeys.Disk(0, "read")).Value.Value, "디스크 읽기");
            Check(p.Get(PeakKeys.Gpu("L2", "usage")) == null && p.Get(PeakKeys.CpuTemp) == null, "없는 항목은 null");

            var s = Snap(t0, 600 * MB, 2 * GB, 1000);
            s.PhysTotal = 64 * GB; s.PhysAvail = 24 * GB; s.CommitTotal = 48 * GB; s.CommitLimit = 64 * GB; s.KernelNonpaged = 3 * GB;
            p.Observe(s);
            s.Time = t0.AddMinutes(1); s.PhysAvail = 30 * GB; s.CommitTotal = 40 * GB;
            p.Observe(s);
            Equal((double)(40 * GB), p.Get(PeakKeys.RamUsed).Value.Value, "RAM 최고");
            Equal(t0, p.Get(PeakKeys.RamUsed).Value.Time, "RAM 최고 시각");
            Equal(75.0, p.Get(PeakKeys.CommitPercent).Value.Value, "커밋 % 최고");
            Equal((double)(3 * GB), p.Get(PeakKeys.Nonpaged).Value.Value, "논페이지드");
            p.Observe(new Snapshot { PerfOk = false, Time = t0, PhysTotal = 999 * GB });
            Equal((double)(40 * GB), p.Get(PeakKeys.RamUsed).Value.Value, "실패한 스냅샷 무시");

            var before = p.Since;
            p.Reset();
            Check(p.Count == 0 && p.Since >= before && p.Get(PeakKeys.CpuUsage) == null, "초기화");
        }

        static void LargeStatic()
        {
            var t = new DateTime(2026, 10, 20, 18, 0, 0);
            var s = Snap(t, 935 * MB, 1 * GB, 267230);
            s.Pools[0].Outstanding = 900982;
            s.Pools.Add(new PoolTag { Tag = "PIM1", NonPaged = 800 * MB });
            s.Procs[1].GdiObjects = 9600;
            var groups = Grouping.Groups(s);
            var r = Diagnosis.Evaluate(new DiagnosisInput { Snap = s, Groups = groups, IsAdmin = true, PoolCandidates = new Dictionary<string, string> { { "PCM1", "nvlddmkm.sys" } } });
            var pool = r.Findings.Single(f => f.Id == "pooltag.large");
            Equal(FindingLevel.Warning, pool.Level, "768MB~2GB는 주의");
            Check(pool.Title.Contains("PCM1") && pool.Detail.Contains("900,982") && pool.Detail.Contains("nvlddmkm.sys") && pool.Detail.Contains("'PIM1'"), "풀 태그 설명: " + pool.Detail);
            var h = r.Findings.Single(f => f.Id == "handles.large");
            Check(h.Level == FindingLevel.Warning && h.Value == "267,230개" && h.Detail.Contains("PID 100"), "핸들 26만: " + h.Value);
            var gui = r.Findings.Single(f => f.Id == "gui.large");
            Check(gui.Level == FindingLevel.Critical && gui.Title.Contains("GDI") && gui.Value == "9,600개", "GDI 9600은 위험");

            // 증가 중으로 이미 보고한 태그는 크기 판정에서 뺀다. 남은 PIM1이 대신 나온다.
            var leak = new GrowthItem { Kind = "pool", Key = "PCM1", Label = "PCM1", PerHour = 30 * MB, Change = 60 * MB, Current = 935 * MB, Span = TimeSpan.FromHours(2), Fit = 0.9 };
            r = Diagnosis.Evaluate(new DiagnosisInput { Snap = s, Groups = groups, IsAdmin = true, Leaks = new List<GrowthItem> { leak } });
            Check(r.Findings.Any(f => f.Id == "pooltag.trend"), "증가 카드 유지");
            Check(r.Findings.Single(f => f.Id == "pooltag.large").Title.Contains("PIM1"), "중복 제외 후 PIM1");

            // 위험 기준과 기준 미만
            s.Pools[0].NonPaged = 2 * GB; s.Procs[0].HandleCount = 500000;
            r = Diagnosis.Evaluate(new DiagnosisInput { Snap = s, Groups = groups, IsAdmin = true });
            Equal(FindingLevel.Critical, r.Findings.Single(f => f.Id == "pooltag.large").Level, "2GB 위험");
            Equal(FindingLevel.Critical, r.Findings.Single(f => f.Id == "handles.large").Level, "50만 위험");
            var normal = Snap(t, 700 * MB, 1 * GB, 99999);
            r = Diagnosis.Evaluate(new DiagnosisInput { Snap = normal, IsAdmin = true });
            Check(!r.Findings.Any(f => f.Id.EndsWith(".large")), "기준 미만은 없음");

            // 위험 수준 크기 판정은 알림 대상이고 주의 수준은 아니다.
            var mon = new AlertMonitor { Sustain = TimeSpan.Zero };
            var alerts = mon.Evaluate(normal, Diagnosis.Evaluate(new DiagnosisInput { Snap = s, Groups = groups, IsAdmin = true }), t);
            Check(alerts.Any(a => a.Id == "pooltag.large") && alerts.Any(a => a.Id == "gui.large"), "위험 항목 알림");
        }

        static void LeakDetection()
        {
            var lt = new LeakTracker(null);
            var t0 = new DateTime(2026, 10, 20, 9, 0, 0);
            for (int i = 0; i <= 60; i++)
            {
                var s = Snap(t0.AddMinutes(i), 600 * MB + i * 2 * MB, 2 * GB + i * 10 * MB, 1000 + i * 100);
                lt.Add(s, Grouping.Groups(s));
            }
            var leaks = lt.Leaks();
            var pool = leaks.SingleOrDefault(g => g.Kind == "pool");
            Check(pool != null && pool.Key == "PCM1" && Math.Abs(pool.PerHour - 120 * MB) < MB, "풀 태그 120MB/h");
            var app = leaks.SingleOrDefault(g => g.Kind == "app");
            Check(app != null && app.Label == "leaky.exe" && Math.Abs(app.PerHour - 600 * MB) < MB, "프로그램 600MB/h");
            var h = leaks.SingleOrDefault(g => g.Kind == "handles");
            Check(h != null && Math.Abs(h.PerHour - 6000) < 1, "핸들 6000/h");
            Check(!leaks.Any(g => g.Label == "steady.exe" || g.Key == "Ok  "), "일정한 것은 제외");
            Check(lt.Top("app", 5).Count == 1, "증가하는 것만 상위 목록");

            var last = Snap(t0.AddMinutes(60), 720 * MB, 2 * GB + 600 * MB, 7000);
            var diag = Diagnosis.Evaluate(new DiagnosisInput { Snap = last, Groups = Grouping.Groups(last), IsAdmin = true, Leaks = leaks, PoolCandidates = new Dictionary<string, string> { { "PCM1", "pcm.sys" } } });
            var f = diag.Findings.Single(x => x.Id == "pooltag.trend");
            Check(f.Title.Contains("PCM1") && f.Detail.Contains("pcm.sys") && f.Action == FindingAction.ShowKernelPool, "풀 태그 카드");
            Check(diag.Findings.Any(x => x.Id == "app.trend" && x.Title.StartsWith("leaky.exe")), "프로그램 카드");
            Check(diag.Findings.Any(x => x.Id == "handles.trend" && x.Value.Contains("6,000")), "핸들 카드");
            var alerts = new AlertMonitor { Sustain = TimeSpan.Zero }.Evaluate(last, diag, t0.AddMinutes(60));
            Check(new[] { "pooltag.trend", "app.trend", "handles.trend" }.All(id => alerts.Any(a => a.Id == id)), "알림으로 이어짐");

            var shortLt = new LeakTracker(null);
            for (int i = 0; i <= 20; i++) { var s = Snap(t0.AddMinutes(i), 600 * MB + i * 10 * MB, 2 * GB, 1000); shortLt.Add(s, Grouping.Groups(s)); }
            Equal(0, shortLt.Leaks().Count, "20분 기록은 판정 안 함 (30분 필요)");
        }

        // 부모 Code.exe(PID 1000) 아래 node.exe 와 helper.exe 자식만 만든 가짜 스냅샷. 다른 증가 항목은 만들지 않는다.
        static Snapshot ChildSnap(DateTime t, int nodeChildren, int helperChildren = 0, bool parent = true, bool truncated = false, bool procsOk = true, int parentCreate = 100, int childCreate = 200, string parentName = "Code.exe")
        {
            var s = new Snapshot { PerfOk = true, ProcsOk = procsOk, ProcsTruncated = truncated, Time = t, PhysTotal = 64 * GB, PhysAvail = 32 * GB, CommitTotal = 40 * GB, CommitLimit = 80 * GB, KernelNonpaged = 2 * GB, KernelPaged = 1 * GB };
            s.Pools = new List<PoolTag> { new PoolTag { Tag = "Ok  ", NonPaged = 300 * MB } };
            if (parent) s.Procs.Add(new ProcInfo { Pid = 1000, ParentPid = 1, Name = parentName, CreateTime = parentCreate, Commit = 200 * MB, HandleCount = 500 });
            for (int i = 0; i < nodeChildren; i++) s.Procs.Add(new ProcInfo { Pid = 2000 + i, ParentPid = 1000, Name = "node.exe", CreateTime = childCreate });
            for (int i = 0; i < helperChildren; i++) s.Procs.Add(new ProcInfo { Pid = 5000 + i, ParentPid = 1000, Name = "helper.exe", CreateTime = childCreate });
            return s;
        }

        static void ChildLeakDetection()
        {
            var t0 = new DateTime(2026, 10, 20, 9, 0, 0);
            var lt = new LeakTracker(null);
            // 2개에서 시작해 2분마다 1개씩 60분 동안 32개까지 꾸준히 증가
            for (int i = 0; i <= 60; i++) { var s = ChildSnap(t0.AddMinutes(i), 2 + i / 2); lt.Add(s, Grouping.Groups(s)); }
            string key = "g:code.exe|1000|100|node.exe";
            Equal("g:code.exe", Grouping.GroupKey(new ProcInfo { Pid = 1000, Name = "Code.exe" }), "프로그램 키 식");
            Equal(61, lt.Children.Series(key).Count, "61개 표본");
            Equal("Code.exe의 node.exe", lt.Children.Label(key), "표시 이름");
            var leaks = lt.Leaks();
            var child = leaks.SingleOrDefault(g => g.Kind == "children");
            Check(child != null, "꾸준히 쌓이는 자식은 누수로 나와야 함");
            Equal(key, child.Key, "키");
            Equal("Code.exe의 node.exe", child.Label, "이름");
            Equal("g:code.exe", LeakTracker.ParentKey(child.Key), "ParentKey");
            Equal("node.exe", LeakTracker.ChildName(child.Key), "ChildName");
            Equal("Code.exe", LeakTracker.ParentName(child), "ParentName");
            Check(child.PerHour >= LeakTracker.ChildMinPerHour && child.Change >= LeakTracker.ChildMinChange && child.Fit >= LeakTracker.MinFit, "기준 통과");
            Equal(30L, child.Change, "늘어난 수");
            Equal(32L, child.Current, "지금 수");
            Check(leaks.All(g => g.Kind == "children"), "다른 종류 누수는 없음");
            Check(lt.Top("children", 5).Any(g => g.Key == key), "Top children");

            var last = ChildSnap(t0.AddMinutes(60), 32);
            var groups = Grouping.Groups(last);
            var diag = Diagnosis.Evaluate(new DiagnosisInput { Snap = last, Groups = groups, IsAdmin = true, Leaks = leaks });
            var f = diag.Findings.SingleOrDefault(x => x.Id == "children.trend");
            Check(f != null, "children.trend 카드");
            Equal(FindingLevel.Warning, f.Level, "수준");
            Equal(FindingAction.ShowProcesses, f.Action, "동작");
            Equal("프로그램 보기", f.ActionText, "버튼");
            Check(f.Title == "Code.exe의 자식 프로세스 계속 증가", "제목: " + f.Title);
            Check(f.Value.Contains("개/시간"), "값: " + f.Value);
            Check(f.Detail.Contains("node.exe") && f.Detail.Contains("+30개") && f.Detail.Contains("32개"), "설명 숫자와 자식 이름: " + f.Detail);
            Check(f.Detail.Contains("정리하지 않는 것일 수 있습니다") && f.Detail.Contains("다시 시작하면 정리될 수 있습니다"), "설명 문장: " + f.Detail);
            var alerts = new AlertMonitor { Sustain = TimeSpan.Zero }.Evaluate(last, diag, t0.AddMinutes(60));
            Check(alerts.Any(a => a.Id == "children.trend" && a.Action == FindingAction.ShowProcesses), "알림으로 이어짐");

            // handles.trend 뒤에 붙는다
            var withHandles = new List<GrowthItem>(leaks) { new GrowthItem { Kind = "handles", Key = "g:code.exe", Label = "Code.exe", PerHour = 6000, Change = 6000, Current = 7000, Span = TimeSpan.FromHours(1), Fit = 0.99 } };
            var diag2 = Diagnosis.Evaluate(new DiagnosisInput { Snap = last, Groups = groups, IsAdmin = true, Leaks = withHandles });
            int hi = diag2.Findings.FindIndex(x => x.Id == "handles.trend"), ci = diag2.Findings.FindIndex(x => x.Id == "children.trend");
            Check(hi >= 0 && ci > hi, "handles.trend 뒤에 children.trend");

            // 두 묶음이 함께 늘면 설명에 덧붙인다
            var lt2 = new LeakTracker(null);
            for (int i = 0; i <= 60; i++) { var s = ChildSnap(t0.AddMinutes(i), 2 + i / 2, 2 + i / 2); lt2.Add(s, Grouping.Groups(s)); }
            var leaks2 = lt2.Leaks();
            Equal(2, leaks2.Count(g => g.Kind == "children"), "두 자식 묶음");
            var both = ChildSnap(t0.AddMinutes(60), 32, 32);
            var diag3 = Diagnosis.Evaluate(new DiagnosisInput { Snap = both, Groups = Grouping.Groups(both), IsAdmin = true, Leaks = leaks2 });
            var f3 = diag3.Findings.Single(x => x.Id == "children.trend");
            Check(f3.Detail.Contains("함께 늘고 있는 자식 프로세스") && f3.Detail.Contains("helper.exe"), "함께 늘고 있는 것: " + f3.Detail);
        }

        static void ChildLeakRules()
        {
            var t0 = new DateTime(2026, 10, 20, 9, 0, 0);
            string key = "g:code.exe|1000|100|node.exe";
            // 같은 exe 이름의 자식은 뺀다
            var same = new LeakTracker(null);
            for (int i = 0; i <= 60; i++)
            {
                var s = ChildSnap(t0.AddMinutes(i), 2 + i / 2, 0, true, false, true, 100, 200, "chrome.exe");
                foreach (var p in s.Procs) if (p.Pid >= 2000) p.Name = "CHROME.exe";
                same.Add(s, Grouping.Groups(s));
            }
            Equal(0, same.Children.KeyCount, "같은 exe 이름 자식");
            Check(!same.Leaks().Any(g => g.Kind == "children"), "같은 exe 이름은 누수 아님");

            // 한 번에 30개를 띄우고 그대로 (띄운 시점이 기간의 앞, 가운데, 뒤)
            foreach (int jump in new[] { 24, 30, 36 })
            {
                var lt = new LeakTracker(null);
                for (int i = 0; i <= 60; i++) { var s = ChildSnap(t0.AddMinutes(i), i < jump ? 2 : 32); lt.Add(s, Grouping.Groups(s)); }
                var raw = lt.Children.Growth("children", LeakTracker.Window, LeakTracker.MinSpan);
                Check(raw.Any(g => g.Key == key && g.Fit >= LeakTracker.MinFit && g.PerHour >= LeakTracker.ChildMinPerHour && g.Change >= LeakTracker.ChildMinChange), "한 번에 늘림은 기울기 기준만으로는 걸림 (" + jump + ")");
                Check(!lt.Leaks().Any(g => g.Kind == "children"), "한 번에 30개 늘고 그대로면 누수 아님 (" + jump + ")");
            }

            // 늘었다 줄었다 함 (기울기와 꾸준함만으로는 걸리지만 가운데 구간이 줄어든다)
            var dip = new LeakTracker(null);
            for (int i = 0; i <= 60; i++)
            {
                int n = i <= 20 ? 2 + i : i <= 40 ? 22 - (i - 20) / 3 : 16 + (i - 40);
                var s = ChildSnap(t0.AddMinutes(i), n); dip.Add(s, Grouping.Groups(s));
            }
            var dipRaw = dip.Children.Growth("children", LeakTracker.Window, LeakTracker.MinSpan);
            Check(dipRaw.Any(g => g.Key == key && g.Fit >= LeakTracker.MinFit && g.Change >= LeakTracker.ChildMinChange), "늘었다 줄었다도 기울기 기준만으로는 걸림");
            Check(!dip.Leaks().Any(g => g.Kind == "children"), "늘었다 줄었다 하면 누수 아님");

            // 부모 PID 재사용 (자식이 부모보다 먼저 시작)
            var reuse = new LeakTracker(null);
            for (int i = 0; i <= 60; i++) { var s = ChildSnap(t0.AddMinutes(i), 2 + i / 2, 0, true, false, true, 300, 200); reuse.Add(s, Grouping.Groups(s)); }
            Equal(0, reuse.Children.KeyCount, "부모 PID 재사용");

            // 부모가 꺼진 자식
            var orphan = new LeakTracker(null);
            for (int i = 0; i <= 60; i++) { var s = ChildSnap(t0.AddMinutes(i), 2 + i / 2, 0, false); orphan.Add(s, Grouping.Groups(s)); }
            Equal(0, orphan.Children.KeyCount, "부모가 꺼진 자식");

            // 부모 PID 4 이하
            var low = new LeakTracker(null);
            for (int i = 0; i <= 60; i++)
            {
                var s = ChildSnap(t0.AddMinutes(i), 0, 0, false);
                s.Procs.Add(new ProcInfo { Pid = 4, ParentPid = 0, Name = "System", CreateTime = 1 });
                for (int c = 0; c < 2 + i / 2; c++) s.Procs.Add(new ProcInfo { Pid = 3000 + c, ParentPid = 4, Name = "worker.exe", CreateTime = 200 });
                low.Add(s, Grouping.Groups(s));
            }
            Equal(0, low.Children.KeyCount, "부모 PID 4 이하");

            // 2개 미만은 기록하지 않는다
            var single = new LeakTracker(null);
            for (int i = 0; i <= 60; i++) { var s = ChildSnap(t0.AddMinutes(i), 1); single.Add(s, Grouping.Groups(s)); }
            Equal(0, single.Children.KeyCount, "자식 1개는 기록하지 않음");

            // 30분 미만 기록
            var brief = new LeakTracker(null);
            for (int i = 0; i <= 20; i++) { var s = ChildSnap(t0.AddMinutes(i), 2 + i); brief.Add(s, Grouping.Groups(s)); }
            Check(!brief.Leaks().Any(g => g.Kind == "children"), "20분 기록은 판정 안 함");

            // ProcsTruncated / ProcsOk=false 표본이 중간에 섞여도 기록이 이어짐
            var trunc = new LeakTracker(null);
            for (int i = 0; i <= 60; i++)
            {
                if (i == 30) { var bad = ChildSnap(t0.AddMinutes(i), 0, 0, false, true, true); trunc.Add(bad, Grouping.Groups(bad)); continue; }
                if (i == 31) { var bad = ChildSnap(t0.AddMinutes(i), 0, 0, false, false, false); trunc.Add(bad, Grouping.Groups(bad)); continue; }
                var s = ChildSnap(t0.AddMinutes(i), 2 + i / 2); trunc.Add(s, Grouping.Groups(s));
            }
            var truncSeries = trunc.Children.Series(key);
            Equal(59, truncSeries.Count, "잘린 표본과 실패한 표본은 건너뜀");
            Check(truncSeries.Any(p => p.Time == t0) && truncSeries.Any(p => p.Time == t0.AddMinutes(60)) && !truncSeries.Any(p => p.Time == t0.AddMinutes(30) || p.Time == t0.AddMinutes(31)), "기록이 이어짐");
            Check(trunc.Leaks().Any(g => g.Kind == "children" && g.Key == key), "잘린 표본이 섞여도 판정");

            // 부모가 사라지면 키와 이름이 모두 지워짐
            var gone = new LeakTracker(null);
            for (int i = 0; i <= 20; i++) { var s = ChildSnap(t0.AddMinutes(i), 2 + i / 2); gone.Add(s, Grouping.Groups(s)); }
            Check(gone.Children.Series(key).Count > 0 && gone.Children.Label(key) == "Code.exe의 node.exe", "부모 살아 있을 때");
            var after = ChildSnap(t0.AddMinutes(21), 10, 0, false);
            gone.Add(after, Grouping.Groups(after));
            Equal(0, gone.Children.Series(key).Count, "부모가 사라지면 키가 지워짐");
            Equal(key, gone.Children.Label(key), "부모가 사라지면 이름도 지워짐");
            Equal(0, gone.Children.KeyCount, "남은 children 키 없음");
        }

        static void SnapshotCompare(string outDir)
        {
            var store = new SnapshotStore(Path.Combine(outDir, "snaps-" + Guid.NewGuid().ToString("N").Substring(0, 8)));
            var t0 = new DateTime(2026, 10, 20, 20, 0, 0);
            var before = Snap(t0, 600 * MB, 2 * GB, 1000);
            var after = Snap(t0.AddMinutes(95), 900 * MB, 3 * GB, 4000);
            after.CommitTotal = 42 * GB;
            after.Procs.RemoveAll(p => p.Name == "steady.exe");
            after.Procs.Add(new ProcInfo { Pid = 200, Name = "game.exe", Commit = 5 * GB, HandleCount = 2000 });
            after.Pools.Add(new PoolTag { Tag = "New ", Paged = 50 * MB });
            var a = SavedSnapshot.From(before, null, new ZombieReport { Count = 10 }, "게임 전\t탭");
            var b = SavedSnapshot.From(after, null, null, "게임 후");
            string pa = store.Save(a), pb = store.Save(b);
            string pa2 = store.Save(SavedSnapshot.From(before, null, null, "같은 시각"));
            Check(pa != pa2 && File.Exists(pa2), "같은 시각이면 다른 파일 이름");
            var list = store.List();
            Check(list.Count == 3 && list[0].Name == "게임 후", "목록 (최근 먼저)");
            string err;
            var la = SnapshotStore.Load(pa, out err);
            Check(err == null && la.Name == "게임 전 탭" && la.Apps.Count == 2 && la.Pools.Count == 2 && la.Zombies == 10 && la.Time == t0, "불러오기: " + err);

            var d = SnapshotDiff.Compare(SnapshotStore.Load(pb, out err), la); // 순서가 바뀌어도 시각 순으로
            Equal(TimeSpan.FromMinutes(95), d.Elapsed, "경과");
            Equal(2 * GB, d.Totals.Single(x => x.Label == "할당 메모리").Delta, "커밋 변화");
            Check(d.Totals.All(x => x.Label != "좀비 프로세스"), "한쪽에 좀비 정보가 없으면 생략");
            var game = d.Apps.Single(x => x.Exe == "game.exe");
            Check(game.Status == DiffStatus.Added && game.CommitDelta == 5 * GB, "새 프로그램");
            Check(d.Apps.Single(x => x.Exe == "steady.exe").Status == DiffStatus.Removed, "종료된 프로그램");
            var leaky = d.Apps.Single(x => x.Exe == "leaky.exe");
            Check(leaky.Status == DiffStatus.Changed && leaky.CommitDelta == 1 * GB && leaky.HandlesDelta == 3000, "변한 프로그램");
            Equal("game.exe", d.Apps[0].Exe, "변화 큰 순");
            Check(d.Pools[0].Tag == "PCM1" && d.Pools[0].Delta == 300 * MB && d.Pools.Any(x => x.Tag == "New " && x.Before == 0), "풀 태그 변화");
            Check(d.Summary.StartsWith("1시간 35분 동안 할당 메모리 +2.00 GB") && d.Summary.Contains("PCM1"), "요약: " + d.Summary);

            File.WriteAllText(Path.Combine(store.Folder, "snap-broken.txt"), "아무 내용");
            Check(SnapshotStore.Load(Path.Combine(store.Folder, "snap-broken.txt"), out err) == null && err != null, "깨진 파일");
            Equal(3, store.List().Count, "깨진 파일은 목록에서 제외");
            Check(!store.Delete(Path.Combine(outDir, "other.txt"), out err), "폴더 밖 파일은 삭제 거부");
            Check(store.Delete(pa2, out err) && !File.Exists(pa2), "삭제");
        }

        static void ReportBuild(string outDir)
        {
            Equal("%USERPROFILE%\\x &lt;사용자&gt; &lt;PC&gt;", DiagnosticReport.Mask("C:\\Users\\Kim\\x kim DESK-1", "C:\\Users\\Kim", "Kim", "DESK-1"), "가리기");
            var t0 = new DateTime(2026, 10, 20, 9, 0, 0);
            var lt = new LeakTracker(null);
            var hist = new List<MemorySample>();
            for (int i = 0; i <= 40; i++)
            {
                var s = Snap(t0.AddMinutes(i), 600 * MB + i * 3 * MB, 2 * GB, 1000);
                lt.Add(s, Grouping.Groups(s));
                hist.Add(new MemorySample { Time = s.Time, PhysUsed = 30 * GB, PhysTotal = 64 * GB, CommitTotal = 40 * GB, CommitLimit = 80 * GB, KernelNonpaged = 2 * GB + i * MB });
            }
            var snap = Snap(t0.AddMinutes(40), 720 * MB, 2 * GB, 1000);
            snap.Procs[0].Path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "leaky.exe");
            var html = DiagnosticReport.Build(new ReportInput
            {
                Snap = snap, Zombies = new ZombieReport { Count = 4000 }, History = hist, Leaks = lt, IsAdmin = false,
                Drivers = new List<SuspectDriver> { new SuspectDriver { Name = "pcm<x>", Company = "Acme", Category = "테스트", Description = "d", Priority = 3 } },
                PoolDescriptions = new Dictionary<string, string> { { "PCM1", "테스트 태그" } }
            });
            Check(html.StartsWith("<!doctype html>") && html.Contains("진단 요약") && html.Contains("증가 추적") && html.Contains("&#39;PCM1&#39; 테스트 태그"), "섹션");
            Check(html.Contains("pcm&lt;x&gt;") && !html.Contains("pcm<x>"), "HTML 이스케이프");
            Check(html.Contains("<svg") && html.Contains("<polyline"), "추세 그래프");
            Check(html.Contains("%USERPROFILE%\\leaky.exe") && html.IndexOf(Environment.UserName, StringComparison.OrdinalIgnoreCase) < 0, "사용자 이름 가림");
            string path = Path.Combine(outDir, "report-test.html"), err;
            Check(DiagnosticReport.Save(html, path, out err) && File.ReadAllBytes(path).Take(3).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF }), "저장");
            bool threw = false;
            try { DiagnosticReport.Build(new ReportInput { Snap = new Snapshot() }); } catch (InvalidOperationException) { threw = true; }
            Check(threw, "수집 전이면 거부");

            var real = new Collector().Take(true);
            var realHtml = DiagnosticReport.Build(new ReportInput { Snap = real, IsAdmin = AppElevation.IsAdmin, Drivers = Zombies.ThirdPartyDrivers() });
            Check(realHtml.Length > 2000 && realHtml.IndexOf(Environment.MachineName, StringComparison.OrdinalIgnoreCase) < 0, "실제 수집으로 작성, PC 이름 가림");
            File.WriteAllText(Path.Combine(outDir, "report-real.html"), realHtml);
        }

        static void Presets()
        {
            CollectionsEqual(new[] { "discord.exe", "nzxt cam.exe" }, KillPresets.Normalize(new[] { " Discord ", "NZXT CAM.exe", "", "discord.exe", "a|b" }), "정규화");
            var s = AppSettings.InMemory();
            Equal(0, KillPresets.Load(s).Count, "기본은 빈 목록");
            KillPresets.Save(s, new[] { "Discord.exe", "spotify" });
            CollectionsEqual(new[] { "discord.exe", "spotify.exe" }, KillPresets.Load(s), "저장·불러오기");

            var snap = new Snapshot { PerfOk = true };
            snap.Procs.Add(new ProcInfo { Pid = 10, Name = "Discord.exe", Path = @"C:\a\Discord.exe", Commit = 500 * MB });
            snap.Procs.Add(new ProcInfo { Pid = 11, Name = "Discord.exe", Path = @"C:\a\Discord.exe", Commit = 300 * MB });
            snap.Procs.Add(new ProcInfo { Pid = 12, Name = "Discord.exe", Path = @"D:\other\Discord.exe", Commit = 100 * MB });
            snap.Procs.Add(new ProcInfo { Pid = 13, Name = "svchost.exe", Commit = 100 * MB });
            snap.Procs.Add(new ProcInfo { Pid = 14, Name = "OneDrive.exe", Path = @"C:\b\OneDrive.exe", Commit = 50 * MB });
            var groups = Grouping.Groups(snap);
            var plan = KillPresets.Resolve(groups, new[] { "discord.exe", "svchost.exe", "spotify.exe" });
            Check(plan.Targets.Count == 2 && plan.Targets.Sum(t => t.Targets.Count) == 3 && plan.Commit == 900 * MB, "두 경로의 Discord 모두");
            CollectionsEqual(new[] { "spotify.exe" }, plan.NotRunning, "실행 중 아님");
            CollectionsEqual(new[] { "svchost.exe" }, plan.Protected, "보호 항목 제외");
            var sug = KillPresets.RunningSuggestions(groups);
            Check(sug.Count == 2 && sug[0].Key == "discord.exe" && sug[1].Key == "onedrive.exe", "실행 중인 추천 (큰 순)");
            Check(!KillPresets.Suggestions.Any(x => x.Key.Contains("steam") || x.Key.Contains("launcher")), "게임 런처는 추천하지 않음");
        }

        static void CollectionsEqual(IEnumerable<string> e, IEnumerable<string> a, string w)
        {
            if (!e.SequenceEqual(a)) throw new Exception(w + ": expected [" + string.Join(", ", e) + "], actual [" + string.Join(", ", a) + "]");
        }

        static string TaskXml(string path, string trigger, string user, string runLevel, bool enabled, string exe)
        {
            return "<!-- " + path + " -->\r\n<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">" +
                "<Principals><Principal id=\"Author\">" + (user == null ? "<GroupId>S-1-5-32-545</GroupId>" : "<UserId>" + user + "</UserId>") + "<RunLevel>" + runLevel + "</RunLevel></Principal></Principals>" +
                "<Triggers>" + trigger + "</Triggers><Settings><Enabled>" + (enabled ? "true" : "false") + "</Enabled></Settings>" +
                "<Actions Context=\"Author\"><Exec><Command>\"" + exe + "\"</Command><Arguments>--quiet</Arguments></Exec></Actions></Task>\r\n";
        }

        static void TasksFake()
        {
            string sid;
            using (var id = System.Security.Principal.WindowsIdentity.GetCurrent()) sid = id.User.Value;
            string exe = Path.Combine(Environment.SystemDirectory, "notepad.exe");
            string xml = "\r\n<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n<Tasks>\r\n" +
                TaskXml(@"\Mine", "<LogonTrigger><Enabled>true</Enabled></LogonTrigger>", sid, "LeastPrivilege", true, exe) +
                TaskXml(@"\Vendor\Updater", "<BootTrigger/>", "S-1-5-18", "HighestAvailable", false, @"C:\없음\upd.exe") +
                TaskXml(@"\Microsoft\Windows\Skip", "<LogonTrigger/>", sid, "LeastPrivilege", true, exe) +
                TaskXml(@"\Daily", "<CalendarTrigger/>", sid, "LeastPrivilege", true, exe) +
                TaskXml(@"\MineHigh", "<LogonTrigger/>", sid, "HighestAvailable", true, exe) +
                TaskXml(@"\Group", "<LogonTrigger/>", null, "LeastPrivilege", true, exe) +
                "</Tasks>";
            var m = new StartupManager { TaskXml = () => xml, IsAdmin = () => false };
            var tasks = m.ListTasks();
            CollectionsEqual(new[] { "task|\\Mine", "task|\\Vendor\\Updater", "task|\\MineHigh", "task|\\Group" }, tasks.Select(t => t.Id), "로그온·부팅만, Microsoft 제외, 연속된 작업도 빠짐없이");
            var mine = tasks[0];
            Check(mine.Name == "Mine" && mine.Enabled && !mine.NeedsAdmin && mine.ExePath == exe && mine.Command.EndsWith("--quiet") && mine.Source.Contains("로그온") && mine.Publisher.Contains("Microsoft"), "내 작업");
            var upd = tasks[1];
            Check(!upd.Enabled && upd.NeedsAdmin && upd.FileMissing && upd.Source.Contains("부팅"), "다른 계정·꺼짐·파일 없음");
            Check(tasks[2].NeedsAdmin && tasks[3].NeedsAdmin, "가장 높은 권한·그룹 작업은 관리자 필요");

            var original = AppAutostart.RunSchtasks;
            var calls = new List<string>();
            try
            {
                AppAutostart.RunSchtasks = a => { calls.Add(string.Join(" ", a)); return Tuple.Create(0, ""); };
                string error;
                Check(m.SetEnabled("task|\\Mine", false, out error), "내 작업 끄기: " + error);
                Equal("/Change /TN \\Mine /DISABLE", calls.Single(), "schtasks 인수");
                Check(!m.SetEnabled("task|\\Vendor\\Updater", true, out error) && error.Contains("관리자"), "관리자 필요 → 거부");
                Check(!m.SetEnabled("task|\\없음", true, out error) && error.Contains("찾지"), "없는 작업");
                AppAutostart.RunSchtasks = a => Tuple.Create(1, "오류: 액세스가 거부되었습니다.");
                Check(!m.SetEnabled("task|\\Mine", true, out error) && error.Contains("거부"), "실패 메시지 전달");
            }
            finally { AppAutostart.RunSchtasks = original; }
            Equal(0, new StartupManager { TaskXml = () => null }.ListTasks().Count, "조회 실패면 빈 목록");
            Equal(0, new StartupManager { TaskXml = () => "<깨진" }.ListTasks().Count, "깨진 XML은 예외 없이 빈 목록");
            Equal(1, new StartupManager { TaskXml = () => xml.Substring(0, xml.IndexOf("<!-- \\Vendor")) + "<Task 잘림" }.ListTasks().Count, "중간에 깨지면 앞부분만");
        }

        static void TasksReal()
        {
            var tasks = new StartupManager().ListTasks();
            Check(tasks.All(t => t.Id.StartsWith("task|\\") && !t.Location.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase)), "형식");
            Console.WriteLine("      로그온·부팅 작업 " + tasks.Count + "개: " + string.Join(", ", tasks.Take(6).Select(t => t.Name + (t.Enabled ? "" : "(꺼짐)"))));
        }
    }
}
