using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace MemDoctor
{
    // 화면 상태를 기억하는 설정 저장소. %APPDATA%\MemDoctor\settings.ini에 "키=값" 줄로 저장한다.
    // 파일이 없거나 깨져도 예외를 던지지 않고 기본값을 쓴다. 저장은 임시 파일에 쓴 뒤 교체해서 중간에 꺼져도 깨지지 않는다.
    // UI 스레드에서만 쓰는 것을 전제로 한다 (잠금 없음).
    class AppSettings
    {
        public const int MaxValueLength = 4096;
        readonly Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.Ordinal);
        public readonly string FilePath;
        public string LoadError { get; private set; } // null이면 정상 (파일 없음도 정상)
        public bool Dirty { get; private set; }

        public AppSettings(string filePath) { FilePath = filePath; }

        public static string DefaultPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MemDoctor", "settings.ini"); }
        }

        // 메모리 전용 (스크린숏 모드, 테스트). Save()는 아무것도 하지 않는다.
        public static AppSettings InMemory() { return new AppSettings(null); }

        public static AppSettings Load(string filePath)
        {
            var s = new AppSettings(filePath);
            if (filePath == null) return s;
            try
            {
                if (!File.Exists(filePath)) return s;
                foreach (string line in File.ReadAllLines(filePath, Encoding.UTF8))
                {
                    if (line.Length == 0 || line[0] == '#') continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim();
                    if (!ValidKey(key)) continue;
                    s.values[key] = Unescape(line.Substring(eq + 1));
                }
            }
            catch (Exception ex)
            {
                s.values.Clear();
                s.LoadError = ex.Message;
            }
            return s;
        }

        public bool Save() { string error; return Save(out error); }

        public bool Save(out string error)
        {
            error = null;
            if (FilePath == null) { Dirty = false; return true; }
            string tmp = FilePath + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                var sb = new StringBuilder("# 메모리 닥터 설정 (자동 생성)\r\n");
                foreach (var kv in values.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                    sb.Append(kv.Key).Append('=').Append(Escape(kv.Value)).Append("\r\n");
                File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
                if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null);
                else File.Move(tmp, FilePath);
                Dirty = false;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                return false;
            }
        }

        // 키는 영문·숫자·점·밑줄·하이픈만 (예: "procs.sortColumn")
        public static bool ValidKey(string key)
        {
            if (string.IsNullOrEmpty(key) || key.Length > 100) return false;
            foreach (char c in key)
                if (!(c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z' || c >= '0' && c <= '9' || c == '.' || c == '_' || c == '-')) return false;
            return true;
        }

        public bool Has(string key) { return values.ContainsKey(key); }

        public string GetString(string key, string fallback)
        {
            string v;
            return values.TryGetValue(key, out v) ? v : fallback;
        }

        public int GetInt(string key, int fallback, int min = int.MinValue, int max = int.MaxValue)
        {
            int v;
            if (!int.TryParse(GetString(key, null), NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) return fallback;
            return v < min || v > max ? fallback : v;
        }

        // allowed 중 하나일 때만 받아들인다 (예: 새로고침 주기 1·2·3·5·10초)
        public int GetChoice(string key, int fallback, params int[] allowed)
        {
            int v = GetInt(key, fallback);
            return allowed.Contains(v) ? v : fallback;
        }

        public bool GetBool(string key, bool fallback)
        {
            string v = GetString(key, null);
            if (v == "1" || v == "true") return true;
            if (v == "0" || v == "false") return false;
            return fallback;
        }

        public void Set(string key, string value)
        {
            if (!ValidKey(key)) throw new ArgumentException("설정 키 형식이 잘못됐습니다: " + key);
            if (value == null) { if (values.Remove(key)) Dirty = true; return; }
            if (value.Length > MaxValueLength) value = value.Substring(0, MaxValueLength);
            string old;
            if (values.TryGetValue(key, out old) && old == value) return;
            values[key] = value;
            Dirty = true;
        }
        public void Set(string key, int value) { Set(key, value.ToString(CultureInfo.InvariantCulture)); }
        public void Set(string key, bool value) { Set(key, value ? "1" : "0"); }
        public void Remove(string key) { Set(key, (string)null); }

        // ── 창 위치 ──

        public void SetWindow(Rectangle normalBounds, bool maximized)
        {
            Set(SettingKeys.WindowBounds, string.Join(",", new[] { normalBounds.X, normalBounds.Y, normalBounds.Width, normalBounds.Height }.Select(i => i.ToString(CultureInfo.InvariantCulture))));
            Set(SettingKeys.WindowMaximized, maximized);
        }

        // 저장된 창 위치를 현재 모니터 배치에 맞춘다. 모니터가 빠져서 화면 밖이 되면 null (기본 위치 사용).
        public Rectangle? GetWindow(Rectangle[] workAreas, Size minimum)
        {
            var parts = GetString(SettingKeys.WindowBounds, "").Split(',');
            int[] n = new int[4];
            if (parts.Length != 4) return null;
            for (int i = 0; i < 4; i++)
                if (!int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out n[i])) return null;
            return FitToScreens(new Rectangle(n[0], n[1], n[2], n[3]), workAreas, minimum);
        }

        public static Rectangle? FitToScreens(Rectangle r, Rectangle[] workAreas, Size minimum)
        {
            if (workAreas == null || workAreas.Length == 0 || r.Width <= 0 || r.Height <= 0) return null;
            // 제목 표시줄 부분(위쪽 40px)이 어느 화면에든 충분히 보이는지로 판단한다.
            var title = new Rectangle(r.X, r.Y, r.Width, Math.Min(40, r.Height));
            Rectangle best = Rectangle.Empty; long bestArea = 0;
            foreach (var wa in workAreas)
            {
                var inter = Rectangle.Intersect(title, wa);
                long area = (long)inter.Width * inter.Height;
                if (area > bestArea) { bestArea = area; best = wa; }
            }
            if (bestArea == 0 || bestArea < Math.Min(100L * 20, (long)title.Width * title.Height)) return null;
            int w = Math.Min(Math.Max(r.Width, minimum.Width), best.Width);
            int h = Math.Min(Math.Max(r.Height, minimum.Height), best.Height);
            int x = Math.Max(best.Left, Math.Min(r.X, best.Right - w));
            int y = Math.Max(best.Top, Math.Min(r.Y, best.Bottom - h));
            return new Rectangle(x, y, w, h);
        }

        static string Escape(string v)
        {
            var sb = new StringBuilder(v.Length);
            foreach (char c in v)
            {
                if (c == '\\') sb.Append("\\\\");
                else if (c == '\n') sb.Append("\\n");
                else if (c == '\r') sb.Append("\\r");
                else sb.Append(c);
            }
            return sb.ToString();
        }

        static string Unescape(string v)
        {
            var sb = new StringBuilder(v.Length);
            for (int i = 0; i < v.Length; i++)
            {
                if (v[i] == '\\' && i + 1 < v.Length)
                {
                    char n = v[++i];
                    sb.Append(n == 'n' ? '\n' : n == 'r' ? '\r' : n);
                }
                else sb.Append(v[i]);
            }
            return sb.ToString();
        }
    }

    // 프론트엔드가 쓰는 설정 키. 새 키가 필요하면 여기에 추가한다 (형식: 영문·숫자·점·밑줄·하이픈).
    static class SettingKeys
    {
        public const string WindowBounds = "window.bounds";         // "x,y,w,h" (최대화 전 일반 크기)
        public const string WindowMaximized = "window.maximized";   // bool
        public const string Section = "nav.section";                // 마지막으로 연 화면 ID (NavSections)
        public const string AutoRefresh = "refresh.auto";           // bool, 기본 true
        public const string RefreshSeconds = "refresh.seconds";     // 1·2·3·5·10, 기본 3
        public const string ProcIndividual = "procs.individual";    // bool
        public const string ProcSortColumn = "procs.sortColumn";    // int
        public const string ProcSortDesc = "procs.sortDesc";        // bool
        public const string PoolSortColumn = "pool.sortColumn";
        public const string PoolSortDesc = "pool.sortDesc";
        public const string SidebarCollapsed = "nav.collapsed";     // bool
        public const string Theme = "ui.theme";                     // "system"(기본) 또는 ThemePalettes.Ids — ThemePalettes.Normalize/Resolve
        public const string TrayCloseToTray = "tray.closeToTray";   // bool, 기본 false: X를 누르면 종료 대신 트레이로
        public const string TrayMinimizeToTray = "tray.minimizeToTray"; // bool, 기본 false: 최소화하면 작업 표시줄 대신 트레이로
        public const string AlertsEnabled = "alerts.enabled";       // bool, 기본 true
        public const string AlertCommitPercent = "alerts.commitPercent"; // 50~99, 기본 90
        public const string AlertRamPercent = "alerts.ramPercent";  // 50~99, 기본 95
        public const string AlertCriticalFindings = "alerts.criticalFindings"; // bool, 기본 true
        public const string HistoryEnabled = "history.enabled";     // bool, 기본 true
        public const string HistoryRetentionDays = "history.retentionDays"; // 1~90, 기본 7
        public const string PresetGame = "presets.game";            // "게임 전 정리" 실행 파일 이름들, '|'로 구분 (KillPresets)
        public const string ReportMaskUser = "report.maskUser";     // bool, 기본 true: 보고서에서 사용자 이름·PC 이름 가리기
        public const string UpdateAutoCheck = "update.autoCheck";   // bool, 기본 true: GitHub 릴리스에서 새 버전 자동 확인 (AppUpdater)
        public static readonly int[] RefreshChoices = { 1, 2, 3, 5, 10 };
    }

    // 사이드바 화면 ID. 설정에 저장되므로 이름을 바꾸지 말 것 (모르는 값은 Home으로 대체).
    static class NavSections
    {
        public const string Home = "home";
        public const string Memory = "memory";          // 메모리 구성 (도넛 2개)
        public const string Processes = "processes";
        public const string Zombies = "zombies";
        public const string KernelPool = "pool";
        public const string Cpu = "cpu";
        public const string Gpu = "gpu";
        public const string Network = "network";
        public const string Storage = "storage";
        public const string MemoryCleanup = "cleanup.memory";
        public const string StorageCleanup = "cleanup.storage";
        public static readonly string[] All = { Home, Memory, Processes, Zombies, KernelPool, Cpu, Gpu, Network, Storage, MemoryCleanup, StorageCleanup };
        public static string Normalize(string id) { return All.Contains(id) ? id : Home; }
    }
}
