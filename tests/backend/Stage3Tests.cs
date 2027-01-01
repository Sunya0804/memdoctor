using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Win32;

// 3단계 백엔드 검증: 알림 판정, 기록 파일, 시작 프로그램 관리, 자동 시작.
// 시작 프로그램 켜기/끄기는 HKCU\Software\MemDoctorTest 아래 가짜 키와 결과 폴더 안 가짜 시작 폴더에만 한다.
// 실제 작업 스케줄러 작업은 만들지 않는다 (조회만).
namespace MemDoctor.Tests
{
    static class Stage3Tests
    {
        public static IEnumerable<KeyValuePair<string, Action>> All(string outDir)
        {
            yield return T("알림: 지속 시간·재알림 간격·풀림", AlertTiming);
            yield return T("알림: 진단 위험 항목·끄기", AlertFindings);
            yield return T("기록: 1분 간격 저장·읽기·솎기", () => HistoryRoundTrip(outDir));
            yield return T("기록: 깨진 줄·보관 기간·내보내기·이어 붙이기", () => HistoryMaintenance(outDir));
            yield return T("기록: 날짜별 요약과 하루 증가량", HistorySummary);
            yield return T("네모 지도: 빈틈없이 나누기", TreemapFills);
            yield return T("시작 프로그램: 목록·끄기·켜기 (가짜 위치)", () => StartupFake(outDir));
            yield return T("시작 프로그램: 명령 해석·상태 값", StartupParsing);
            yield return T("시작 프로그램: 실제 목록 (읽기만)", StartupReal);
            yield return T("자동 시작: 작업 인수·상태 해석 (등록 안 함)", AutostartQuery);
            yield return T("자동 시작: Program Files 경로 판단·다시 등록 결정", AutostartDecision);
            yield return T("자동 시작: 사본 복사·시작 시 다시 등록 (가짜 폴더)", () => AutostartRepairFake(outDir));
        }

        static KeyValuePair<string, Action> T(string n, Action a) { return new KeyValuePair<string, Action>(n, a); }
        static void Check(bool c, string m) { if (!c) throw new Exception(m); }
        static void Equal<TV>(TV e, TV a, string w) { if (!EqualityComparer<TV>.Default.Equals(e, a)) throw new Exception(w + ": expected " + e + ", actual " + a); }

        const long GB = 1L << 30, MB = 1L << 20;

        static Snapshot Snap(double commitPct, double ramPct)
        {
            return new Snapshot { PerfOk = true, PhysTotal = 64 * GB, PhysAvail = (long)(64 * GB * (1 - ramPct / 100)), CommitLimit = 100 * GB, CommitTotal = (long)(100 * GB * commitPct / 100) };
        }

        static void AlertTiming()
        {
            var m = new AlertMonitor { Sustain = TimeSpan.FromSeconds(15), Cooldown = TimeSpan.FromMinutes(30), CriticalFindings = false };
            var t0 = new DateTime(2026, 10, 20, 9, 0, 0);
            Equal(0, m.Evaluate(Snap(92, 50), null, t0).Count, "처음엔 지속 시간 대기");
            Equal(0, m.Evaluate(Snap(93, 50), null, t0.AddSeconds(10)).Count, "10초");
            var a = m.Evaluate(Snap(93, 50), null, t0.AddSeconds(15));
            Check(a.Count == 1 && a[0].Id == "commit" && a[0].Action == FindingAction.ShowProcesses && a[0].Title.Contains("93%"), "15초 지속 → 알림");
            Equal(0, m.Evaluate(Snap(95, 50), null, t0.AddMinutes(40)).Count, "풀리기 전에는 다시 안 울림");
            Equal(0, m.Evaluate(Snap(87, 50), null, t0.AddMinutes(41)).Count, "기준-5% 이내(87)는 풀림 아님");
            Equal(0, m.Evaluate(Snap(91, 50), null, t0.AddMinutes(42)).Count, "다시 올라와도 아직 무장 안 됨");
            m.Evaluate(Snap(80, 50), null, t0.AddMinutes(43)); // 85 미만 → 풀림
            m.Evaluate(Snap(92, 50), null, t0.AddMinutes(44));
            Equal(1, m.Evaluate(Snap(92, 50), null, t0.AddMinutes(44).AddSeconds(15)).Count, "풀린 뒤 재발 + 재알림 간격 경과 → 알림");

            var c = new AlertMonitor { CriticalFindings = false };
            c.Evaluate(Snap(92, 50), null, t0); c.Evaluate(Snap(92, 50), null, t0.AddSeconds(20));
            c.Evaluate(Snap(70, 50), null, t0.AddMinutes(1)); c.Evaluate(Snap(92, 50), null, t0.AddMinutes(2));
            Equal(0, c.Evaluate(Snap(92, 50), null, t0.AddMinutes(3)).Count, "재알림 간격(30분) 안에서는 안 울림");

            var r = new AlertMonitor { CriticalFindings = false, Sustain = TimeSpan.Zero };
            var ram = r.Evaluate(Snap(10, 97), null, t0);
            Check(ram.Count == 1 && ram[0].Id == "ram", "RAM 97% 즉시 (Sustain 0)");
            Equal(0, new AlertMonitor { Sustain = TimeSpan.Zero }.Evaluate(new Snapshot { PerfOk = false }, null, t0).Count, "수집 실패는 무시");

            var s = AppSettings.InMemory();
            s.Set(SettingKeys.AlertCommitPercent, 120); s.Set(SettingKeys.AlertsEnabled, false); s.Set(SettingKeys.AlertRamPercent, 80);
            var fromSettings = new AlertMonitor(); fromSettings.ApplySettings(s);
            Check(!fromSettings.Enabled && fromSettings.CommitPercent == 90 && fromSettings.RamPercent == 80, "설정 반영·범위 밖은 기본값");
        }

        static void AlertFindings()
        {
            var t0 = new DateTime(2026, 10, 20, 9, 0, 0);
            var diag = new DiagnosisResult();
            diag.Findings.Add(new Finding { Id = "nonpaged", Level = FindingLevel.Critical, Title = "커널 논페이지드 풀이 큼", Value = "3.1 GB", Detail = "d", Action = FindingAction.ShowKernelPool });
            diag.Findings.Add(new Finding { Id = "commit", Level = FindingLevel.Critical, Title = "커밋", Value = "95%" });
            diag.Findings.Add(new Finding { Id = "unknown", Level = FindingLevel.Warning, Title = "출처 불명" });
            diag.Findings.Add(new Finding { Id = "nonpaged.trend", Level = FindingLevel.Warning, Title = "논페이지드 풀 증가 중", Value = "+80 MB/시간", Action = FindingAction.ShowKernelPool });
            diag.Findings.Add(new Finding { Id = "admin", Level = FindingLevel.Info, Title = "제한 모드" });
            var m = new AlertMonitor { Sustain = TimeSpan.Zero, CommitPercent = 99 };
            var a = m.Evaluate(Snap(50, 50), diag, t0);
            var ids = a.Select(x => x.Id).OrderBy(x => x).ToList();
            Check(ids.SequenceEqual(new[] { "nonpaged", "nonpaged.trend" }), "위험 항목과 추세만 (진단 commit·주의·참고 제외): " + string.Join(",", ids));
            Check(a.First(x => x.Id == "nonpaged").Title == "커널 논페이지드 풀이 큼, 3.1 GB", "제목 + 값");
            Equal(0, m.Evaluate(Snap(50, 50), diag, t0.AddHours(2)).Count, "계속 있으면 다시 안 울림");
            var gone = new DiagnosisResult();
            m.Evaluate(Snap(50, 50), gone, t0.AddHours(3));
            Equal(2, m.Evaluate(Snap(50, 50), diag, t0.AddHours(4)).Count, "사라졌다 다시 생기면 알림");
            Equal(0, new AlertMonitor { Sustain = TimeSpan.Zero, CriticalFindings = false }.Evaluate(Snap(50, 50), diag, t0).Count, "진단 알림 끄기");
            Equal(0, new AlertMonitor { Sustain = TimeSpan.Zero, Enabled = false }.Evaluate(Snap(99, 99), diag, t0).Count, "알림 전체 끄기");
        }

        static MemorySample Sample(DateTime t, long nonpaged)
        {
            return new MemorySample { Time = t, PhysUsed = 30 * GB, PhysTotal = 64 * GB, CommitTotal = 50 * GB, CommitLimit = 80 * GB, KernelNonpaged = nonpaged, KernelPaged = 1 * GB, UnknownCommit = 5 * GB, Zombies = 12 };
        }

        static string NewDir(string outDir, string name)
        {
            string d = Path.Combine(outDir, name + "-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(d);
            return d;
        }

        static void HistoryRoundTrip(string outDir)
        {
            var store = new HistoryStore(Path.Combine(NewDir(outDir, "history"), "h"));
            var t0 = new DateTime(2026, 10, 19, 23, 58, 0);
            int written = 0;
            for (int i = 0; i < 40; i++) if (store.Append(Sample(t0.AddSeconds(15 * i), 500 * MB + i * MB))) written++; // 10분, 15초 간격
            Equal(10, written, "1분 간격만 저장");
            Check(store.LastError == null, "오류 없음: " + store.LastError);
            Check(File.Exists(store.FileFor(t0)) && File.Exists(store.FileFor(t0.AddDays(1))), "자정을 넘기면 다음 날 파일");
            Equal(HistoryStore.Header, File.ReadLines(store.FileFor(t0)).First(), "헤더");
            var all = store.Load(t0, t0.AddHours(1));
            Equal(10, all.Count, "모두 읽기");
            Check(all.Zip(all.Skip(1), (a, b) => a.Time < b.Time).All(x => x), "시간순");
            Equal(500 * MB, all[0].KernelNonpaged, "값 보존");
            Equal(12, all[0].Zombies, "좀비 보존");
            Equal(3, store.Load(t0.AddMinutes(2), t0.AddMinutes(4)).Count, "범위");
            var thin = store.Load(t0, t0.AddHours(1), 4);
            Check(thin.Count == 4 && thin[0].Time == all[0].Time && thin[3].Time == all[9].Time, "솎아도 처음과 끝 유지");
            Equal(0, store.Load(t0.AddDays(5), t0.AddDays(6)).Count, "없는 날");
        }

        static void HistorySummary()
        {
            var t0 = new DateTime(2026, 12, 23, 12, 0, 0); var list = new List<MemorySample>(); TimeSpan span;
            for (int i = 0; i <= 24 * 60; i++) { var s = Sample(t0.AddMinutes(i), GB); s.UnknownCommit = GB + i * (2 * GB / 1440); s.Zombies = i; list.Add(s); } // 하루 2 GB씩
            double perDay = HistoryReport.Growth(list, out span);
            Check(Math.Abs(perDay - 2 * GB) < 10 * MB && span.TotalHours == 24, "꾸준한 증가: " + perDay);
            var days = HistoryReport.DaysOf(list);
            Check(days.Count == 2 && days[0].Day == t0.Date.AddDays(1) && days[0].ZombiePeak == 1440 && Math.Abs(days[0].UnknownChange - GB) < 10 * MB, "새 날짜부터, 그날 처음과 마지막의 차이");
            Equal(0d, HistoryReport.Growth(list.Take(300).ToList(), out span), "6시간이 안 되면 말하지 않음");
            var cut = list.Where((s, i) => i < 1300 || i > 1320).ToList();
            Equal(0d, HistoryReport.Growth(cut, out span), "끊긴 뒤 구간만 본다");
            Equal(0d, HistoryReport.Growth(new List<MemorySample>(), out span), "빈 기록");
            Equal(0, HistoryReport.DaysOf(new List<MemorySample>()).Count, "빈 날짜");
        }

        static void TreemapFills()
        {
            var values = new List<double> { 50, 20, 12, 8, 5, 3, 1, 1, 0 }; var area = new System.Drawing.RectangleF(0, 0, 600, 400);
            var r = TreemapLayout.Arrange(values, area);
            Equal(values.Count, r.Count, "칸 수");
            Check(Math.Abs(r.Sum(x => x.Width * x.Height) - 240000) < 50, "넓이 합");
            for (int i = 0; i < 8; i++) Check(Math.Abs(r[i].Width * r[i].Height - values[i] / 100 * 240000) < 50, "값에 비례: " + i);
            Check(r.All(x => x.Left >= 0 && x.Top >= 0 && x.Right <= 600.5f && x.Bottom <= 400.5f), "바깥으로 나가지 않음");
            for (int i = 0; i < 8; i++) for (int j = i + 1; j < 8; j++) { var o = System.Drawing.RectangleF.Intersect(r[i], r[j]); Check(o.Width * o.Height < 1, "겹치지 않음"); }
            Equal(0, TreemapLayout.Arrange(new List<double>(), area).Count, "빈 목록");
        }

        static void HistoryMaintenance(string outDir)
        {
            string folder = NewDir(outDir, "history-m");
            var store = new HistoryStore(folder, TimeSpan.FromMinutes(1), 3);
            var today = new DateTime(2026, 10, 20, 12, 0, 0);
            for (int d = 5; d >= 0; d--) Check(store.Append(Sample(today.AddDays(-d), 1 * GB)), "오래된 날부터 기록");
            Check(!store.Append(Sample(today.AddDays(-1), 1 * GB)), "시각이 거꾸로 가면 기록하지 않음");
            File.AppendAllText(store.FileFor(today), "깨진 줄\n2026-10-20T12:30:00,1,2,3\n");
            File.WriteAllText(Path.Combine(folder, "mem-notadate.csv"), "x");
            File.WriteAllText(Path.Combine(folder, "other.txt"), "x");
            Equal(1, store.Load(today.Date, today.Date.AddDays(1)).Count, "깨진 줄 건너뜀");
            Equal(3, store.Prune(today), "3일 보관 → 오래된 3개 삭제");
            Check(File.Exists(store.FileFor(today.AddDays(-2))) && !File.Exists(store.FileFor(today.AddDays(-3))), "경계");
            Check(File.Exists(Path.Combine(folder, "mem-notadate.csv")) && File.Exists(Path.Combine(folder, "other.txt")), "형식이 다른 파일은 그대로");

            string csv = Path.Combine(folder, "export.csv");
            string err;
            Equal(3, store.Export(today.AddDays(-10), today.AddDays(1), csv, out err), "내보낸 줄");
            var lines = File.ReadAllLines(csv);
            Check(lines[0].StartsWith("시각,RAM 사용(GB)") && lines.Length == 4, "내보내기 형식");
            Check(lines[1].Contains(",30.00,64.00,50.00,80.00,1024,1024,5.00,12"), "단위 변환: " + lines[1]);
            Check(File.ReadAllBytes(csv).Take(3).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF }), "엑셀용 BOM");
            Equal(-1, store.Export(today, today, Path.Combine(folder, "no\\such\\dir\\x.csv"), out err), "쓰기 실패");
            Check(err != null, "실패 이유");

            var h = new MemoryHistory(5);
            var live = Snap(50, 50); live.Time = today; h.Push(live, null);
            int seeded = h.Seed(store.Load(today.AddDays(-5), today.AddDays(1)));
            Equal(2, seeded, "현재 표본보다 앞선 것만 (오늘 12:00 표본은 같은 시각이라 제외)");
            Equal(3, h.Samples.Count, "합계");
            Check(h.Samples[0].Time < h.Samples[1].Time && h.Samples[2].Time == today, "순서");
            h.Seed(Enumerable.Range(1, 10).Select(i => Sample(today.AddDays(-30).AddMinutes(i), 1)));
            Equal(5, h.Samples.Count, "용량 제한");
            Equal(today, h.Last.Time, "최신은 유지");
        }

        static void StartupFake(string outDir)
        {
            string root = @"Software\MemDoctorTest\" + Guid.NewGuid().ToString("N").Substring(0, 8);
            string userFolder = NewDir(outDir, "startup-user"), commonFolder = NewDir(outDir, "startup-common");
            try
            {
                var m = new StartupManager
                {
                    UserHive = Registry.CurrentUser, MachineHive = Registry.CurrentUser,
                    UserRun = root + @"\U\Run", MachineRun = root + @"\M\Run", MachineRun32 = root + @"\M\Run32",
                    UserApproved = root + @"\U\Approved", MachineApproved = root + @"\M\Approved",
                    UserStartupFolder = userFolder, CommonStartupFolder = commonFolder, IsAdmin = () => false, TaskXml = null
                };
                string exe = Path.Combine(Environment.SystemDirectory, "notepad.exe");
                using (var k = Registry.CurrentUser.CreateSubKey(m.UserRun))
                {
                    k.SetValue("Notepad", "\"" + exe + "\" /a");
                    k.SetValue("Gone", @"C:\없는 폴더\gone.exe -min");
                }
                using (var k = Registry.CurrentUser.CreateSubKey(m.MachineRun)) k.SetValue("Machine", exe);
                using (var k = Registry.CurrentUser.CreateSubKey(m.UserApproved + @"\Run"))
                    k.SetValue("Gone", StartupManager.MakeApproved(false, new DateTime(2026, 1, 2, 3, 4, 5)), RegistryValueKind.Binary);
                File.WriteAllText(Path.Combine(userFolder, "Tool.lnk"), "");
                File.WriteAllText(Path.Combine(userFolder, "desktop.ini"), "");

                var list = m.List();
                Equal(4, list.Count, "항목 수 (desktop.ini 제외): " + string.Join(", ", list.Select(i => i.Id)));
                var np = list.Single(i => i.Id == "hkcu|Notepad");
                Check(np.Enabled && np.ExePath == exe && !np.FileMissing && np.Publisher.Contains("Microsoft") && !np.NeedsAdmin, "현재 사용자 항목");
                var gone = list.Single(i => i.Id == "hkcu|Gone");
                Check(!gone.Enabled && gone.DisabledAt == new DateTime(2026, 1, 2, 3, 4, 5) && gone.FileMissing, "꺼진 항목·끈 시각·없는 파일");
                Check(list.Single(i => i.Id == "hklm|Machine").NeedsAdmin, "모든 사용자 항목");
                var lnk = list.Single(i => i.Id == "folder|Tool.lnk");
                Check(lnk.Name == "Tool" && lnk.Enabled && lnk.Source.Contains("폴더"), "시작프로그램 폴더");

                string error;
                Check(m.SetEnabled("hkcu|Notepad", false, out error), "끄기: " + error);
                Check(!m.List().Single(i => i.Id == "hkcu|Notepad").Enabled, "꺼짐 확인");
                using (var k = Registry.CurrentUser.OpenSubKey(m.UserRun)) Check(k.GetValue("Notepad") != null, "실행 항목 자체는 그대로");
                Check(m.SetEnabled("hkcu|Notepad", true, out error) && m.List().Single(i => i.Id == "hkcu|Notepad").Enabled, "다시 켜기");
                Check(m.SetEnabled("folder|Tool.lnk", false, out error) && !m.List().Single(i => i.Id == "folder|Tool.lnk").Enabled, "폴더 항목 끄기");
                Check(File.Exists(Path.Combine(userFolder, "Tool.lnk")), "바로 가기 파일은 그대로");
                Check(!m.SetEnabled("hklm|Machine", false, out error) && error.Contains("관리자"), "관리자 아님 → 거부");
                m.IsAdmin = () => true;
                Check(m.SetEnabled("hklm|Machine", false, out error) && !m.List().Single(i => i.Id == "hklm|Machine").Enabled, "관리자면 허용");
                Check(!m.SetEnabled("hkcu|없음", false, out error) && error.Contains("찾지"), "없는 항목");
                Check(!m.SetEnabled("bad", false, out error) && !m.SetEnabled(null, false, out error), "잘못된 Id");
            }
            finally
            {
                try { Registry.CurrentUser.DeleteSubKeyTree(root); } catch { }
                using (var parent = Registry.CurrentUser.OpenSubKey(@"Software\MemDoctorTest", true))
                    if (parent != null && parent.SubKeyCount == 0) Registry.CurrentUser.DeleteSubKey(@"Software\MemDoctorTest", false);
            }
        }

        static void StartupParsing()
        {
            Equal(@"C:\a b\x.exe", StartupManager.ExtractExe("\"C:\\a b\\x.exe\" --flag"), "따옴표");
            Equal(@"C:\Program Files\App\app.exe", StartupManager.ExtractExe(@"C:\Program Files\App\app.exe -min"), "따옴표 없는 공백 경로");
            Equal("rundll32.exe", StartupManager.ExtractExe("rundll32.exe shell32.dll,Control_RunDLL"), "rundll32");
            Equal(Environment.GetEnvironmentVariable("SystemRoot") + @"\x.exe", StartupManager.ExtractExe(@"%SystemRoot%\x.exe"), "환경 변수");
            Check(StartupManager.ExtractExe("  ") == null && StartupManager.ExtractExe("\"") == null, "빈 값");
            DateTime? at;
            Check(StartupManager.ParseApproved(null, out at) && at == null, "값 없음 = 켜짐");
            Check(StartupManager.ParseApproved(new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, out at), "02 = 켜짐");
            Check(StartupManager.ParseApproved(new byte[] { 6, 0, 0, 0 }, out at), "06 = 켜짐");
            Check(!StartupManager.ParseApproved(new byte[] { 7, 0, 0, 0 }, out at) && at == null, "07 = 꺼짐 (시각 없음)");
            var when = new DateTime(2026, 10, 20, 8, 0, 0);
            Check(!StartupManager.ParseApproved(StartupManager.MakeApproved(false, when), out at) && at == when, "만든 값 왕복");
            Equal(12, StartupManager.MakeApproved(true, when).Length, "12바이트");
        }

        static void StartupReal()
        {
            var list = new StartupManager().List();
            Check(list.All(i => i.Id.Contains("|") && i.Name.Length > 0 && i.Source.Length > 0), "형식");
            Check(list.Select(i => i.Id).Distinct().Count() == list.Count, "Id 중복 없음");
            Console.WriteLine("      시작 항목 " + list.Count + "개, 꺼짐 " + list.Count(i => !i.Enabled) + "개, 파일 없음 " + list.Count(i => i.FileMissing) + "개");
        }

        static void AutostartQuery()
        {
            var args = AppAutostart.CreateArguments(@"C:\메모리 닥터\MemDoctor.exe");
            string joined = AppElevation.JoinArguments(args);
            Check(joined.Contains("/SC ONLOGON") && joined.Contains("/RL HIGHEST") && joined.Contains("/F"), "작업 인수: " + joined);
            Check(joined.Contains("\"\\\"C:\\메모리 닥터\\MemDoctor.exe\\\" --tray\""), "실행 명령 따옴표: " + joined);

            var original = AppAutostart.RunSchtasks;
            try
            {
                string self;
                using (var p = System.Diagnostics.Process.GetCurrentProcess()) self = p.MainModule.FileName;
                AppAutostart.RunSchtasks = a => Tuple.Create(0, "\r\n<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\"><Settings><Enabled>false</Enabled></Settings><Actions Context=\"Author\"><Exec><Command>\"" + self + "\"</Command><Arguments>--tray</Arguments></Exec></Actions></Task>");
                var st = AppAutostart.Query();
                Check(st.Registered && !st.Enabled && st.PointsToThisExe && st.Error == null, "XML 해석: " + st.Error);
                AppAutostart.RunSchtasks = a => Tuple.Create(1, "오류: 지정된 파일을 찾을 수 없습니다.");
                Check(!AppAutostart.Query().Registered, "작업 없음");
            }
            finally { AppAutostart.RunSchtasks = original; }

            var real = AppAutostart.Query(); // 실제 schtasks 조회 (읽기만)
            Check(real.Error == null, "실제 조회 오류: " + real.Error);
            Console.WriteLine("      자동 시작 작업 " + (real.Registered ? "있음 (" + real.Command + ")" : "없음"));
        }

        static void AutostartDecision()
        {
            string pf = @"C:\Program Files";
            Check(AppAutostart.IsUnderProgramFiles(@"C:\Program Files\MemDoctor\MemDoctor.exe", pf), "Program Files 아래");
            Check(!AppAutostart.IsUnderProgramFiles(@"C:\Program Files Fake\MemDoctor\MemDoctor.exe", pf), "Program Files Fake 거부");
            Check(!AppAutostart.IsUnderProgramFiles(@"C:\Program Files Fake\", pf), "Program Files Fake 폴더 거부");
            Check(!AppAutostart.IsUnderProgramFiles(@"C:\Program Files\MemDoctor\..\..\Users\evil\MemDoctor.exe", pf), "..로 벗어남 거부");
            Check(!AppAutostart.IsUnderProgramFiles(@"C:\Program Files\MemDoctor\..\..\Windows\MemDoctor.exe", pf), ".. 다른 곳 거부");
            Check(!AppAutostart.IsUnderProgramFiles(@"C:\Program Files\.. \Users\evil.exe", pf), ".. 뒤 공백 거부");
            Check(!AppAutostart.IsUnderProgramFiles(@"MemDoctor\MemDoctor.exe", pf), "상대 경로 거부");
            Check(!AppAutostart.IsUnderProgramFiles(@"..\Program Files\MemDoctor\MemDoctor.exe", pf), ".. 상대 경로 거부");
            Check(!AppAutostart.IsUnderProgramFiles(@"C:\Program Files", pf), "Program Files 폴더 자체 거부");
            Check(AppAutostart.IsUnderProgramFiles(@"c:\program files\memdoctor\memdoctor.exe", @"C:\Program Files\"), "대소문자·끝 구분자 무시");
            Check(AppAutostart.IsUnderProgramFiles(@"C:\Program Files\Tools\..\MemDoctor\MemDoctor.exe", pf), ".. 안에서 정규화");
            Check(!AppAutostart.IsUnderProgramFiles("", pf) && !AppAutostart.IsUnderProgramFiles(null, pf), "빈 경로 거부");
            Check(!AppAutostart.IsUnderProgramFiles(@"C:\Program Files\MemDoctor\MemDoctor.exe", ""), "Program Files 빈 값 거부");
            Check(!AppAutostart.IsUnderProgramFiles(@"C:\Program Files\MemDoctor\MemDoctor.exe", null), "Program Files null 거부");

            Equal(@"C:\Program Files\MemDoctor\MemDoctor.exe", AppAutostart.TargetPath(@"D:\portable\MemDoctor.exe", pf), "밖이면 사본 경로");
            Equal(@"C:\Program Files\Tools\MemDoctor.exe", AppAutostart.TargetPath(@"C:\Program Files\Tools\MemDoctor.exe", pf), "안이면 그대로");

            var older = new Version(1, 0, 0, 0); var newer = new Version(2, 0, 0, 0);
            Equal(AppAutostart.RepairAction.None, AppAutostart.DecideRepair(false, true, @"C:\Users\a\MemDoctor.exe", @"C:\Users\a\MemDoctor.exe", pf, newer, older), "등록 안 됨");
            Equal(AppAutostart.RepairAction.None, AppAutostart.DecideRepair(true, false, @"C:\Users\a\MemDoctor.exe", @"C:\Users\a\MemDoctor.exe", pf, newer, older), "꺼 둔 작업 유지");
            Equal(AppAutostart.RepairAction.Reregister, AppAutostart.DecideRepair(true, true, @"C:\Users\a\MemDoctor.exe", @"C:\Users\a\MemDoctor.exe", pf, newer, newer), "안전하지 않은 경로 다시 등록");
            Equal(AppAutostart.RepairAction.None, AppAutostart.DecideRepair(true, true, @"C:\Program Files\MemDoctor\MemDoctor.exe", @"C:\Program Files\MemDoctor\MemDoctor.exe", pf, newer, newer), "사본 스스로 실행 중");
            Equal(AppAutostart.RepairAction.ReplaceCopy, AppAutostart.DecideRepair(true, true, @"C:\Program Files\MemDoctor\MemDoctor.exe", @"D:\portable\MemDoctor.exe", pf, newer, older), "지금 exe가 더 높으면 사본 바꿈");
            Equal(AppAutostart.RepairAction.None, AppAutostart.DecideRepair(true, true, @"C:\Program Files\MemDoctor\MemDoctor.exe", @"D:\portable\MemDoctor.exe", pf, older, newer), "지금 exe가 낮으면 그대로");
            Equal(AppAutostart.RepairAction.None, AppAutostart.DecideRepair(true, true, @"C:\Program Files\MemDoctor\MemDoctor.exe", @"D:\portable\MemDoctor.exe", pf, newer, newer), "같으면 그대로");
            Equal(AppAutostart.RepairAction.ReplaceCopy, AppAutostart.DecideRepair(true, true, @"C:\Program Files\MemDoctor\MemDoctor.exe", @"D:\portable\MemDoctor.exe", pf, newer, null), "사본 버전을 모르면 바꿈");
            Check(AppAutostart.ShouldReplaceCopy(newer, older) && !AppAutostart.ShouldReplaceCopy(older, newer) && !AppAutostart.ShouldReplaceCopy(newer, newer), "ShouldReplaceCopy");
        }

        static void AutostartRepairFake(string outDir)
        {
            string dir = Path.Combine(outDir, "autostart-fake-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(dir);
            string fakePf = Path.Combine(dir, "Program Files");
            string safeCopy = AppAutostart.InstallPath(fakePf);
            string portable = Path.Combine(dir, "portable", "MemDoctor.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(portable));
            File.WriteAllText(portable, "new-build");

            var oldRun = AppAutostart.RunSchtasks;
            var oldAdmin = AppAutostart.IsAdmin;
            var oldSelf = AppAutostart.SelfPath;
            var oldPf = AppAutostart.ProgramFiles;
            var oldVersion = AppAutostart.ReadVersion;
            try
            {
                var calls = new List<string>();
                string registered = null; // null이면 작업 없음
                bool enabled = true;
                var versions = new Dictionary<string, Version>(StringComparer.OrdinalIgnoreCase);
                AppAutostart.IsAdmin = () => true;
                AppAutostart.SelfPath = () => portable;
                AppAutostart.ProgramFiles = () => fakePf;
                AppAutostart.ReadVersion = path =>
                {
                    Version v;
                    return path != null && versions.TryGetValue(path, out v) ? v : null;
                };
                AppAutostart.RunSchtasks = a =>
                {
                    calls.Add(string.Join(" ", a));
                    if (a[0] == "/Query")
                    {
                        if (registered == null) return Tuple.Create(1, "오류: 작업 없음");
                        return Tuple.Create(0, "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\"><Settings><Enabled>" + (enabled ? "true" : "false") + "</Enabled></Settings><Actions><Exec><Command>\"" + registered + "\"</Command><Arguments>--tray</Arguments></Exec></Actions></Task>");
                    }
                    if (a[0] == "/Create")
                    {
                        string tr = a[Array.IndexOf(a, "/TR") + 1];
                        registered = tr.Substring(1, tr.IndexOf('"', 1) - 1);
                        enabled = true;
                        return Tuple.Create(0, "");
                    }
                    if (a[0] == "/Delete") { registered = null; return Tuple.Create(0, ""); }
                    return Tuple.Create(0, "");
                };
                var v1 = new Version(1, 0, 0, 0); var v2 = new Version(2, 0, 0, 0); var v3 = new Version(3, 0, 0, 0);
                versions[portable] = v2;
                string error;

                // 작업이 없으면 아무것도 하지 않는다
                AppAutostart.Repair();
                Check(calls.Count == 1 && calls[0].StartsWith("/Query"), "작업 없음: 조회만");
                Check(!File.Exists(safeCopy), "작업 없으면 사본 안 만듦");

                // 꺼 둔 작업은 켜지 않는다
                registered = portable; enabled = false; calls.Clear();
                AppAutostart.Repair();
                Check(calls.Count == 1 && calls[0].StartsWith("/Query"), "꺼 둔 작업: 조회만");
                Check(!File.Exists(safeCopy), "꺼 둔 작업이면 사본 안 만듦");

                // 안전하지 않은 경로로 켜져 있고 사본이 없으면 복사하고 다시 등록한다
                registered = portable; enabled = true; calls.Clear();
                AppAutostart.Repair();
                Equal(safeCopy, registered, "사본 경로로 다시 등록");
                Equal("new-build", File.ReadAllText(safeCopy), "사본 내용");
                Check(calls.Count == 2 && calls[0].StartsWith("/Query") && calls[1].StartsWith("/Create"), "조회 후 등록: " + string.Join(" | ", calls));
                Check(!File.Exists(safeCopy + ".new") && !File.Exists(safeCopy + ".old"), "임시 파일 없음");

                // 사본으로 등록된 상태는 화면에서 정상으로 본다
                var st = AppAutostart.Query();
                Check(st.Registered && st.Enabled && st.SafePath && !st.PointsToThisExe && st.Error == null, "사본 등록 상태 해석");

                // 사본이 이미 더 높은 버전이면 그대로 두고 그 경로를 등록한다
                File.WriteAllText(safeCopy, "newer-build");
                versions[safeCopy] = v3;
                registered = portable; calls.Clear();
                AppAutostart.Repair();
                Equal(safeCopy, registered, "높은 버전 사본 등록");
                Equal("newer-build", File.ReadAllText(safeCopy), "높은 사본 유지");
                Check(calls.Count == 2 && calls[1].StartsWith("/Create"), "다시 등록 호출");

                // 사본으로 등록돼 있고 지금 exe가 더 높으면 작업은 그대로, 사본 파일만 바꾼다
                File.WriteAllText(safeCopy, "old-build");
                versions[safeCopy] = v1;
                registered = safeCopy; calls.Clear();
                AppAutostart.Repair();
                Equal(safeCopy, registered, "작업은 그대로");
                Equal("new-build", File.ReadAllText(safeCopy), "사본을 새 버전으로 교체");
                Check(calls.Count == 1 && calls[0].StartsWith("/Query"), "파일만 교체: " + string.Join(" | ", calls));
                versions[safeCopy] = v2;

                // 사본으로 등록돼 있고 지금 exe가 같거나 낮으면 그대로 둔다
                File.WriteAllText(safeCopy, "same-build");
                registered = safeCopy; calls.Clear();
                AppAutostart.Repair();
                Equal("same-build", File.ReadAllText(safeCopy), "같은 버전 사본 유지");
                Check(calls.Count == 1, "바꿀 것 없음");

                // 꺼 두기: 작업만 지우고 사본은 남긴다
                registered = safeCopy; enabled = true; calls.Clear();
                Check(AppAutostart.Set(false, out error), "끄기: " + error);
                Check(registered == null && calls.Any(c => c.StartsWith("/Delete")), "작업 삭제");
                Check(File.Exists(safeCopy), "사본 유지");

                // 켜기: Program Files 밖 exe는 사본으로 복사해 등록한다
                versions[safeCopy] = v1;
                calls.Clear();
                Check(AppAutostart.Set(true, out error), "켜기: " + error);
                Equal(safeCopy, registered, "사본 경로 등록");
                Equal("new-build", File.ReadAllText(safeCopy), "켤 때 사본 복사");
                Check(calls.Any(c => c.StartsWith("/Create")), "등록 호출");

                // 켜기: 지금 exe가 Program Files 아래면 그대로 등록한다
                Directory.CreateDirectory(Path.Combine(fakePf, "Tools"));
                string inPf = Path.Combine(fakePf, "Tools", "MemDoctor.exe");
                File.WriteAllText(inPf, "in-program-files");
                AppAutostart.SelfPath = () => inPf;
                calls.Clear(); registered = null;
                Check(AppAutostart.Set(true, out error), "Program Files 안 켜기: " + error);
                Equal(inPf, registered, "그대로 등록");
                Check(!File.Exists(safeCopy + ".new"), "복사 안 함");

                // 복사에 실패하면 등록하지 않고 이유를 알린다
                AppAutostart.SelfPath = () => portable;
                string blocked = Path.Combine(dir, "blocked");
                File.WriteAllText(blocked, "파일이라 폴더를 만들 수 없다");
                AppAutostart.ProgramFiles = () => blocked;
                calls.Clear(); registered = null;
                Check(!AppAutostart.Set(true, out error) && error != null && error.Contains("복사"), "복사 실패 안내: " + error);
                Check(registered == null && calls.Count == 0, "복사 실패면 등록 안 함");

                // 사본이 실행 중이어도 바꿔 끼울 수 있다
                AppAutostart.ProgramFiles = () => fakePf;
                File.WriteAllText(safeCopy, "running-build");
                using (var running = new FileStream(safeCopy, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                {
                    Check(AppAutostart.CopyToInstall(portable, safeCopy, out error), "실행 중 사본 교체: " + error);
                }
                Equal("new-build", File.ReadAllText(safeCopy), "실행 중 사본 내용");
            }
            finally
            {
                AppAutostart.RunSchtasks = oldRun; AppAutostart.IsAdmin = oldAdmin; AppAutostart.SelfPath = oldSelf;
                AppAutostart.ProgramFiles = oldPf; AppAutostart.ReadVersion = oldVersion;
            }
        }
    }
}
