using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MemDoctor
{
    class ProcInfo
    {
        public int Pid, ParentPid, SessionId, HandleCount;
        public long CreateTime;
        public string Name = "";
        public string Path;
        public bool Critical;
        public long PrivateWS, WorkingSet, Commit;
        public int GdiObjects = -1, UserObjects = -1; // GetGuiResources. 열 수 없는 프로세스는 -1
    }

    class PoolTag
    {
        public string Tag;
        public uint Key;
        public long Paged, NonPaged, Outstanding;
        public long Total { get { return Paged + NonPaged; } }
    }

    class Snapshot
    {
        public DateTime Time = DateTime.Now;
        public long PhysTotal, PhysAvail, CommitTotal, CommitLimit, CommitPeak, KernelPaged, KernelNonpaged, SystemCache;
        public long FileCacheWS = -1;
        public bool HasLists;
        public int ListStatus, PoolStatus;
        public long Zero, Free, Modified, ModifiedNoWrite, Standby;
        public List<ProcInfo> Procs = new List<ProcInfo>();
        public List<PoolTag> Pools;

        // 수집 상태: 값이 0인 것과 조회에 실패한 것을 구분하기 위한 정보
        public bool PerfOk;            // GetPerformanceInfo 성공 여부 (false면 PhysTotal 등 성능 값은 0)
        public int PerfError;          // GetPerformanceInfo 실패 시 Win32 오류 코드
        public bool ProcsOk;           // 프로세스 목록 조회 성공 여부
        public int ProcStatus;         // 프로세스 목록 조회 NTSTATUS
        public bool ProcsTruncated;    // 프로세스 목록 데이터가 깨져서 일부만 읽었는지
        public bool PoolsTruncated;    // 풀 태그 데이터가 버퍼보다 많다고 보고되어 일부만 읽었는지
        public bool FileCacheOk;       // 파일 캐시 조회 성공 여부 (false면 FileCacheWS = -1)
        public int FileCacheStatus;    // 파일 캐시 조회 NTSTATUS
        public int PathFailures;       // 실행 파일 경로를 확인하지 못한 프로세스 수 (PID 0·4 제외)
    }

    class Collector
    {
        class Meta { public string Path; public bool Critical; }

        // UI와 백그라운드에서 같은 인스턴스의 Take()가 동시에 불려도 안전하도록 동시성 컬렉션 사용
        readonly ConcurrentDictionary<string, Meta> meta = new ConcurrentDictionary<string, Meta>();

        // SYSTEM_PROCESS_INFORMATION(x64)에서 읽는 마지막 필드(PagefileUsage, 184)까지의 크기
        internal const int ProcEntryMinSize = 192;
        const int PoolEntrySize = 40;
        const int MemoryListSize = 40 + 8 * 8;

        public Snapshot Take(bool withPools)
        {
            var s = new Snapshot();
            long page = 4096;

            Native.PERFORMANCE_INFORMATION pi;
            s.PerfOk = Native.GetPerformanceInfo(out pi, (uint)Marshal.SizeOf(typeof(Native.PERFORMANCE_INFORMATION)));
            if (!s.PerfOk) s.PerfError = Marshal.GetLastWin32Error();
            else
            {
                if (pi.PageSize.ToUInt64() != 0) page = (long)pi.PageSize.ToUInt64();
                s.PhysTotal = (long)pi.PhysicalTotal.ToUInt64() * page;
                s.PhysAvail = (long)pi.PhysicalAvailable.ToUInt64() * page;
                s.CommitTotal = (long)pi.CommitTotal.ToUInt64() * page;
                s.CommitLimit = (long)pi.CommitLimit.ToUInt64() * page;
                s.CommitPeak = (long)pi.CommitPeak.ToUInt64() * page;
                s.KernelPaged = (long)pi.KernelPaged.ToUInt64() * page;
                s.KernelNonpaged = (long)pi.KernelNonpaged.ToUInt64() * page;
                s.SystemCache = (long)pi.SystemCache.ToUInt64() * page;
            }

            // SYSTEM_MEMORY_LIST_INFORMATION (관리자 + SeProfileSingleProcessPrivilege 필요)
            bool listsParsed = false;
            bool listsQueried = Native.Query(Native.SystemMemoryListInformation, 256, (b, len) => { listsParsed = ParseMemoryLists(b, len, page, s); }, out s.ListStatus);
            s.HasLists = listsQueried && listsParsed;
            if (listsQueried && !listsParsed) s.ListStatus = Native.StatusMalformedData;

            bool cacheParsed = false;
            bool cacheQueried = Native.Query(Native.SystemFileCacheInformation, 128, (b, len) =>
            {
                if (len < 8) return;
                s.FileCacheWS = Marshal.ReadInt64(b, 0);
                cacheParsed = true;
            }, out s.FileCacheStatus);
            s.FileCacheOk = cacheQueried && cacheParsed;
            if (cacheQueried && !cacheParsed) s.FileCacheStatus = Native.StatusMalformedData;

            ReadProcesses(s);
            if (withPools)
            {
                bool truncated;
                s.Pools = ReadPools(out s.PoolStatus, out truncated);
                s.PoolsTruncated = truncated;
            }
            return s;
        }

        internal static bool ParseMemoryLists(IntPtr b, int len, long page, Snapshot s)
        {
            if (len < MemoryListSize) return false;
            s.Zero = Marshal.ReadInt64(b, 0) * page;
            s.Free = Marshal.ReadInt64(b, 8) * page;
            s.Modified = Marshal.ReadInt64(b, 16) * page;
            s.ModifiedNoWrite = Marshal.ReadInt64(b, 24) * page;
            long standby = 0;
            for (int i = 0; i < 8; i++) standby += Marshal.ReadInt64(b, 40 + i * 8);
            s.Standby = standby * page;
            return true;
        }

        // SYSTEM_PROCESS_INFORMATION 목록을 읽는다. 버퍼 밖을 읽지 않으며, 구조가 깨져 있으면 거기서 멈추고 truncated를 true로 한다.
        internal static void ParseProcesses(IntPtr b, int len, List<ProcInfo> into, out bool truncated)
        {
            truncated = false;
            long baseAddr = b.ToInt64(), end = baseAddr + len;
            long off = 0;
            for (int guard = 0; ; guard++)
            {
                if (guard >= 1 << 20 || off < 0 || off + ProcEntryMinSize > len) { truncated = true; return; }
                IntPtr p = new IntPtr(baseAddr + off);
                int next = Marshal.ReadInt32(p, 0);
                var info = new ProcInfo();
                info.PrivateWS = Marshal.ReadInt64(p, 8);
                info.CreateTime = Marshal.ReadInt64(p, 32);
                int nameLen = (ushort)Marshal.ReadInt16(p, 56);
                long nameBuf = Marshal.ReadIntPtr(p, 64).ToInt64();
                info.Pid = (int)Marshal.ReadInt64(p, 80);
                info.ParentPid = (int)Marshal.ReadInt64(p, 88);
                info.SessionId = Marshal.ReadInt32(p, 100);
                info.HandleCount = Marshal.ReadInt32(p, 96);
                info.WorkingSet = Marshal.ReadInt64(p, 144);
                info.Commit = Marshal.ReadInt64(p, 184);
                if (nameBuf == 0) info.Name = info.Pid == 0 ? "Idle" : "";
                else if (nameBuf >= baseAddr && nameBuf + nameLen <= end && nameLen % 2 == 0)
                    info.Name = Marshal.PtrToStringUni(new IntPtr(nameBuf), nameLen / 2);
                else info.Name = ""; // 이름 포인터가 버퍼 밖을 가리키면 읽지 않는다
                into.Add(info);
                if (next == 0) return;
                if (next < ProcEntryMinSize) { truncated = true; return; }
                off += next;
            }
        }

        void ReadProcesses(Snapshot s)
        {
            var seen = new HashSet<string>();
            bool truncated = false;
            s.ProcsOk = Native.Query(Native.SystemProcessInformation, 1 << 20, (b, len) => ParseProcesses(b, len, s.Procs, out truncated), out s.ProcStatus);
            s.ProcsTruncated = truncated;

            foreach (var p in s.Procs)
            {
                string key = p.Pid + ":" + p.CreateTime;
                seen.Add(key);
                var m = meta.GetOrAdd(key, k => LoadMeta(p.Pid));
                p.Path = m.Path;
                p.Critical = m.Critical;
                if (p.Pid > 4 && m.Path == null) s.PathFailures++;
                if (CollectGuiResources) ReadGuiResources(p);
            }
            if (meta.Count > seen.Count + 200)
                foreach (var k in meta.Keys)
                    if (!seen.Contains(k))
                    {
                        Meta removed;
                        meta.TryRemove(k, out removed);
                    }
        }

        // GDI·USER 개체 수 (핸들 누수와 별개로 창·그리기 자원이 새는 프로그램을 찾는 데 쓴다). 프로세스 500개 기준 수 ms.
        public bool CollectGuiResources = true;

        static void ReadGuiResources(ProcInfo p)
        {
            if (p.Pid <= 4) return;
            IntPtr h = Native.OpenProcess(0x1000, false, p.Pid);
            if (h == IntPtr.Zero) return;
            try
            {
                p.GdiObjects = Native.GetGuiResources(h, 0);
                p.UserObjects = Native.GetGuiResources(h, 1);
            }
            finally { Native.CloseHandle(h); }
        }

        static Meta LoadMeta(int pid)
        {
            var m = new Meta();
            if (pid <= 4) return m;
            IntPtr h = Native.OpenProcess(0x1000, false, pid);
            if (h == IntPtr.Zero) return m;
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                if (Native.QueryFullProcessImageName(h, 0, sb, ref size)) m.Path = sb.ToString();
                bool crit;
                try { if (Native.IsProcessCritical(h, out crit)) m.Critical = crit; } catch { }
            }
            finally { Native.CloseHandle(h); }
            return m;
        }

        static List<PoolTag> ReadPools(out int status, out bool truncated)
        {
            List<PoolTag> result = null;
            bool cut = false;
            bool ok = Native.Query(Native.SystemPoolTagInformation, 1 << 18, (b, len) => { result = ParsePools(b, len, out cut); }, out status);
            truncated = cut;
            if (ok && result == null) status = Native.StatusMalformedData;
            return result;
        }

        // SYSTEM_POOLTAG_INFORMATION을 읽는다. 데이터가 깨졌으면 null, 보고된 항목 수가 버퍼보다 많으면 읽을 수 있는 만큼만 읽고 truncated = true.
        internal static List<PoolTag> ParsePools(IntPtr b, int len, out bool truncated)
        {
            truncated = false;
            if (len < 8) return null;
            int count = Marshal.ReadInt32(b, 0);
            if (count < 0) return null;
            int fits = (len - 8) / PoolEntrySize;
            if (count > fits) { truncated = true; count = fits; }
            var list = new List<PoolTag>(count);
            for (int i = 0; i < count; i++)
            {
                int o = 8 + i * PoolEntrySize;
                uint key = unchecked((uint)Marshal.ReadInt32(b, o)) & 0x7FFFFFFF;
                uint pa = unchecked((uint)Marshal.ReadInt32(b, o + 4));
                uint pf = unchecked((uint)Marshal.ReadInt32(b, o + 8));
                long pu = Marshal.ReadInt64(b, o + 16);
                uint na = unchecked((uint)Marshal.ReadInt32(b, o + 24));
                uint nf = unchecked((uint)Marshal.ReadInt32(b, o + 28));
                long nu = Marshal.ReadInt64(b, o + 32);
                if (pu == 0 && nu == 0) continue;
                list.Add(new PoolTag
                {
                    Key = key,
                    Tag = TagString(key),
                    Paged = pu,
                    NonPaged = nu,
                    Outstanding = (long)unchecked(pa - pf) + (long)unchecked(na - nf)
                });
            }
            return list;
        }

        public static string TagString(uint key)
        {
            var bytes = BitConverter.GetBytes(key);
            var chars = new char[4];
            for (int i = 0; i < 4; i++)
                chars[i] = bytes[i] == 0 ? ' ' : (bytes[i] >= 32 && bytes[i] < 127 ? (char)bytes[i] : '?');
            return new string(chars);
        }
    }

    static class Fmt
    {
        const double GiB = 1073741824.0;

        public static string Size(long b)
        {
            double v = Math.Abs((double)b);
            if (v >= GiB) return (b / GiB).ToString("0.00") + " GB";
            if (v >= 1048576) return (b / 1048576.0).ToString("0") + " MB";
            return (b / 1024.0).ToString("0") + " KB";
        }

        public static string GB(long b) { return (b / GiB).ToString("0.0") + " GB"; }

        public static string Signed(long b) { return (b >= 0 ? "+" : "-") + Size(Math.Abs(b)); }
    }

    static class AppInfo
    {
        // UI 스레드(목록 갱신)와 백그라운드(드라이버 목록)에서 동시에 쓰이므로 동시성 컬렉션 사용.
        // 같은 경로를 두 스레드가 동시에 처음 조회하면 버전 정보를 두 번 읽을 수 있지만 결과는 같다.
        static readonly ConcurrentDictionary<string, string> descriptions = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static readonly ConcurrentDictionary<string, string> companies = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // 읽기 전용 (초기화 후 수정하지 않음)
        static readonly Dictionary<string, string> special = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "System", "Windows 커널 (System)" },
            { "Registry", "레지스트리" },
            { "Memory Compression", "메모리 압축 저장소 (Windows)" },
            { "Secure System", "보안 커널 (VBS)" },
            { "Idle", "유휴" },
        };

        public static string Describe(string name, string path)
        {
            string d;
            if (special.TryGetValue(name, out d)) return d;
            if (name.StartsWith("vmmem", StringComparison.OrdinalIgnoreCase)) return "가상 머신 메모리 (" + name + ")";
            if (string.IsNullOrEmpty(path)) return name;
            return descriptions.GetOrAdd(path, p =>
            {
                string desc = null;
                try
                {
                    var v = FileVersionInfo.GetVersionInfo(p);
                    desc = v.FileDescription;
                    if (string.IsNullOrWhiteSpace(desc)) desc = v.ProductName;
                }
                catch { }
                return string.IsNullOrWhiteSpace(desc) ? name : desc.Trim();
            });
        }

        public static string Company(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            return companies.GetOrAdd(path, p =>
            {
                string c = null;
                try { c = FileVersionInfo.GetVersionInfo(p).CompanyName; } catch { }
                return (c ?? "").Trim();
            });
        }
    }

    class Row
    {
        public string Key, Display, Exe, Info, IconPath, ProtectReason;
        public int Count, Pid;
        public long Commit, PrivWS, WS;
        public long Handles;            // 핸들 수 합계
        public long GdiObjects, UserObjects; // GDI·USER 개체 수 합계 (읽을 수 있는 프로세스만)
        public bool GuiPartial;         // 일부 프로세스의 GDI·USER 수를 읽지 못함 (합계가 실제보다 작을 수 있음)
        public bool Protected;
        public List<KeyValuePair<int, long>> Targets = new List<KeyValuePair<int, long>>();
    }

    static class Grouping
    {
        static readonly HashSet<string> CriticalNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "System", "Idle", "Registry", "Memory Compression", "Secure System", "smss.exe", "csrss.exe",
            "wininit.exe", "winlogon.exe", "services.exe", "lsass.exe", "LsaIso.exe", "svchost.exe", "dwm.exe",
            "fontdrvhost.exe", "ctfmon.exe", "sihost.exe", "MsMpEng.exe", "WUDFHost.exe", "audiodg.exe"
        };

        public static readonly int SelfPid = Process.GetCurrentProcess().Id;

        static string ProtectReason(ProcInfo p)
        {
            if (p.Pid == SelfPid) return "이 프로그램 자신";
            if (p.Pid <= 4 || CriticalNames.Contains(p.Name)) return "Windows 핵심 프로세스";
            if (p.Critical) return "시스템 필수 프로세스";
            return null;
        }

        internal static string GroupKey(ProcInfo p) { return "g:" + (string.IsNullOrEmpty(p.Path) ? p.Name : p.Path).ToLowerInvariant(); }

        public static List<Row> Groups(Snapshot s)
        {
            var map = new Dictionary<string, Row>();
            foreach (var p in s.Procs)
            {
                if (p.Pid == 0) continue;
                string key = GroupKey(p);
                Row r;
                if (!map.TryGetValue(key, out r))
                {
                    r = new Row
                    {
                        Key = key,
                        Exe = p.Name,
                        Display = AppInfo.Describe(p.Name, p.Path),
                        Info = p.Path ?? "(경로 확인 불가: 시스템/보호 프로세스)",
                        IconPath = p.Path
                    };
                    map[key] = r;
                }
                AddTo(r, p);
            }
            return map.Values.ToList();
        }

        public static List<Row> Individuals(Snapshot s, Dictionary<int, string> cmdlines)
        {
            var byPid = new Dictionary<int, ProcInfo>();
            foreach (var p in s.Procs) byPid[p.Pid] = p;
            var rows = new List<Row>();
            foreach (var p in s.Procs)
            {
                if (p.Pid == 0) continue;
                ProcInfo parent;
                string parentName = byPid.TryGetValue(p.ParentPid, out parent) && parent.CreateTime <= p.CreateTime ? parent.Name : "종료됨";
                string cmd;
                cmdlines.TryGetValue(p.Pid, out cmd);
                var r = new Row
                {
                    Key = "p:" + p.Pid + ":" + p.CreateTime,
                    Exe = p.Name,
                    Pid = p.Pid,
                    Display = AppInfo.Describe(p.Name, p.Path),
                    Info = "[부모 " + parentName + " " + p.ParentPid + "]  " + (string.IsNullOrEmpty(cmd) ? (p.Path ?? "") : cmd),
                    IconPath = p.Path
                };
                AddTo(r, p);
                rows.Add(r);
            }
            return rows;
        }

        static void AddTo(Row r, ProcInfo p)
        {
            r.Count++;
            r.Commit += p.Commit;
            r.PrivWS += p.PrivateWS;
            r.WS += p.WorkingSet;
            r.Handles += p.HandleCount;
            if (p.GdiObjects >= 0) { r.GdiObjects += p.GdiObjects; r.UserObjects += Math.Max(0, p.UserObjects); }
            else r.GuiPartial = true;
            var why = ProtectReason(p);
            if (why != null) { r.Protected = true; r.ProtectReason = why; }
            else r.Targets.Add(new KeyValuePair<int, long>(p.Pid, p.CreateTime));
        }
    }

    class PagefileInfo
    {
        public long AllocatedMB, CurrentMB, PeakMB;
        public bool Auto;
        public string Files = "";
        public string Error;
    }

    static class SystemInfo
    {
        public static PagefileInfo GetPagefile()
        {
            var r = new PagefileInfo();
            try
            {
                using (var q = new ManagementObjectSearcher("SELECT AutomaticManagedPagefile FROM Win32_ComputerSystem"))
                using (var results = q.Get())
                    foreach (ManagementObject o in results)
                        using (o) r.Auto = o["AutomaticManagedPagefile"] is bool && (bool)o["AutomaticManagedPagefile"];
                var names = new List<string>();
                using (var q = new ManagementObjectSearcher("SELECT Name, AllocatedBaseSize, CurrentUsage, PeakUsage FROM Win32_PageFileUsage"))
                using (var results = q.Get())
                    foreach (ManagementObject o in results)
                        using (o)
                        {
                            r.AllocatedMB += Convert.ToInt64(o["AllocatedBaseSize"]);
                            r.CurrentMB += Convert.ToInt64(o["CurrentUsage"]);
                            r.PeakMB += Convert.ToInt64(o["PeakUsage"]);
                            names.Add(Convert.ToString(o["Name"]));
                        }
                r.Files = string.Join(", ", names);
            }
            catch (Exception ex) { r.Error = ex.Message; }
            return r;
        }

        public static Dictionary<int, string> CommandLines()
        {
            var d = new Dictionary<int, string>();
            using (var q = new ManagementObjectSearcher("SELECT ProcessId, CommandLine FROM Win32_Process"))
            using (var results = q.Get())
                foreach (ManagementObject o in results)
                    using (o) d[Convert.ToInt32(o["ProcessId"])] = Convert.ToString(o["CommandLine"]) ?? "";
            return d;
        }
    }

    static class PoolTagDb
    {
        static readonly Dictionary<string, string> builtins = new Dictionary<string, string>
        {
            { "MmSt", "메모리 관리자: 매핑된 파일·섹션 추적" },
            { "MmCa", "메모리 관리자: 섹션 제어 영역" },
            { "MmRe", "메모리 관리자: ASLR 재배치 정보" },
            { "MmPb", "메모리 관리자: 페이징 블록" },
            { "File", "파일 객체" },
            { "Ntfx", "NTFS 일반 할당" },
            { "NtFs", "NTFS" },
            { "Ntff", "NTFS 파일 제어 블록(FCB)" },
            { "FMfn", "필터 관리자: 파일 이름 캐시" },
            { "FMfc", "필터 관리자: 파일 컨텍스트" },
            { "Thre", "스레드 객체" },
            { "Proc", "프로세스 객체" },
            { "Toke", "보안 토큰" },
            { "CM31", "레지스트리 (구성 관리자)" },
            { "CM25", "레지스트리 (구성 관리자)" },
            { "CM16", "레지스트리 (구성 관리자)" },
            { "Cont", "연속 물리 메모리 (드라이버 DMA 등)" },
            { "Irp ", "I/O 요청 패킷" },
            { "Mdl ", "메모리 디스크립터 목록 (MDL)" },
            { "Even", "이벤트 객체" },
            { "ObNm", "객체 이름" },
            { "Key ", "레지스트리 키 객체" },
            { "Vad ", "가상 주소 설명자 (VAD)" },
            { "VadS", "가상 주소 설명자 (VAD)" },
            { "DxgK", "DirectX 그래픽 커널 (dxgkrnl)" },
            { "Dxgk", "DirectX 그래픽 커널 (dxgkrnl)" },
            { "smNp", "메모리 압축 저장소 관리자" },
            { "EtwB", "ETW 이벤트 추적 버퍼" },
            { "AlMs", "ALPC 메시지" },
            { "IoNm", "I/O 이름 버퍼" },
            { "Muta", "뮤텍스 객체" },
            { "ConT", "콘솔/그래픽 연결" },
            { "MiP2", "메모리 관리자: 프로세스별 구조 (프로세스·좀비 수에 비례)" },
            { "SeAt", "보안 속성" },
            { "Wnf ", "Windows 알림 기능 (WNF)" },
            { "FMsl", "필터 관리자: 스트림 목록" },
            { "NtxF", "NTFS" },
            { "NtfF", "NTFS" },
        };

        public static Dictionary<string, string> Load()
        {
            var d = new Dictionary<string, string>(builtins, StringComparer.Ordinal);
            string[] candidates =
            {
                @"C:\Program Files (x86)\Windows Kits\10\Debuggers\x64\triage\pooltag.txt",
                @"C:\Program Files\Windows Kits\10\Debuggers\x64\triage\pooltag.txt",
                System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "pooltag.txt"),
            };
            foreach (var path in candidates)
            {
                if (!File.Exists(path)) continue;
                try
                {
                    foreach (var line in File.ReadLines(path))
                    {
                        var t = line.TrimEnd();
                        if (t.Length < 6 || t.StartsWith("//") || t.StartsWith(";") || t.StartsWith("rem", StringComparison.OrdinalIgnoreCase)) continue;
                        var parts = t.Split(new[] { " - " }, 3, StringSplitOptions.None);
                        if (parts.Length < 2) continue;
                        string tag = parts[0].Trim();
                        if (tag.Length == 0 || tag.Length > 4) continue;
                        tag = tag.PadRight(4);
                        if (d.ContainsKey(tag)) continue;
                        d[tag] = parts.Length == 3 ? parts[2].Trim() + " (" + parts[1].Trim() + ")" : parts[1].Trim();
                    }
                }
                catch { }
            }
            return d;
        }
    }

    static class DriverScan
    {
        public static List<string> LoadedDrivers()
        {
            var list = new List<string>();
            var addrs = new IntPtr[4096];
            int needed;
            bool ok = Native.EnumDeviceDrivers(addrs, addrs.Length * IntPtr.Size, out needed);
            // 드라이버가 배열보다 많으면 필요한 크기로 한 번 더 조회한다
            if (ok && needed > addrs.Length * IntPtr.Size)
            {
                addrs = new IntPtr[needed / IntPtr.Size + 256];
                ok = Native.EnumDeviceDrivers(addrs, addrs.Length * IntPtr.Size, out needed);
            }
            if (ok)
            {
                int n = Math.Min(needed / IntPtr.Size, addrs.Length);
                for (int i = 0; i < n; i++)
                {
                    if (addrs[i] == IntPtr.Zero) continue;
                    var sb = new StringBuilder(1024);
                    if (Native.GetDeviceDriverFileName(addrs[i], sb, sb.Capacity) > 0) list.Add(Normalize(sb.ToString()));
                }
            }
            if (list.Count == 0)
            {
                // 관리자 권한이 없으면 커널 주소가 가려지므로 drivers 폴더 전체로 대체
                try { list.AddRange(Directory.GetFiles(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "drivers"), "*.sys")); }
                catch { }
            }
            return list.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        static string Normalize(string p)
        {
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (p.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase)) return System.IO.Path.Combine(win, p.Substring(12));
            if (p.StartsWith(@"\??\")) return p.Substring(4);
            if (p.StartsWith(@"\Windows\", StringComparison.OrdinalIgnoreCase)) return System.IO.Path.GetPathRoot(win).TrimEnd('\\') + p;
            if (!p.Contains("\\")) return System.IO.Path.Combine(win, @"System32\drivers", p);
            return p;
        }

        // 각 드라이버 파일에서 풀 태그 4바이트가 등장하는지 찾는다 (poolmon/findstr과 같은 방식).
        public static Dictionary<string, List<string>> Scan(List<PoolTag> tags, Action<string> progress)
        {
            var keys = new Dictionary<uint, string>();
            var first = new bool[256];
            var result = new Dictionary<string, List<string>>();
            foreach (var t in tags)
            {
                keys[t.Key] = t.Tag;
                first[t.Key & 0xFF] = true;
                result[t.Tag] = new List<string>();
            }
            var files = LoadedDrivers();
            for (int i = 0; i < files.Count; i++)
            {
                if (progress != null) progress("드라이버 스캔 중 " + (i + 1) + "/" + files.Count + ": " + System.IO.Path.GetFileName(files[i]));
                byte[] b;
                try { b = File.ReadAllBytes(files[i]); } catch { continue; }
                var found = new HashSet<uint>();
                for (int j = 0; j + 4 <= b.Length; j++)
                {
                    if (!first[b[j]]) continue;
                    uint v = (uint)(b[j] | b[j + 1] << 8 | b[j + 2] << 16 | b[j + 3] << 24);
                    if (keys.ContainsKey(v)) found.Add(v);
                }
                foreach (var v in found) result[keys[v]].Add(files[i]);
            }
            return result;
        }

        public static string Describe(List<string> paths)
        {
            if (paths == null || paths.Count == 0) return "찾지 못함";
            var items = paths
                .Select(p => new { Name = System.IO.Path.GetFileName(p), Co = AppInfo.Company(p) })
                .OrderBy(x => IsMicrosoft(x.Co) ? 1 : 0)
                .Select(x => x.Name + (x.Co.Length == 0 ? "" : " (" + ShortCompany(x.Co) + ")"))
                .ToList();
            if (items.Count > 5)
                return "흔한 태그, 드라이버 " + items.Count + "개에서 발견 (예: " + string.Join(", ", items.Take(3)) + ")";
            return string.Join(", ", items);
        }

        public static bool IsMicrosoft(string company)
        {
            return company != null && company.IndexOf("Microsoft", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static string ShortCompany(string c)
        {
            if (IsMicrosoft(c)) return "MS";
            foreach (var suffix in new[] { " Corporation", " Corp.", " Inc.", ", Inc.", " Co., Ltd.", " Ltd.", " LLC" })
                if (c.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) c = c.Substring(0, c.Length - suffix.Length);
            return c.Length > 28 ? c.Substring(0, 28) : c;
        }
    }

    class TempResult { public long Bytes; public int Files, Failed; public List<string> LockedBy = new List<string>(); internal List<string> LockPaths = new List<string>(); } // LockedBy: 지우지 못한 파일을 쓰고 있는 프로그램, LockPaths: 그 후보 경로

    static class Cleaner
    {
        public static string MemoryCommand(int command, string label)
        {
            IntPtr p = Marshal.AllocHGlobal(4);
            try
            {
                Marshal.WriteInt32(p, command);
                int st = Native.NtSetSystemInformation(Native.SystemMemoryListInformation, p, 4);
                return st == 0 ? "[완료] " + label : "[실패] " + label + " (0x" + st.ToString("X8") + ")";
            }
            finally { Marshal.FreeHGlobal(p); }
        }

        public static string FlushFileCache()
        {
            bool ok = Native.SetSystemFileCacheSize(new IntPtr(-1), new IntPtr(-1), 0);
            return ok ? "[완료] 시스템 파일 캐시 비우기" : "[실패] 시스템 파일 캐시 비우기 (오류 " + Marshal.GetLastWin32Error() + ")";
        }

        public static string SetAutoPagefile()
        {
            try
            {
                var scope = new ManagementScope(@"\\.\root\cimv2", new ConnectionOptions { EnablePrivileges = true });
                using (var q = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM Win32_ComputerSystem")))
                using (var results = q.Get())
                    foreach (ManagementObject o in results)
                        using (o)
                        {
                            o["AutomaticManagedPagefile"] = true;
                            o.Put();
                        }
                return "[완료] 페이지 파일을 Windows 자동 관리로 전환했습니다. 재부팅 후 적용됩니다.";
            }
            catch (Exception ex) { return "[실패] 페이지 파일 설정: " + ex.Message; }
        }

        public static IEnumerable<string> TempDirs()
        {
            var dirs = new List<string> { Path.GetTempPath() };
            var sysRoot = Environment.GetEnvironmentVariable("SystemRoot");
            if (sysRoot != null) dirs.Add(Path.Combine(sysRoot, "Temp"));
            return dirs.Select(d => d.TrimEnd('\\')).Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase);
        }

        // 읽기만 한다: root 아래에서 cutoff 이전에 마지막으로 바뀐 파일의 크기와 개수를 res에 더한다.
        // 폴더마다 EnumerateFileSystemInfos()로 한 번만 읽고 항목에 든 크기·시각·속성을 그대로 쓴다.
        // 폴더를 한 단계씩 나눠 최대 4개 스레드로 읽고, 폴더별 합계는 lock 안에서 한 번에 더한다.
        // 링크 폴더는 들어가지 않고 읽지 못한 폴더는 건너뛴다. 폴더마다 취소를 확인하고, 취소되면 예외 없이 그때까지의 합계로 끝낸다.
        internal static void Measure(string root, DateTime cutoff, CancellationToken cancel, TempResult res)
        {
            var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount) };
            var level = new List<string> { root };
            while (level.Count > 0 && !cancel.IsCancellationRequested)
            {
                var next = new List<string>();
                Parallel.ForEach(level, options, d =>
                {
                    if (cancel.IsCancellationRequested) return;
                    long bytes = 0;
                    int files = 0, failed = 0;
                    var subs = new List<string>();
                    try
                    {
                        foreach (var info in new DirectoryInfo(d).EnumerateFileSystemInfos())
                        {
                            try
                            {
                                FileAttributes attr = info.Attributes;
                                if ((attr & FileAttributes.Directory) != 0)
                                {
                                    if ((attr & FileAttributes.ReparsePoint) == 0) subs.Add(info.FullName);
                                    continue;
                                }
                                if (info.LastWriteTime > cutoff) continue;
                                bytes += ((FileInfo)info).Length;
                                files++;
                            }
                            catch { failed++; }
                        }
                    }
                    catch { }
                    lock (res)
                    {
                        res.Bytes += bytes; res.Files += files; res.Failed += failed;
                        next.AddRange(subs);
                    }
                });
                level = next;
            }
        }

        // 24시간 이상 수정되지 않은 파일만 대상. dryRun이면 크기만 계산한다.
        public static TempResult CleanTemp(bool dryRun)
        {
            var res = new TempResult();
            var cutoff = DateTime.Now.AddHours(-24);
            foreach (var root in TempDirs())
            {
                if (dryRun) { Measure(root, cutoff, CancellationToken.None, res); continue; }
                var dirs = new List<string>();
                var stack = new Stack<string>();
                stack.Push(root);
                while (stack.Count > 0)
                {
                    var d = stack.Pop();
                    try
                    {
                        foreach (var f in Directory.EnumerateFiles(d))
                        {
                            try
                            {
                                var fi = new FileInfo(f);
                                if (fi.LastWriteTime > cutoff) continue;
                                long len = fi.Length;
                                if ((fi.Attributes & FileAttributes.ReadOnly) != 0) fi.Attributes &= ~FileAttributes.ReadOnly;
                                fi.Delete();
                                res.Bytes += len;
                                res.Files++;
                            }
                            catch (Exception ex) { res.Failed++; if (FileLocks.IsLocked(ex)) FileLocks.AddLockPath(res.LockPaths, f); }
                        }
                        foreach (var sub in Directory.EnumerateDirectories(d))
                        {
                            if ((new DirectoryInfo(sub).Attributes & FileAttributes.ReparsePoint) != 0) continue;
                            stack.Push(sub);
                            dirs.Add(sub);
                        }
                    }
                    catch { }
                }
                foreach (var d in dirs.OrderByDescending(x => x.Length))
                {
                    try
                    {
                        var di = new DirectoryInfo(d);
                        if (di.CreationTime < cutoff && !di.EnumerateFileSystemInfos().Any()) di.Delete();
                    }
                    catch { }
                }
            }
            if (res.LockPaths.Count > 0) res.LockedBy = FileLocks.Users(res.LockPaths);
            return res;
        }

        public static bool Kill(int pid, long createTime, out string error)
        {
            error = null;
            IntPtr h = Native.OpenProcess(0x1001, false, pid);
            if (h == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                if (err == 87) return true; // 이미 종료됨
                error = "열 수 없음 (오류 " + err + ")";
                return false;
            }
            try
            {
                long c, x, k, u;
                bool timesOk = Native.GetProcessTimes(h, out c, out x, out k, out u);
                error = VerifyIdentity(timesOk, timesOk ? 0 : Marshal.GetLastWin32Error(), c, createTime);
                if (error != null) return false;
                if (!Native.TerminateProcess(h, 1))
                {
                    error = "종료 실패 (오류 " + Marshal.GetLastWin32Error() + ")";
                    return false;
                }
                return true;
            }
            finally { Native.CloseHandle(h); }
        }

        // 종료하려는 핸들이 목록에서 본 그 프로세스인지 판정한다. 같은 프로세스로 확인되면 null, 아니면 종료하지 않을 이유.
        // 생성 시각을 확인하지 못하면 PID 재사용 여부를 알 수 없으므로 종료하지 않는다.
        internal static string VerifyIdentity(bool timesOk, int timesError, long actualCreateTime, long expectedCreateTime)
        {
            if (expectedCreateTime == 0) return "생성 시각 정보가 없어 같은 프로세스인지 확인할 수 없음";
            if (!timesOk) return "생성 시각 조회 실패 (오류 " + timesError + "): 같은 프로세스인지 확인할 수 없음";
            if (actualCreateTime != expectedCreateTime) return "PID가 다른 프로세스에 재사용됨";
            return null;
        }
    }
}
