using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

[assembly: AssemblyTitle("메모리 닥터")]
[assembly: AssemblyProduct("메모리 닥터")]
[assembly: AssemblyDescription("PC 메모리 사용량 진단 및 정리")]
[assembly: AssemblyVersion("1.2.0.0")]
[assembly: AssemblyFileVersion("1.2.0.0")]
// exe 옆에 둔 가짜 DLL 대신 System32의 DLL만 읽는다.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace MemDoctor
{
    static class Program
    {
        // 스크린숏 모드에서 --theme로 지정한 테마. 지정하지 않았거나 일반 실행이면 null (설정의 ui.theme를 따른다).
        public static ThemeMode? ScreenshotTheme;
        // 같은 --theme 값을 테마 Id로 (dark/light/midnight/graphite/nord/contrast). 모르는 값이면 null.
        public static string ScreenshotPalette;
        // --tray: 창을 띄우지 않고 트레이 아이콘으로만 시작 (Windows 시작 시 자동 실행이 이 인수를 쓴다)
        public static bool StartInTray;

        [STAThread]
        static int Main(string[] args)
        {
            foreach (var p in new[] { "SeDebugPrivilege", "SeProfileSingleProcessPrivilege", "SeIncreaseQuotaPrivilege", "SeCreatePagefilePrivilege" })
                Native.EnablePrivilege(p);

            if (args.Length >= 2 && args[0] == "--selftest") return SelfTest.Run(args[1]);
            if (args.Length >= 2 && args[0] == "--hwtest") return HwSelfTest.Run(args[1], args.Length >= 3 ? args[2] : null);
            if (args.Length >= 3 && args[0] == "--diskscan") return DiskScanSelfTest.Run(args[1], args[2]);
            if (args.Length >= 2 && args[0] == "--updatetest") return AppUpdater.SelfTest(args[1]);

            AppUpdater.OnStartup(args);
            if (args.Length >= 2 && args[0] == AppUpdater.WaitPidArgument) args = args.Skip(2).ToArray(); // 업데이트 후 재시작

            StartInTray = args.Length >= 1 && args[0] == AppAutostart.TrayArgument;
            string screenshotDir = args.Length >= 2 && args[0] == "--screenshot" ? args[1] : null;
            // --screenshot <폴더> --theme light|dark : 스크린숏 모드에서 테마를 강제 (설정 파일은 읽지 않으므로)
            if (screenshotDir != null && args.Length >= 4 && args[2] == "--theme")
            {
                ScreenshotTheme = AppTheme.Parse(args[3]);
                ScreenshotPalette = ThemePalettes.Get(ThemePalettes.Normalize(args[3])) != null ? ThemePalettes.Normalize(args[3]) : null;
            }
            if (screenshotDir != null) Directory.CreateDirectory(screenshotDir); // 없는 폴더면 첫 저장(과 error.txt)에서 죽는다
            if (screenshotDir == null) AppAutostart.RepairOnStartup();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) =>
            {
                if (screenshotDir != null) { File.WriteAllText(Path.Combine(screenshotDir, "error.txt"), e.Exception.ToString()); Application.Exit(); }
                else MessageBox.Show(e.Exception.ToString(), "메모리 닥터 오류", MessageBoxButtons.OK, MessageBoxIcon.Error);
            };
            Application.Run(new MainForm(screenshotDir));
            return 0;
        }
    }

    // 개발용: GUI 없이 수집 결과를 텍스트로 출력한다.
    // 종료 코드: 0 = 필수 수집 성공 (선택 기능은 권한 부족 등으로 실패할 수 있음), 1 = 필수 수집 실패,
    //            2 = 결과 정리 중 예기치 못한 예외, 3 = 결과 파일을 쓰지 못함
    static class SelfTest
    {
        public const int ExitOk = 0, ExitRequiredFailed = 1, ExitUnexpected = 2, ExitWriteFailed = 3;

        // 이 값들 없이는 진단 자체가 성립하지 않는다
        internal static List<string> RequiredFailures(Snapshot s)
        {
            var list = new List<string>();
            if (!s.PerfOk) list.Add("성능 정보(GetPerformanceInfo) 조회 실패 (Win32 오류 " + s.PerfError + ")");
            if (!s.ProcsOk) list.Add("프로세스 목록 조회 실패 (상태 " + Native.Hex(s.ProcStatus) + ")");
            else if (s.ProcsTruncated) list.Add("프로세스 목록 데이터가 깨져 일부만 읽음 (" + s.Procs.Count + "개)");
            else if (s.Procs.Count == 0) list.Add("프로세스 목록이 비어 있음");
            return list;
        }

        // 관리자 권한이 없거나 환경에 따라 실패할 수 있는 기능
        internal static List<string> OptionalWarnings(Snapshot s)
        {
            var list = new List<string>();
            if (!s.HasLists) list.Add("메모리 목록 미수집: " + Describe(s.ListStatus));
            if (!s.FileCacheOk) list.Add("파일 캐시 정보 미수집: " + Describe(s.FileCacheStatus));
            if (s.Pools == null) list.Add("커널 풀 미수집: " + Describe(s.PoolStatus));
            else if (s.PoolsTruncated) list.Add("커널 풀 데이터 일부만 읽음");
            if (s.PathFailures > 0) list.Add("실행 파일 경로 미확인 프로세스 " + s.PathFailures + "개 (보호 프로세스이거나 권한 부족)");
            return list;
        }

        static string Describe(int status)
        {
            if (Native.IsAccessDenied(status)) return "권한 부족 (" + Native.Hex(status) + ")";
            if (status == Native.StatusMalformedData) return "데이터 형식 오류 (" + Native.Hex(status) + ")";
            if (status == Native.StatusRetriesExhausted) return "버퍼 재시도 한도 초과";
            return "상태 " + Native.Hex(status);
        }

        internal static int ExitCodeFor(List<string> required, bool unexpected)
        {
            if (required.Count > 0) return ExitRequiredFailed;
            return unexpected ? ExitUnexpected : ExitOk;
        }

        // 선택 기능 한 구간을 실행하고, 예외가 나면 경고로 남긴 뒤 계속한다
        static void Optional(StringBuilder sb, List<string> warnings, string name, Action body)
        {
            try { body(); }
            catch (Exception ex)
            {
                warnings.Add(name + " 실패: " + ex.GetType().Name + ": " + ex.Message);
                sb.AppendLine(name + " ERROR " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        public static int Run(string outPath)
        {
            var sb = new StringBuilder();
            var required = new List<string>();
            var warnings = new List<string>();
            bool unexpected = false;
            Snapshot s = null;
            try { s = new Collector().Take(true); }
            catch (Exception ex) { required.Add("스냅샷 수집 중 예외: " + ex); }

            if (s != null)
            {
                required.AddRange(RequiredFailures(s));
                warnings.AddRange(OptionalWarnings(s));
                try { AppendDetails(sb, s, warnings); }
                catch (Exception ex) { unexpected = true; sb.AppendLine("UNEXPECTED " + ex); }
            }

            int code = ExitCodeFor(required, unexpected);
            var head = new StringBuilder();
            head.AppendLine("RESULT " + (code == ExitOk ? "OK" : "FAIL") + " exit=" + code + " admin=" + IsAdmin());
            foreach (var r in required) head.AppendLine("REQUIRED_FAIL " + r);
            foreach (var w in warnings) head.AppendLine("OPTIONAL_WARN " + w);
            if (s != null)
                head.AppendLine("STATUS perf=" + s.PerfOk + "(" + s.PerfError + ") procs=" + s.ProcsOk + "(" + Native.Hex(s.ProcStatus) + (s.ProcsTruncated ? ",truncated" : "") + ")" +
                    " lists=" + s.HasLists + "(" + Native.Hex(s.ListStatus) + ") fileCache=" + s.FileCacheOk + "(" + Native.Hex(s.FileCacheStatus) + ")" +
                    " pools=" + (s.Pools != null) + "(" + Native.Hex(s.PoolStatus) + (s.PoolsTruncated ? ",truncated" : "") + ") pathFailures=" + s.PathFailures);
            head.AppendLine("----");
            try { File.WriteAllText(outPath, head.ToString() + sb.ToString(), Encoding.UTF8); }
            catch { return ExitWriteFailed; }
            return code;
        }

        static bool IsAdmin()
        {
            try { return new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator); }
            catch { return false; }
        }

        static void AppendDetails(StringBuilder sb, Snapshot s, List<string> warnings)
        {
            sb.AppendLine("PhysTotal " + Fmt.Size(s.PhysTotal) + "  Avail " + Fmt.Size(s.PhysAvail));
            sb.AppendLine("Commit " + Fmt.Size(s.CommitTotal) + " / " + Fmt.Size(s.CommitLimit) + "  Peak " + Fmt.Size(s.CommitPeak));
            sb.AppendLine("Paged " + Fmt.Size(s.KernelPaged) + "  NonPaged " + Fmt.Size(s.KernelNonpaged) + "  SystemCache " + Fmt.Size(s.SystemCache) + "  FileCacheWS " + Fmt.Size(s.FileCacheWS));
            sb.AppendLine("Lists " + s.HasLists + " (0x" + s.ListStatus.ToString("X8") + ")  Zero " + Fmt.Size(s.Zero) + " Free " + Fmt.Size(s.Free) + " Modified " + Fmt.Size(s.Modified) + " Standby " + Fmt.Size(s.Standby));
            sb.AppendLine("Procs " + s.Procs.Count + "  SumCommit " + Fmt.Size(s.Procs.Sum(p => p.Commit)) + "  SumPrivWS " + Fmt.Size(s.Procs.Sum(p => p.PrivateWS)) + "  WithPath " + s.Procs.Count(p => p.Path != null));
            foreach (var r in Grouping.Groups(s).OrderByDescending(r => r.Commit).Take(15))
                sb.AppendLine("  " + r.Display + " | " + r.Exe + " x" + r.Count + " | commit " + Fmt.Size(r.Commit) + " | privWS " + Fmt.Size(r.PrivWS) + (r.Protected ? " | protected: " + r.ProtectReason : ""));
            sb.AppendLine("Pools " + (s.Pools == null ? "null" : s.Pools.Count.ToString()) + " (0x" + s.PoolStatus.ToString("X8") + ")");
            if (s.Pools != null)
            {
                sb.AppendLine("  Sum NP " + Fmt.Size(s.Pools.Sum(p => p.NonPaged)) + "  Sum P " + Fmt.Size(s.Pools.Sum(p => p.Paged)));
                foreach (var p in s.Pools.OrderByDescending(p => p.Total).Take(12))
                    sb.AppendLine("  [" + p.Tag + "] NP " + Fmt.Size(p.NonPaged) + " P " + Fmt.Size(p.Paged) + " outstanding " + p.Outstanding);
            }
            Optional(sb, warnings, "Pagefile", () =>
            {
                var pf = SystemInfo.GetPagefile();
                sb.AppendLine("Pagefile auto=" + pf.Auto + " alloc=" + pf.AllocatedMB + "MB files=" + pf.Files + " err=" + pf.Error);
                if (pf.Error != null) warnings.Add("페이지 파일 정보 미수집: " + pf.Error);
            });
            Optional(sb, warnings, "Drivers", () =>
            {
                var sw = Stopwatch.StartNew();
                var drivers = DriverScan.LoadedDrivers();
                sb.AppendLine("Drivers " + drivers.Count + " (" + sw.ElapsedMilliseconds + "ms)  e.g. " + string.Join(", ", drivers.Take(3)));
                if (s.Pools != null)
                {
                    sw.Restart();
                    var top = s.Pools.OrderByDescending(p => p.NonPaged).Take(6).ToList();
                    var scan = DriverScan.Scan(top, null);
                    sb.AppendLine("Scan " + sw.ElapsedMilliseconds + "ms");
                    foreach (var kv in scan) sb.AppendLine("  [" + kv.Key + "] " + DriverScan.Describe(kv.Value));
                }
            });
            Optional(sb, warnings, "Zombies", () =>
            {
                var z = Zombies.Scan(s);
                sb.AppendLine("Zombies " + z.Count + " lastMinute " + z.LastMinute + " (" + z.Seconds.ToString("0.0") + "s)  maxHandles " + z.MaxHandleCount + " " + z.MaxHandleOwner);
                sb.AppendLine("  range " + z.ScanPidStart + ".." + z.ScanPidEnd + " probed " + z.PidsProbed + " accessDenied " + z.AccessDenied + " highestZombie " + z.HighestZombiePid + " complete " + z.Complete);
                foreach (var r in z.IncompleteReasons) sb.AppendLine("  incomplete: " + r);
                foreach (var kv in z.ByImage.Take(5)) sb.AppendLine("  " + kv.Value + "\t" + kv.Key);
                foreach (var p in z.ByParent.Take(5)) sb.AppendLine("  parent " + p.Pid + " " + p.Image + " x" + p.Count + " recent " + p.RecentCount + (p.Running ? " running" : "") + (p.PidReused ? " pid-reused" : ""));
            });
            Optional(sb, warnings, "ThirdPartyDrivers", () =>
            {
                foreach (var d in Zombies.ThirdPartyDrivers().Take(8)) sb.AppendLine("  driver " + d.Name + " | " + d.Category + " | " + d.Company);
            });
            Optional(sb, warnings, "Temp", () =>
            {
                var temp = Cleaner.CleanTemp(true); // 크기 계산만 (삭제하지 않음)
                sb.AppendLine("Temp estimate " + Fmt.Size(temp.Bytes) + " / " + temp.Files + " files");
            });
        }
    }
}
