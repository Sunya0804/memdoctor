using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace MemDoctor
{
    // ── 스냅샷 저장·비교: "게임 한 판 하고 나서 뭐가 남았나"를 확인하는 용도 ──

    class SavedApp
    {
        public string Key = "", Display = "", Exe = "";
        public int Count;
        public long Commit, PrivWS, Handles, GdiObjects, UserObjects;
    }

    class SavedPool { public string Tag = ""; public long NonPaged, Paged; public long Total { get { return NonPaged + Paged; } } }

    class SavedSnapshot
    {
        public const int FormatVersion = 1;
        public string FilePath;         // 불러온 파일 (저장 전이면 null)
        public string Name = "";        // 사용자가 붙인 이름 (예: "게임 전")
        public DateTime Time;
        public long PhysUsed, PhysTotal, CommitTotal, CommitLimit, KernelNonpaged, KernelPaged, UnknownCommit;
        public int Zombies = -1, ProcessCount;
        public List<SavedApp> Apps = new List<SavedApp>();
        public List<SavedPool> Pools = new List<SavedPool>(); // 관리자가 아니면 비어 있을 수 있음

        public static SavedSnapshot From(Snapshot s, List<Row> groups, ZombieReport zombies, string name)
        {
            var r = new SavedSnapshot
            {
                Name = (name ?? "").Trim(), Time = s.Time,
                PhysUsed = s.PhysTotal - s.PhysAvail, PhysTotal = s.PhysTotal, CommitTotal = s.CommitTotal, CommitLimit = s.CommitLimit,
                KernelNonpaged = s.KernelNonpaged, KernelPaged = s.KernelPaged, UnknownCommit = MemoryMath.UnknownCommit(s),
                Zombies = zombies != null ? zombies.Count : -1, ProcessCount = s.Procs.Count
            };
            foreach (var g in groups ?? Grouping.Groups(s))
                r.Apps.Add(new SavedApp { Key = g.Key, Display = g.Display, Exe = g.Exe, Count = g.Count, Commit = g.Commit, PrivWS = g.PrivWS, Handles = g.Handles, GdiObjects = g.GdiObjects, UserObjects = g.UserObjects });
            if (s.Pools != null)
                foreach (var p in s.Pools.OrderByDescending(p => p.Total).Take(500))
                    r.Pools.Add(new SavedPool { Tag = p.Tag, NonPaged = p.NonPaged, Paged = p.Paged });
            return r;
        }
    }

    // %APPDATA%\MemDoctor\snapshots\snap-yyyyMMdd-HHmmss.txt (탭으로 나눈 텍스트). 파일 작업이므로 백그라운드에서 부를 것.
    class SnapshotStore
    {
        public readonly string Folder;
        public SnapshotStore(string folder) { Folder = folder; }
        public static string DefaultFolder { get { return Path.Combine(Path.GetDirectoryName(AppSettings.DefaultPath), "snapshots"); } }

        public string Save(SavedSnapshot snap)
        {
            Directory.CreateDirectory(Folder);
            string path = Path.Combine(Folder, "snap-" + snap.Time.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".txt");
            for (int i = 2; File.Exists(path); i++)
                path = Path.Combine(Folder, "snap-" + snap.Time.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + i + ".txt");
            var c = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.Append("memdoctor-snapshot\t").Append(SavedSnapshot.FormatVersion).Append('\n');
            sb.Append("name\t").Append(Clean(snap.Name)).Append('\n');
            sb.Append("time\t").Append(snap.Time.ToString("o", c)).Append('\n');
            sb.Append("totals\t").Append(string.Join("\t", new long[] { snap.PhysUsed, snap.PhysTotal, snap.CommitTotal, snap.CommitLimit, snap.KernelNonpaged, snap.KernelPaged, snap.UnknownCommit, snap.Zombies, snap.ProcessCount }.Select(v => v.ToString(c)))).Append('\n');
            foreach (var a in snap.Apps)
                sb.Append("app\t").Append(Clean(a.Key)).Append('\t').Append(Clean(a.Display)).Append('\t').Append(Clean(a.Exe)).Append('\t')
                  .Append(string.Join("\t", new long[] { a.Count, a.Commit, a.PrivWS, a.Handles, a.GdiObjects, a.UserObjects }.Select(v => v.ToString(c)))).Append('\n');
            foreach (var p in snap.Pools)
                sb.Append("pool\t").Append(Clean(p.Tag)).Append('\t').Append(p.NonPaged.ToString(c)).Append('\t').Append(p.Paged.ToString(c)).Append('\n');
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            snap.FilePath = path;
            return path;
        }

        static string Clean(string s) { return (s ?? "").Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' '); }

        // 깨진 파일이면 null과 이유
        public static SavedSnapshot Load(string path, out string error)
        {
            error = null;
            try
            {
                var lines = File.ReadAllLines(path, Encoding.UTF8);
                if (lines.Length < 4 || !lines[0].StartsWith("memdoctor-snapshot\t")) { error = "메모리 닥터 스냅샷 파일이 아닙니다."; return null; }
                var c = CultureInfo.InvariantCulture;
                var s = new SavedSnapshot { FilePath = path };
                foreach (var line in lines.Skip(1))
                {
                    var p = line.Split('\t');
                    switch (p[0])
                    {
                        case "name": s.Name = p.Length > 1 ? p[1] : ""; break;
                        case "time": s.Time = DateTime.Parse(p[1], c, DateTimeStyles.RoundtripKind); break;
                        case "totals":
                            var t = p.Skip(1).Select(v => long.Parse(v, c)).ToArray();
                            s.PhysUsed = t[0]; s.PhysTotal = t[1]; s.CommitTotal = t[2]; s.CommitLimit = t[3]; s.KernelNonpaged = t[4]; s.KernelPaged = t[5]; s.UnknownCommit = t[6]; s.Zombies = (int)t[7]; s.ProcessCount = (int)t[8];
                            break;
                        case "app":
                            if (p.Length < 10) continue;
                            s.Apps.Add(new SavedApp { Key = p[1], Display = p[2], Exe = p[3], Count = int.Parse(p[4], c), Commit = long.Parse(p[5], c), PrivWS = long.Parse(p[6], c), Handles = long.Parse(p[7], c), GdiObjects = long.Parse(p[8], c), UserObjects = long.Parse(p[9], c) });
                            break;
                        case "pool":
                            if (p.Length < 4) continue;
                            s.Pools.Add(new SavedPool { Tag = p[1], NonPaged = long.Parse(p[2], c), Paged = long.Parse(p[3], c) });
                            break;
                    }
                }
                if (s.Time == default(DateTime)) { error = "시각 정보가 없습니다."; return null; }
                return s;
            }
            catch (Exception ex) { error = "스냅샷을 읽지 못했습니다: " + ex.Message; return null; }
        }

        // 저장된 스냅샷 목록 (최근 것이 먼저). 이름과 시각만 빠르게 읽는다.
        public List<SavedSnapshot> List()
        {
            var list = new List<SavedSnapshot>();
            if (!Directory.Exists(Folder)) return list;
            foreach (var f in Directory.GetFiles(Folder, "snap-*.txt"))
            {
                try
                {
                    var head = File.ReadLines(f, Encoding.UTF8).Take(3).ToList();
                    if (head.Count < 3 || !head[0].StartsWith("memdoctor-snapshot\t")) continue;
                    var s = new SavedSnapshot { FilePath = f, Name = head[1].Length > 5 ? head[1].Substring(5) : "" };
                    s.Time = DateTime.Parse(head[2].Substring(5), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
                    list.Add(s);
                }
                catch { }
            }
            return list.OrderByDescending(s => s.Time).ToList();
        }

        public bool Delete(string path, out string error)
        {
            error = null;
            try
            {
                if (Path.GetDirectoryName(Path.GetFullPath(path)) != Path.GetFullPath(Folder).TrimEnd('\\') || !Path.GetFileName(path).StartsWith("snap-"))
                { error = "스냅샷 폴더의 파일만 지울 수 있습니다."; return false; }
                File.Delete(path);
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }
    }

    enum DiffStatus { Changed, Added, Removed }

    class AppDelta
    {
        public string Key = "", Display = "", Exe = "";
        public DiffStatus Status;
        public long CommitBefore, CommitAfter, HandlesBefore, HandlesAfter, GdiBefore, GdiAfter;
        public int CountBefore, CountAfter;
        public long CommitDelta { get { return CommitAfter - CommitBefore; } }
        public long HandlesDelta { get { return HandlesAfter - HandlesBefore; } }
    }

    class PoolDelta
    {
        public string Tag = "";
        public long Before, After;     // NonPaged + Paged
        public long NonPagedDelta;
        public long Delta { get { return After - Before; } }
    }

    class TotalDelta { public string Label = ""; public long Before, After; public bool IsBytes = true; public long Delta { get { return After - Before; } } }

    class SnapshotDiff
    {
        public SavedSnapshot Before, After;
        public TimeSpan Elapsed;
        public List<TotalDelta> Totals = new List<TotalDelta>();
        public List<AppDelta> Apps = new List<AppDelta>();   // |커밋 변화| 큰 순. 변화가 1MB 미만이고 핸들 변화가 100개 미만인 프로그램은 뺀다.
        public List<PoolDelta> Pools = new List<PoolDelta>(); // |변화| 큰 순 상위 50개 (1MB 이상)
        public string Summary = "";     // 한 줄 요약

        public static SnapshotDiff Compare(SavedSnapshot before, SavedSnapshot after)
        {
            if (before.Time > after.Time) { var t = before; before = after; after = t; }
            var d = new SnapshotDiff { Before = before, After = after, Elapsed = after.Time - before.Time };
            d.Totals.Add(new TotalDelta { Label = "RAM 사용", Before = before.PhysUsed, After = after.PhysUsed });
            d.Totals.Add(new TotalDelta { Label = "할당 메모리", Before = before.CommitTotal, After = after.CommitTotal });
            d.Totals.Add(new TotalDelta { Label = "출처 불명 메모리", Before = before.UnknownCommit, After = after.UnknownCommit });
            d.Totals.Add(new TotalDelta { Label = "논페이지드 풀", Before = before.KernelNonpaged, After = after.KernelNonpaged });
            d.Totals.Add(new TotalDelta { Label = "페이지드 풀", Before = before.KernelPaged, After = after.KernelPaged });
            if (before.Zombies >= 0 && after.Zombies >= 0) d.Totals.Add(new TotalDelta { Label = "좀비 프로세스", Before = before.Zombies, After = after.Zombies, IsBytes = false });
            d.Totals.Add(new TotalDelta { Label = "프로세스 수", Before = before.ProcessCount, After = after.ProcessCount, IsBytes = false });

            var b = before.Apps.GroupBy(a => a.Key).ToDictionary(g => g.Key, g => g.First());
            var a2 = after.Apps.GroupBy(a => a.Key).ToDictionary(g => g.Key, g => g.First());
            foreach (var key in b.Keys.Union(a2.Keys))
            {
                SavedApp x, y;
                b.TryGetValue(key, out x); a2.TryGetValue(key, out y);
                var src = y ?? x;
                var delta = new AppDelta
                {
                    Key = key, Display = src.Display, Exe = src.Exe,
                    Status = x == null ? DiffStatus.Added : y == null ? DiffStatus.Removed : DiffStatus.Changed,
                    CommitBefore = x == null ? 0 : x.Commit, CommitAfter = y == null ? 0 : y.Commit,
                    HandlesBefore = x == null ? 0 : x.Handles, HandlesAfter = y == null ? 0 : y.Handles,
                    GdiBefore = x == null ? 0 : x.GdiObjects, GdiAfter = y == null ? 0 : y.GdiObjects,
                    CountBefore = x == null ? 0 : x.Count, CountAfter = y == null ? 0 : y.Count
                };
                if (Math.Abs(delta.CommitDelta) < (1L << 20) && Math.Abs(delta.HandlesDelta) < 100 && delta.Status == DiffStatus.Changed) continue;
                d.Apps.Add(delta);
            }
            d.Apps = d.Apps.OrderByDescending(x => Math.Abs(x.CommitDelta)).ToList();

            var pb = before.Pools.GroupBy(p => p.Tag).ToDictionary(g => g.Key, g => g.First());
            var pa = after.Pools.GroupBy(p => p.Tag).ToDictionary(g => g.Key, g => g.First());
            foreach (var tag in pb.Keys.Union(pa.Keys))
            {
                SavedPool x, y;
                pb.TryGetValue(tag, out x); pa.TryGetValue(tag, out y);
                var pd = new PoolDelta { Tag = tag, Before = x == null ? 0 : x.Total, After = y == null ? 0 : y.Total, NonPagedDelta = (y == null ? 0 : y.NonPaged) - (x == null ? 0 : x.NonPaged) };
                if (Math.Abs(pd.Delta) >= (1L << 20)) d.Pools.Add(pd);
            }
            d.Pools = d.Pools.OrderByDescending(x => Math.Abs(x.Delta)).Take(50).ToList();

            var commit = d.Totals[1];
            var grew = d.Apps.Where(x => x.CommitDelta > 0).Take(2).Select(x => x.Display + " " + Fmt.Signed(x.CommitDelta));
            var pool = d.Pools.FirstOrDefault(x => x.Delta > 0);
            d.Summary = FormatElapsed(d.Elapsed) + " 동안 할당 메모리 " + Fmt.Signed(commit.Delta) +
                (grew.Any() ? ", 많이 는 프로그램: " + string.Join(", ", grew) : "") +
                (pool != null ? ", 가장 많이 는 커널 풀 태그 '" + pool.Tag.Trim() + "' " + Fmt.Signed(pool.Delta) : "");
            return d;
        }

        internal static string FormatElapsed(TimeSpan t)
        {
            return t.TotalHours >= 1 ? ((int)t.TotalHours) + "시간 " + t.Minutes + "분" : t.TotalMinutes >= 1 ? ((int)t.TotalMinutes) + "분" : ((int)t.TotalSeconds) + "초";
        }
    }
}
