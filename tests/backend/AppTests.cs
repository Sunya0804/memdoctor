using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;

// 1단계 UI 개편용 백엔드 검증: 설정 저장, 관리자 재실행 인수, 홈 진단, 메모리 기록.
// 관리자 재실행은 UAC 창이 뜨므로 실제로 실행하지 않고 인수 조립만 검사한다.
namespace MemDoctor.Tests
{
    static class AppTests
    {
        public static IEnumerable<KeyValuePair<string, Action>> All(string outDir)
        {
            yield return T("설정: 저장 후 다시 읽기", () => SettingsRoundTrip(outDir));
            yield return T("설정: 깨진 파일·잘못된 값은 기본값", () => SettingsCorrupt(outDir));
            yield return T("설정: 창 위치 화면 맞춤", WindowFit);
            yield return T("관리자 재실행: 인수 따옴표 처리", QuoteArgs);
            yield return T("진단: 기존 판정 기준 유지", DiagnosisThresholds);
            yield return T("진단: 정상·수집 실패·디스크·제한 모드", DiagnosisOtherCases);
            yield return T("메모리 기록: 간격·용량·추세", HistoryTrend);
            yield return T("진단: 실제 수집으로 실행", DiagnosisReal);
            yield return T("테마: 설정값·판정", ThemeResolve);
            yield return T("테마: 창 제목 표시줄·컨트롤 적용", ThemeApplyReal);
            yield return T("업데이트: 버전 해석·서명 확인", UpdateVerify);
            yield return T("업데이트: 파일 교체·실패 시 원상복구", () => UpdateSwap(outDir));
        }

        static void UpdateVerify()
        {
            Equal(new Version(1, 2, 3, 0), AppUpdater.ParseVersion(" v1.2.3.0\r\n"), "v 접두사·공백");
            Check(AppUpdater.ParseVersion("abc") == null && AppUpdater.ParseVersion(null) == null, "잘못된 버전");
            using (var rsa = new System.Security.Cryptography.RSACryptoServiceProvider(2048))
            {
                var data = new byte[] { 1, 2, 3, 4, 5 };
                var sig = rsa.SignData(data, "SHA256");
                string pub = rsa.ToXmlString(false);
                Check(AppUpdater.Verify(data, sig, pub), "올바른 서명");
                data[0] = 9;
                Check(!AppUpdater.Verify(data, sig, pub), "바뀐 파일 거부");
                Check(!AppUpdater.Verify(new byte[] { 1, 2, 3, 4, 5 }, sig, AppUpdater.PublicKeyXml), "다른 키 서명 거부");
            }
        }

        static void UpdateSwap(string outDir)
        {
            string dir = Path.Combine(outDir, "update-swap");
            Directory.CreateDirectory(dir);
            string exe = Path.Combine(dir, "MemDoctor.exe"), fresh = exe + ".new";
            File.WriteAllText(exe, "old");
            File.WriteAllText(fresh, "new");
            File.WriteAllText(exe + ".old", "stale");
            string error;
            Check(AppUpdater.Swap(exe, fresh, out error), "교체: " + error);
            Equal("new", File.ReadAllText(exe), "새 파일이 자리에");
            Equal("old", File.ReadAllText(exe + ".old"), "옛 파일은 .old로");
            Check(!File.Exists(fresh), ".new 없어짐");
            Check(!AppUpdater.Swap(exe, Path.Combine(dir, "missing.new"), out error) && error != null, "새 파일 없으면 실패");
            Equal("new", File.ReadAllText(exe), "실패해도 원래 exe 유지");
        }

        static void ThemeResolve()
        {
            Equal(ThemeMode.System, AppTheme.Parse(null), "null");
            Equal(ThemeMode.System, AppTheme.Parse("모름"), "모르는 값");
            Equal(ThemeMode.Dark, AppTheme.Parse(AppTheme.ToSetting(ThemeMode.Dark)), "dark 왕복");
            Equal(ThemeMode.Light, AppTheme.Parse(AppTheme.ToSetting(ThemeMode.Light)), "light 왕복");
            Equal("system", AppTheme.ToSetting(ThemeMode.System), "system");
            Check(AppTheme.ResolveDark(ThemeMode.Dark, false, false), "강제 어둡게");
            Check(!AppTheme.ResolveDark(ThemeMode.Light, true, false), "강제 밝게");
            Check(AppTheme.ResolveDark(ThemeMode.System, true, false), "시스템 따라 어둡게");
            Check(!AppTheme.ResolveDark(ThemeMode.System, false, false), "시스템 따라 밝게");
            Check(!AppTheme.ResolveDark(ThemeMode.Dark, true, true), "고대비면 항상 시스템 색");
            Equal(0x00332211, AppTheme.ToColorRef(Color.FromArgb(0x11, 0x22, 0x33)), "COLORREF");
            AppTheme.SystemPrefersDark(); // 예외 없이 끝나야 함
        }

        static void ThemeApplyReal()
        {
            Check(!AppTheme.ApplyTitleBar(IntPtr.Zero, true) && !AppTheme.ApplyControlTheme(IntPtr.Zero, true), "핸들 없음은 false");
            using (var form = new System.Windows.Forms.Form { ShowInTaskbar = false })
            using (var list = new System.Windows.Forms.ListView())
            {
                form.Controls.Add(list);
                var h = form.Handle; var lh = list.Handle; // 핸들 생성 (창은 띄우지 않음)
                Check(AppTheme.ApplyTitleBar(h, true), "제목 표시줄 어둡게 (Windows 10 1809 이상)");
                Check(AppTheme.ApplyTitleBar(h, false), "제목 표시줄 밝게");
                Check(AppTheme.ApplyControlTheme(lh, true) && AppTheme.ApplyControlTheme(lh, false), "컨트롤 테마");
                AppTheme.ApplyCaptionColor(h, AppTheme.ToColorRef(Color.Black), AppTheme.ToColorRef(Color.Black)); // Windows 10에서는 false일 수 있음
            }
        }

        static KeyValuePair<string, Action> T(string n, Action a) { return new KeyValuePair<string, Action>(n, a); }
        static void Check(bool c, string m) { if (!c) throw new Exception(m); }
        static void Equal<TV>(TV e, TV a, string w) { if (!EqualityComparer<TV>.Default.Equals(e, a)) throw new Exception(w + ": expected " + e + ", actual " + a); }

        static void SettingsRoundTrip(string outDir)
        {
            string path = Path.Combine(outDir, "settings-" + Guid.NewGuid().ToString("N").Substring(0, 8), "sub", "settings.ini");
            var s = AppSettings.Load(path);
            Check(s.LoadError == null, "없는 파일은 오류가 아님");
            s.Set(SettingKeys.Section, NavSections.Processes);
            s.Set(SettingKeys.RefreshSeconds, 5);
            s.Set(SettingKeys.AutoRefresh, false);
            s.Set("test.text", "줄\n바꿈 \\ 역슬래시 = 등호");
            s.SetWindow(new Rectangle(10, 20, 1300, 800), true);
            Check(s.Dirty, "변경 후 Dirty");
            Check(s.Save(), "저장 성공");
            Check(!s.Dirty && !File.Exists(path + ".tmp"), "임시 파일 정리");
            s.Set("test.text", "두 번째");
            Check(s.Save(), "덮어쓰기 저장");

            var r = AppSettings.Load(path);
            Equal(NavSections.Processes, NavSections.Normalize(r.GetString(SettingKeys.Section, null)), "화면");
            Equal(5, r.GetChoice(SettingKeys.RefreshSeconds, 3, SettingKeys.RefreshChoices), "주기");
            Equal(false, r.GetBool(SettingKeys.AutoRefresh, true), "자동 새로고침");
            Equal("두 번째", r.GetString("test.text", null), "문자열");
            Equal(true, r.GetBool(SettingKeys.WindowMaximized, false), "최대화");
            r.Set("test.text", "줄\n바꿈 \\ 역슬래시 = 등호");
            r.Save();
            Equal("줄\n바꿈 \\ 역슬래시 = 등호", AppSettings.Load(path).GetString("test.text", null), "이스케이프");

            var mem = AppSettings.InMemory();
            mem.Set("a", 1);
            Check(mem.Save(), "메모리 전용 저장은 성공으로 처리");
            bool threw = false;
            try { mem.Set("bad key", 1); } catch (ArgumentException) { threw = true; }
            Check(threw, "잘못된 키 거부");
        }

        static void SettingsCorrupt(string outDir)
        {
            string dir = Path.Combine(outDir, "settings-bad-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "settings.ini");
            File.WriteAllBytes(path, new byte[] { 0xFF, 0xFE, 0x00, 0x41, 0x3D });
            File.AppendAllText(path, "\nrefresh.seconds=7\nnav.section=없는화면\nrefresh.auto=maybe\n=빈키\n공백 키=1\nprocs.sortColumn=abc\n");
            var s = AppSettings.Load(path);
            Equal(3, s.GetChoice(SettingKeys.RefreshSeconds, 3, SettingKeys.RefreshChoices), "허용되지 않은 주기");
            Equal(NavSections.Home, NavSections.Normalize(s.GetString(SettingKeys.Section, null)), "모르는 화면");
            Equal(true, s.GetBool(SettingKeys.AutoRefresh, true), "잘못된 bool");
            Equal(2, s.GetInt(SettingKeys.ProcSortColumn, 2, 0, 6), "잘못된 int");
            Equal(2, AppSettings.Load(path).GetInt("x", 2, 0, 6), "없는 키");
            Check(!s.Has("공백 키"), "잘못된 키는 무시");
        }

        static void WindowFit()
        {
            var screens = new[] { new Rectangle(0, 0, 1920, 1040), new Rectangle(1920, 0, 2560, 1400) };
            var min = new Size(900, 600);
            Equal(new Rectangle(100, 100, 1300, 800), AppSettings.FitToScreens(new Rectangle(100, 100, 1300, 800), screens, min).Value, "그대로");
            Equal(new Rectangle(2000, 50, 1300, 800), AppSettings.FitToScreens(new Rectangle(2000, 50, 1300, 800), screens, min).Value, "두 번째 화면");
            Check(AppSettings.FitToScreens(new Rectangle(5000, 50, 1300, 800), screens, min) == null, "빠진 모니터");
            Check(AppSettings.FitToScreens(new Rectangle(100, -500, 1300, 800), screens, min) == null, "제목 표시줄이 화면 밖");
            var big = AppSettings.FitToScreens(new Rectangle(-10, 10, 3000, 2000), screens, min).Value;
            Check(screens[0].Contains(big), "큰 창은 화면 안으로 축소: " + big);
            Equal(new Size(900, 600), AppSettings.FitToScreens(new Rectangle(10, 10, 300, 200), screens, min).Value.Size, "최소 크기");

            var s = AppSettings.InMemory();
            s.SetWindow(new Rectangle(1, 2, 1000, 700), false);
            Equal(new Rectangle(1, 2, 1000, 700), s.GetWindow(screens, min).Value, "SetWindow/GetWindow");
            s.Set(SettingKeys.WindowBounds, "1,2,x,4");
            Check(s.GetWindow(screens, min) == null, "깨진 값");
        }

        static void QuoteArgs()
        {
            Equal("", AppElevation.JoinArguments(new string[0]), "빈 인수");
            Equal("--screenshot \"C:\\a b\\\\\"", AppElevation.JoinArguments(new[] { "--screenshot", "C:\\a b\\" }), "공백과 끝 역슬래시");
            Equal("\"\"", AppElevation.Quote(""), "빈 문자열");
            Equal("\"a\\\"b\"", AppElevation.Quote("a\"b"), "따옴표");
            Equal("\"a\\\\\\\"b\"", AppElevation.Quote("a\\\"b"), "역슬래시 + 따옴표");
            Equal("C:\\x\\y", AppElevation.Quote("C:\\x\\y"), "공백 없는 경로는 그대로");
        }

        const long GB = 1L << 30, MB = 1L << 20;

        static Snapshot Snap(long physTotal, long physAvail, long commit, long limit, long nonpaged, long paged, params long[] procCommits)
        {
            var s = new Snapshot { PerfOk = true, ProcsOk = true, PhysTotal = physTotal, PhysAvail = physAvail, CommitTotal = commit, CommitLimit = limit, KernelNonpaged = nonpaged, KernelPaged = paged };
            int pid = 100;
            foreach (long c in procCommits) s.Procs.Add(new ProcInfo { Pid = pid++, Name = "app" + pid + ".exe", Commit = c });
            return s;
        }

        static List<Row> Rows(Snapshot s)
        {
            return s.Procs.Select(p => new Row { Key = p.Name, Display = p.Name, Exe = p.Name, Info = "", Count = 1, Commit = p.Commit }).ToList();
        }

        static Finding Find(DiagnosisResult r, string id) { return r.Findings.FirstOrDefault(f => f.Id == id); }

        static void DiagnosisThresholds()
        {
            // 커밋 81%, 논페이지드 2.9GB, 출처 불명 = 54 - 40 - 2.9 - 2.8 ≈ 8.3GB (15.4%)
            var s = Snap(64 * GB, 26 * GB, 54 * GB, (long)(66.7 * GB), (long)(2.9 * GB), (long)(2.8 * GB), 30 * GB, 10 * GB);
            s.Pools = new List<PoolTag> { new PoolTag { Tag = "PCM1", NonPaged = 612 * MB }, new PoolTag { Tag = "Abcd", NonPaged = 10 * MB } };
            var z = new ZombieReport { Count = 4000, LastMinute = 12 };
            z.ByImage.Add(new KeyValuePair<string, int>("reg.exe", 3000));
            var r = Diagnosis.Evaluate(new DiagnosisInput
            {
                Snap = s, Groups = Rows(s), Zombies = z, IsAdmin = true,
                Pagefile = new PagefileInfo { Auto = false, AllocatedMB = 4096 },
                PoolCandidates = new Dictionary<string, string> { { "PCM1", "pcm.sys" } }
            });
            var commit = Find(r, "commit");
            Check(commit != null && commit.Level == FindingLevel.Warning && commit.Value == "81%", "커밋 81% → 주의");
            Equal(FindingAction.ShowMemoryCleanup, commit.Action, "고정 페이지 파일이면 페이지 파일 설정으로");
            var np = Find(r, "nonpaged");
            Check(np != null && np.Level == FindingLevel.Critical && np.Detail.Contains("PCM1") && np.Detail.Contains("pcm.sys"), "논페이지드 2.9GB → 위험, 후보 포함");
            Equal(FindingLevel.Warning, Find(r, "zombies").Level, "좀비 4000 → 주의");
            Equal(FindingLevel.Warning, Find(r, "unknown").Level, "출처 불명 15% 초과 → 주의");
            Check(Find(r, "ram") == null, "RAM 59%는 경고 없음");
            Check(Find(r, "admin") == null, "관리자면 제한 모드 카드 없음");
            Equal(FindingLevel.Critical, r.Overall, "전체 수준");
            Equal("nonpaged", r.Findings[0].Id, "위험이 맨 앞");
            Check(r.Headline.StartsWith("조치가 필요한 문제 1건"), "헤드라인: " + r.Headline);
            for (int i = 1; i < r.Findings.Count; i++) Check(r.Findings[i - 1].Level >= r.Findings[i].Level, "수준 순 정렬");
            Check(r.Findings.All(f => (f.Action == FindingAction.None) == (f.ActionText == "")), "버튼 글자 일관성");
            Equal(MemoryMath.UnknownCommit(s), 54 * GB - 40 * GB - (long)(2.9 * GB) - (long)(2.8 * GB), "UnknownCommit");

            // 경계: 커밋 74.9%는 경고 없음, 90%는 위험, 자동 페이지 파일이면 프로그램 보기
            Check(Find(Diagnosis.Evaluate(new DiagnosisInput { Snap = Snap(64 * GB, 40 * GB, 749 * GB / 10, 100 * GB, 0, 0, 749 * GB / 10), IsAdmin = true, Groups = new List<Row>() }), "commit") == null, "74.9%");
            var c90 = Find(Diagnosis.Evaluate(new DiagnosisInput { Snap = Snap(64 * GB, 40 * GB, 90 * GB, 100 * GB, 0, 0, 90 * GB), IsAdmin = true, Groups = new List<Row>(), Pagefile = new PagefileInfo { Auto = true, AllocatedMB = 1024 } }), "commit");
            Check(c90.Level == FindingLevel.Critical && c90.Action == FindingAction.ShowProcesses, "90% 자동 페이지 파일");
        }

        static void DiagnosisOtherCases()
        {
            var ok = Diagnosis.Evaluate(new DiagnosisInput { Snap = Snap(64 * GB, 40 * GB, 20 * GB, 80 * GB, 300 * MB, 500 * MB, 19 * GB), IsAdmin = true, Groups = new List<Row>() });
            Equal(FindingLevel.Info, ok.Overall, "정상");
            Equal("특별한 이상이 없습니다", ok.Headline, "정상 헤드라인");

            var failed = Diagnosis.Evaluate(new DiagnosisInput { Snap = new Snapshot { PerfOk = false, PerfError = 5 } });
            Check(failed.Findings.Count == 1 && failed.Findings[0].Id == "collect", "수집 실패");
            Check(Diagnosis.Evaluate(new DiagnosisInput()).Findings[0].Id == "collect", "스냅샷 없음");

            var drives = new List<DriveVolumeInfo>
            {
                new DriveVolumeInfo { Name = "C:\\", Ready = true, DriveType = "고정", TotalBytes = 1000 * GB, FreeBytes = 30 * GB },  // 3% → 위험
                new DriveVolumeInfo { Name = "D:\\", Ready = true, DriveType = "고정", TotalBytes = 100 * GB, FreeBytes = 8 * GB },    // 8% → 주의
                new DriveVolumeInfo { Name = "E:\\", Ready = true, DriveType = "고정", TotalBytes = 1000 * GB, FreeBytes = 500 * GB },
                new DriveVolumeInfo { Name = "F:\\", Ready = true, DriveType = "이동식", TotalBytes = 16 * GB, FreeBytes = 0 },
                new DriveVolumeInfo { Name = "G:\\", Ready = false, DriveType = "고정" },
            };
            var r = Diagnosis.Evaluate(new DiagnosisInput { Snap = Snap(64 * GB, 40 * GB, 20 * GB, 80 * GB, 0, 0, 19 * GB), IsAdmin = false, Groups = new List<Row>(), Drives = drives });
            Equal(FindingLevel.Critical, Find(r, "disk.C:").Level, "C: 3%");
            Equal(FindingLevel.Warning, Find(r, "disk.D:").Level, "D: 8%");
            Check(Find(r, "disk.E:") == null && Find(r, "disk.F:") == null && Find(r, "disk.G:") == null, "여유 충분·이동식·준비 안 됨 제외");
            Equal(FindingAction.ShowStorageCleanup, Find(r, "disk.C:").Action, "공간 확보 버튼");
            var admin = Find(r, "admin");
            Check(admin != null && admin.Action == FindingAction.RelaunchAsAdmin && admin.Level == FindingLevel.Info, "제한 모드 카드");

            var ram = Find(Diagnosis.Evaluate(new DiagnosisInput { Snap = Snap(64 * GB, 1 * GB, 20 * GB, 80 * GB, 0, 0, 19 * GB), IsAdmin = true, Groups = new List<Row>() }), "ram");
            Check(ram != null && ram.Level == FindingLevel.Critical, "RAM 98% → 위험");
        }

        static void HistoryTrend()
        {
            var h = new MemoryHistory(100, TimeSpan.FromSeconds(5));
            var t0 = new DateTime(2026, 10, 19, 12, 0, 0);
            Check(!h.Push(new Snapshot { PerfOk = false, Time = t0 }, null), "실패 스냅샷 거부");
            // 3초마다 수집 → 5초 간격 미만은 덮어쓰기
            for (int i = 0; i < 10; i++)
            {
                var s = Snap(64 * GB, 32 * GB, 20 * GB, 80 * GB, 500 * MB, 0, 20 * GB);
                s.Time = t0.AddSeconds(3 * i);
                h.Push(s, null);
            }
            Check(h.Samples.Count >= 5 && h.Samples.Count <= 6, "간격 병합: " + h.Samples.Count);
            for (int i = 1; i < h.Samples.Count; i++) Check(h.Samples[i].Time - h.Samples[i - 1].Time >= TimeSpan.FromSeconds(5), "최소 간격");
            var back = Snap(64 * GB, 32 * GB, 20 * GB, 80 * GB, 0, 0);
            back.Time = t0.AddSeconds(-100);
            Check(!h.Push(back, null), "시계가 뒤로 가면 거부");

            // 1분 간격 40분: 논페이지드 시간당 120MB 증가, 출처 불명 일정
            var g = new MemoryHistory(30, TimeSpan.FromSeconds(5));
            for (int i = 0; i <= 40; i++)
            {
                var s = Snap(64 * GB, 32 * GB, 20 * GB, 80 * GB, 500 * MB + i * 2 * MB, 0, 18 * GB);
                s.Time = t0.AddMinutes(i);
                g.Push(s, new ZombieReport { Count = 10 });
            }
            Equal(30, g.Samples.Count, "용량 제한");
            Equal(t0.AddMinutes(11), g.Samples[0].Time, "오래된 것부터 버림");
            var np = g.Trend(x => x.KernelNonpaged, TimeSpan.FromMinutes(60));
            Check(np.Valid && Math.Abs(np.PerHour - 120 * MB) < 1 * MB, "기울기 120MB/h: " + np.PerHour / MB);
            Equal(29 * 2 * MB, np.Change, "변화량");
            Equal(TimeSpan.FromMinutes(29), np.Span, "기간");
            var flat = g.Trend(x => x.PhysUsed, TimeSpan.FromMinutes(60));
            Check(flat.Valid && Math.Abs(flat.PerHour) < 1, "일정한 값의 기울기 0: " + flat.PerHour);
            // 출처 불명 = 커밋 - 프로세스 - 커널 풀이라 논페이지드가 늘면 그만큼 줄어든다
            var unk = g.Trend(x => x.UnknownCommit, TimeSpan.FromMinutes(60));
            Check(Math.Abs(unk.PerHour + 120 * MB) < 1 * MB, "출처 불명 기울기 -120MB/h: " + unk.PerHour / MB);
            Equal(10, g.Last.Zombies, "좀비 수 기록");

            var last = g.Samples.Last();
            var snap = Snap(64 * GB, 32 * GB, 20 * GB, 80 * GB, 500 * MB + 80 * MB, 0, 18 * GB);
            var r = Diagnosis.Evaluate(new DiagnosisInput { Snap = snap, IsAdmin = true, Groups = new List<Row>(), History = g });
            var trend = Find(r, "nonpaged.trend");
            Check(trend != null && trend.Level == FindingLevel.Warning && trend.Action == FindingAction.ShowKernelPool, "증가 추세 카드");
            Check(Find(r, "unknown.trend") == null, "평탄하면 카드 없음");

            // 기간이 짧으면 판정하지 않음
            var shortH = new MemoryHistory();
            for (int i = 0; i < 15; i++)
            {
                var s = Snap(64 * GB, 32 * GB, 20 * GB, 80 * GB, 500 * MB + i * 50 * MB, 0, 18 * GB);
                s.Time = t0.AddSeconds(30 * i);
                shortH.Push(s, null);
            }
            Check(Find(Diagnosis.Evaluate(new DiagnosisInput { Snap = snap, IsAdmin = true, Groups = new List<Row>(), History = shortH }), "nonpaged.trend") == null, "7분 기록은 추세 판정 안 함");
            Check(!new MemoryHistory().Trend(x => x.PhysUsed, TimeSpan.FromHours(1)).Valid, "빈 기록");
        }

        static void DiagnosisReal()
        {
            var s = new Collector().Take(true);
            var h = new MemoryHistory();
            Check(h.Push(s, null), "실제 스냅샷 기록");
            var r = Diagnosis.Evaluate(new DiagnosisInput { Snap = s, IsAdmin = AppElevation.IsAdmin, History = h });
            Check(r.Findings.Count > 0 && r.Headline.Length > 0, "결과 있음");
            Check(r.Findings.Any(f => f.Id == "top"), "가장 큰 프로그램");
            Check(AppElevation.IsAdmin || r.Findings.Any(f => f.Id == "admin"), "일반 권한이면 제한 모드 카드");
        }
    }
}
