using System;
using System.Collections.Generic;
using System.Linq;

namespace MemDoctor
{
    // 트레이 알림 한 건. 프론트엔드가 NotifyIcon 풍선(토스트)으로 보여 주고, 누르면 Action으로 이동한다.
    class AppAlert
    {
        public string Id = "";          // "commit", "ram", 또는 진단 항목 Id
        public FindingLevel Level;
        public string Title = "";
        public string Message = "";
        public FindingAction Action;
        public DateTime Time;
    }

    // 알림을 언제 띄울지 판정한다. 같은 문제로 계속 울리지 않도록
    // ① 조건이 Sustain 동안 이어져야 처음 알리고 ② 알린 뒤에는 조건이 풀렸다가(해제 기준) 다시 생기고 Cooldown이 지나야 다시 알린다.
    // UI 스레드에서 RefreshAll 성공 때마다 Evaluate를 부르는 것을 전제로 한다 (잠금 없음).
    class AlertMonitor
    {
        public bool Enabled = true;
        public int CommitPercent = 90;      // 커밋 사용률 경고 기준 (%)
        public int RamPercent = 95;         // RAM 사용률 경고 기준 (%)
        public bool CriticalFindings = true; // 진단의 위험(Critical) 항목도 알림 (커밋·RAM 제외: 위 기준으로 따로 판정)
        public TimeSpan Sustain = TimeSpan.FromSeconds(15);
        public TimeSpan Cooldown = TimeSpan.FromMinutes(30);
        public const int ReleaseMarginPercent = 5;  // 기준보다 이만큼 내려가야 "풀림"

        sealed class State { public DateTime? Since; public DateTime? LastFired; public bool Armed = true; }
        readonly Dictionary<string, State> states = new Dictionary<string, State>(StringComparer.Ordinal);

        // 알림을 띄우지 않을 진단 항목 (참고성·권한 안내)
        static readonly HashSet<string> SkipFindings = new HashSet<string>(StringComparer.Ordinal) { "commit", "ram", "admin", "devtools", "top", "collect" };

        public void ApplySettings(AppSettings s)
        {
            Enabled = s.GetBool(SettingKeys.AlertsEnabled, true);
            CommitPercent = s.GetInt(SettingKeys.AlertCommitPercent, 90, 50, 99);
            RamPercent = s.GetInt(SettingKeys.AlertRamPercent, 95, 50, 99);
            CriticalFindings = s.GetBool(SettingKeys.AlertCriticalFindings, true);
        }

        public List<AppAlert> Evaluate(Snapshot snap, DiagnosisResult diagnosis, DateTime now)
        {
            var fired = new List<AppAlert>();
            if (!Enabled || snap == null || !snap.PerfOk) return fired;

            double commit = MemoryMath.CommitRatio(snap) * 100, ram = MemoryMath.RamRatio(snap) * 100;
            Check("commit", commit >= CommitPercent, commit < CommitPercent - ReleaseMarginPercent, now, fired, () => new AppAlert
            {
                Level = commit >= 97 ? FindingLevel.Critical : FindingLevel.Warning,
                Title = "메모리 할당 " + commit.ToString("0") + "%, 메모리 부족 경고가 곧 뜰 수 있습니다",
                Message = "한도 " + Fmt.GB(snap.CommitLimit) + " 중 " + Fmt.GB(snap.CommitTotal) + " 사용 중입니다. 쓰지 않는 프로그램을 닫으세요.",
                Action = FindingAction.ShowProcesses
            });
            Check("ram", ram >= RamPercent, ram < RamPercent - ReleaseMarginPercent, now, fired, () => new AppAlert
            {
                Level = FindingLevel.Warning,
                Title = "RAM " + ram.ToString("0") + "% 사용 중",
                Message = "사용 가능한 RAM이 " + Fmt.GB(snap.PhysAvail) + "뿐입니다.",
                Action = FindingAction.ShowProcesses
            });

            if (CriticalFindings && diagnosis != null)
            {
                var critical = diagnosis.Findings.Where(f => f.Level == FindingLevel.Critical && !SkipFindings.Contains(f.Id)).ToList();
                // 추세 항목은 Warning이라도 누수 신호이므로 알린다.
                critical.AddRange(diagnosis.Findings.Where(f => f.Id.EndsWith(".trend", StringComparison.Ordinal) && f.Level < FindingLevel.Critical));
                var presentIds = new HashSet<string>(critical.Select(f => f.Id));
                foreach (var f in critical)
                {
                    var finding = f;
                    Check("f:" + f.Id, true, false, now, fired, () => new AppAlert
                    {
                        Level = finding.Level,
                        Title = finding.Title + (finding.Value.Length > 0 ? ", " + finding.Value : ""),
                        Message = finding.Detail,
                        Action = finding.Action
                    });
                }
                // 이번에 없어진 진단 항목은 풀림 처리
                foreach (var key in states.Keys.Where(k => k.StartsWith("f:", StringComparison.Ordinal) && !presentIds.Contains(k.Substring(2))).ToList())
                    Release(states[key]);
            }
            return fired;
        }

        void Check(string key, bool on, bool released, DateTime now, List<AppAlert> fired, Func<AppAlert> make)
        {
            State st;
            if (!states.TryGetValue(key, out st)) states[key] = st = new State();
            if (!on)
            {
                st.Since = null;
                if (released) Release(st);
                return;
            }
            if (st.Since == null) st.Since = now;
            if (!st.Armed) return;
            if (now - st.Since.Value < Sustain) return;
            if (st.LastFired.HasValue && now - st.LastFired.Value < Cooldown) return;
            var a = make();
            a.Id = key.StartsWith("f:", StringComparison.Ordinal) ? key.Substring(2) : key;
            a.Time = now;
            fired.Add(a);
            st.LastFired = now;
            st.Armed = false;
        }

        static void Release(State st) { st.Since = null; st.Armed = true; }

        // 사용자가 기준을 바꾸면 처음부터 다시 판정한다.
        public void Reset() { states.Clear(); }
    }
}
