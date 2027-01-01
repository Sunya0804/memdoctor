using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace MemDoctor
{
    class HistoryDay
    {
        public DateTime Day;
        public long CommitPeak, RamPeak, UnknownChange;
        public int ZombiePeak = -1;        // -1 = 그날 검사하지 않음
    }

    // 기록 화면에 필요한 요약. 저장소 파일을 읽으므로 백그라운드에서 만든다.
    class HistoryReport
    {
        public const long NoticeGrowthPerDay = 512L << 20;
        public List<HistoryDay> Days = new List<HistoryDay>();
        public double GrowthPerDay; public TimeSpan GrowthSpan;   // 출처 불명 메모리가 꾸준히 늘 때만 0보다 크다
        public int Files, RetentionDays; public long Bytes; public TimeSpan Interval; public string Error;

        public static HistoryReport Read(HistoryStore store, DateTime now)
        {
            var week = store.Load(now.AddDays(-7), now); var r = new HistoryReport { Days = DaysOf(week), RetentionDays = store.RetentionDays, Interval = store.Interval, Error = store.LastError };
            r.GrowthPerDay = Growth(week, out r.GrowthSpan);
            try { if (Directory.Exists(store.Folder)) foreach (var f in new DirectoryInfo(store.Folder).GetFiles("mem-*.csv")) { r.Files++; r.Bytes += f.Length; } }
            catch (Exception ex) { r.Error = ex.Message; }
            return r;
        }
        // 새 날짜부터. 변화는 그날 첫 기록과 마지막 기록의 차이다.
        public static List<HistoryDay> DaysOf(List<MemorySample> samples)
        {
            return samples.GroupBy(s => s.Time.Date).OrderByDescending(g => g.Key).Select(g => new HistoryDay { Day = g.Key, CommitPeak = g.Max(s => s.CommitTotal), RamPeak = g.Max(s => s.PhysUsed), UnknownChange = g.Last().UnknownCommit - g.First().UnknownCommit, ZombiePeak = g.Max(s => s.Zombies) }).ToList();
        }
        // 끊기지 않은 마지막 구간이 6시간을 넘고 직선에 가깝게 늘 때만 하루치 증가량을 돌려준다. 아니면 0.
        public static double Growth(List<MemorySample> samples, out TimeSpan span)
        {
            span = TimeSpan.Zero; int start = samples.Count - 1; while (start > 0 && (samples[start].Time - samples[start - 1].Time).TotalMinutes <= 10) start--;
            if (start < 0 || samples[samples.Count - 1].Time - samples[start].Time < TimeSpan.FromHours(6)) return 0;
            double perHour, fit; SeriesTracker.Regress(samples.Skip(start).Select(s => new SeriesPoint { Time = s.Time, Value = s.UnknownCommit }).ToList(), out perHour, out fit);
            if (fit < 0.7 || perHour * 24 < NoticeGrowthPerDay) return 0;
            span = samples[samples.Count - 1].Time - samples[start].Time; return perHour * 24;
        }
    }
}
