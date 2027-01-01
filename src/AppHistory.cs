using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace MemDoctor
{
    // 메모리 기록을 파일로 남긴다: %APPDATA%\MemDoctor\history\mem-YYYYMMDD.csv (하루 한 파일, 1분 간격).
    // 앱을 다시 켜도 추세를 이어 볼 수 있고, 며칠에 걸친 누수를 확인하거나 CSV로 내보낼 수 있다.
    // Append는 UI 스레드에서 불러도 될 만큼 가볍다 (1분에 한 줄). Load·Export·Prune은 파일을 여러 개 읽으므로 백그라운드에서 부를 것.
    class HistoryStore
    {
        public const string Header = "time,physUsed,physTotal,commitTotal,commitLimit,nonpaged,paged,unknownCommit,zombies";
        const string TimeFormat = "yyyy-MM-dd'T'HH:mm:ss";
        public readonly string Folder;
        public readonly TimeSpan Interval;
        public int RetentionDays;
        public string LastError { get; private set; }
        DateTime lastWritten = DateTime.MinValue;

        public HistoryStore(string folder, TimeSpan? interval = null, int retentionDays = 7)
        {
            Folder = folder;
            Interval = interval ?? TimeSpan.FromMinutes(1);
            RetentionDays = Math.Max(1, Math.Min(90, retentionDays));
        }

        public static string DefaultFolder
        {
            get { return Path.Combine(Path.GetDirectoryName(AppSettings.DefaultPath), "history"); }
        }

        public string FileFor(DateTime day) { return Path.Combine(Folder, "mem-" + day.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".csv"); }

        // Interval이 지났을 때만 한 줄 추가한다. 쓰면 true. 실패해도 예외 없이 LastError에 남긴다.
        public bool Append(MemorySample m)
        {
            if (m == null || m.Time - lastWritten < Interval) return false;
            try
            {
                Directory.CreateDirectory(Folder);
                string path = FileFor(m.Time);
                bool fresh = !File.Exists(path);
                using (var w = new StreamWriter(path, true, new UTF8Encoding(false)))
                {
                    if (fresh) w.WriteLine(Header);
                    w.WriteLine(Line(m));
                }
                lastWritten = m.Time;
                LastError = null;
                return true;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                return false;
            }
        }

        static string Line(MemorySample m)
        {
            var c = CultureInfo.InvariantCulture;
            return string.Join(",", m.Time.ToString(TimeFormat, c), m.PhysUsed.ToString(c), m.PhysTotal.ToString(c), m.CommitTotal.ToString(c), m.CommitLimit.ToString(c),
                m.KernelNonpaged.ToString(c), m.KernelPaged.ToString(c), m.UnknownCommit.ToString(c), m.Zombies.ToString(c));
        }

        internal static MemorySample Parse(string line)
        {
            var p = line.Split(',');
            if (p.Length != 9) return null;
            var c = CultureInfo.InvariantCulture;
            DateTime t;
            if (!DateTime.TryParseExact(p[0], TimeFormat, c, DateTimeStyles.None, out t)) return null;
            long[] v = new long[7];
            for (int i = 0; i < 7; i++) if (!long.TryParse(p[i + 1], NumberStyles.Integer, c, out v[i])) return null;
            int z;
            if (!int.TryParse(p[8], NumberStyles.Integer, c, out z)) return null;
            return new MemorySample { Time = t, PhysUsed = v[0], PhysTotal = v[1], CommitTotal = v[2], CommitLimit = v[3], KernelNonpaged = v[4], KernelPaged = v[5], UnknownCommit = v[6], Zombies = z };
        }

        // from~to 사이 기록을 시간순으로. 깨진 줄은 건너뛴다. maxPoints를 넘으면 고르게 솎아낸다 (그래프용).
        public List<MemorySample> Load(DateTime from, DateTime to, int maxPoints = int.MaxValue)
        {
            var list = new List<MemorySample>();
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
                            var m = Parse(line);
                            if (m != null && m.Time >= from && m.Time <= to) list.Add(m);
                        }
                    }
                }
                catch (Exception ex) { LastError = ex.Message; }
            }
            list.Sort((a, b) => a.Time.CompareTo(b.Time));
            if (list.Count > maxPoints && maxPoints >= 2)
            {
                var thin = new List<MemorySample>(maxPoints);
                for (int i = 0; i < maxPoints; i++) thin.Add(list[(int)((long)i * (list.Count - 1) / (maxPoints - 1))]);
                list = thin;
            }
            return list;
        }

        // 보관 기간이 지난 파일을 지운다 (mem-YYYYMMDD.csv 형식만). 지운 개수.
        public int Prune(DateTime now)
        {
            int removed = 0;
            if (!Directory.Exists(Folder)) return 0;
            DateTime keepFrom = now.Date.AddDays(-(RetentionDays - 1));
            try
            {
                foreach (var f in Directory.GetFiles(Folder, "mem-*.csv"))
                {
                    DateTime day;
                    string name = Path.GetFileNameWithoutExtension(f);
                    if (name.Length != 12 || !DateTime.TryParseExact(name.Substring(4), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day)) continue;
                    if (day >= keepFrom) continue;
                    try { File.Delete(f); removed++; } catch (Exception ex) { LastError = ex.Message; }
                }
            }
            catch (Exception ex) { LastError = ex.Message; }
            return removed;
        }

        // from~to 기록을 사람이 읽기 좋은 CSV(GB 단위, 엑셀용 BOM 포함)로 저장한다. 내보낸 줄 수, 실패하면 -1.
        public int Export(DateTime from, DateTime to, string destination, out string error)
        {
            error = null;
            try
            {
                var rows = Load(from, to);
                var sb = new StringBuilder("시각,RAM 사용(GB),RAM 전체(GB),커밋(GB),커밋 한도(GB),논페이지드 풀(MB),페이지드 풀(MB),출처 불명 커밋(GB),좀비 프로세스\r\n");
                var c = CultureInfo.InvariantCulture;
                Func<long, string> gb = b => (b / 1073741824.0).ToString("0.00", c);
                Func<long, string> mb = b => (b / 1048576.0).ToString("0", c);
                foreach (var m in rows)
                    sb.Append(m.Time.ToString("yyyy-MM-dd HH:mm:ss", c)).Append(',').Append(gb(m.PhysUsed)).Append(',').Append(gb(m.PhysTotal)).Append(',')
                      .Append(gb(m.CommitTotal)).Append(',').Append(gb(m.CommitLimit)).Append(',').Append(mb(m.KernelNonpaged)).Append(',').Append(mb(m.KernelPaged)).Append(',')
                      .Append(gb(m.UnknownCommit)).Append(',').Append(m.Zombies < 0 ? "" : m.Zombies.ToString(c)).Append("\r\n");
                File.WriteAllText(destination, sb.ToString(), new UTF8Encoding(true));
                return rows.Count;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return -1;
            }
        }
    }
}
