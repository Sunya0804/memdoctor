using System;
using System.Collections.Generic;
using System.Linq;

namespace MemDoctor
{
    // 홈 화면 진단. 기존 개요 탭 "자동 진단" 문장을 카드로 그릴 수 있게 구조화한 것.
    // 판정 기준은 기존 MainForm.UpdateFindings와 같고, 관리자 권한·RAM 사용률·디스크 여유·증가 추세가 추가됐다.

    enum FindingLevel { Info = 0, Warning = 1, Critical = 2 }

    // 카드의 버튼이 할 일. 프론트엔드가 화면 이동이나 동작으로 연결한다.
    enum FindingAction
    {
        None,
        RelaunchAsAdmin,    // AppElevation.RelaunchAsAdmin
        ShowMemory,         // NavSections.Memory
        ShowProcesses,      // NavSections.Processes
        ShowZombies,        // NavSections.Zombies
        ShowKernelPool,     // NavSections.KernelPool
        ShowMemoryCleanup,  // NavSections.MemoryCleanup (페이지 파일 설정 포함)
        ShowStorageCleanup  // NavSections.StorageCleanup
    }

    class Finding
    {
        public string Id = "";          // 고정 식별자 (예: "commit"). 카드 재사용·숨김 기억에 쓴다.
        public FindingLevel Level;
        public string Title = "";       // 카드 제목 (짧게)
        public string Value = "";       // 큰 숫자 (예: "81%", "2.9 GB"). 없으면 ""
        public string Detail = "";      // 설명 한두 문장
        public FindingAction Action;
        public string ActionText = "";  // 버튼 글자. Action == None이면 ""
    }

    class DiagnosisResult
    {
        public FindingLevel Overall;    // 가장 높은 수준
        public string Headline = "";    // 예: "주의할 항목 2건"
        public string Summary = "";     // 한 줄 요약 (가장 심각한 항목 제목들)
        public List<Finding> Findings = new List<Finding>(); // 수준 높은 순, 같은 수준은 아래 Evaluate 순서
        public int CountAtLeast(FindingLevel level) { return Findings.Count(f => f.Level >= level); }
    }

    class DiagnosisInput
    {
        public Snapshot Snap;                       // 필수
        public List<Row> Groups;                    // null이면 Grouping.Groups(Snap)
        public ZombieReport Zombies;                // 검사 전이면 null
        public PagefileInfo Pagefile;               // 확인 전이면 null
        public Dictionary<string, string> PoolCandidates; // 커널 풀 탭의 드라이버 후보 (없으면 null)
        public bool IsAdmin;
        public MemoryHistory History;               // null이면 추세 판정 생략
        public List<DriveVolumeInfo> Drives;        // HardwareSnapshot.Storage.Drives (없으면 null)
        public List<GrowthItem> Leaks;              // LeakTracker.Leaks() (없으면 null)
    }

    // 개요 차트·카드와 진단이 같은 숫자를 쓰도록 계산을 한곳에 둔다.
    static class MemoryMath
    {
        public static long UnknownCommit(Snapshot s)
        {
            return Math.Max(0, s.CommitTotal - s.Procs.Sum(p => p.Commit) - s.KernelPaged - s.KernelNonpaged);
        }
        public static double CommitRatio(Snapshot s) { return s.CommitLimit > 0 ? (double)s.CommitTotal / s.CommitLimit : 0; }
        public static double RamRatio(Snapshot s) { return s.PhysTotal > 0 ? (double)(s.PhysTotal - s.PhysAvail) / s.PhysTotal : 0; }
        public static double UnknownRatio(Snapshot s) { return s.CommitTotal > 0 ? (double)UnknownCommit(s) / s.CommitTotal : 0; }
    }

    static class Diagnosis
    {
        static readonly string[] DevToolHints = { "claude", "codex", "chatgpt", "node", "idea64", "code", "cursor", "windsurf", "rustc", "cargo", "java", "python", "copilot", "gradle", "kotlin" };

        // 추세 경고 기준 (시간당 증가량). 최소 20분 이상 쌓인 기록에서만 판정한다.
        public const long NonpagedGrowthPerHour = 50L << 20;     // 50 MB/h
        public const long UnknownGrowthPerHour = 512L << 20;     // 512 MB/h
        public static readonly TimeSpan TrendWindow = TimeSpan.FromMinutes(60);
        public static readonly TimeSpan TrendMinSpan = TimeSpan.FromMinutes(20);

        // 크기 자체가 비정상인 기준 (증가 여부와 상관없음). Huge 이상이면 위험.
        public const long LargePoolTag = 768L << 20, HugePoolTag = 2L << 30;   // 풀 태그 하나 (페이지드+논페이지드)
        public const int LargeHandles = 100000, HugeHandles = 500000;          // 프로세스 하나의 핸들
        public const int GuiObjectLimit = 10000, LargeGuiObjects = 8000, HugeGuiObjects = 9500; // 프로세스 하나의 GDI·USER 개체 (기본 한도 10,000)

        public static DiagnosisResult Evaluate(DiagnosisInput input)
        {
            var s = input.Snap;
            var list = new List<Finding>();
            if (s == null || !s.PerfOk)
            {
                list.Add(F("collect", FindingLevel.Warning, "메모리 정보를 읽지 못했습니다", "", s == null ? "아직 수집 전입니다." : "성능 정보 조회 실패 (Win32 오류 " + s.PerfError + ")"));
                return Finish(list);
            }
            var groups = input.Groups ?? Grouping.Groups(s);
            var z = input.Zombies;
            var pf = input.Pagefile != null && input.Pagefile.Error == null ? input.Pagefile : null;
            long unknownCommit = MemoryMath.UnknownCommit(s);
            double commitRatio = MemoryMath.CommitRatio(s), ramRatio = MemoryMath.RamRatio(s), unknownRatio = MemoryMath.UnknownRatio(s);

            if (z != null && z.Count > 3000)
            {
                string kinds = z.ByImage.Count > 0 ? " 가장 많은 종류는 " + string.Join(", ", z.ByImage.Take(2).Select(kv => kv.Key + " " + kv.Value.ToString("N0") + "개")) + "." : "";
                list.Add(F("zombies", z.Count > 20000 ? FindingLevel.Critical : FindingLevel.Warning, "좀비 프로세스", z.Count.ToString("N0") + "개",
                    "종료됐는데 커널에서 해제되지 않은 프로세스입니다 (최근 1분 +" + z.LastMinute.ToString("N0") + "). 출처 불명 메모리의 주원인으로 보입니다 (개당 약 " +
                    Fmt.Size(unknownCommit / z.Count) + ")." + kinds + " '다시 시작'하면 모두 해제됩니다.",
                    FindingAction.ShowZombies, "원인 찾기"));
            }

            if (commitRatio >= 0.75)
            {
                bool fixedPf = pf != null && !pf.Auto;
                string limit = "RAM " + Fmt.GB(s.PhysTotal) + (pf != null ? " + 페이지 파일 " + Fmt.GB(pf.AllocatedMB * 1048576) + (pf.Auto ? " (자동)" : " (고정)") : "");
                list.Add(F("commit", commitRatio >= 0.9 ? FindingLevel.Critical : FindingLevel.Warning, "메모리 한도에 가까움", (commitRatio * 100).ToString("0") + "%",
                    "한도(" + limit + ")에 가깝습니다. RAM이 남아 있어도 이 한도에 닿으면 '메모리 부족'이 뜹니다." +
                    (fixedPf ? " 페이지 파일을 자동 관리로 바꾸면 한도가 늘어납니다." : " 메모리를 많이 쓰는 프로그램을 닫으면 줄어듭니다."),
                    fixedPf ? FindingAction.ShowMemoryCleanup : FindingAction.ShowProcesses, fixedPf ? "페이지 파일 설정" : "큰 프로그램 보기"));
            }

            if (ramRatio > 0.92)
                list.Add(F("ram", ramRatio > 0.97 ? FindingLevel.Critical : FindingLevel.Warning, "RAM 거의 가득 참", (ramRatio * 100).ToString("0") + "%",
                    "사용 가능한 RAM이 " + Fmt.GB(s.PhysAvail) + "뿐입니다. 디스크로 내보내는 일이 잦아져 느려질 수 있습니다.",
                    FindingAction.ShowProcesses, "큰 프로그램 보기"));

            if (unknownRatio > 0.15)
                list.Add(F("unknown", unknownRatio > 0.3 ? FindingLevel.Critical : FindingLevel.Warning, "출처 불명 메모리", Fmt.GB(unknownCommit),
                    "할당한 메모리의 " + (unknownRatio * 100).ToString("0") + "%가 어느 프로그램에도 속하지 않습니다. 공유 메모리나 드라이버 할당이 주원인일 수 있습니다. 시간이 지날수록 커지면 드라이버 누수를 의심하세요.",
                    FindingAction.ShowMemory, "원인 찾기"));

            var topNonPaged = s.Pools == null ? null : s.Pools.OrderByDescending(p => p.NonPaged).FirstOrDefault();
            if (s.KernelNonpaged > (1L << 30))
            {
                string cand = null;
                if (topNonPaged != null && input.PoolCandidates != null) input.PoolCandidates.TryGetValue(topNonPaged.Tag, out cand);
                list.Add(F("nonpaged", s.KernelNonpaged > (2L << 30) ? FindingLevel.Critical : FindingLevel.Warning, "커널 논페이지드 풀이 큼", Fmt.GB(s.KernelNonpaged),
                    "보통 1GB 미만입니다." + (topNonPaged != null ? " 가장 큰 태그는 '" + topNonPaged.Tag.Trim() + "' " + Fmt.Size(topNonPaged.NonPaged) +
                    (string.IsNullOrEmpty(cand) ? "" : ", 후보: " + cand) + "." : ""),
                    FindingAction.ShowKernelPool, "드라이버 찾기"));
            }

            if (input.History != null)
            {
                var np = input.History.Trend(x => x.KernelNonpaged, TrendWindow);
                if (np.Valid && np.Span >= TrendMinSpan && np.PerHour >= NonpagedGrowthPerHour)
                    list.Add(F("nonpaged.trend", FindingLevel.Warning, "논페이지드 풀 증가 중", "+" + Fmt.Size((long)np.PerHour) + "/시간",
                        "최근 " + Minutes(np.Span) + " 동안 " + Fmt.Signed(np.Change) + " 늘었습니다. 계속 늘면 드라이버 메모리 누수일 수 있습니다.",
                        FindingAction.ShowKernelPool, "드라이버 찾기"));
                var uc = input.History.Trend(x => x.UnknownCommit, TrendWindow);
                if (uc.Valid && uc.Span >= TrendMinSpan && uc.PerHour >= UnknownGrowthPerHour)
                    list.Add(F("unknown.trend", FindingLevel.Warning, "출처 불명 메모리 증가 중", "+" + Fmt.Size((long)uc.PerHour) + "/시간",
                        "최근 " + Minutes(uc.Span) + " 동안 " + Fmt.Signed(uc.Change) + " 늘었습니다. 좀비 프로세스나 드라이버 누수를 확인하세요.",
                        z != null && z.Count > 1000 ? FindingAction.ShowZombies : FindingAction.ShowMemory, "원인 찾기"));
            }

            if (input.Leaks != null)
            {
                var pools = input.Leaks.Where(g => g.Kind == "pool").OrderByDescending(g => g.PerHour).ToList();
                if (pools.Count > 0)
                {
                    var topPool = pools[0];
                    string cand = null;
                    if (input.PoolCandidates != null) input.PoolCandidates.TryGetValue(topPool.Key, out cand);
                    list.Add(F("pooltag.trend", FindingLevel.Warning, "커널 풀 태그 '" + topPool.Key.Trim() + "' 증가 중", "+" + Fmt.Size((long)topPool.PerHour) + "/시간",
                        "최근 " + Minutes(topPool.Span) + " 동안 " + Fmt.Signed(topPool.Change) + " 늘어 지금 " + Fmt.Size(topPool.Current) + "입니다" +
                        (string.IsNullOrEmpty(cand) ? ". [커널 풀]에서 '드라이버 후보 찾기'로 어떤 드라이버인지 확인하세요." : ". 후보 드라이버: " + cand + ".") +
                        (pools.Count > 1 ? " 함께 늘고 있는 태그: " + string.Join(", ", pools.Skip(1).Take(3).Select(g => "'" + g.Key.Trim() + "' +" + Fmt.Size((long)g.PerHour) + "/시간")) + "." : ""),
                        FindingAction.ShowKernelPool, "드라이버 찾기"));
                }
                var apps = input.Leaks.Where(g => g.Kind == "app").OrderByDescending(g => g.PerHour).ToList();
                if (apps.Count > 0)
                    list.Add(F("app.trend", FindingLevel.Warning, apps[0].Label + " 메모리 계속 증가", "+" + Fmt.Size((long)apps[0].PerHour) + "/시간",
                        "최근 " + Minutes(apps[0].Span) + " 동안 할당 메모리가 " + Fmt.Signed(apps[0].Change) + " 늘어 지금 " + Fmt.Size(apps[0].Current) + "입니다. 다시 시작하면 돌아올 가능성이 큽니다." +
                        (apps.Count > 1 ? " 함께 늘고 있는 프로그램: " + string.Join(", ", apps.Skip(1).Take(3).Select(g => g.Label + " +" + Fmt.Size((long)g.PerHour) + "/시간")) + "." : ""),
                        FindingAction.ShowProcesses, "프로그램 보기"));
                var handles = input.Leaks.Where(g => g.Kind == "handles").OrderByDescending(g => g.PerHour).ToList();
                if (handles.Count > 0)
                    list.Add(F("handles.trend", FindingLevel.Warning, handles[0].Label + " 핸들 계속 증가", "+" + handles[0].PerHour.ToString("N0") + "개/시간",
                        "최근 " + Minutes(handles[0].Span) + " 동안 핸들이 " + handles[0].Change.ToString("+#,0;-#,0") + "개 늘어 지금 " + handles[0].Current.ToString("N0") + "개입니다. 핸들 누수는 메모리와 별개로 시스템을 느리게 만들 수 있습니다.",
                        FindingAction.ShowProcesses, "프로그램 보기"));
                var children = input.Leaks.Where(g => g.Kind == "children").OrderByDescending(g => g.PerHour).ToList();
                if (children.Count > 0)
                {
                    var c0 = children[0];
                    string child = LeakTracker.ChildName(c0.Key), parent = LeakTracker.ParentName(c0);
                    list.Add(F("children.trend", FindingLevel.Warning, parent + "의 자식 프로세스 계속 증가", "+" + c0.PerHour.ToString("N0") + "개/시간",
                        "최근 " + Minutes(c0.Span) + " 동안 " + child + " 자식 프로세스가 " + c0.Change.ToString("+#,0;-#,0") + "개 늘어 지금 " + c0.Current.ToString("N0") + "개입니다. 끝난 작업을 정리하지 않는 것일 수 있습니다. 작업을 저장한 뒤 그 프로그램을 다시 시작하면 정리될 수 있습니다." +
                        (children.Count > 1 ? " 함께 늘고 있는 자식 프로세스: " + string.Join(", ", children.Skip(1).Take(3).Select(g => g.Label + " +" + g.PerHour.ToString("N0") + "개/시간")) + "." : ""),
                        FindingAction.ShowProcesses, "프로그램 보기"));
                }
            }

            // 늘지 않더라도 이미 비정상적으로 큰 것 (예전에 쌓인 누수가 멈춘 상태). 증가 중으로 이미 보고한 태그는 뺀다.
            if (s.Pools != null)
            {
                var growing = new HashSet<string>(input.Leaks == null ? new string[0] : input.Leaks.Where(g => g.Kind == "pool").Select(g => g.Key));
                var big = s.Pools.Where(p => p.Total >= LargePoolTag && !growing.Contains(p.Tag)).OrderByDescending(p => p.Total).ToList();
                if (big.Count > 0)
                {
                    var p0 = big[0];
                    string cand = null;
                    if (input.PoolCandidates != null) input.PoolCandidates.TryGetValue(p0.Tag, out cand);
                    list.Add(F("pooltag.large", p0.Total >= HugePoolTag ? FindingLevel.Critical : FindingLevel.Warning, "커널 풀 태그 '" + p0.Tag.Trim() + "'가 매우 큼", Fmt.Size(p0.Total),
                        "태그 하나가 보통 수십 MB를 넘지 않는데 " + Fmt.Size(p0.Total) + "(미해제 할당 " + p0.Outstanding.ToString("N0") + "개)를 쥐고 있습니다. 지금은 늘지 않아도 예전에 쌓인 누수일 수 있습니다" +
                        (string.IsNullOrEmpty(cand) ? ". [커널 풀]에서 '드라이버 후보 찾기'로 어떤 드라이버인지 확인하세요." : ". 후보 드라이버: " + cand + ".") +
                        (big.Count > 1 ? " 다른 큰 태그: " + string.Join(", ", big.Skip(1).Take(3).Select(p => "'" + p.Tag.Trim() + "' " + Fmt.Size(p.Total))) + "." : "") +
                        " 다시 시작하면 해제됩니다.",
                        FindingAction.ShowKernelPool, "드라이버 찾기"));
                }
            }

            var manyHandles = s.Procs.Where(p => p.Pid != 0 && p.HandleCount >= LargeHandles).OrderByDescending(p => p.HandleCount).ToList();
            if (manyHandles.Count > 0)
            {
                var p0 = manyHandles[0];
                list.Add(F("handles.large", p0.HandleCount >= HugeHandles ? FindingLevel.Critical : FindingLevel.Warning, ProcLabel(p0, groups) + " 핸들이 매우 많음", p0.HandleCount.ToString("N0") + "개",
                    "프로그램 하나는 보통 수천 개 이하를 씁니다 (PID " + p0.Pid + "). 핸들마다 커널 메모리를 차지하므로 커널 풀이 큰 원인일 수 있습니다. 이 프로그램을 다시 시작하면 해제됩니다." +
                    (manyHandles.Count > 1 ? " 다른 프로그램: " + string.Join(", ", manyHandles.Skip(1).Take(3).Select(p => ProcLabel(p, groups) + " " + p.HandleCount.ToString("N0") + "개")) + "." : ""),
                    FindingAction.ShowProcesses, "프로그램 보기"));
            }

            var manyGui = s.Procs.Where(p => Math.Max(p.GdiObjects, p.UserObjects) >= LargeGuiObjects).OrderByDescending(p => Math.Max(p.GdiObjects, p.UserObjects)).ToList();
            if (manyGui.Count > 0)
            {
                var p0 = manyGui[0];
                bool gdi = p0.GdiObjects >= p0.UserObjects;
                int n = Math.Max(p0.GdiObjects, p0.UserObjects);
                list.Add(F("gui.large", n >= HugeGuiObjects ? FindingLevel.Critical : FindingLevel.Warning, ProcLabel(p0, groups) + (gdi ? " GDI" : " USER") + " 개체 한도에 가까움", n.ToString("N0") + "개",
                    "프로그램 하나당 한도는 " + GuiObjectLimit.ToString("N0") + "개입니다 (PID " + p0.Pid + "). 한도에 닿으면 창·메뉴가 그려지지 않거나 프로그램이 멈춥니다. 다시 시작하면 돌아옵니다." +
                    (manyGui.Count > 1 ? " 다른 프로그램: " + string.Join(", ", manyGui.Skip(1).Take(3).Select(p => ProcLabel(p, groups) + " " + Math.Max(p.GdiObjects, p.UserObjects).ToString("N0") + "개")) + "." : ""),
                    FindingAction.ShowProcesses, "프로그램 보기"));
            }

            if (input.Drives != null)
                foreach (var d in input.Drives.Where(d => d.Ready && d.DriveType == "고정" && d.TotalBytes > 0).OrderBy(d => d.Name))
                {
                    double free = (double)d.FreeBytes / d.TotalBytes;
                    FindingLevel? lv = free < 0.05 || d.FreeBytes < (2L << 30) ? FindingLevel.Critical
                        : free < 0.10 || d.FreeBytes < (10L << 30) ? FindingLevel.Warning : (FindingLevel?)null;
                    if (lv == null) continue;
                    string name = d.Name.TrimEnd('\\');
                    list.Add(F("disk." + name, lv.Value, name + " 드라이브 공간 부족", Fmt.GB(d.FreeBytes) + " 남음",
                        "전체 " + Fmt.GB(d.TotalBytes) + " 중 " + (free * 100).ToString("0.#") + "%만 남았습니다." +
                        (name.Equals("C:", StringComparison.OrdinalIgnoreCase) ? " 시스템 드라이브가 가득 차면 페이지 파일과 업데이트가 실패할 수 있습니다." : ""),
                        FindingAction.ShowStorageCleanup, "공간 확보"));
                }

            if (!input.IsAdmin)
                list.Add(F("admin", FindingLevel.Info, "제한 모드로 실행 중", "",
                    "관리자 권한이 없어 메모리 목록, 커널 풀, 일부 정리 기능과 센서 값이 제한됩니다.",
                    FindingAction.RelaunchAsAdmin, "관리자로 다시 실행"));

            var dev = groups.Where(r => DevToolHints.Any(h => r.Exe.StartsWith(h, StringComparison.OrdinalIgnoreCase))).OrderByDescending(r => r.Commit).ToList();
            if (dev.Count > 0)
            {
                int claudeCli = s.Procs.Count(p => p.Name.Equals("claude.exe", StringComparison.OrdinalIgnoreCase) && p.Path != null && p.Path.IndexOf(@"\.local\", StringComparison.OrdinalIgnoreCase) >= 0);
                int codexCli = s.Procs.Count(p => p.Name.Equals("codex.exe", StringComparison.OrdinalIgnoreCase) && p.Path != null && p.Path.IndexOf("node_modules", StringComparison.OrdinalIgnoreCase) >= 0);
                string sessions = claudeCli > 1 || codexCli > 1 ? " 실행 중인 세션: Claude Code " + claudeCli + "개, Codex CLI " + codexCli + "개. 쓰지 않는 세션은 닫으세요." : "";
                list.Add(F("devtools", FindingLevel.Info, "AI·개발 도구", Fmt.GB(dev.Sum(r => r.Commit)),
                    "프로세스 " + dev.Sum(r => r.Count) + "개 (" + string.Join(", ", dev.Take(5).Select(r => r.Display + " " + Fmt.Size(r.Commit))) + ")." + sessions,
                    FindingAction.ShowProcesses, "프로그램 보기"));
            }

            var top = groups.OrderByDescending(r => r.Commit).FirstOrDefault();
            if (top != null)
                list.Add(F("top", FindingLevel.Info, "메모리를 가장 많이 쓰는 프로그램", Fmt.Size(top.Commit),
                    top.Display + " (프로세스 " + top.Count + "개)", FindingAction.ShowProcesses, "프로그램 보기"));

            return Finish(list);
        }

        static DiagnosisResult Finish(List<Finding> list)
        {
            // OrderByDescending은 안정 정렬이라 같은 수준 안에서는 추가한 순서가 유지된다.
            var sorted = list.OrderByDescending(f => (int)f.Level).ToList();
            var r = new DiagnosisResult { Findings = sorted };
            r.Overall = sorted.Count == 0 ? FindingLevel.Info : sorted[0].Level;
            int crit = r.Findings.Count(f => f.Level == FindingLevel.Critical), warn = r.Findings.Count(f => f.Level == FindingLevel.Warning);
            r.Headline = crit > 0 ? "조치가 필요한 문제 " + crit + "건" + (warn > 0 ? ", 주의 " + warn + "건" : "")
                : warn > 0 ? "주의할 항목 " + warn + "건"
                : "특별한 이상이 없습니다";
            r.Summary = string.Join(", ", sorted.Where(f => f.Level == r.Overall && f.Level > FindingLevel.Info).Take(3).Select(f => f.Title + (f.Value.Length > 0 ? " " + f.Value : "")));
            return r;
        }

        static Finding F(string id, FindingLevel level, string title, string value, string detail, FindingAction action = FindingAction.None, string actionText = "")
        {
            return new Finding { Id = id, Level = level, Title = title, Value = value, Detail = detail, Action = action, ActionText = action == FindingAction.None ? "" : actionText };
        }

        // 묶음 이름(예: "NVIDIA Container")이 있으면 그것을, 없으면 실행 파일 이름을 쓴다.
        static string ProcLabel(ProcInfo p, List<Row> groups)
        {
            var g = groups.FirstOrDefault(r => r.Targets != null && r.Targets.Any(t => t.Key == p.Pid));
            return g != null && !string.IsNullOrEmpty(g.Display) ? g.Display : p.Name;
        }

        static string Minutes(TimeSpan t) { return t.TotalMinutes >= 90 ? (t.TotalHours).ToString("0.#") + "시간" : t.TotalMinutes.ToString("0") + "분"; }
    }

    // ── 메모리 기록 (홈 화면 추세 그래프와 증가 판정용) ──

    class MemorySample
    {
        public DateTime Time;
        public long PhysUsed, PhysTotal, CommitTotal, CommitLimit, KernelNonpaged, KernelPaged, UnknownCommit;
        public int Zombies = -1;   // 검사 전이면 -1
    }

    struct MemoryTrend
    {
        public bool Valid;          // 표본 10개 이상, 기간 1분 이상
        public int Samples;
        public TimeSpan Span;       // 첫 표본부터 마지막 표본까지
        public double PerHour;      // 최소제곱 기울기 (바이트/시간)
        public long Change;         // 마지막 값 - 첫 값
    }

    // 메모리 안에서만 유지한다 (앱을 끄면 사라짐). UI 스레드에서 Push하고 읽는 것을 전제로 한다.
    class MemoryHistory
    {
        public readonly int Capacity;
        public readonly TimeSpan MinInterval;
        readonly List<MemorySample> samples = new List<MemorySample>();

        // 기본: 5초 간격 최대 1440개 = 2시간
        public MemoryHistory(int capacity = 1440, TimeSpan? minInterval = null)
        {
            Capacity = Math.Max(2, capacity);
            MinInterval = minInterval ?? TimeSpan.FromSeconds(5);
        }

        public IReadOnlyList<MemorySample> Samples { get { return samples; } }
        public MemorySample Last { get { return samples.Count == 0 ? null : samples[samples.Count - 1]; } }

        // 성능 정보 조회에 실패한 스냅샷은 버린다. MinInterval보다 짧은 간격이면 마지막 표본을 덮어쓴다.
        public bool Push(Snapshot s, ZombieReport zombies)
        {
            if (s == null || !s.PerfOk) return false;
            var m = new MemorySample
            {
                Time = s.Time,
                PhysTotal = s.PhysTotal,
                PhysUsed = s.PhysTotal - s.PhysAvail,
                CommitTotal = s.CommitTotal,
                CommitLimit = s.CommitLimit,
                KernelNonpaged = s.KernelNonpaged,
                KernelPaged = s.KernelPaged,
                UnknownCommit = MemoryMath.UnknownCommit(s),
                Zombies = zombies != null ? zombies.Count : -1
            };
            var last = Last;
            if (last != null && m.Time < last.Time) return false; // 시계가 뒤로 감
            if (last != null && m.Time - last.Time < MinInterval)
            {
                // 직전 표본의 시각은 유지해서 간격이 일정하게 쌓이도록 값만 갱신한다.
                m.Time = last.Time;
                samples[samples.Count - 1] = m;
                return true;
            }
            samples.Add(m);
            if (samples.Count > Capacity) samples.RemoveRange(0, samples.Count - Capacity);
            return true;
        }

        public List<MemorySample> Since(DateTime from) { return samples.Where(x => x.Time >= from).ToList(); }

        // 앱을 시작할 때 HistoryStore에서 읽은 지난 기록을 앞에 채운다. 이미 있는 첫 표본보다 앞선 것만 넣고, 용량을 넘으면 오래된 것부터 버린다.
        public int Seed(IEnumerable<MemorySample> older)
        {
            var first = samples.Count == 0 ? (DateTime?)null : samples[0].Time;
            var add = older.Where(x => x != null && (first == null || x.Time < first.Value)).OrderBy(x => x.Time).ToList();
            samples.InsertRange(0, add);
            if (samples.Count > Capacity) samples.RemoveRange(0, samples.Count - Capacity);
            return add.Count;
        }

        public MemoryTrend Trend(Func<MemorySample, long> value, TimeSpan window)
        {
            var last = Last;
            var t = new MemoryTrend();
            if (last == null) return t;
            var pts = Since(last.Time - window);
            t.Samples = pts.Count;
            if (pts.Count < 2) return t;
            t.Span = pts[pts.Count - 1].Time - pts[0].Time;
            t.Change = value(pts[pts.Count - 1]) - value(pts[0]);
            // 평균을 뺀 뒤 계산해야 GB 단위 값에서도 자릿수 손실이 없다.
            var t0 = pts[0].Time;
            long y0 = value(pts[0]);
            double mx = pts.Average(p => (p.Time - t0).TotalHours), my = pts.Average(p => (double)(value(p) - y0));
            double sxx = 0, sxy = 0;
            foreach (var p in pts)
            {
                double dx = (p.Time - t0).TotalHours - mx, dy = (value(p) - y0) - my;
                sxx += dx * dx; sxy += dx * dy;
            }
            if (sxx <= 0) return t;
            t.PerHour = sxy / sxx;
            t.Valid = pts.Count >= 10 && t.Span >= TimeSpan.FromMinutes(1);
            return t;
        }
    }
}
