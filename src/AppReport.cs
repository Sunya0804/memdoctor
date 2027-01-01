using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;

namespace MemDoctor
{
    // ── 진단 보고서: 지금 상태·진단·추세·의심 드라이버를 HTML 한 파일로 ──
    // 질문 글에 첨부하거나 다른 사람에게 보여 주는 용도라 기본으로 사용자 이름·PC 이름을 가린다.

    class ReportInput
    {
        public Snapshot Snap;                       // 필수
        public List<Row> Groups;                    // null이면 계산
        public DiagnosisResult Diagnosis;           // null이면 계산
        public ZombieReport Zombies;
        public PagefileInfo Pagefile;
        public IList<MemorySample> History;         // 그래프용 (MemoryHistory.Samples 또는 HistoryStore.Load 결과)
        public LeakTracker Leaks;
        public List<SuspectDriver> Drivers;         // Zombies.ThirdPartyDrivers() (없으면 생략)
        public HardwareSnapshot Hardware;           // 마지막 하드웨어 표본 (없으면 생략)
        public Dictionary<string, string> PoolDescriptions, PoolCandidates;
        public bool IsAdmin;
        public bool MaskUser = true;
    }

    static class DiagnosticReport
    {
        public static string Build(ReportInput r)
        {
            var s = r.Snap;
            if (s == null || !s.PerfOk) throw new InvalidOperationException("메모리 정보를 아직 읽지 못했습니다.");
            var groups = r.Groups ?? Grouping.Groups(s);
            var diag = r.Diagnosis ?? Diagnosis.Evaluate(new DiagnosisInput { Snap = s, Groups = groups, Zombies = r.Zombies, Pagefile = r.Pagefile, IsAdmin = r.IsAdmin, Leaks = r.Leaks == null ? null : r.Leaks.Leaks(), PoolCandidates = r.PoolCandidates });
            var h = new StringBuilder();
            h.Append("<!doctype html><html lang=\"ko\"><head><meta charset=\"utf-8\"><title>메모리 닥터 진단 보고서</title><style>")
             .Append("body{font-family:'Malgun Gothic',sans-serif;max-width:1000px;margin:24px auto;padding:0 16px;color:#212529;background:#f5f6f8}")
             .Append("h1{font-size:22px}h2{font-size:17px;margin-top:28px;border-bottom:2px solid #dee2e6;padding-bottom:4px}")
             .Append("table{border-collapse:collapse;width:100%;background:#fff;font-size:13px}td,th{border:1px solid #e2e5ea;padding:5px 8px;text-align:left}th{background:#eef1f5}")
             .Append("td.n{text-align:right;white-space:nowrap}.c2{color:#d62728;font-weight:bold}.c1{color:#e67e22;font-weight:bold}.c0{color:#4e79a7}.muted{color:#6c757d;font-size:12px}")
             .Append(".card{background:#fff;border:1px solid #e2e5ea;border-radius:8px;padding:12px 16px;margin:8px 0}</style></head><body>");
            h.Append("<h1>메모리 닥터 진단 보고서</h1><p class=\"muted\">작성 ").Append(E(s.Time.ToString("yyyy-MM-dd HH:mm:ss"))).Append(" · ")
             .Append(r.IsAdmin ? "관리자 권한" : "일반 권한 (일부 정보 제한)").Append("</p>");

            // 진단
            h.Append("<h2>진단 요약</h2><div class=\"card\"><b class=\"c").Append((int)diag.Overall).Append("\">").Append(E(diag.Headline)).Append("</b>");
            if (diag.Summary.Length > 0) h.Append("<br><span class=\"muted\">").Append(E(diag.Summary)).Append("</span>");
            h.Append("</div><table><tr><th>수준</th><th>항목</th><th>값</th><th>설명</th></tr>");
            foreach (var f in diag.Findings.Where(f => f.Id != "admin"))
                h.Append("<tr><td class=\"c").Append((int)f.Level).Append("\">").Append(f.Level == FindingLevel.Critical ? "위험" : f.Level == FindingLevel.Warning ? "주의" : "참고")
                 .Append("</td><td>").Append(E(f.Title)).Append("</td><td class=\"n\">").Append(E(f.Value)).Append("</td><td>").Append(E(f.Detail)).Append("</td></tr>");
            h.Append("</table>");

            // 시스템
            h.Append("<h2>시스템</h2><table>");
            if (r.Hardware != null)
            {
                var sys = r.Hardware.System;
                Row2(h, "PC", sys.ComputerName);
                Row2(h, "Windows", sys.OsName + " " + sys.OsVersion);
                Row2(h, "메인보드", sys.Motherboard);
                Row2(h, "CPU", r.Hardware.Cpu.Name + " (" + r.Hardware.Cpu.PhysicalCores + "코어 / " + r.Hardware.Cpu.LogicalProcessors + "스레드)");
                Row2(h, "GPU", string.Join(", ", r.Hardware.Gpus.Select(g => g.Name)));
                Row2(h, "가동 시간", sys.Uptime.Days + "일 " + sys.Uptime.Hours + "시간 " + sys.Uptime.Minutes + "분");
            }
            Row2(h, "RAM", Fmt.GB(s.PhysTotal - s.PhysAvail) + " / " + Fmt.GB(s.PhysTotal) + " 사용 (" + (MemoryMath.RamRatio(s) * 100).ToString("0") + "%)");
            Row2(h, "할당 메모리", Fmt.GB(s.CommitTotal) + " / 한도 " + Fmt.GB(s.CommitLimit) + " (" + (MemoryMath.CommitRatio(s) * 100).ToString("0") + "%)");
            Row2(h, "출처 불명 메모리", Fmt.GB(MemoryMath.UnknownCommit(s)) + " (" + (MemoryMath.UnknownRatio(s) * 100).ToString("0") + "%)");
            Row2(h, "커널 풀", "논페이지드 " + Fmt.Size(s.KernelNonpaged) + " · 페이지드 " + Fmt.Size(s.KernelPaged));
            if (r.Pagefile != null && r.Pagefile.Error == null) Row2(h, "페이지 파일", Fmt.GB(r.Pagefile.AllocatedMB * 1048576) + (r.Pagefile.Auto ? " (자동 관리)" : " (고정: " + r.Pagefile.Files + ")"));
            if (r.Zombies != null) Row2(h, "좀비 프로세스", r.Zombies.Count.ToString("N0") + "개 (최근 1분 +" + r.Zombies.LastMinute + ")");
            if (r.Hardware != null)
                foreach (var d in r.Hardware.Storage.Drives.Where(d => d.Ready && d.TotalBytes > 0))
                    Row2(h, "드라이브 " + d.Name.TrimEnd('\\'), Fmt.GB(d.FreeBytes) + " 남음 / " + Fmt.GB(d.TotalBytes));
            h.Append("</table>");

            // 추세 그래프
            if (r.History != null && r.History.Count >= 2)
            {
                h.Append("<h2>메모리 추세</h2><div class=\"card\">").Append(Chart(r.History)).Append("<div class=\"muted\">")
                 .Append(E(r.History[0].Time.ToString("MM-dd HH:mm"))).Append(" ~ ").Append(E(r.History[r.History.Count - 1].Time.ToString("MM-dd HH:mm")))
                 .Append(" · <span style=\"color:#4e79a7\">RAM 사용</span> · <span style=\"color:#e8743b\">할당</span> · <span style=\"color:#d62728\">논페이지드 풀 (오른쪽 축)</span></div></div>");
            }

            // 증가 추적
            if (r.Leaks != null)
            {
                h.Append("<h2>증가 추적 (최근 3시간)</h2>");
                GrowthTable(h, "커널 풀 태그", r.Leaks.Top("pool", 10), true, r.PoolDescriptions);
                GrowthTable(h, "프로그램 할당 메모리", r.Leaks.Top("app", 10), true, null);
                GrowthTable(h, "프로그램 핸들", r.Leaks.Top("handles", 10), false, null);
                var children = r.Leaks.Leaks().Where(g => g.Kind == "children").OrderByDescending(g => g.PerHour).Take(10).ToList();
                if (children.Count > 0) GrowthTable(h, "쌓이는 자식 프로세스", children, false, null);
            }

            // 상위 프로그램
            h.Append("<h2>메모리를 많이 쓰는 프로그램</h2><table><tr><th>프로그램</th><th>실행 파일</th><th>개수</th><th>할당</th><th>물리(전용)</th><th>핸들</th><th>GDI</th><th>경로</th></tr>");
            foreach (var g in groups.OrderByDescending(g => g.Commit).Take(20))
                h.Append("<tr><td>").Append(E(g.Display)).Append("</td><td>").Append(E(g.Exe)).Append("</td><td class=\"n\">").Append(g.Count)
                 .Append("</td><td class=\"n\">").Append(Fmt.Size(g.Commit)).Append("</td><td class=\"n\">").Append(Fmt.Size(g.PrivWS))
                 .Append("</td><td class=\"n\">").Append(g.Handles.ToString("N0")).Append("</td><td class=\"n\">").Append(g.GdiObjects.ToString("N0"))
                 .Append("</td><td class=\"muted\">").Append(E(g.Info)).Append("</td></tr>");
            h.Append("</table>");

            // 커널 풀
            if (s.Pools != null && s.Pools.Count > 0)
            {
                h.Append("<h2>커널 풀 상위 태그</h2><table><tr><th>태그</th><th>논페이지드</th><th>페이지드</th><th>설명</th><th>드라이버 후보</th></tr>");
                foreach (var p in s.Pools.OrderByDescending(p => p.Total).Take(15))
                {
                    string desc = null, cand = null;
                    if (r.PoolDescriptions != null) r.PoolDescriptions.TryGetValue(p.Tag, out desc);
                    if (r.PoolCandidates != null) r.PoolCandidates.TryGetValue(p.Tag, out cand);
                    h.Append("<tr><td><code>").Append(E(p.Tag)).Append("</code></td><td class=\"n\">").Append(Fmt.Size(p.NonPaged)).Append("</td><td class=\"n\">").Append(Fmt.Size(p.Paged))
                     .Append("</td><td>").Append(E(desc ?? "")).Append("</td><td>").Append(E(cand ?? "")).Append("</td></tr>");
                }
                h.Append("</table>");
            }

            // 좀비
            if (r.Zombies != null && r.Zombies.ByParent.Count > 0)
            {
                h.Append("<h2>좀비 프로세스를 만든 부모 (상위 10)</h2><table><tr><th>부모</th><th>PID</th><th>좀비 수</th><th>최근 1분</th><th>상태</th></tr>");
                foreach (var p in r.Zombies.ByParent.Take(10))
                    h.Append("<tr><td>").Append(E(Path.GetFileName(p.Image))).Append("</td><td class=\"n\">").Append(p.Pid).Append("</td><td class=\"n\">").Append(p.Count.ToString("N0"))
                     .Append("</td><td class=\"n\">").Append(p.RecentCount).Append("</td><td>").Append(p.PidReused ? "PID 재사용됨" : p.Running ? "실행 중" : "종료됨").Append("</td></tr>");
                h.Append("</table>");
            }

            // 드라이버
            if (r.Drivers != null && r.Drivers.Count > 0)
            {
                h.Append("<h2>비 Microsoft 커널 드라이버</h2><table><tr><th>드라이버</th><th>분류</th><th>제조사</th><th>설명</th></tr>");
                foreach (var d in r.Drivers.Take(30))
                    h.Append("<tr><td class=\"c").Append(d.Priority >= 3 ? 2 : d.Priority == 2 ? 1 : 0).Append("\">").Append(E(d.Name)).Append("</td><td>").Append(E(d.Category))
                     .Append("</td><td>").Append(E(d.Company)).Append("</td><td>").Append(E(d.Description)).Append("</td></tr>");
                h.Append("</table>");
            }

            h.Append("<p class=\"muted\">메모리 닥터가 만든 보고서입니다.").Append(r.MaskUser ? " 사용자 이름과 PC 이름은 가렸습니다." : "").Append("</p></body></html>");
            string html = h.ToString();
            return r.MaskUser ? Mask(html) : html;
        }

        // 사용자 폴더 경로 → %USERPROFILE%, 사용자 이름 → &lt;사용자&gt;, PC 이름 → &lt;PC&gt;
        internal static string Mask(string text, string profile = null, string user = null, string machine = null)
        {
            profile = profile ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            user = user ?? Environment.UserName;
            machine = machine ?? Environment.MachineName;
            if (!string.IsNullOrEmpty(profile)) text = ReplaceIgnoreCase(text, profile, "%USERPROFILE%");
            if (!string.IsNullOrEmpty(user) && user.Length >= 2) text = ReplaceIgnoreCase(text, user, "&lt;사용자&gt;");
            if (!string.IsNullOrEmpty(machine) && machine.Length >= 2) text = ReplaceIgnoreCase(text, machine, "&lt;PC&gt;");
            return text;
        }

        static string ReplaceIgnoreCase(string text, string find, string repl)
        {
            var sb = new StringBuilder();
            int i = 0;
            while (true)
            {
                int j = text.IndexOf(find, i, StringComparison.OrdinalIgnoreCase);
                if (j < 0) { sb.Append(text, i, text.Length - i); return sb.ToString(); }
                sb.Append(text, i, j - i).Append(repl);
                i = j + find.Length;
            }
        }

        // 저장. 실패하면 false와 이유.
        public static bool Save(string html, string path, out string error)
        {
            error = null;
            try { File.WriteAllText(path, html, new UTF8Encoding(true)); return true; }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        static void Row2(StringBuilder h, string k, string v) { h.Append("<tr><th style=\"width:160px\">").Append(E(k)).Append("</th><td>").Append(E(v)).Append("</td></tr>"); }

        static void GrowthTable(StringBuilder h, string title, List<GrowthItem> items, bool bytes, Dictionary<string, string> desc)
        {
            h.Append("<h3 style=\"font-size:14px\">").Append(E(title)).Append("</h3>");
            if (items.Count == 0) { h.Append("<p class=\"muted\">늘고 있는 항목이 없거나 기록이 아직 짧습니다 (10분 이상 필요).</p>"); return; }
            h.Append("<table><tr><th>항목</th><th>시간당 증가</th><th>기간 내 변화</th><th>현재</th><th>꾸준함</th><th>기록</th></tr>");
            foreach (var g in items)
            {
                string d = null;
                if (desc != null) desc.TryGetValue(g.Key, out d);
                bool leak = g.Kind == "pool" ? g.PerHour >= LeakTracker.PoolMinPerHour && g.Change >= LeakTracker.PoolMinChange
                          : g.Kind == "app" ? g.PerHour >= LeakTracker.AppMinPerHour && g.Change >= LeakTracker.AppMinChange
                          : g.Kind == "children" ? g.PerHour >= LeakTracker.ChildMinPerHour && g.Change >= LeakTracker.ChildMinChange
                          : g.PerHour >= LeakTracker.HandleMinPerHour && g.Change >= LeakTracker.HandleMinChange;
                leak &= g.Fit >= LeakTracker.MinFit && g.Span >= LeakTracker.MinSpan;
                h.Append("<tr><td").Append(leak ? " class=\"c1\"" : "").Append(">").Append(E(g.Kind == "pool" ? "'" + g.Key.Trim() + "'" + (string.IsNullOrEmpty(d) ? "" : " " + d) : g.Label)).Append("</td><td class=\"n\">")
                 .Append(bytes ? "+" + Fmt.Size((long)g.PerHour) : "+" + g.PerHour.ToString("N0")).Append("</td><td class=\"n\">")
                 .Append(bytes ? Fmt.Signed(g.Change) : g.Change.ToString("+#,0;-#,0")).Append("</td><td class=\"n\">")
                 .Append(bytes ? Fmt.Size(g.Current) : g.Current.ToString("N0")).Append("</td><td class=\"n\">").Append((g.Fit * 100).ToString("0")).Append("%</td><td class=\"n\">")
                 .Append((int)g.Span.TotalMinutes).Append("분</td></tr>");
            }
            h.Append("</table>");
        }

        // RAM·커밋(왼쪽 축, GB)과 논페이지드 풀(오른쪽 축) 선 그래프 SVG. 표본이 많으면 600개로 솎는다.
        internal static string Chart(IList<MemorySample> data)
        {
            var pts = data.Count > 600 ? Enumerable.Range(0, 600).Select(i => data[(int)((long)i * (data.Count - 1) / 599)]).ToList() : data.ToList();
            const double W = 940, H = 220, L = 50, R = 50, T = 10, B = 24;
            double t0 = pts[0].Time.Ticks, t1 = Math.Max(t0 + 1, pts[pts.Count - 1].Time.Ticks);
            double maxL = Math.Max(1, pts.Max(p => Math.Max(Math.Max(p.PhysUsed, p.CommitTotal), p.CommitLimit))) * 1.05;
            double maxR = Math.Max(1, pts.Max(p => p.KernelNonpaged)) * 1.2;
            Func<MemorySample, double> x = p => L + (p.Time.Ticks - t0) / (t1 - t0) * (W - L - R);
            Func<double, double, double> y = (v, max) => T + (1 - v / max) * (H - T - B);
            var c = CultureInfo.InvariantCulture;
            Func<Func<MemorySample, double>, double, string> line = (f, max) => string.Join(" ", pts.Select(p => x(p).ToString("0.#", c) + "," + y(f(p), max).ToString("0.#", c)));
            var sb = new StringBuilder();
            sb.Append("<svg viewBox=\"0 0 ").Append(W).Append(' ').Append(H).Append("\" width=\"100%\" xmlns=\"http://www.w3.org/2000/svg\" font-size=\"11\" fill=\"#6c757d\">");
            for (int i = 0; i <= 4; i++)
            {
                double gy = T + i * (H - T - B) / 4;
                sb.Append("<line x1=\"").Append(L).Append("\" x2=\"").Append(W - R).Append("\" y1=\"").Append(gy.ToString("0.#", c)).Append("\" y2=\"").Append(gy.ToString("0.#", c)).Append("\" stroke=\"#e2e5ea\"/>");
                sb.Append("<text x=\"4\" y=\"").Append((gy + 4).ToString("0.#", c)).Append("\">").Append((maxL * (4 - i) / 4 / 1073741824).ToString("0", c)).Append(" GB</text>");
                sb.Append("<text x=\"").Append(W - R + 4).Append("\" y=\"").Append((gy + 4).ToString("0.#", c)).Append("\">").Append((maxR * (4 - i) / 4 / 1073741824).ToString("0.0", c)).Append(" GB</text>");
            }
            sb.Append("<polyline fill=\"none\" stroke=\"#4e79a7\" stroke-width=\"2\" points=\"").Append(line(p => p.PhysUsed, maxL)).Append("\"/>");
            sb.Append("<polyline fill=\"none\" stroke=\"#e8743b\" stroke-width=\"2\" points=\"").Append(line(p => p.CommitTotal, maxL)).Append("\"/>");
            sb.Append("<polyline fill=\"none\" stroke=\"#adb5bd\" stroke-dasharray=\"4 3\" points=\"").Append(line(p => p.CommitLimit, maxL)).Append("\"/>");
            sb.Append("<polyline fill=\"none\" stroke=\"#d62728\" stroke-width=\"1.5\" points=\"").Append(line(p => p.KernelNonpaged, maxR)).Append("\"/>");
            sb.Append("</svg>");
            return sb.ToString();
        }

        static string E(string s) { return WebUtility.HtmlEncode(s ?? ""); }
    }
}
