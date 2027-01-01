using System;
using System.Collections.Generic;
using System.Linq;

namespace MemDoctor
{
    // "게임 전 정리" 프리셋: 미리 고른 백그라운드 프로그램(실행 파일 이름)을 한 번에 종료 대상으로 고른다.
    // 실제 종료는 프론트엔드의 확인 창 흐름(KillRows → Cleaner.Kill)으로만 한다.
    static class KillPresets
    {
        // 게임 실행에 필요한 런처(Steam, Epic, Battle.net, 넥슨·넷마블 런처 등)는 넣지 않는다. 종료하면 게임도 꺼질 수 있다.
        public static readonly KeyValuePair<string, string>[] Suggestions =
        {
            new KeyValuePair<string, string>("discord.exe", "Discord (게임 중 음성 채팅을 쓰면 빼세요)"),
            new KeyValuePair<string, string>("slack.exe", "Slack"),
            new KeyValuePair<string, string>("ms-teams.exe", "Teams"),
            new KeyValuePair<string, string>("teams.exe", "Teams (클래식)"),
            new KeyValuePair<string, string>("spotify.exe", "Spotify"),
            new KeyValuePair<string, string>("kakaotalk.exe", "카카오톡"),
            new KeyValuePair<string, string>("onedrive.exe", "OneDrive (동기화가 멈춥니다)"),
            new KeyValuePair<string, string>("nzxt cam.exe", "NZXT CAM (팬과 조명 제어가 멈출 수 있습니다)"),
            new KeyValuePair<string, string>("razerappengine.exe", "Razer 앱 엔진"),
            new KeyValuePair<string, string>("adobe desktop service.exe", "Adobe Desktop Service"),
            new KeyValuePair<string, string>("creative cloud.exe", "Adobe Creative Cloud"),
            new KeyValuePair<string, string>("notion.exe", "Notion"),
            new KeyValuePair<string, string>("code.exe", "VS Code (저장하지 않은 작업 확인)"),
            new KeyValuePair<string, string>("chrome.exe", "Chrome (열린 탭 확인)"),
            new KeyValuePair<string, string>("msedge.exe", "Edge (열린 탭 확인. 게임 오버레이나 위젯이 쓰기도 합니다)"),
        };

        // 설정의 프리셋 (소문자 실행 파일 이름). 설정이 없으면 빈 목록.
        public static List<string> Load(AppSettings s)
        {
            return Normalize(s.GetString(SettingKeys.PresetGame, "").Split('|'));
        }

        public static void Save(AppSettings s, IEnumerable<string> exes)
        {
            s.Set(SettingKeys.PresetGame, string.Join("|", Normalize(exes)));
        }

        internal static List<string> Normalize(IEnumerable<string> exes)
        {
            return exes.Select(e => (e ?? "").Trim().ToLowerInvariant()).Where(e => e.Length > 0 && e.IndexOf('|') < 0)
                       .Select(e => e.EndsWith(".exe") ? e : e + ".exe").Distinct().ToList();
        }

        // 지금 실행 중인 추천 항목 (프리셋 편집 화면의 체크 목록용). 메모리 큰 순.
        public static List<KeyValuePair<string, string>> RunningSuggestions(List<Row> groups)
        {
            var running = groups.Where(g => !g.Protected).GroupBy(g => g.Exe.ToLowerInvariant()).ToDictionary(g => g.Key, g => g.Sum(r => r.Commit));
            return Suggestions.Where(s => running.ContainsKey(s.Key)).OrderByDescending(s => running[s.Key]).ToList();
        }

        public class Plan
        {
            public List<Row> Targets = new List<Row>();      // 종료할 프로그램 묶음 (보호 항목 제외). KillRows에 그대로 넘긴다.
            public List<string> NotRunning = new List<string>(); // 프리셋에 있지만 지금 실행 중이 아님
            public List<string> Protected = new List<string>();  // 보호 항목이라 제외
            public long Commit { get { return Targets.Sum(t => t.Commit); } } // 종료하면 줄어들 것으로 예상되는 커밋
        }

        // 프리셋 이름과 지금 프로그램 묶음(Grouping.Groups)을 맞춘다. 같은 실행 파일이 여러 경로에 있으면 모두 포함.
        public static Plan Resolve(List<Row> groups, IEnumerable<string> preset)
        {
            var plan = new Plan();
            foreach (var exe in Normalize(preset))
            {
                var hits = groups.Where(g => g.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase)).ToList();
                if (hits.Count == 0) { plan.NotRunning.Add(exe); continue; }
                foreach (var h in hits)
                {
                    if (h.Protected || h.Targets.Count == 0) { if (!plan.Protected.Contains(exe)) plan.Protected.Add(exe); }
                    else plan.Targets.Add(h);
                }
            }
            return plan;
        }
    }
}
