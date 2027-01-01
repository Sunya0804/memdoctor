using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace MemDoctor
{
    // ── 누수 추적: 커널 풀 태그·프로그램별 커밋·프로그램별 핸들이 시간에 따라 꾸준히 늘어나는지 본다 ──

    struct SeriesPoint
    {
        public DateTime Time;
        public long Value;
        public SeriesPoint(DateTime t, long v) { Time = t; Value = v; }
    }

    class GrowthItem
    {
        public string Kind = "";        // "pool" / "app" / "handles" / "children"
        public string Key = "";         // 풀 태그(4글자), 프로그램 키(Row.Key), children은 ChildKey 형식
        public string Label = "";       // 화면 표시 이름 (프로그램 이름, 태그)
        public double PerHour;          // 최소제곱 기울기 (바이트/시간, handles는 개수/시간)
        public long Change;             // 기간 안의 마지막 값 - 첫 값
        public long Current;            // 마지막 값
        public TimeSpan Span;
        public int Samples;
        public double Fit;              // 결정계수 R² (0~1). 1에 가까울수록 꾸준히 늘어남
    }

    // 키별 시계열. Add는 Interval보다 자주 불러도 Interval마다 한 번만 기록한다. UI 스레드 전용 (잠금 없음).
    class SeriesTracker
    {
        public readonly TimeSpan Interval, Keep;
        public readonly bool MissingAsZero;  // 이번 표본에 없는 키: true면 0으로 기록 (풀 태그), false면 그 키의 기록을 끊음 (프로그램 종료 = 다시 시작)
        readonly Dictionary<string, List<SeriesPoint>> series = new Dictionary<string, List<SeriesPoint>>(StringComparer.Ordinal);
        readonly Dictionary<string, string> labels = new Dictionary<string, string>(StringComparer.Ordinal);
        DateTime last = DateTime.MinValue;

        public SeriesTracker(TimeSpan interval, TimeSpan keep, bool missingAsZero)
        {
            Interval = interval; Keep = keep; MissingAsZero = missingAsZero;
        }

        public int KeyCount { get { return series.Count; } }
        public DateTime LastTime { get { return last; } }

        public bool Add(DateTime time, IEnumerable<KeyValuePair<string, long>> values, IDictionary<string, string> names = null)
        {
            if (time < last || (last != DateTime.MinValue && time - last < Interval)) return false;
            last = time;
            var present = new HashSet<string>(StringComparer.Ordinal);
            foreach (var kv in values)
            {
                if (!present.Add(kv.Key)) continue;
                List<SeriesPoint> list;
                if (!series.TryGetValue(kv.Key, out list)) series[kv.Key] = list = new List<SeriesPoint>();
                list.Add(new SeriesPoint(time, kv.Value));
                string n;
                if (names != null && names.TryGetValue(kv.Key, out n)) labels[kv.Key] = n;
            }
            foreach (var key in series.Keys.Where(k => !present.Contains(k)).ToList())
            {
                if (MissingAsZero) series[key].Add(new SeriesPoint(time, 0));
                else { series.Remove(key); labels.Remove(key); }
            }
            Trim(time);
            return true;
        }

        void Trim(DateTime now)
        {
            DateTime from = now - Keep;
            foreach (var key in series.Keys.ToList())
            {
                var list = series[key];
                int cut = list.FindIndex(p => p.Time >= from);
                if (cut < 0) list.Clear(); else if (cut > 0) list.RemoveRange(0, cut);
                // 풀 태그: 기간 내내 0이면 지운다
                if (list.Count == 0 || list.All(p => p.Value == 0)) { series.Remove(key); labels.Remove(key); }
            }
        }

        // 파일에서 읽은 지난 기록을 앞에 붙인다 (이미 있는 첫 시각보다 앞선 것만).
        public void Seed(string key, IEnumerable<SeriesPoint> older, string label = null)
        {
            List<SeriesPoint> list;
            if (!series.TryGetValue(key, out list)) series[key] = list = new List<SeriesPoint>();
            DateTime? first = list.Count == 0 ? (DateTime?)null : list[0].Time;
            var add = older.Where(p => first == null || p.Time < first.Value).OrderBy(p => p.Time).ToList();
            list.InsertRange(0, add);
            if (label != null && !labels.ContainsKey(key)) labels[key] = label;
            if (list.Count > 0 && list[list.Count - 1].Time > last) last = list[list.Count - 1].Time;
        }

        public List<SeriesPoint> Series(string key)
        {
            List<SeriesPoint> list;
            return series.TryGetValue(key, out list) ? new List<SeriesPoint>(list) : new List<SeriesPoint>();
        }

        public string Label(string key) { string l; return labels.TryGetValue(key, out l) ? l : key; }

        // window 안 기록으로 기울기를 계산한다. 표본 6개 이상, 기간 minSpan 이상인 키만. 증가 속도 큰 순.
        public List<GrowthItem> Growth(string kind, TimeSpan window, TimeSpan minSpan, Func<List<SeriesPoint>, bool> accept = null)
        {
            var result = new List<GrowthItem>();
            foreach (var kv in series)
            {
                var list = kv.Value;
                if (list.Count == 0) continue;
                DateTime from = list[list.Count - 1].Time - window;
                var pts = list.Where(p => p.Time >= from).ToList();
                if (pts.Count < 6) continue;
                var span = pts[pts.Count - 1].Time - pts[0].Time;
                if (span < minSpan) continue;
                if (accept != null && !accept(pts)) continue;
                double slope, fit;
                Regress(pts, out slope, out fit);
                result.Add(new GrowthItem
                {
                    Kind = kind, Key = kv.Key, Label = Label(kv.Key), PerHour = slope, Fit = fit, Span = span, Samples = pts.Count,
                    Change = pts[pts.Count - 1].Value - pts[0].Value, Current = pts[pts.Count - 1].Value
                });
            }
            return result.OrderByDescending(g => g.PerHour).ToList();
        }

        internal static void Regress(List<SeriesPoint> pts, out double perHour, out double fit)
        {
            var t0 = pts[0].Time;
            long y0 = pts[0].Value;
            double mx = pts.Average(p => (p.Time - t0).TotalHours), my = pts.Average(p => (double)(p.Value - y0));
            double sxx = 0, sxy = 0, syy = 0;
            foreach (var p in pts)
            {
                double dx = (p.Time - t0).TotalHours - mx, dy = (p.Value - y0) - my;
                sxx += dx * dx; sxy += dx * dy; syy += dy * dy;
            }
            perHour = sxx > 0 ? sxy / sxx : 0;
            fit = sxx > 0 && syy > 0 ? (sxy * sxy) / (sxx * syy) : 0;
        }
    }

    // 한 시점에 저장된 기록 묶음 (시각, 키별 값과 이름)
    class SeriesRecord
    {
        public DateTime Time;
        public Dictionary<string, long> Values = new Dictionary<string, long>(StringComparer.Ordinal);
        public Dictionary<string, string> Names = new Dictionary<string, string>(StringComparer.Ordinal);
    }

    // 장기 기록 파일: <폴더>\<prefix>-YYYYMMDD.csv, 줄 형식 "시각,키,값,이름". 5분 간격으로 상위 항목만 남긴다.
    class SeriesStore
    {
        const string TimeFormat = "yyyy-MM-dd'T'HH:mm:ss";
        struct Row { public DateTime Time; public string Key, Name; public long Value; }
        public readonly string Folder, Prefix;
        public readonly TimeSpan Interval;
        public int RetentionDays;
        public string LastError { get; private set; }
        DateTime lastWritten = DateTime.MinValue;

        public SeriesStore(string folder, string prefix, TimeSpan interval, int retentionDays)
        {
            Folder = folder; Prefix = prefix; Interval = interval; RetentionDays = Math.Max(1, Math.Min(90, retentionDays));
        }

        public string FileFor(DateTime day) { return Path.Combine(Folder, Prefix + "-" + day.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".csv"); }

        public bool Append(DateTime time, IEnumerable<KeyValuePair<string, long>> values, IDictionary<string, string> names = null)
        {
            if (time < lastWritten || time - lastWritten < Interval) return false;
            try
            {
                Directory.CreateDirectory(Folder);
                var sb = new StringBuilder();
                string t = time.ToString(TimeFormat, CultureInfo.InvariantCulture);
                foreach (var kv in values)
                {
                    string n = null;
                    if (names != null) names.TryGetValue(kv.Key, out n);
                    sb.Append(t).Append(',').Append(Clean(kv.Key)).Append(',').Append(kv.Value.ToString(CultureInfo.InvariantCulture)).Append(',').Append(Clean(n ?? "")).Append('\n');
                }
                File.AppendAllText(FileFor(time), sb.ToString(), new UTF8Encoding(false));
                lastWritten = time;
                LastError = null;
                return true;
            }
            catch (Exception ex) { LastError = ex.Message; return false; }
        }

        static string Clean(string s) { return s.Replace(',', ' ').Replace('\n', ' ').Replace('\r', ' '); }

        // 백그라운드에서 부를 것. 키별 시간순 목록과 이름.
        public Dictionary<string, List<SeriesPoint>> Load(DateTime from, DateTime to, Dictionary<string, string> namesOut = null)
        {
            var map = new Dictionary<string, List<SeriesPoint>>(StringComparer.Ordinal);
            for (var day = from.Date; day <= to.Date; day = day.AddDays(1))
            {
                string path = FileFor(day);
                if (!File.Exists(path)) continue;
                try
                {
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var r = new StreamReader(fs, Encoding.UTF8))
                    {
                        string line;
                        while ((line = r.ReadLine()) != null)
                        {
                            var p = line.Split(',');
                            if (p.Length != 4) continue;
                            DateTime t; long v;
                            if (!DateTime.TryParseExact(p[0], TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) continue;
                            if (!long.TryParse(p[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out v) || t < from || t > to) continue;
                            List<SeriesPoint> list;
                            if (!map.TryGetValue(p[1], out list)) map[p[1]] = list = new List<SeriesPoint>();
                            list.Add(new SeriesPoint(t, v));
                            if (namesOut != null && p[3].Length > 0) namesOut[p[1]] = p[3];
                        }
                    }
                }
                catch (Exception ex) { LastError = ex.Message; }
            }
            foreach (var list in map.Values) list.Sort((a, b) => a.Time.CompareTo(b.Time));
            return map;
        }

        // 백그라운드에서 부를 것. at에 가장 가까운 한 번의 기록 (앞뒤 tolerance 안, 같으면 앞 시각). 없으면 null.
        // 자정 근처면 옆 날짜 파일도 보고, 깨진 줄은 건너뛴다. 파일을 읽지 못하면 LastError를 남기고 예외를 다시 던진다.
        public SeriesRecord Nearest(DateTime at, TimeSpan tolerance)
        {
            DateTime from = at - tolerance, to = at + tolerance, best = DateTime.MaxValue;
            long bestDistance = long.MaxValue;
            bool found = false;
            var rows = new List<Row>();
            for (var day = from.Date; day <= to.Date; day = day.AddDays(1))
            {
                string path = FileFor(day);
                if (!File.Exists(path)) continue;
                try
                {
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var r = new StreamReader(fs, Encoding.UTF8))
                    {
                        string line;
                        while ((line = r.ReadLine()) != null)
                        {
                            var p = line.Split(',');
                            if (p.Length != 4 || p[1].Length == 0) continue;
                            DateTime t; long v;
                            if (!DateTime.TryParseExact(p[0], TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) continue;
                            if (!long.TryParse(p[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out v) || t < from || t > to) continue;
                            rows.Add(new Row { Time = t, Key = p[1], Name = p[3], Value = v });
                            long distance = Math.Abs(t.Ticks - at.Ticks);
                            if (!found || distance < bestDistance || (distance == bestDistance && t < best)) { bestDistance = distance; best = t; found = true; }
                        }
                    }
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
                catch (Exception ex) { LastError = ex.Message; throw; }
            }
            if (!found) return null;
            var record = new SeriesRecord { Time = best };
            foreach (var row in rows)
            {
                if (row.Time != best) continue;
                record.Values[row.Key] = row.Value;
                if (row.Name.Length > 0) record.Names[row.Key] = row.Name;
            }
            return record;
        }

        public int Prune(DateTime now)
        {
            int removed = 0;
            if (!Directory.Exists(Folder)) return 0;
            DateTime keepFrom = now.Date.AddDays(-(RetentionDays - 1));
            try
            {
                foreach (var f in Directory.GetFiles(Folder, Prefix + "-*.csv"))
                {
                    string name = Path.GetFileNameWithoutExtension(f);
                    DateTime day;
                    if (name.Length != Prefix.Length + 9 || !DateTime.TryParseExact(name.Substring(Prefix.Length + 1), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day)) continue;
                    if (day >= keepFrom) continue;
                    try { File.Delete(f); removed++; } catch (Exception ex) { LastError = ex.Message; }
                }
            }
            catch (Exception ex) { LastError = ex.Message; }
            return removed;
        }
    }

    // 지난 기록 묶음 (백그라운드에서 읽고 UI 스레드에서 Seed)
    class LeakPast
    {
        public Dictionary<string, List<SeriesPoint>> Pools, Apps, Handles;
        public Dictionary<string, string> AppNames = new Dictionary<string, string>();
    }

    // 한 시점의 프로그램별 할당량 (많은 순). Change는 1시간 전 같은 프로그램과의 차이, 모르면 null.
    class AppUsage
    {
        public DateTime Time;
        public List<AppUsageItem> Apps = new List<AppUsageItem>();
    }

    class AppUsageItem
    {
        public string Key = "", Name = "";
        public long Commit;
        public long? Change;
    }

    // MainForm에서 하나만 둔다. RefreshAll 성공 때마다 Add(snap, groups)를 부르면 1분마다 기록한다.
    class LeakTracker
    {
        public static readonly TimeSpan Window = TimeSpan.FromHours(3), MinSpan = TimeSpan.FromMinutes(30);
        static readonly TimeSpan AppTolerance = TimeSpan.FromMinutes(5);
        // 판정 기준 (Diagnosis가 카드로 만든다)
        public const double PoolMinPerHour = 20L << 20, AppMinPerHour = 200L << 20, HandleMinPerHour = 2000;
        public const long PoolMinChange = 50L << 20, AppMinChange = 300L << 20, HandleMinChange = 5000;
        public const double MinFit = 0.7;
        public const double ChildMinPerHour = 5;
        public const long ChildMinChange = 15;
        const int StoredPools = 100, StoredApps = 60, TrackedPools = 300;

        public readonly SeriesTracker Pools = new SeriesTracker(TimeSpan.FromMinutes(1), TimeSpan.FromHours(6), true);
        public readonly SeriesTracker Apps = new SeriesTracker(TimeSpan.FromMinutes(1), TimeSpan.FromHours(6), false);
        public readonly SeriesTracker Handles = new SeriesTracker(TimeSpan.FromMinutes(1), TimeSpan.FromHours(6), false);
        // 한 프로세스가 띄워 놓은 같은 이름의 자식 프로세스 수. 파일에는 남기지 않는다.
        public readonly SeriesTracker Children = new SeriesTracker(TimeSpan.FromMinutes(1), TimeSpan.FromHours(6), false);
        readonly SeriesStore poolStore, appStore, handleStore;

        // children 키: "부모 Row.Key|부모 PID|부모 시작 시각|자식 exe 이름"
        public static string ParentKey(string childKey) { return childKey.Split('|')[0]; }
        public static string ChildName(string childKey) { int at = childKey == null ? -1 : childKey.LastIndexOf('|'); return at < 0 ? childKey ?? "" : childKey.Substring(at + 1); }
        // children 항목의 Label("부모 표시 이름의 자식 exe 이름")에서 부모 표시 이름만 뗀다.
        public static string ParentName(GrowthItem item)
        {
            if (item == null) return "";
            string label = item.Label ?? "", suffix = "의 " + ChildName(item.Key);
            return label.EndsWith(suffix, StringComparison.Ordinal) ? label.Substring(0, label.Length - suffix.Length) : label;
        }
        public SeriesTracker For(string kind) { return kind == "pool" ? Pools : kind == "app" ? Apps : kind == "children" ? Children : Handles; }

        // folder가 null이면 파일에 남기지 않는다 (스크린숏 모드·테스트).
        public LeakTracker(string folder, int retentionDays = 7)
        {
            if (folder == null) return;
            var five = TimeSpan.FromMinutes(5);
            poolStore = new SeriesStore(folder, "pool", five, retentionDays);
            appStore = new SeriesStore(folder, "apps", five, retentionDays);
            handleStore = new SeriesStore(folder, "handles", five, retentionDays);
        }

        public static string DefaultFolder { get { return HistoryStore.DefaultFolder; } }
        public string LastError { get { return poolStore == null ? null : poolStore.LastError ?? appStore.LastError ?? handleStore.LastError; } }

        public bool Add(Snapshot s, List<Row> groups)
        {
            if (s == null || !s.PerfOk || groups == null) return false;
            var time = s.Time;
            bool added = false;
            if (s.Pools != null)
            {
                var top = s.Pools.OrderByDescending(p => p.Total).Take(TrackedPools).Select(p => new KeyValuePair<string, long>(p.Tag, p.Total)).ToList();
                added |= Pools.Add(time, top);
                if (poolStore != null) poolStore.Append(time, top.Take(StoredPools));
            }
            // 보호 프로세스(svchost 등)도 포함한다: 누수 원인일 수 있다. Idle·System은 제외.
            var apps = groups.Where(r => r.Exe != "System" && r.Exe != "Idle").ToList();
            var names = apps.ToDictionary(r => r.Key, r => r.Display);
            var commits = apps.Select(r => new KeyValuePair<string, long>(r.Key, r.Commit)).ToList();
            var handles = apps.Select(r => new KeyValuePair<string, long>(r.Key, r.Handles)).ToList();
            added |= Apps.Add(time, commits, names);
            Handles.Add(time, handles, names);
            if (appStore != null)
            {
                appStore.Append(time, commits.OrderByDescending(k => k.Value).Take(StoredApps), names);
                handleStore.Append(time, handles.OrderByDescending(k => k.Value).Take(StoredApps), names);
            }
            if (s.ProcsOk && !s.ProcsTruncated) added |= AddChildren(s, groups);
            return added;
        }

        // 살아 있는 직접 자식이 같은 exe 이름으로 2개 이상인 (부모, 자식 exe) 묶음을 기록한다. 파일에는 남기지 않는다.
        bool AddChildren(Snapshot s, List<Row> groups)
        {
            var byPid = new Dictionary<int, ProcInfo>();
            foreach (var p in s.Procs) if (p.Pid != 0) byPid[p.Pid] = p;
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var parentNames = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var p in s.Procs)
            {
                if (p.Pid == 0 || p.ParentPid <= 4) continue;
                ProcInfo parent;
                if (!byPid.TryGetValue(p.ParentPid, out parent) || parent.CreateTime > p.CreateTime) continue;
                if (string.Equals(parent.Name, p.Name, StringComparison.OrdinalIgnoreCase)) continue;
                string parentKey = Grouping.GroupKey(parent);
                string key = parentKey + "|" + parent.Pid + "|" + parent.CreateTime + "|" + p.Name;
                int n;
                counts.TryGetValue(key, out n);
                counts[key] = n + 1;
                if (!parentNames.ContainsKey(parentKey)) parentNames[parentKey] = parent.Name;
            }
            var displays = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var r in groups) if (r.Key != null && !string.IsNullOrEmpty(r.Display)) displays[r.Key] = r.Display;
            var values = new List<KeyValuePair<string, long>>();
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var kv in counts)
            {
                if (kv.Value < 2) continue;
                string child = ChildName(kv.Key), parentKey = ParentKey(kv.Key), display;
                if (!displays.TryGetValue(parentKey, out display) || string.IsNullOrEmpty(display)) parentNames.TryGetValue(parentKey, out display);
                values.Add(new KeyValuePair<string, long>(kv.Key, kv.Value));
                names[kv.Key] = (display ?? parentKey) + "의 " + child;
            }
            return Children.Add(s.Time, values, names);
        }

        // 기간을 시간으로 셋으로 나눠 세 구간 모두 끝 값이 시작 값보다 커야 한다. 한 번에 늘리고 그대로인 경우를 거른다.
        static bool RoseInThirds(List<SeriesPoint> pts)
        {
            if (pts.Count < 3) return false;
            long start = pts[0].Time.Ticks, total = pts[pts.Count - 1].Time.Ticks - start;
            if (total <= 0) return false;
            for (int part = 0; part < 3; part++)
            {
                long from = start + total * part / 3, to = start + total * (part + 1) / 3;
                int count = 0; long first = 0, last = 0;
                foreach (var p in pts)
                {
                    long t = p.Time.Ticks;
                    if (t < from || (part < 2 && t >= to) || t > to) continue;
                    if (count == 0) first = p.Value;
                    last = p.Value; count++;
                }
                if (count < 2 || last <= first) return false;
            }
            return true;
        }

        // 백그라운드에서: 지난 Window 동안의 파일 기록을 읽는다.
        public LeakPast ReadPast(DateTime now)
        {
            var past = new LeakPast();
            if (poolStore == null) return past;
            past.Pools = poolStore.Load(now - Window, now);
            past.Apps = appStore.Load(now - Window, now, past.AppNames);
            past.Handles = handleStore.Load(now - Window, now, past.AppNames);
            return past;
        }

        // 백그라운드에서: at에 가장 가까운 프로그램 기록과 그 1시간 전 기록의 차이. 허용 차이(5분) 안에 없으면 null.
        // 1시간 전 기록이 없거나 그 기록에 없는 프로그램은 Change가 null(모름)이다.
        public AppUsage AppsAt(DateTime at)
        {
            if (appStore == null) return null;
            var record = appStore.Nearest(at, AppTolerance);
            if (record == null) return null;
            var before = appStore.Nearest(record.Time.AddHours(-1), AppTolerance);
            var usage = new AppUsage { Time = record.Time };
            foreach (var kv in record.Values.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal))
            {
                string name;
                if (!record.Names.TryGetValue(kv.Key, out name) || name.Length == 0) name = kv.Key;
                long old;
                usage.Apps.Add(new AppUsageItem { Key = kv.Key, Name = name, Commit = kv.Value, Change = before != null && before.Values.TryGetValue(kv.Key, out old) ? (long?)(kv.Value - old) : null });
            }
            return usage;
        }

        // UI 스레드에서: 읽은 기록을 앞에 붙인다.
        public void Seed(LeakPast past)
        {
            if (past == null || past.Pools == null) return;
            foreach (var kv in past.Pools) Pools.Seed(kv.Key, kv.Value);
            foreach (var kv in past.Apps) { string n; past.AppNames.TryGetValue(kv.Key, out n); Apps.Seed(kv.Key, kv.Value, n); }
            foreach (var kv in past.Handles) { string n; past.AppNames.TryGetValue(kv.Key, out n); Handles.Seed(kv.Key, kv.Value, n); }
        }

        public int Prune(DateTime now)
        {
            return poolStore == null ? 0 : poolStore.Prune(now) + appStore.Prune(now) + handleStore.Prune(now);
        }

        // 기준을 넘는 증가 항목만 (꾸준함 Fit ≥ 0.7). 화면 목록에는 GrowthAll을 쓴다.
        public List<GrowthItem> Leaks()
        {
            var list = new List<GrowthItem>();
            list.AddRange(Pools.Growth("pool", Window, MinSpan).Where(g => g.PerHour >= PoolMinPerHour && g.Change >= PoolMinChange && g.Fit >= MinFit));
            list.AddRange(Apps.Growth("app", Window, MinSpan).Where(g => g.PerHour >= AppMinPerHour && g.Change >= AppMinChange && g.Fit >= MinFit));
            list.AddRange(Handles.Growth("handles", Window, MinSpan).Where(g => g.PerHour >= HandleMinPerHour && g.Change >= HandleMinChange && g.Fit >= MinFit));
            list.AddRange(Children.Growth("children", Window, MinSpan, RoseInThirds).Where(g => g.PerHour >= ChildMinPerHour && g.Change >= ChildMinChange && g.Fit >= MinFit));
            return list;
        }

        // 화면 표용: 종류별 증가 속도 상위 n개 (기준 미만 포함, 감소는 제외)
        public List<GrowthItem> Top(string kind, int n)
        {
            return For(kind).Growth(kind, Window, TimeSpan.FromMinutes(10)).Where(g => g.PerHour > 0).Take(n).ToList();
        }
    }
}
