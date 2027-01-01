using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Xml;
using Microsoft.Win32;

namespace MemDoctor
{
    // ── 시작 프로그램 관리 ──
    // 작업 관리자의 "시작 앱"과 같은 방식으로 켜고 끈다: 실행 항목 자체는 지우지 않고
    // Explorer\StartupApproved 아래에 사용 안 함 표시만 한다. 그래서 언제든 다시 켤 수 있다.

    class StartupItem
    {
        public string Id = "";          // 원본 + 이름. 켜기/끄기에 그대로 넘긴다.
        public string Name = "";        // 레지스트리 값 이름 또는 바로 가기 파일 이름
        public string Command = "";     // 실행 명령 (바로 가기는 .lnk 경로)
        public string ExePath;          // 명령에서 뽑은 실행 파일 경로 (아이콘·제조사 표시용). 못 뽑으면 null
        public string Source = "";      // "레지스트리 (현재 사용자)" / "레지스트리 (모든 사용자)" / "레지스트리 (모든 사용자, 32비트)" / "시작프로그램 폴더 (현재 사용자)" / "시작프로그램 폴더 (모든 사용자)"
        public string Location = "";    // 레지스트리 키 또는 파일 경로 (안내·"위치 열기"용)
        public bool Enabled = true;
        public DateTime? DisabledAt;    // 끈 시각 (작업 관리자가 기록한 값 포함)
        public bool NeedsAdmin;         // 모든 사용자 항목: 켜고 끄려면 관리자 권한 필요
        public string Publisher = "";   // 실행 파일의 제조사 (모르면 "")
        public bool FileMissing;        // 실행 파일이 없음 (지워진 프로그램의 흔적)
    }

    class StartupManager
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string Run32Key = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
        const string ApprovedRoot = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved";

        // 테스트에서 실제 레지스트리·폴더 대신 다른 위치를 쓰도록 바꿀 수 있다.
        internal RegistryKey UserHive = Registry.CurrentUser, MachineHive = Registry.LocalMachine;
        internal string UserRun = RunKey, MachineRun = RunKey, MachineRun32 = Run32Key;
        internal string UserApproved = ApprovedRoot, MachineApproved = ApprovedRoot;
        internal string UserStartupFolder = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
        internal string CommonStartupFolder = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup);
        internal Func<bool> IsAdmin = () => AppElevation.IsAdmin;
        // 작업 스케줄러 전체 목록 XML (schtasks /Query /XML ONE). 테스트에서 바꿔 끼운다. null이면 작업은 목록에서 빠진다.
        internal Func<string> TaskXml = () =>
        {
            var r = AppAutostart.RunSchtasks(new[] { "/Query", "/XML", "ONE" });
            return r.Item1 == 0 ? r.Item2 : null;
        };
        const string TaskNs = "http://schemas.microsoft.com/windows/2004/02/mit/task";

        sealed class Src
        {
            public string Kind, Label; public bool Machine; public bool Folder; public string RunPath, FolderPath, ApprovedSub;
        }

        List<Src> Sources()
        {
            return new List<Src>
            {
                new Src { Kind = "hkcu", Label = "레지스트리 (현재 사용자)", RunPath = UserRun, ApprovedSub = "Run" },
                new Src { Kind = "hklm", Label = "레지스트리 (모든 사용자)", Machine = true, RunPath = MachineRun, ApprovedSub = "Run" },
                new Src { Kind = "hklm32", Label = "레지스트리 (모든 사용자, 32비트)", Machine = true, RunPath = MachineRun32, ApprovedSub = "Run32" },
                new Src { Kind = "folder", Label = "시작프로그램 폴더 (현재 사용자)", Folder = true, FolderPath = UserStartupFolder, ApprovedSub = "StartupFolder" },
                new Src { Kind = "commonfolder", Label = "시작프로그램 폴더 (모든 사용자)", Machine = true, Folder = true, FolderPath = CommonStartupFolder, ApprovedSub = "StartupFolder" },
            };
        }

        RegistryKey Hive(Src s) { return s.Machine ? MachineHive : UserHive; }
        string ApprovedPath(Src s) { return (s.Machine ? MachineApproved : UserApproved) + "\\" + s.ApprovedSub; }

        // 읽기만 한다. 빠르지만(수십 ms) 제조사 조회 때문에 백그라운드에서 부르는 것을 권장.
        public List<StartupItem> List()
        {
            var list = new List<StartupItem>();
            foreach (var s in Sources())
            {
                try
                {
                    var entries = new List<KeyValuePair<string, string>>();
                    if (s.Folder)
                    {
                        if (string.IsNullOrEmpty(s.FolderPath) || !Directory.Exists(s.FolderPath)) continue;
                        foreach (var f in Directory.GetFiles(s.FolderPath))
                        {
                            string n = Path.GetFileName(f);
                            if (n.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                            entries.Add(new KeyValuePair<string, string>(n, f));
                        }
                    }
                    else
                    {
                        using (var k = Hive(s).OpenSubKey(s.RunPath))
                        {
                            if (k == null) continue;
                            foreach (var n in k.GetValueNames())
                            {
                                if (n.Length == 0) continue;
                                entries.Add(new KeyValuePair<string, string>(n, Convert.ToString(k.GetValue(n, "", RegistryValueOptions.None))));
                            }
                        }
                    }
                    using (var approved = Hive(s).OpenSubKey(ApprovedPath(s)))
                        foreach (var e in entries)
                        {
                            var item = new StartupItem
                            {
                                Id = s.Kind + "|" + e.Key,
                                Name = s.Folder ? Path.GetFileNameWithoutExtension(e.Key) : e.Key,
                                Command = e.Value,
                                Source = s.Label,
                                Location = s.Folder ? e.Value : (s.Machine ? "HKLM\\" : "HKCU\\") + s.RunPath,
                                NeedsAdmin = s.Machine
                            };
                            byte[] state = approved == null ? null : approved.GetValue(e.Key) as byte[];
                            DateTime? at;
                            item.Enabled = ParseApproved(state, out at);
                            item.DisabledAt = item.Enabled ? null : at;
                            item.ExePath = s.Folder ? e.Value : ExtractExe(e.Value);
                            if (!s.Folder && item.ExePath != null && Path.IsPathRooted(item.ExePath)) item.FileMissing = !File.Exists(item.ExePath);
                            if (item.ExePath != null && File.Exists(item.ExePath) && !s.Folder)
                                try { item.Publisher = FileVersionInfo.GetVersionInfo(item.ExePath).CompanyName ?? ""; } catch { }
                            list.Add(item);
                        }
                }
                catch (SecurityException) { }
                catch (UnauthorizedAccessException) { }
                catch (IOException) { }
            }
            try { list.AddRange(ListTasks()); } catch { }
            return list;
        }

        // 로그온·부팅 시 실행되는 작업 스케줄러 작업 (\Microsoft\ 아래 Windows 기본 작업은 제외)
        internal List<StartupItem> ListTasks()
        {
            var list = new List<StartupItem>();
            string xml = TaskXml == null ? null : TaskXml();
            if (string.IsNullOrEmpty(xml)) return list;
            int start = xml.IndexOf('<');
            if (start < 0) return list;
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreWhitespace = true };
            try { ParseTasks(xml.Substring(start), settings, list); }
            catch (XmlException) { } // 깨진 출력: 그때까지 읽은 항목만
            return list;
        }

        void ParseTasks(string xml, XmlReaderSettings settings, List<StartupItem> list)
        {
            string path = null;
            string me = Environment.UserName, domainMe = Environment.UserDomainName + "\\" + Environment.UserName, mySid = "";
            try { using (var id = System.Security.Principal.WindowsIdentity.GetCurrent()) mySid = id.User == null ? "" : id.User.Value; } catch { }
            using (var reader = XmlReader.Create(new StringReader(xml), settings))
            {
                reader.Read();
                while (!reader.EOF)
                {
                    if (reader.NodeType == XmlNodeType.Comment) { path = reader.Value.Trim(); reader.Read(); continue; }
                    if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "Task") { reader.Read(); continue; }
                    // 작업 하나를 읽어 처리한 다음에야 다음 노드로 넘어간다 (뒤가 깨져 있어도 이 작업은 남도록)
                    var doc = new XmlDocument { XmlResolver = null };
                    using (var sub = reader.ReadSubtree()) doc.Load(sub);
                    string taskPath = path; path = null;
                    var item = TaskItem(doc, taskPath, me, domainMe, mySid);
                    if (item != null) list.Add(item);
                    reader.Read();
                }
            }
        }

        static StartupItem TaskItem(XmlDocument doc, string taskPath, string me, string domainMe, string mySid)
        {
            if (string.IsNullOrEmpty(taskPath) || taskPath.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase)) return null;
            var ns = new XmlNamespaceManager(doc.NameTable);
            ns.AddNamespace("t", TaskNs);
            bool logon = doc.SelectSingleNode("//t:Triggers/t:LogonTrigger", ns) != null;
            bool boot = doc.SelectSingleNode("//t:Triggers/t:BootTrigger", ns) != null;
            var cmd = doc.SelectSingleNode("//t:Actions/t:Exec/t:Command", ns);
            if ((!logon && !boot) || cmd == null) return null;
            var args = doc.SelectSingleNode("//t:Actions/t:Exec/t:Arguments", ns);
            var enabled = doc.SelectSingleNode("//t:Settings/t:Enabled", ns);
            var runLevel = doc.SelectSingleNode("//t:Principals/t:Principal/t:RunLevel", ns);
            var userId = doc.SelectSingleNode("//t:Principals/t:Principal/t:UserId", ns);
            string user = userId == null ? "" : userId.InnerText.Trim();
            bool mine = user.Length > 0 && (user.Equals(me, StringComparison.OrdinalIgnoreCase) || user.Equals(domainMe, StringComparison.OrdinalIgnoreCase) || user.Equals(mySid, StringComparison.OrdinalIgnoreCase));
            string exe = Environment.ExpandEnvironmentVariables(cmd.InnerText.Trim().Trim('"'));
            var item = new StartupItem
            {
                Id = "task|" + taskPath,
                Name = taskPath.Substring(taskPath.LastIndexOf('\\') + 1),
                Command = (cmd.InnerText.Trim() + (args == null ? "" : " " + args.InnerText.Trim())).Trim(),
                ExePath = exe,
                Source = logon ? "작업 스케줄러 (로그온 시)" : "작업 스케줄러 (부팅 시)",
                Location = taskPath,
                Enabled = enabled == null || enabled.InnerText.Trim() != "false",
                NeedsAdmin = !mine || (runLevel != null && runLevel.InnerText.Trim() == "HighestAvailable")
            };
            if (Path.IsPathRooted(exe))
            {
                item.FileMissing = !File.Exists(exe);
                if (!item.FileMissing) try { item.Publisher = FileVersionInfo.GetVersionInfo(exe).CompanyName ?? ""; } catch { }
            }
            return item;
        }

        // 켜기/끄기. 실패하면 false와 이유. 모든 사용자 항목은 관리자 권한이 필요하다.
        public bool SetEnabled(string id, bool enabled, out string error)
        {
            error = null;
            if (id != null && id.StartsWith("task|", StringComparison.Ordinal)) return SetTaskEnabled(id, enabled, out error);
            int bar = id == null ? -1 : id.IndexOf('|');
            var s = bar <= 0 ? null : Sources().FirstOrDefault(x => x.Kind == id.Substring(0, bar));
            if (s == null) { error = "알 수 없는 시작 항목입니다."; return false; }
            string name = id.Substring(bar + 1);
            if (s.Machine && !IsAdmin()) { error = "모든 사용자 항목은 관리자 권한으로 실행해야 바꿀 수 있습니다."; return false; }
            if (!List().Any(i => i.Id == id)) { error = "시작 항목을 찾지 못했습니다. 이미 삭제됐을 수 있습니다."; return false; }
            try
            {
                using (var k = Hive(s).CreateSubKey(ApprovedPath(s)))
                    k.SetValue(name, MakeApproved(enabled, DateTime.Now), RegistryValueKind.Binary);
                return true;
            }
            catch (Exception ex)
            {
                error = ex is UnauthorizedAccessException || ex is SecurityException ? "권한이 없어 바꾸지 못했습니다." : ex.Message;
                return false;
            }
        }

        bool SetTaskEnabled(string id, bool enabled, out string error)
        {
            error = null;
            var item = ListTasks().FirstOrDefault(i => i.Id == id);
            if (item == null) { error = "작업을 찾지 못했습니다. 이미 삭제됐을 수 있습니다."; return false; }
            if (item.NeedsAdmin && !IsAdmin()) { error = "이 작업은 관리자 권한으로 실행해야 바꿀 수 있습니다."; return false; }
            try
            {
                var r = AppAutostart.RunSchtasks(new[] { "/Change", "/TN", item.Location, enabled ? "/ENABLE" : "/DISABLE" });
                if (r.Item1 == 0) return true;
                error = r.Item2.Trim().Length > 0 ? r.Item2.Trim() : "schtasks 종료 코드 " + r.Item1;
                return false;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        // StartupApproved 값: 12바이트. 첫 바이트가 짝수(02, 06)면 켜짐, 홀수(03, 07)면 꺼짐. 4~11바이트는 끈 시각(FILETIME).
        internal static bool ParseApproved(byte[] v, out DateTime? disabledAt)
        {
            disabledAt = null;
            if (v == null || v.Length == 0) return true;
            bool enabled = (v[0] & 1) == 0;
            if (!enabled && v.Length >= 12)
            {
                long ft = BitConverter.ToInt64(v, 4);
                if (ft > 0) try { disabledAt = DateTime.FromFileTime(ft); } catch { }
            }
            return enabled;
        }

        internal static byte[] MakeApproved(bool enabled, DateTime when)
        {
            var v = new byte[12];
            v[0] = (byte)(enabled ? 2 : 3);
            if (!enabled) Array.Copy(BitConverter.GetBytes(when.ToFileTime()), 0, v, 4, 8);
            return v;
        }

        // "C:\a b\x.exe" --flag  /  C:\x\y.exe -min  /  rundll32.exe a.dll,Entry  →  실행 파일 경로
        internal static string ExtractExe(string command)
        {
            if (string.IsNullOrWhiteSpace(command)) return null;
            string c = Environment.ExpandEnvironmentVariables(command.Trim());
            if (c.StartsWith("\""))
            {
                int end = c.IndexOf('"', 1);
                return end > 1 ? c.Substring(1, end - 1) : null;
            }
            int exe = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exe > 0) return c.Substring(0, exe + 4);
            int space = c.IndexOf(' ');
            return space > 0 ? c.Substring(0, space) : c;
        }
    }

    // ── 메모리 닥터 자체의 Windows 시작 시 실행 ──
    // dist\MemDoctor.exe는 관리자 권한을 요구하므로 Run 레지스트리로는 시작할 때마다 UAC 창이 뜬다.
    // 그래서 작업 스케줄러에 "로그온 시, 가장 높은 권한으로" 작업을 만든다 (만들 때 관리자 권한 필요).
    static class AppAutostart
    {
        public const string TaskName = "MemDoctor";
        public const string TrayArgument = "--tray";
        const string ProductFolder = "MemDoctor", ExeName = "MemDoctor.exe";

        internal static Func<string[], Tuple<int, string>> RunSchtasks = args =>
        {
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), AppElevation.JoinArguments(args))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                // schtasks는 콘솔 코드 페이지(한국어 Windows는 949)로 출력한다. 사용자 폴더 이름이 한글이면 경로가 깨지지 않도록 맞춘다.
                StandardOutputEncoding = OemEncoding(), StandardErrorEncoding = OemEncoding()
            };
            using (var p = Process.Start(psi))
            {
                var errTask = p.StandardError.ReadToEndAsync();
                string output = p.StandardOutput.ReadToEnd();
                if (!p.WaitForExit(15000)) { try { p.Kill(); } catch { } return Tuple.Create(-1, "시간 초과"); }
                return Tuple.Create(p.ExitCode, output + errTask.Result);
            }
        };

        // 테스트에서 실제 Program Files, 실행 파일, 관리자 권한 대신 다른 값을 쓰도록 바꿀 수 있다.
        internal static Func<bool> IsAdmin = () => AppElevation.IsAdmin;
        internal static Func<string> SelfPath = () =>
        {
            using (var self = Process.GetCurrentProcess()) return self.MainModule.FileName;
        };
        internal static Func<string> ProgramFiles = () => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        internal static Func<string, Version> ReadVersion = path =>
        {
            try { return AppUpdater.ParseVersion(FileVersionInfo.GetVersionInfo(path).FileVersion); }
            catch { return null; }
        };

        static Encoding OemEncoding()
        {
            try { return Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage); }
            catch { return Encoding.Default; }
        }

        public class Status
        {
            public bool Registered;     // 작업이 있음
            public bool Enabled;        // 작업이 켜져 있음
            public bool PointsToThisExe;// 지금 실행 중인 exe를 가리킴
            public bool SafePath;       // Program Files 아래 exe를 가리킴 (사본으로 등록된 정상 상태)
            public string Command = ""; // 작업에 등록된 실행 파일
            public string Error;        // 상태를 읽지 못한 이유
        }

        // Program Files 폴더 안의 절대 경로인지. 'C:\Program Files Fake'나 ..로 벗어나는 경로와 상대 경로는 아니다.
        internal static bool IsUnderProgramFiles(string path, string programFiles)
        {
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(programFiles)) return false;
            try
            {
                if (!Path.IsPathRooted(path) || !Path.IsPathRooted(programFiles)) return false;
                string root = Path.GetFullPath(programFiles).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (root.Length == 0) return false;
                string full = Path.GetFullPath(path);
                foreach (var part in full.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                    if (part.EndsWith(" ", StringComparison.Ordinal) || part.EndsWith(".", StringComparison.Ordinal)) return false;
                return full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception) { return false; }
        }

        internal static bool SamePath(string a, string b)
        {
            if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
            try
            {
                return Path.IsPathRooted(a) && Path.IsPathRooted(b) &&
                    string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception) { return false; }
        }

        internal static string InstallPath(string programFiles)
        {
            return Path.Combine(programFiles, ProductFolder, ExeName);
        }

        // 지금 exe가 Program Files 아래면 그 경로를, 아니면 Program Files의 사본 경로를 등록 대상으로 고른다.
        internal static string TargetPath(string selfPath, string programFiles)
        {
            return IsUnderProgramFiles(selfPath, programFiles) ? Path.GetFullPath(selfPath) : InstallPath(programFiles);
        }

        // 지금 exe가 사본보다 높은 버전이거나 사본이 없으면 사본을 새로 만든다. 낮거나 같으면 그대로 둔다.
        internal static bool ShouldReplaceCopy(Version selfVersion, Version copyVersion)
        {
            return copyVersion == null || (selfVersion != null && selfVersion > copyVersion);
        }

        internal enum RepairAction { None, ReplaceCopy, Reregister }

        // 시작할 때 자동 시작 작업을 손볼지 판단한다. schtasks와 파일은 건드리지 않는다.
        internal static RepairAction DecideRepair(bool registered, bool enabled, string command, string selfPath, string programFiles, Version selfVersion, Version registeredVersion)
        {
            if (!registered || !enabled) return RepairAction.None;
            if (!IsUnderProgramFiles(command, programFiles)) return RepairAction.Reregister;
            if (SamePath(command, selfPath)) return RepairAction.None;
            if (ShouldReplaceCopy(selfVersion, registeredVersion)) return RepairAction.ReplaceCopy;
            return RepairAction.None;
        }

        // 읽기만 한다 (schtasks /Query, 약 0.1~0.5초). 백그라운드에서 부를 것.
        public static Status Query()
        {
            var st = new Status();
            try
            {
                var r = RunSchtasks(new[] { "/Query", "/TN", TaskName, "/XML" });
                if (r.Item1 != 0) return st; // 없음
                string xml = r.Item2;
                int start = xml.IndexOf('<');
                if (start < 0) { st.Error = "작업 정보를 해석하지 못했습니다."; return st; }
                var doc = new XmlDocument();
                doc.LoadXml(xml.Substring(start));
                var ns = new XmlNamespaceManager(doc.NameTable);
                ns.AddNamespace("t", "http://schemas.microsoft.com/windows/2004/02/mit/task");
                st.Registered = true;
                var enabled = doc.SelectSingleNode("//t:Settings/t:Enabled", ns);
                st.Enabled = enabled == null || enabled.InnerText.Trim() != "false";
                var cmd = doc.SelectSingleNode("//t:Actions/t:Exec/t:Command", ns);
                st.Command = cmd == null ? "" : cmd.InnerText.Trim().Trim('"');
                st.PointsToThisExe = SamePath(st.Command, SelfPath());
                st.SafePath = IsUnderProgramFiles(st.Command, ProgramFiles());
            }
            catch (Exception ex) { st.Error = ex.Message; }
            return st;
        }

        internal static string[] CreateArguments(string exe)
        {
            return new[] { "/Create", "/TN", TaskName, "/TR", "\"" + exe + "\" " + TrayArgument, "/SC", "ONLOGON", "/RL", "HIGHEST", "/DELAY", "0000:30", "/F" };
        }

        // 같은 폴더의 .new에 복사한 뒤 AppUpdater.Swap으로 바꾼다. 사본이 실행 중이어도 이름을 바꿔 교체할 수 있다.
        internal static bool CopyToInstall(string source, string target, out string error)
        {
            string fresh = target + ".new";
            try
            {
                string dir = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.Copy(source, fresh, true);
                if (File.Exists(target))
                {
                    if (!AppUpdater.Swap(target, fresh, out error))
                    {
                        try { File.Delete(fresh); } catch { }
                        return false;
                    }
                    try { File.Delete(target + ".old"); } catch { } // 실행 중인 사본이면 다음 시작 때 지운다
                }
                else File.Move(fresh, target);
                error = null;
                return true;
            }
            catch (Exception ex)
            {
                try { if (File.Exists(fresh)) File.Delete(fresh); } catch { }
                error = "Program Files에 복사하지 못했습니다: " + ex.Message;
                return false;
            }
        }

        // 시작할 때 한 번: 안전하지 않은 경로로 등록된 작업을 Program Files 사본으로 다시 등록한다.
        // 꺼 둔 작업은 켜지 않는다.
        internal static void Repair()
        {
            var st = Query();
            if (!st.Registered || st.Error != null || !st.Enabled) return;
            string self = SelfPath(), programFiles = ProgramFiles();
            Version selfVersion = ReadVersion(self);
            Version registeredVersion = IsUnderProgramFiles(st.Command, programFiles) ? ReadVersion(st.Command) : null;
            var action = DecideRepair(st.Registered, st.Enabled, st.Command, self, programFiles, selfVersion, registeredVersion);
            string error;
            if (action == RepairAction.Reregister)
            {
                string target = TargetPath(self, programFiles);
                if (!SamePath(target, self) && ShouldReplaceCopy(selfVersion, ReadVersion(target)) && !CopyToInstall(self, target, out error)) return;
                RunSchtasks(CreateArguments(target));
            }
            else if (action == RepairAction.ReplaceCopy) CopyToInstall(self, st.Command, out error);
        }

        // 관리자 권한으로 시작하면 백그라운드에서 한 번 위 방식을 다시 등록한다.
        public static void RepairOnStartup()
        {
            if (!IsAdmin()) return;
            System.Threading.Tasks.Task.Run(() => { try { Repair(); } catch { } });
        }

        // 켜기: 지금 exe가 Program Files 아래면 그대로, 아니면 사본으로 복사해 로그온 30초 뒤 트레이로 실행하는 작업을 만든다.
        // 끄기: 작업만 지우고 사본은 남긴다. 관리자 권한 필요.
        public static bool Set(bool enabled, out string error)
        {
            error = null;
            if (!IsAdmin()) { error = "Windows 시작 시 실행을 바꾸려면 관리자 권한으로 실행해야 합니다."; return false; }
            try
            {
                Tuple<int, string> r;
                if (enabled)
                {
                    string self = SelfPath(), target = TargetPath(self, ProgramFiles());
                    if (!SamePath(target, self) && ShouldReplaceCopy(ReadVersion(self), ReadVersion(target)) && !CopyToInstall(self, target, out error)) return false;
                    r = RunSchtasks(CreateArguments(target));
                }
                else
                {
                    if (!Query().Registered) return true;
                    r = RunSchtasks(new[] { "/Delete", "/TN", TaskName, "/F" });
                }
                if (r.Item1 == 0) return true;
                error = r.Item2.Trim().Length > 0 ? r.Item2.Trim() : "schtasks 종료 코드 " + r.Item1;
                return false;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }
    }
}
