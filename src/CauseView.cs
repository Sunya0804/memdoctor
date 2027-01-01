using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace MemDoctor
{
    // 이미 끝났지만 남아 있는 프로세스를 만든 쪽을 화면에 쓰는 말로 바꾼다 (원인 찾기·좀비 프로세스 공용)
    static class ZombieText
    {
        static readonly Dictionary<string, string> found = new Dictionary<string, string>();
        public static string FileName(ZombieParent p) { return p.Image == "?" || p.Image.Length == 0 ? "" : Path.GetFileName(p.Image); }
        // 검사 결과의 경로에는 드라이브 글자가 없다("…\Program Files\a.exe"). 그 파일이 있는 드라이브를 찾아 붙이고, 없으면 빈 글자를 돌려준다.
        public static string FullPath(ZombieParent p)
        {
            string path; if (p.Image.Length < 3 || p.Image[0] != '…') return p.Image.Contains(":\\") ? p.Image : ""; if (found.TryGetValue(p.Image, out path)) return path;
            path = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed).Select(d => d.Name.TrimEnd('\\') + p.Image.Substring(1)).FirstOrDefault(File.Exists) ?? ""; found[p.Image] = path; return path;
        }
        public static string Name(ZombieParent p) { string file = FileName(p); return file.Length == 0 ? "이미 종료된 프로그램" : AppInfo.Describe(file, FullPath(p)); }
        public static string State(ZombieParent p) { return FileName(p).Length == 0 ? "PID " + p.Pid : (p.Running ? "실행 중" : "종료됨") + ", PID " + p.Pid; }
        // 지금도 실행 중이면서 방금까지 새로 남기고 있는 프로그램
        public static ZombieParent Suspect(ZombieReport z) { return z == null ? null : z.ByParent.Where(p => p.Running && p.RecentCount > 0).OrderByDescending(p => p.Count).FirstOrDefault(); }
        public static string Kinds(ZombieReport z, int n) { return string.Join(", ", z.ByImage.Take(n).Select(k => k.Key + " " + k.Value.ToString("N0") + "개")); }
    }

    // 표 안에 그리는 작은 추세선
    static class UiSpark
    {
        public static void Draw(Graphics g, Rectangle r, List<SeriesPoint> points, Color ink)
        {
            if (points.Count < 2 || r.Width < 4) return; g.SmoothingMode = SmoothingMode.AntiAlias; long low = points.Min(p => p.Value), high = points.Max(p => p.Value); double span = Math.Max(1, (points[points.Count - 1].Time - points[0].Time).TotalSeconds), range = Math.Max(1, high - low);
            // 바닥을 조금 띄워 0에서 시작하지 않는 선임을 드러낸다.
            var line = points.Select(p => new PointF(r.X + (float)((p.Time - points[0].Time).TotalSeconds / span) * r.Width, r.Bottom - r.Height * .2f - (float)((p.Value - low) / range) * r.Height * .75f)).ToArray();
            using (var area = new GraphicsPath()) { area.AddLines(line); area.AddLine(line[line.Length - 1].X, r.Bottom, line[0].X, r.Bottom); area.CloseFigure(); using (var b = new SolidBrush(Color.FromArgb(36, ink))) g.FillPath(b, area); }
            using (var p = new Pen(ink, 1.6f * UiScale.Factor) { LineJoin = LineJoin.Round }) g.DrawLines(p, line);
        }
    }

    // 원인 찾기: 출처 불명 메모리를 좁혀 가는 화면. 좀비 프로세스, 커널 풀, 계속 늘어나는 것을 한자리에 모은다.
    class CauseView : UiStack
    {
        class Rising { public GrowthItem Item; public bool Leak; public List<SeriesPoint> Points; }
        readonly UiStrip strip = new UiStrip(72) { StartText = "0" }; readonly UiFigures figures = new UiFigures(138);
        readonly UiHead zombieHead = new UiHead("좀비 프로세스"), poolHead = new UiHead("커널 풀", "가장 큰 태그 4개"), risingHead = new UiHead("계속 늘어나는 것", "최근 3시간");
        readonly UiTable<ZombieParent> parents; readonly UiTable<PoolTag> pools; readonly UiTable<Rising> rising; readonly UiText kinds = UiText.Muted("", 13), poolNote = UiText.Muted("", 13), advice = UiText.Muted("");
        readonly UiButton open; Action openTarget; Func<string, string> describe = t => ""; Dictionary<string, GrowthItem> growth = new Dictionary<string, GrowthItem>(); HashSet<string> leaks = new HashSet<string>();
        public string Title = "출처 불명 메모리를 확인하고 있습니다", Subtitle = "";
        public event Action<string> Navigate, PoolRequested, ProgramRequested; public event Action SaveRequested;
        static int S(int v) { return UiScale.Pixels(v); }
        public CauseView()
        {
            parents = new UiTable<ZombieParent>(p => p.Pid.ToString(), 41,
                new UiColumn<ZombieParent> { Title = "만든 프로그램", Width = 170, Grow = .6f, Text = ZombieText.Name, Bold = p => true },
                new UiColumn<ZombieParent> { Title = "상태", Width = 130, Grow = .4f, Text = ZombieText.State, From = 440 },
                new UiColumn<ZombieParent> { Title = "개수", Width = 96, Right = true, Text = p => p.Count.ToString("N0") + "개" },
                new UiColumn<ZombieParent> { Title = "최근 1분", Width = 84, Right = true, Text = p => p.RecentCount > 0 ? "+" + p.RecentCount.ToString("N0") : "0", Bold = p => p.RecentCount > 0, Ink = p => p.Running && p.RecentCount > 0 ? (Color?)Palette.Current.WarnText : null })
            { Empty = "검사하는 중입니다", Tip = (p, i) => i == 0 ? p.Image : null, AccessibleName = "좀비 프로세스를 만든 프로그램" };
            parents.Activated += p => Raise(Navigate, NavSections.Zombies);
            pools = new UiTable<PoolTag>(p => p.Tag, 41,
                new UiColumn<PoolTag> { Title = "태그", Width = 74, Text = p => p.Tag.Trim(), Bold = p => true },
                new UiColumn<PoolTag> { Title = "쓰는 곳", Width = 150, Grow = 1, Text = p => describe(p.Tag) },
                new UiColumn<PoolTag> { Title = "크기", Width = 92, Right = true, Text = p => Fmt.Size(p.Total), Bold = p => p.Total >= Diagnosis.LargePoolTag, Ink = p => p.Total >= Diagnosis.LargePoolTag ? (Color?)Palette.Current.WarnText : null },
                new UiColumn<PoolTag> { Title = "시간당 변화", Width = 106, Right = true, Text = p => Rate(growth, p.Tag), Bold = p => leaks.Contains(p.Tag.Trim()), Ink = p => leaks.Contains(p.Tag.Trim()) ? (Color?)Palette.Current.WarnText : null })
            { Tip = (p, i) => i < 2 ? "두 번 누르면 커널 풀 화면에서 봅니다" : null, AccessibleName = "크기가 큰 커널 풀 태그" };
            pools.Activated += p => Raise(PoolRequested, p.Tag.Trim());
            rising = new UiTable<Rising>(r => r.Item.Kind + r.Item.Key, 70,
                new UiColumn<Rising> { Width = 130, Grow = 1, SubBelow = true, Text = r => r.Item.Kind == "children" ? LeakTracker.ParentName(r.Item) : r.Item.Label.Trim(), Bold = r => true, Sub = r => r.Item.Kind == "pool" ? "커널 풀 " + Fmt.Size(r.Item.Current) : r.Item.Kind == "app" ? "할당 " + Fmt.Size(r.Item.Current) : r.Item.Kind == "children" ? "자식 " + r.Item.Current.ToString("N0") + "개, " + LeakTracker.ChildName(r.Item.Key) : "핸들 " + r.Item.Current.ToString("N0") + "개" },
                new UiColumn<Rising> { Width = 126, From = 320, Text = r => "", Paint = (g, r, x) => UiSpark.Draw(g, new Rectangle(r.X, r.Y + (r.Height - S(36)) / 2, r.Width, S(36)), x.Points, Palette.Current.Line) },
                new UiColumn<Rising> { Width = 110, Right = true, SubBelow = true, Text = r => r.Item.Kind == "handles" || r.Item.Kind == "children" ? "+" + r.Item.PerHour.ToString("N0") + "개" : "+" + Fmt.Size((long)r.Item.PerHour), Sub = r => "시간당", Bold = r => true, Ink = r => r.Leak ? (Color?)Palette.Current.WarnText : null })
            { HeaderStyle = ColumnHeaderStyle.None, Empty = "기록을 모으는 중입니다. 10분쯤 걸립니다", Tip = (r, i) => (r.Item.Kind == "children" ? r.Item.Label + "\n" : "") + "최근 " + Span(r.Item.Span) + " 동안 " + ((r.Item.Kind == "handles" || r.Item.Kind == "children") ? r.Item.Change.ToString("+#,0;-#,0;0") + "개" : Fmt.Signed(r.Item.Change)) + " 변했습니다\n꾸준히 늘어난 정도 " + (r.Item.Fit * 100).ToString("0") + "%\n두 번 누르면 자세히 봅니다", AccessibleName = "계속 늘어나는 것" };
            rising.Activated += r => Raise(r.Item.Kind == "pool" ? PoolRequested : ProgramRequested, r.Item.Kind == "pool" ? r.Item.Key.Trim() : r.Item.Kind == "children" ? LeakTracker.ParentKey(r.Item.Key) : r.Item.Key);
            open = UiActions.Button("", () => { if (openTarget != null) openTarget(); }); advice.Margin = new Padding(0, 0, 0, S(12));
            strip.Margin = new Padding(0, 0, 0, S(8)); figures.Margin = new Padding(0, 0, 0, S(28)); kinds.Margin = poolNote.Margin = new Padding(0, S(8), 0, 0); poolHead.Margin = new Padding(0, S(28), 0, 0); poolNote.Visible = kinds.Visible = false;
            var card = Card(new UiHead("이렇게 해 보세요"), advice, new UiActions(UiActions.Button("지금 상태 저장", () => { if (SaveRequested != null) SaveRequested(); }), open)); card.Margin = new Padding(0, S(32), 0, 0);
            Controls.AddRange(new Control[] { strip, figures, new UiColumns(new UiStack(zombieHead, parents, kinds, poolHead, pools, poolNote), new UiStack(risingHead, rising, card)) });
        }
        static void Raise(Action<string> handler, string value) { if (handler != null) handler(value); }
        public static string Span(TimeSpan span) { return span.TotalHours >= 1 ? (int)span.TotalHours + "시간" + (span.Minutes > 0 ? " " + span.Minutes + "분" : "") : Math.Max(1, (int)span.TotalMinutes) + "분"; }
        public static string Rate(Dictionary<string, GrowthItem> growth, string tag) { GrowthItem g; return !growth.TryGetValue(tag.Trim(), out g) ? "-" : Math.Abs(g.PerHour) < 1 << 19 ? "0 MB" : Fmt.Signed((long)g.PerHour); }

        public void Apply(Snapshot s, List<Row> groups, ZombieReport z, PagefileInfo pagefile, LeakTracker tracker, Dictionary<string, GrowthItem> poolGrowth, HashSet<string> poolLeaks, Func<string, string> poolText)
        {
            growth = poolGrowth; leaks = poolLeaks; describe = poolText; long unknown = MemoryMath.UnknownCommit(s); double ratio = MemoryMath.UnknownRatio(s); bool much = ratio > 0.15, many = z != null && z.Count > 1000;
            Title = much ? Fmt.GB(unknown) + "의 주인을 찾고 있습니다" : "출처 불명 메모리는 " + Fmt.GB(unknown) + "로 많지 않습니다";
            Subtitle = !much ? "할당의 " + (ratio * 100).ToString("0") + "%입니다. 15%를 넘으면 원인을 찾아보는 것이 좋습니다."
                : z == null ? "좀비 프로세스를 검사하고 있습니다."
                : many ? "가장 의심되는 원인은 좀비 프로세스 " + z.Count.ToString("N0") + "개입니다. 하나에 약 " + Fmt.Size(unknown / z.Count) + "씩에 해당합니다."
                : "할당의 " + (ratio * 100).ToString("0") + "%입니다. 좀비 프로세스는 " + z.Count.ToString("N0") + "개로 적어서 공유 메모리나 드라이버가 주원인일 수 있습니다.";
            ApplyStrip(s, groups, unknown);
            figures.Set(Figure("RAM 사용", Fmt.GB(s.PhysTotal - s.PhysAvail), Fmt.GB(s.PhysTotal)), Figure("할당", Fmt.GB(s.CommitTotal), Fmt.GB(s.CommitLimit)), Figure(s.HasLists ? "대기 메모리" : "쓸 수 있는 RAM", Fmt.GB(s.HasLists ? s.Standby : s.PhysAvail)),
                Figure("커널 메모리", Fmt.GB(s.KernelNonpaged + s.KernelPaged)), Figure("페이지 파일", pagefile == null ? "확인 중" : pagefile.Error != null ? "-" : Fmt.GB(pagefile.AllocatedMB * 1048576) + (pagefile.Auto ? ", 자동" : ", 고정")));

            zombieHead.Note = z == null ? "" : z.Count.ToString("N0") + "개, 최근 1분에 " + z.LastMinute.ToString("N0") + "개 생김"; if (z != null && z.ByParent.Count == 0) parents.Empty = "남아 있는 프로세스가 없습니다";
            parents.SetRows(z == null ? new ZombieParent[0] : z.ByParent.Take(4)); kinds.Visible = z != null && z.ByImage.Count > 0; kinds.Text = z == null ? "" : "많이 남은 프로세스: " + ZombieText.Kinds(z, 4);
            pools.SetRows(s.Pools == null ? new PoolTag[0] : s.Pools.OrderByDescending(p => p.Total).Take(4)); pools.Visible = s.Pools != null; poolNote.Visible = s.Pools == null; if (s.Pools == null) poolNote.Text = "커널 풀을 읽지 못했습니다. 관리자 권한으로 다시 실행하면 볼 수 있습니다.";

            var sure = tracker.Leaks(); var items = sure.OrderBy(g => g.Kind == "app" ? 0 : g.Kind == "pool" ? 1 : g.Kind == "children" ? 2 : 3).ThenByDescending(g => g.PerHour).Take(4).ToList();
            if (items.Count == 0) foreach (string kind in new[] { "app", "pool", "handles" }) items.AddRange(tracker.Top(kind, 1).Where(g => kind == "handles" ? g.PerHour >= 1 : g.PerHour >= 1 << 20));
            risingHead.Note = sure.Count > 0 || items.Count == 0 ? "최근 3시간" : "기준을 넘은 것은 없습니다";
            rising.SetRows(items.Select(g => new Rising { Item = g, Leak = sure.Count > 0, Points = tracker.For(g.Kind).Series(g.Key) }));
            ApplyAdvice(z, sure, many, groups);
        }
        void ApplyStrip(Snapshot s, List<Row> groups, long unknown)
        {
            var sorted = HomeView.ByName(groups).OrderByDescending(r => r.Commit).ToList(); var items = sorted.Take(4).Select(r => Grey(r.Display, r.Commit, r.Exe + ", 프로세스 " + r.Count + "개", NavSections.Processes)).ToList();
            items.Add(Grey("그 외 " + Math.Max(0, sorted.Count - 4) + "개", sorted.Skip(4).Sum(r => r.Commit), "나머지 프로그램을 모두 더한 양", NavSections.Processes)); items.Add(Grey("시스템", s.KernelNonpaged + s.KernelPaged, "Windows 커널과 드라이버가 쓰는 메모리", NavSections.KernelPool));
            items.Add(StripItem.Unknown(unknown, "어느 프로그램에도 속하지 않는 할당입니다")); items.Add(StripItem.Free("남음", Math.Max(0, s.CommitLimit - s.CommitTotal), "한도까지 더 쓸 수 있는 양"));
            strip.TickRatio = s.CommitLimit > 0 ? (double)s.PhysTotal / s.CommitLimit : -1; strip.TickText = "실제 RAM " + Fmt.GB(s.PhysTotal); strip.EndText = "한도 " + Fmt.GB(s.CommitLimit); strip.Set(items);
        }
        StripItem Grey(string label, long bytes, string tip, string page) { var i = StripItem.Free(label, bytes, tip); i.Click = () => Raise(Navigate, page); return i; }
        // "24.9 / 31.1 GB"처럼 단위를 한 번만 쓴다
        static UiFigures.Figure Figure(string label, string value, string total = null) { return new UiFigures.Figure { Label = label, Value = total == null ? value : value.Replace(" GB", "") + " / " + total }; }
        void ApplyAdvice(ZombieReport z, List<GrowthItem> sure, bool many, List<Row> groups)
        {
            var suspect = many ? ZombieText.Suspect(z) : null; var app = sure.FirstOrDefault(g => g.Kind == "app") ?? sure.FirstOrDefault(g => g.Kind == "handles"); var pool = sure.FirstOrDefault(g => g.Kind == "pool"); var child = sure.FirstOrDefault(g => g.Kind == "children"); string text, label = null; openTarget = null;
            if (suspect != null) { string name = ZombieText.Name(suspect); text = "지금도 좀비를 남기고 있는 프로그램은 " + name + "입니다. 다시 시작하면 새로 쌓이는 속도가 줄어들 수 있습니다. 이미 쌓인 것은 컴퓨터를 다시 시작해야 사라집니다."; label = name + " 보기"; string target = "g:" + ZombieText.FullPath(suspect).ToLowerInvariant(); openTarget = () => Raise(ProgramRequested, target); }
            else if (many) { text = "좀비를 남긴 프로그램이 지금은 꺼져 있습니다. 이미 쌓인 것은 컴퓨터를 다시 시작해야 사라집니다. '시스템 종료'가 아니라 '다시 시작'을 고르세요."; label = "좀비 프로세스 보기"; openTarget = () => Raise(Navigate, NavSections.Zombies); }
            else if (app != null) { text = app.Label + " 사용량이 계속 늘고 있습니다. 저장한 뒤 다시 시작하면 돌아올 가능성이 큽니다."; label = app.Label + " 보기"; openTarget = () => Raise(ProgramRequested, app.Key); }
            else if (pool != null) { text = "커널 풀 태그 " + pool.Key.Trim() + "의 크기가 계속 늘고 있습니다. 커널 풀 화면에서 어떤 드라이버인지 찾아보세요."; label = "커널 풀 보기"; openTarget = () => Raise(PoolRequested, pool.Key.Trim()); }
            else if (child != null)
            {
                string parentKey = LeakTracker.ParentKey(child.Key); Row parent = groups == null ? null : groups.FirstOrDefault(r => r.Key == parentKey);
                string parentName = parent == null || string.IsNullOrEmpty(parent.Display) ? null : parent.Display;
                text = (parentName == null ? "" : parentName + "의 ") + "자식 프로세스가 계속 쌓이고 있습니다. 저장한 뒤 그 프로그램을 다시 시작하면 정리될 수 있습니다.";
                label = parentName == null ? "프로그램 보기" : parentName + " 보기";
                openTarget = () => Raise(ProgramRequested, parentKey);
            }
            else text = "지금 상태를 저장해 두세요. 메모리가 부족해졌을 때 비교하면 무엇이 늘었는지 알 수 있습니다.";
            advice.Text = text; open.Visible = label != null; if (label != null && open.Text != label) open.Text = label;
        }
    }
}
