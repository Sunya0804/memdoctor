using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;

namespace MemDoctor
{
    // 종료됐지만 누군가 참조를 놓지 않아 커널에 남아 있는 프로세스 (좀비).
    // 좀비는 PID를 계속 점유하므로 PID 범위를 훑으며 열어 보고 종료 여부로 판별한다.
    class ZombieReport
    {
        public int Count, LastMinute, MaxHandleCount;
        public string MaxHandleOwner;
        public DateTime Time = DateTime.Now;
        public DateTime? OldestExit;
        public List<KeyValuePair<string, int>> ByImage = new List<KeyValuePair<string, int>>();
        public List<ZombieParent> ByParent = new List<ZombieParent>();
        public double Seconds;

        // 검사 범위와 완전성 (결과를 어디까지 믿을 수 있는지)
        public int ScanPidStart = Zombies.FirstPid; // 검사한 첫 PID
        public int ScanPidEnd;                      // 검사한 마지막 PID (포함)
        public int PidsProbed;                      // OpenProcess를 시도한 PID 수
        public int AccessDenied;                    // 존재하지만 권한 부족으로 열지 못한 PID 수 (좀비 여부 판정에서 빠짐)
        public int HighestZombiePid;                // 발견한 좀비 중 가장 큰 PID (없으면 0)
        public bool HadSnapshot;                    // 프로세스 스냅샷을 받아 검사 범위를 정했는지
        public bool Complete;                       // 아래 IncompleteReasons가 하나도 없으면 true
        public List<string> IncompleteReasons = new List<string>();
    }

    class ZombieParent
    {
        public int Pid, Count, RecentCount;
        public string Image;
        public bool Running;
        // 지금 그 PID에 있는 프로세스가 좀비보다 늦게 생성됨 → PID가 재사용된 것이므로 Image/Running은 실제 부모가 아님 ("?" / false로 둠)
        public bool PidReused;
    }

    class SuspectDriver
    {
        public string Name, Company, Description, Path, Category;
        public int Priority;
    }

    static class Zombies
    {
        public const int FirstPid = 8;
        const int StillActive = 259;
        const uint QueryLimited = 0x1000, Synchronize = 0x100000;
        const int ErrorAccessDenied = 5;
        const int DefaultMaxPid = 2000000, PidMargin = 500000;
        // 범위 끝에서 이만큼 안쪽에 좀비가 있으면 범위 밖에도 있을 수 있다고 본다
        const int EdgeWindow = 100000;
        const int InfoBufSize = 4096;

        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr h, out int code);
        [DllImport("kernel32.dll")] static extern bool GetProcessTimes(IntPtr h, out long c, out long e, out long k, out long u);
        [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
        [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(IntPtr h, int cls, IntPtr buf, int len, out int ret);

        // 종료 여부를 판정한다. 프로세스 객체가 신호 상태면 종료된 것 (종료 코드가 우연히 259여도 정확).
        // SYNCHRONIZE 권한이 없어 대기에 실패하면 종료 코드로 대신 판단한다.
        static bool IsZombie(IntPtr h)
        {
            uint w = WaitForSingleObject(h, 0);
            if (w == 0) return true;
            if (w == 258) return false; // WAIT_TIMEOUT: 아직 실행 중
            int code;
            return GetExitCodeProcess(h, out code) && code != StillActive;
        }

        // 조회 권한 + SYNCHRONIZE로 열고, 권한 부족이면 조회 권한만으로 다시 연다. accessDenied는 끝내 열지 못한 이유가 권한 부족인지.
        static IntPtr Open(int pid, out bool accessDenied)
        {
            accessDenied = false;
            IntPtr h = OpenProcess(QueryLimited | Synchronize, false, pid);
            if (h != IntPtr.Zero) return h;
            if (Marshal.GetLastWin32Error() != ErrorAccessDenied) return IntPtr.Zero;
            h = OpenProcess(QueryLimited, false, pid);
            if (h == IntPtr.Zero) accessDenied = Marshal.GetLastWin32Error() == ErrorAccessDenied;
            return h;
        }

        static string ImagePath(IntPtr h, IntPtr buf)
        {
            int r;
            if (NtQueryInformationProcess(h, 27, buf, InfoBufSize, out r) != 0) return "?";
            string s = ReadUnicodeStringInBuffer(buf, InfoBufSize);
            if (s == null) return "?";
            int idx = s.IndexOf('\\', s.StartsWith(@"\Device\") ? 8 : 0);
            return s.StartsWith(@"\Device\") && idx > 0 ? "…" + s.Substring(idx) : s;
        }

        // 버퍼 맨 앞의 UNICODE_STRING(x64)을 읽는다. 문자열 포인터가 같은 버퍼 안을 가리킬 때만 읽고, 아니면 null.
        internal static string ReadUnicodeStringInBuffer(IntPtr buf, int bufLen)
        {
            if (bufLen < 16) return null;
            int len = (ushort)Marshal.ReadInt16(buf, 0);
            long p = Marshal.ReadIntPtr(buf, 8).ToInt64();
            long start = buf.ToInt64();
            if (p == 0 || len == 0 || len % 2 != 0) return null;
            if (p < start + 16 || p + len > start + bufLen) return null;
            return Marshal.PtrToStringUni(new IntPtr(p), len / 2);
        }

        static long ParentPid(IntPtr h, IntPtr buf)
        {
            int r;
            return NtQueryInformationProcess(h, 0, buf, 48, out r) == 0 ? Marshal.ReadInt64(buf, 40) : -1;
        }

        // 부모 PID에 지금 있는 프로세스가 자식(좀비)보다 늦게 생성됐다면 원래 부모가 아니다.
        internal static bool ParentPidReused(long parentCreateTime, long earliestChildCreateTime)
        {
            return earliestChildCreateTime > 0 && parentCreateTime > earliestChildCreateTime;
        }

        // 검사 범위: 기본 PID 2,000,000까지, 스냅샷의 최대 PID가 크면 그보다 500,000 더
        internal static int ScanEnd(Snapshot snap)
        {
            int maxLive = snap != null && snap.Procs.Count > 0 ? snap.Procs.Max(p => p.Pid) : 0;
            return (int)Math.Min(int.MaxValue - 4, Math.Max((long)DefaultMaxPid, (long)maxLive + PidMargin));
        }

        internal static void Finish(ZombieReport rep)
        {
            rep.IncompleteReasons.Clear();
            if (!rep.HadSnapshot)
                rep.IncompleteReasons.Add("프로세스 스냅샷 없이 기본 범위(PID " + rep.ScanPidEnd.ToString("N0") + ")까지만 검사함");
            if (rep.AccessDenied > 0)
                rep.IncompleteReasons.Add("권한 부족으로 열지 못한 PID " + rep.AccessDenied.ToString("N0") + "개는 판정하지 못함");
            if (rep.HighestZombiePid > 0 && rep.HighestZombiePid > rep.ScanPidEnd - EdgeWindow)
                rep.IncompleteReasons.Add("검사 범위 끝 근처(PID " + rep.HighestZombiePid.ToString("N0") + ")에서 좀비가 발견되어 범위 밖에도 있을 수 있음");
            rep.Complete = rep.IncompleteReasons.Count == 0;
        }

        public static ZombieReport Scan(Snapshot snap)
        {
            var sw = Stopwatch.StartNew();
            var rep = new ZombieReport();
            var byImage = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            // 부모 PID → [좀비 수, 최근 1분 수], 가장 이른 자식 생성 시각
            var byParent = new Dictionary<long, int[]>();
            var earliestChild = new Dictionary<long, long>();
            long recentCutoff = DateTime.Now.AddMinutes(-1).ToFileTime();
            long oldest = long.MaxValue;
            rep.HadSnapshot = snap != null && snap.Procs.Count > 0;
            rep.ScanPidEnd = ScanEnd(snap);
            IntPtr buf = Marshal.AllocHGlobal(InfoBufSize);
            try
            {
                for (int pid = FirstPid; pid <= rep.ScanPidEnd; pid += 4)
                {
                    rep.PidsProbed++;
                    bool denied;
                    IntPtr h = Open(pid, out denied);
                    if (h == IntPtr.Zero)
                    {
                        if (denied) rep.AccessDenied++;
                        continue;
                    }
                    try
                    {
                        // 핸들을 쥐고 있는 동안 객체가 바뀌지 않으므로 아래 조회는 모두 같은 프로세스에 대한 것이다
                        if (!IsZombie(h)) continue;
                        rep.Count++;
                        if (pid > rep.HighestZombiePid) rep.HighestZombiePid = pid;
                        string name = Path.GetFileName(ImagePath(h, buf));
                        int n;
                        byImage.TryGetValue(name, out n);
                        byImage[name] = n + 1;
                        long c, e, k, u;
                        bool recent = false;
                        long created = 0;
                        if (GetProcessTimes(h, out c, out e, out k, out u))
                        {
                            created = c;
                            if (e > 0 && e < oldest) oldest = e;
                            if (e > recentCutoff) { rep.LastMinute++; recent = true; }
                        }
                        long ppid = ParentPid(h, buf);
                        int[] cnt;
                        if (!byParent.TryGetValue(ppid, out cnt)) byParent[ppid] = cnt = new int[2];
                        cnt[0]++;
                        if (recent) cnt[1]++;
                        long first;
                        if (created > 0 && (!earliestChild.TryGetValue(ppid, out first) || created < first)) earliestChild[ppid] = created;
                    }
                    finally { CloseHandle(h); }
                }

                rep.ByImage = byImage.OrderByDescending(kv => kv.Value).Take(15).ToList();
                foreach (var kv in byParent.OrderByDescending(kv => kv.Value[0]).Take(15))
                {
                    var zp = new ZombieParent { Pid = (int)kv.Key, Count = kv.Value[0], RecentCount = kv.Value[1], Image = "?" };
                    bool denied;
                    IntPtr h = kv.Key > 0 && kv.Key <= int.MaxValue ? Open((int)kv.Key, out denied) : IntPtr.Zero;
                    if (h != IntPtr.Zero)
                    {
                        try
                        {
                            long c, e, k, u, first;
                            if (earliestChild.TryGetValue(kv.Key, out first) && GetProcessTimes(h, out c, out e, out k, out u) && ParentPidReused(c, first))
                                zp.PidReused = true;
                            else
                            {
                                zp.Image = ImagePath(h, buf);
                                zp.Running = !IsZombie(h);
                            }
                        }
                        finally { CloseHandle(h); }
                    }
                    rep.ByParent.Add(zp);
                }
            }
            finally { Marshal.FreeHGlobal(buf); }

            if (oldest != long.MaxValue) rep.OldestExit = DateTime.FromFileTime(oldest);
            if (snap != null)
            {
                var top = snap.Procs.OrderByDescending(p => p.HandleCount).FirstOrDefault();
                if (top != null) { rep.MaxHandleCount = top.HandleCount; rep.MaxHandleOwner = top.Name + " (PID " + top.Pid + ")"; }
            }
            Finish(rep);
            rep.Seconds = sw.Elapsed.TotalSeconds;
            return rep;
        }

        // 짧게 끝나는 프로세스를 여러 개 실행하고, 핸들을 모두 닫은 뒤에도 남아 있는지 확인한다.
        // 생성 시각을 함께 기록해서, 그 사이 PID가 다른 프로세스에 재사용됐으면 집계에서 뺀다.
        public static int[] LeakTest(int count)
        {
            var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "whoami.exe");
            var started = new List<KeyValuePair<int, long>>();
            for (int i = 0; i < count; i++)
            {
                using (var p = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true }))
                {
                    p.StandardOutput.ReadToEnd();
                    p.WaitForExit();
                    long c, e, k, u;
                    started.Add(new KeyValuePair<int, long>(p.Id, GetProcessTimes(p.Handle, out c, out e, out k, out u) ? c : 0));
                }
            }
            GC.Collect();
            GC.WaitForPendingFinalizers();
            Thread.Sleep(2500);
            int leaked = 0;
            foreach (var s in started)
            {
                bool denied;
                IntPtr h = Open(s.Key, out denied);
                if (h == IntPtr.Zero) continue;
                try
                {
                    long c, e, k, u;
                    if (s.Value != 0 && GetProcessTimes(h, out c, out e, out k, out u) && c != s.Value) continue; // PID 재사용
                    if (IsZombie(h)) leaked++;
                }
                finally { CloseHandle(h); }
            }
            return new[] { leaked, count };
        }

        static readonly string[][] Categories =
        {
            new[] { "3", "보안·금융 보안 (프로세스 감시)", "ahnlab", "raonsecure", "touchen", "tewebpro", "mkd2", "jrsukd", "inca", "nprotect", "wizvera", "crossex", "interezen", "softforum", "dreamsecurity", "xecure", "astx", "veraport", "ipinside", "anysign", "kossvc", "k-os" },
            new[] { "3", "게임 보안 (안티치트)", "blackcipher", "easyanticheat", "battleye", "vgk", "gameguard", "xigncode", "npggnt", "nexon", "netmarble", "wellbia", "ace-base" },
            new[] { "2", "가상화·에뮬레이터", "bluestack", "haxm", "vbox", "vmware", "virtualbox", "ldplayer", "nox", "hyperv" },
            new[] { "2", "하드웨어 모니터링·튜닝", "cpuz", "cpuid", "ntiolib", "ryzenmaster", "winring", "nzxt", "razer", "rzpnk", "hwinfo", "aida", "msio", "rtcore", "gpu-z", "asus", "gigabyte" },
            new[] { "1", "VPN·네트워크", "vpn", "softether", "pdanet", "wireguard", "openvpn", "tap0901" },
        };

        public static List<SuspectDriver> ThirdPartyDrivers()
        {
            var list = new List<SuspectDriver>();
            using (var q = new ManagementObjectSearcher("SELECT Name, DisplayName, PathName FROM Win32_SystemDriver WHERE State='Running'"))
            using (var results = q.Get())
                foreach (ManagementObject o in results)
                    using (o)
                    {
                        string path = Convert.ToString(o["PathName"]) ?? "";
                        if (path.StartsWith(@"\??\")) path = path.Substring(4);
                        if (path.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase)) path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), path.Substring(12));
                        else if (path.StartsWith(@"system32\", StringComparison.OrdinalIgnoreCase)) path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), path);
                        string company = AppInfo.Company(path);
                        if (DriverScan.IsMicrosoft(company)) continue;
                        string desc = "";
                        try { desc = FileVersionInfo.GetVersionInfo(path).FileDescription ?? ""; } catch { }
                        var d = new SuspectDriver
                        {
                            Name = Convert.ToString(o["Name"]),
                            Description = string.IsNullOrWhiteSpace(desc) ? Convert.ToString(o["DisplayName"]) : desc.Trim(),
                            Company = company.Length == 0 ? "(제조사 정보 없음)" : company,
                            Path = path,
                            Category = "기타 장치 드라이버"
                        };
                        string hay = (d.Name + " " + d.Company + " " + d.Description + " " + Path.GetFileName(path)).ToLowerInvariant();
                        foreach (var cat in Categories)
                            if (cat.Skip(2).Any(k => hay.Contains(k))) { d.Category = cat[1]; d.Priority = int.Parse(cat[0]); break; }
                        if (company.Length == 0 && d.Priority == 0) { d.Priority = 2; d.Category = "출처 불명 드라이버"; }
                        list.Add(d);
                    }
            return list.OrderByDescending(d => d.Priority).ThenBy(d => d.Company).ToList();
        }
    }
}
