using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace MemDoctor
{
    // 하드웨어 정보 수집 진입점. Sample()은 스레드 안전하며(내부에서 직렬화), 1~3초 간격으로 백그라운드에서 부르는 것을 전제로 한다.
    // 사용률·속도 값은 직전 Sample()과의 차이로 계산하므로 첫 Sample()에서는 비어 있을 수 있다.
    // 프로세스별 네트워크 사용량을 위해 ETW 세션을 열기 때문에, 다 쓴 뒤 반드시 Dispose() 해야 한다.
    sealed class HardwareMonitor : IDisposable
    {
        readonly object gate = new object();
        readonly CpuSampler cpu = new CpuSampler();
        readonly GpuSampler gpu = new GpuSampler();
        readonly NetworkSampler net;
        readonly StorageSampler storage = new StorageSampler();
        readonly ProcessSampler processes = new ProcessSampler();
        readonly SystemSummarySampler system = new SystemSummarySampler();
        DateTime? last;
        bool disposed;

        public HardwareMonitor() : this(true) { }

        // startNetworkTrace = false면 ETW를 열지 않는다 (프로세스별 네트워크는 연결 수만 제공)
        public HardwareMonitor(bool startNetworkTrace)
        {
            net = new NetworkSampler(startNetworkTrace);
        }

        public HardwareSnapshot Sample()
        {
            lock (gate)
            {
                if (disposed) throw new ObjectDisposedException("HardwareMonitor");
                var sw = Stopwatch.StartNew();
                var s = new HardwareSnapshot();
                s.IntervalSeconds = last.HasValue ? (s.Time - last.Value).TotalSeconds : 0;
                last = s.Time;
                Section(s, "시스템", () => s.System = system.Sample());
                Section(s, "CPU", () => s.Cpu = cpu.Sample());
                Section(s, "GPU", () => s.Gpus = gpu.Sample());
                Section(s, "네트워크", () => s.Network = net.Sample(s.IntervalSeconds));
                Section(s, "저장소", () => s.Storage = storage.Sample());
                Section(s, "프로세스", () => s.Programs = processes.Sample());
                s.CollectMilliseconds = sw.Elapsed.TotalMilliseconds;
                return s;
            }
        }

        static void Section(HardwareSnapshot s, string name, Action body)
        {
            try { body(); }
            catch (Exception ex) { s.Errors.Add(name + ": " + ex.GetType().Name + ": " + ex.Message); }
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                net.Dispose();
                gpu.Dispose();
            }
        }
    }

    // 성능 카운터 범주의 모든 인스턴스를 PDH 와일드카드 쿼리 "\범주(*)\카운터"로 읽어 계산된 값을 돌려준다.
    // .NET PerformanceCounter는 프로세스마다 처음 한 번 카운터 이름표 전체를 읽느라 PC에 따라 10초 넘게 걸려서 PDH를 직접 쓴다.
    // 범주·카운터 이름은 영어 이름을 쓴다 (PdhAddEnglishCounter는 지역화된 Windows에서도 영어 이름을 인식한다).
    sealed class PerfCategoryReader
    {
        const uint PdhFmtDouble = 0x00000200, PdhFmtNoCap100 = 0x00008000;
        const int PdhMoreData = unchecked((int)0x800007D2);
        const int ItemSize = 24, StatusOffset = 8, ValueOffset = 16; // PDH_FMT_COUNTERVALUE_ITEM_W: 이름 포인터 + {CStatus, (패딩), double}. x86/x64 모두 8바이트 정렬이라 같다

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhOpenQueryW(string dataSource, IntPtr userData, out IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhAddEnglishCounterW(IntPtr query, string path, IntPtr userData, out IntPtr counter);
        [DllImport("pdh.dll")] static extern int PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr items);
        [DllImport("pdh.dll")] static extern int PdhCloseQuery(IntPtr query);

        readonly string category;
        readonly string[] counters;
        IntPtr query;
        IntPtr[] handles; // counters와 같은 순서. 이 OS에 없는 카운터는 IntPtr.Zero
        DateTime nextExistsCheck = DateTime.MinValue;
        public string Error { get; private set; }

        public PerfCategoryReader(string category, params string[] counters)
        {
            this.category = category;
            this.counters = counters;
        }

        ~PerfCategoryReader() { if (query != IntPtr.Zero) PdhCloseQuery(query); }

        // instance → (counter → 계산된 값). 범주가 없으면 null. 비율형 카운터는 두 번째 호출부터 값이 나온다.
        public Dictionary<string, Dictionary<string, double>> Read()
        {
            if (query == IntPtr.Zero)
            {
                if (DateTime.Now < nextExistsCheck) return null;
                if (!Open())
                {
                    nextExistsCheck = DateTime.Now.AddSeconds(30);
                    return null;
                }
            }
            int st = PdhCollectQueryData(query);
            if (st != 0) { Error = "PDH 수집 실패 " + Native.Hex(st); return null; }
            Error = null;
            var result = new Dictionary<string, Dictionary<string, double>>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < counters.Length; i++)
                if (handles[i] != IntPtr.Zero) ReadCounter(handles[i], counters[i], result);
            return result;
        }

        bool Open()
        {
            IntPtr q;
            int st = PdhOpenQueryW(null, IntPtr.Zero, out q);
            if (st != 0) { Error = "PDH 쿼리 열기 실패 " + Native.Hex(st); return false; }
            var hs = new IntPtr[counters.Length];
            bool any = false;
            for (int i = 0; i < counters.Length; i++)
            {
                IntPtr h;
                if (PdhAddEnglishCounterW(q, "\\" + category + "(*)\\" + counters[i], IntPtr.Zero, out h) == 0) { hs[i] = h; any = true; }
            }
            if (!any)
            {
                PdhCloseQuery(q);
                Error = "성능 카운터 범주 '" + category + "' 없음";
                return false;
            }
            query = q;
            handles = hs;
            return true;
        }

        static void ReadCounter(IntPtr handle, string counter, Dictionary<string, Dictionary<string, double>> result)
        {
            uint size = 0, count;
            // 첫 수집 직후의 비율형 카운터는 여기서 PDH_INVALID_DATA 등을 돌려준다 → 이번에는 값 없음
            if (PdhGetFormattedCounterArrayW(handle, PdhFmtDouble | PdhFmtNoCap100, ref size, out count, IntPtr.Zero) != PdhMoreData || size == 0) return;
            var buf = Marshal.AllocHGlobal((int)size);
            try
            {
                if (PdhGetFormattedCounterArrayW(handle, PdhFmtDouble | PdhFmtNoCap100, ref size, out count, buf) != 0) return;
                for (int k = 0; k < count; k++)
                {
                    var item = buf + k * ItemSize;
                    uint cstatus = (uint)Marshal.ReadInt32(item, StatusOffset);
                    if (cstatus > 1) continue; // PDH_CSTATUS_VALID_DATA(0) / NEW_DATA(1)만
                    double v = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, ValueOffset));
                    if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                    string name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item));
                    Dictionary<string, double> row;
                    if (!result.TryGetValue(name, out row)) result[name] = row = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                    row[counter] = v;
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        internal static double Get(Dictionary<string, double> row, string counter, double fallback)
        {
            double v;
            return row != null && row.TryGetValue(counter, out v) ? v : fallback;
        }
    }

    // PID → 프로세스 이름. 같은 PID가 다른 프로세스에 재사용될 수 있으므로 표시용으로만 쓴다.
    static class ProcessNames
    {
        class Entry { public string Name = "", Path; public DateTime Time; }
        static readonly ConcurrentDictionary<int, Entry> cache = new ConcurrentDictionary<int, Entry>();

        // dwm.exe처럼 권한이 없어 열 수 없는 프로세스는 마지막 프로세스 목록의 이름을 쓴다.
        internal static volatile Dictionary<int, string> Listed = new Dictionary<int, string>();

        public static string Get(int pid)
        {
            if (pid == 0) return "Idle";
            if (pid == 4) return "System";
            var e = Cached(pid); string name;
            return e.Path == null && Listed.TryGetValue(pid, out name) ? name : e.Name;
        }

        public static string PathOf(int pid)
        {
            if (pid <= 4) return null;
            return Cached(pid).Path;
        }

        static Entry Cached(int pid)
        {
            Entry e;
            if (cache.TryGetValue(pid, out e) && (DateTime.Now - e.Time).TotalSeconds < 30) return e;
            e = Lookup(pid);
            cache[pid] = e;
            if (cache.Count > 4000)
                foreach (var kv in cache)
                    if ((DateTime.Now - kv.Value.Time).TotalSeconds > 60)
                    {
                        Entry removed;
                        cache.TryRemove(kv.Key, out removed);
                    }
            return e;
        }

        static Entry Lookup(int pid)
        {
            var e = new Entry { Name = "PID " + pid, Time = DateTime.Now };
            IntPtr h = Native.OpenProcess(0x1000, false, pid);
            if (h == IntPtr.Zero) return e;
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                if (Native.QueryFullProcessImageName(h, 0, sb, ref size)) { e.Path = sb.ToString(); e.Name = Path.GetFileName(e.Path); }
            }
            finally { Native.CloseHandle(h); }
            return e;
        }
    }

    static class Wmi
    {
        // 결과 객체를 모두 해제하면서 각 행을 body로 넘긴다
        public static void Query(string scope, string query, Action<ManagementObject> body)
        {
            using (var q = scope == null ? new ManagementObjectSearcher(query) : new ManagementObjectSearcher(scope, query))
            using (var results = q.Get())
                foreach (ManagementObject o in results)
                    using (o) body(o);
        }

        public static string Str(ManagementBaseObject o, string prop)
        {
            try { return (Convert.ToString(o[prop]) ?? "").Trim(); } catch { return ""; }
        }
    }

    // ───────────────────────── CPU ─────────────────────────

    sealed class CpuSampler
    {
        readonly PerfCategoryReader proc = new PerfCategoryReader("Processor Information", "% Processor Utility", "% Processor Time", "% Processor Performance", "Processor Frequency");
        readonly PerfCategoryReader thermal = new PerfCategoryReader("Thermal Zone Information", "Temperature");
        CpuInfo staticInfo;
        DateTime nextLhmTry = DateTime.MinValue;
        string lhmNamespace;

        public CpuInfo Sample()
        {
            if (staticInfo == null) staticInfo = LoadStatic();
            var c = new CpuInfo { Name = staticInfo.Name, PhysicalCores = staticInfo.PhysicalCores, LogicalProcessors = staticInfo.LogicalProcessors, BaseMhz = staticInfo.BaseMhz };

            var rows = proc.Read();
            if (rows != null)
            {
                Dictionary<string, double> total;
                rows.TryGetValue("_Total", out total);
                c.UsagePercent = Usage(total);
                c.EffectiveMhz = Mhz(total);
                // 인스턴스 이름은 "그룹,번호" (예: "0,15"). 그룹·번호 순으로 논리 프로세서 번호를 매긴다
                var cores = rows.Where(kv => !kv.Key.Contains("_Total"))
                    .Select(kv => new { Key = ParseInstance(kv.Key), Row = kv.Value })
                    .Where(x => x.Key != null)
                    .OrderBy(x => x.Key[0]).ThenBy(x => x.Key[1]).ToList();
                for (int i = 0; i < cores.Count; i++)
                    c.PerCore.Add(new CpuCoreSample { Index = i, UsagePercent = Usage(cores[i].Row), EffectiveMhz = Mhz(cores[i].Row) });
                var mhz = c.PerCore.Where(x => x.EffectiveMhz.HasValue).Select(x => x.EffectiveMhz.Value).ToList();
                if (mhz.Count > 0) c.MaxCoreMhz = mhz.Max();
            }
            ReadTemperature(c);
            return c;
        }

        internal static int[] ParseInstance(string name)
        {
            var parts = name.Split(',');
            int g, n;
            if (parts.Length != 2 || !int.TryParse(parts[0], out g) || !int.TryParse(parts[1], out n)) return null;
            return new[] { g, n };
        }

        static double? Usage(Dictionary<string, double> row)
        {
            if (row == null) return null;
            double v;
            if (!row.TryGetValue("% Processor Utility", out v) && !row.TryGetValue("% Processor Time", out v)) return null;
            return Math.Max(0, Math.Min(100, v));
        }

        // 실효 클럭 = 기본 클럭(Processor Frequency) × 성능 비율(% Processor Performance)
        static double? Mhz(Dictionary<string, double> row)
        {
            if (row == null) return null;
            double f, p;
            if (!row.TryGetValue("Processor Frequency", out f) || f <= 0) return null;
            return row.TryGetValue("% Processor Performance", out p) && p > 0 ? f * p / 100.0 : f;
        }

        static CpuInfo LoadStatic()
        {
            var c = new CpuInfo();
            try
            {
                Wmi.Query(null, "SELECT Name, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed FROM Win32_Processor", o =>
                {
                    if (c.Name.Length == 0) c.Name = Wmi.Str(o, "Name");
                    c.PhysicalCores += Convert.ToInt32(o["NumberOfCores"]);
                    c.LogicalProcessors += Convert.ToInt32(o["NumberOfLogicalProcessors"]);
                    c.BaseMhz = Math.Max(c.BaseMhz, Convert.ToInt32(o["MaxClockSpeed"]));
                });
            }
            catch { }
            if (c.LogicalProcessors == 0) c.LogicalProcessors = Environment.ProcessorCount;
            return c;
        }

        void ReadTemperature(CpuInfo c)
        {
            // 1) LibreHardwareMonitor / OpenHardwareMonitor가 실행 중이면 그 WMI 센서 값을 쓴다 (실제 CPU 코어 온도)
            if (DateTime.Now >= nextLhmTry)
            {
                if (TryLhm(c)) return;
                nextLhmTry = DateTime.Now.AddSeconds(lhmNamespace == null ? 15 : 0);
            }
            // 2) ACPI 온도 영역 (메인보드가 제공하는 값. CPU 코어 온도와 다를 수 있음)
            var rows = thermal.Read();
            if (rows != null && rows.Count > 0)
            {
                var kelvin = rows.Values.Select(r => PerfCategoryReader.Get(r, "Temperature", 0)).Where(k => k > 200 && k < 400).ToList();
                if (kelvin.Count > 0)
                {
                    c.TemperatureC = Math.Round(kelvin.Max() - 273.15, 1);
                    c.TemperatureSource = "ACPI 온도 영역 (메인보드 센서)";
                    c.TemperatureNote = "메인보드가 보고하는 값으로 실제 CPU 코어 온도와 다를 수 있습니다.";
                    return;
                }
            }
            c.TemperatureNote = "CPU 코어 온도는 커널 드라이버가 있어야 읽을 수 있어 Windows 기본 기능으로는 확인할 수 없습니다. " +
                                "LibreHardwareMonitor를 실행해 두면 그 값을 가져와 표시합니다.";
        }

        bool TryLhm(CpuInfo c)
        {
            foreach (var ns in lhmNamespace != null ? new[] { lhmNamespace } : new[] { @"root\LibreHardwareMonitor", @"root\OpenHardwareMonitor" })
            {
                var temps = new List<KeyValuePair<string, double>>();
                double? power = null;
                try
                {
                    Wmi.Query(ns, "SELECT Name, Value, Identifier, SensorType FROM Sensor", o =>
                    {
                        string id = Wmi.Str(o, "Identifier").ToLowerInvariant();
                        if (!id.StartsWith("/amdcpu") && !id.StartsWith("/intelcpu")) return;
                        string type = Wmi.Str(o, "SensorType"), name = Wmi.Str(o, "Name");
                        double v = Convert.ToDouble(o["Value"]);
                        if (type == "Temperature") temps.Add(new KeyValuePair<string, double>(name, v));
                        else if (type == "Power" && name.IndexOf("Package", StringComparison.OrdinalIgnoreCase) >= 0) power = v;
                    });
                }
                catch { if (lhmNamespace == ns) lhmNamespace = null; continue; }
                lhmNamespace = ns;
                var pick = PickCpuTemperature(temps);
                if (pick == null) continue;
                c.TemperatureC = Math.Round(pick.Value.Value, 1);
                c.TemperatureSource = (ns.EndsWith("LibreHardwareMonitor") ? "LibreHardwareMonitor: " : "OpenHardwareMonitor: ") + pick.Value.Key;
                c.PackagePowerW = power;
                return true;
            }
            return false;
        }

        // 대표 CPU 온도 센서를 고른다: 패키지/Tctl/Tdie 우선, 없으면 가장 높은 값
        internal static KeyValuePair<string, double>? PickCpuTemperature(List<KeyValuePair<string, double>> temps)
        {
            var valid = temps.Where(t => t.Value > 0 && t.Value < 150).ToList();
            if (valid.Count == 0) return null;
            foreach (var key in new[] { "Tctl/Tdie", "Package", "Tdie", "Tctl", "Core Average", "Core Max" })
            {
                var hit = valid.Where(t => t.Key.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
                if (hit.Count > 0) return hit.OrderByDescending(t => t.Value).First();
            }
            return valid.OrderByDescending(t => t.Value).First();
        }
    }

    // ───────────────────────── 저장소 ─────────────────────────

    sealed class StorageSampler
    {
        readonly PerfCategoryReader disk = new PerfCategoryReader("PhysicalDisk", "Disk Read Bytes/sec", "Disk Write Bytes/sec", "% Idle Time");
        List<PhysicalDiskInfo> diskCache;
        DateTime diskCacheTime = DateTime.MinValue;
        string diskNote = "";
        List<DriveVolumeInfo> networkDrives = new List<DriveVolumeInfo>();
        DateTime networkTime = DateTime.MinValue;

        public StorageInfo Sample()
        {
            var info = new StorageInfo();
            var perf = disk.Read();
            // 성능 카운터 인스턴스 이름 "0 C: D:" → 디스크 번호와 드라이브 문자
            var letters = new Dictionary<int, List<string>>();
            if (perf != null)
                foreach (var name in perf.Keys)
                {
                    int number;
                    var l = ParseDiskInstance(name, out number);
                    if (l != null) letters[number] = l;
                }

            if (diskCache == null || (DateTime.Now - diskCacheTime).TotalSeconds > 60)
            {
                diskCache = LoadDisks(out diskNote);
                diskCacheTime = DateTime.Now;
            }
            foreach (var d in diskCache)
            {
                var copy = new PhysicalDiskInfo
                {
                    Number = d.Number, Model = d.Model, MediaType = d.MediaType, BusType = d.BusType, Health = d.Health,
                    SizeBytes = d.SizeBytes, TemperatureC = d.TemperatureC, WearPercent = d.WearPercent
                };
                List<string> l;
                if (letters.TryGetValue(d.Number, out l)) copy.DriveLetters = l;
                var row = perf == null ? null : perf.FirstOrDefault(kv => { int n; return ParseDiskInstance(kv.Key, out n) != null && n == d.Number; }).Value;
                if (row != null)
                {
                    double v;
                    if (row.TryGetValue("Disk Read Bytes/sec", out v)) copy.ReadBps = v;
                    if (row.TryGetValue("Disk Write Bytes/sec", out v)) copy.WriteBps = v;
                    if (row.TryGetValue("% Idle Time", out v)) copy.ActivePercent = Math.Max(0, Math.Min(100, 100 - v));
                }
                info.Disks.Add(copy);
            }
            info.Note = diskNote;

            foreach (var drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType == DriveType.Network) continue;
                info.Drives.Add(ReadDrive(drive, letters));
            }
            // 네트워크 드라이브는 응답이 느릴 수 있어 60초마다만 갱신
            if ((DateTime.Now - networkTime).TotalSeconds > 60)
            {
                networkDrives = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Network).Select(d => ReadDrive(d, letters)).ToList();
                networkTime = DateTime.Now;
            }
            info.Drives.AddRange(networkDrives);
            return info;
        }

        internal static List<string> ParseDiskInstance(string name, out int number)
        {
            number = -1;
            var parts = name.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0 || !int.TryParse(parts[0], out number)) return null;
            return parts.Skip(1).Where(p => p.Length == 2 && p[1] == ':').Select(p => p.ToUpperInvariant()).ToList();
        }

        static DriveVolumeInfo ReadDrive(DriveInfo d, Dictionary<int, List<string>> letters)
        {
            var v = new DriveVolumeInfo { Name = d.Name, DriveType = DriveTypeName(d.DriveType) };
            string letter = d.Name.Length >= 2 ? d.Name.Substring(0, 2).ToUpperInvariant() : "";
            foreach (var kv in letters) if (kv.Value.Contains(letter)) v.DiskNumber = kv.Key;
            try
            {
                v.Ready = d.IsReady;
                if (!v.Ready) return v;
                v.Label = d.VolumeLabel;
                v.Format = d.DriveFormat;
                v.TotalBytes = d.TotalSize;
                v.FreeBytes = d.TotalFreeSpace;
                v.UsedBytes = v.TotalBytes - v.FreeBytes;
                v.UsedPercent = v.TotalBytes > 0 ? 100.0 * v.UsedBytes / v.TotalBytes : 0;
            }
            catch { v.Ready = false; }
            return v;
        }

        static string DriveTypeName(DriveType t)
        {
            switch (t)
            {
                case DriveType.Fixed: return "고정";
                case DriveType.Removable: return "이동식";
                case DriveType.Network: return "네트워크";
                case DriveType.CDRom: return "CD-ROM";
                case DriveType.Ram: return "RAM";
                default: return "알 수 없음";
            }
        }

        static List<PhysicalDiskInfo> LoadDisks(out string note)
        {
            note = "";
            var list = new List<PhysicalDiskInfo>();
            bool reliabilityDenied = false;
            try
            {
                Wmi.Query(@"root\Microsoft\Windows\Storage", "SELECT * FROM MSFT_PhysicalDisk", o =>
                {
                    int number;
                    if (!int.TryParse(Wmi.Str(o, "DeviceId"), out number)) return;
                    var d = new PhysicalDiskInfo
                    {
                        Number = number,
                        Model = Wmi.Str(o, "FriendlyName"),
                        MediaType = MediaTypeName(ToInt(o["MediaType"])),
                        BusType = BusTypeName(ToInt(o["BusType"])),
                        Health = HealthName(ToInt(o["HealthStatus"])),
                        SizeBytes = Convert.ToInt64(o["Size"])
                    };
                    // 온도·수명은 관리자 권한이 필요하다
                    try
                    {
                        using (var rel = o.GetRelated("MSFT_StorageReliabilityCounter"))
                            foreach (ManagementObject r in rel)
                                using (r)
                                {
                                    int t = ToInt(r["Temperature"]);
                                    if (t > 0 && t < 150) d.TemperatureC = t;
                                    var wear = r["Wear"];
                                    if (wear != null) d.WearPercent = Convert.ToDouble(wear);
                                }
                    }
                    catch (ManagementException ex) { if (ex.ErrorCode == ManagementStatus.AccessDenied) reliabilityDenied = true; }
                    catch (UnauthorizedAccessException) { reliabilityDenied = true; }
                    list.Add(d);
                });
            }
            catch (Exception ex) { note = "물리 디스크 정보를 읽지 못했습니다: " + ex.Message; }
            bool admin = false;
            try { admin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); } catch { }
            if (reliabilityDenied || (!admin && list.All(d => d.TemperatureC == null))) note = "디스크 온도·수명은 관리자 권한으로 실행해야 확인할 수 있습니다.";
            else if (list.Count > 0 && list.All(d => d.TemperatureC == null)) note = "드라이버가 디스크 온도를 제공하지 않습니다.";
            return list.OrderBy(d => d.Number).ToList();
        }

        static int ToInt(object o) { try { return o == null ? -1 : Convert.ToInt32(o); } catch { return -1; } }

        static string MediaTypeName(int v) { return v == 3 ? "HDD" : v == 4 ? "SSD" : v == 5 ? "SCM" : "알 수 없음"; }

        static string HealthName(int v) { return v == 0 ? "정상" : v == 1 ? "경고" : v == 2 ? "비정상" : "알 수 없음"; }

        static string BusTypeName(int v)
        {
            switch (v)
            {
                case 1: return "SCSI";
                case 3: return "ATA";
                case 7: return "USB";
                case 8: return "RAID";
                case 10: return "SAS";
                case 11: return "SATA";
                case 12: return "SD";
                case 15: return "가상 디스크";
                case 16: return "저장소 공간";
                case 17: return "NVMe";
                default: return "기타";
            }
        }
    }

    // ───────────────────────── 개발용 진단 (--hwtest <출력 파일> [측정 초]) ─────────────────────────
    // 하드웨어 모니터를 측정 간격만큼 두 번 측정해 결과를 텍스트로 남긴다. 종료 코드: 0 = 섹션 오류 없음, 1 = 섹션 오류 있음, 3 = 파일 쓰기 실패
    static class HwSelfTest
    {
        public static int Run(string outPath, string secondsArg)
        {
            double seconds;
            if (secondsArg == null || !double.TryParse(secondsArg, out seconds) || seconds <= 0) seconds = 3;
            var sb = new StringBuilder();
            int code = 0;
            try
            {
                using (var m = new HardwareMonitor())
                {
                    var first = m.Sample();
                    sb.AppendLine("first sample " + first.CollectMilliseconds.ToString("0") + "ms");
                    System.Threading.Thread.Sleep(TimeSpan.FromSeconds(seconds));
                    var s = m.Sample();
                    if (s.Errors.Count > 0) code = 1;
                    Dump(sb, s);
                }
            }
            catch (Exception ex) { code = 1; sb.AppendLine("EXCEPTION " + ex); }
            try { File.WriteAllText(outPath, "RESULT " + (code == 0 ? "OK" : "FAIL") + " exit=" + code + "\r\n" + sb, Encoding.UTF8); }
            catch { return 3; }
            return code;
        }

        static string N(double? v, string unit, string fmt = "0.0") { return v.HasValue ? v.Value.ToString(fmt) + unit : "-"; }
        static string B(long? v) { return v.HasValue ? Fmt.Size(v.Value) : "-"; }
        static string Bps(double? v) { return v.HasValue ? Fmt.Size((long)v.Value) + "/s" : "-"; }

        static void Dump(StringBuilder sb, HardwareSnapshot s)
        {
            sb.AppendLine("sample " + s.CollectMilliseconds.ToString("0") + "ms, interval " + s.IntervalSeconds.ToString("0.00") + "s");
            foreach (var e in s.Errors) sb.AppendLine("ERROR " + e);
            var y = s.System;
            sb.AppendLine("[System] " + y.ComputerName + " | " + y.OsName + " " + y.OsVersion + " | board " + y.Motherboard + " | bios " + y.Bios + " | uptime " + y.Uptime + " | admin " + y.IsAdmin);
            var c = s.Cpu;
            sb.AppendLine("[CPU] " + c.Name + " | " + c.PhysicalCores + "C/" + c.LogicalProcessors + "T base " + c.BaseMhz + "MHz | usage " + N(c.UsagePercent, "%") +
                " | eff " + N(c.EffectiveMhz, "MHz", "0") + " max " + N(c.MaxCoreMhz, "MHz", "0") + " | temp " + N(c.TemperatureC, "C") + " (" + c.TemperatureSource + ") power " + N(c.PackagePowerW, "W"));
            if (c.TemperatureNote.Length > 0) sb.AppendLine("  note: " + c.TemperatureNote);
            sb.AppendLine("  cores: " + string.Join(" ", c.PerCore.Select(k => k.Index + ":" + N(k.UsagePercent, "%", "0") + "@" + N(k.EffectiveMhz, "", "0"))));
            foreach (var g in s.Gpus)
            {
                sb.AppendLine("[GPU] " + g.Name + " (" + g.Vendor + (g.IsIntegrated ? ", integrated" : "") + ") luid " + g.Luid + " | src " + g.Source);
                sb.AppendLine("  usage " + N(g.UsagePercent, "%") + " temp " + N(g.TemperatureC, "C") + " warn " + N(g.TemperatureWarningC, "C") +
                    " core " + N(g.CoreClockMhz, "MHz", "0") + "/" + N(g.MaxCoreClockMhz, "MHz", "0") + " mem " + N(g.MemoryClockMhz, "MHz", "0") +
                    " fan " + N(g.FanRpm, "rpm", "0") + " " + N(g.FanPercent, "%", "0") + " power " + N(g.PowerW, "W") + "/" + N(g.PowerLimitW, "W") + " (" + N(g.PowerPercent, "%") + ")");
                sb.AppendLine("  vram " + B(g.DedicatedUsedBytes) + " / " + B(g.DedicatedTotalBytes) + "  shared " + B(g.SharedUsedBytes) + " / " + B(g.SharedTotalBytes));
                sb.AppendLine("  engines " + string.Join(", ", g.Engines.Take(6).Select(e => e.EngineType + " " + e.UsagePercent.ToString("0.0") + "%")));
                foreach (var p in g.TopProcesses.Take(5)) sb.AppendLine("  proc " + p.Pid + " " + p.Name + " " + p.UsagePercent.ToString("0.0") + "% " + Fmt.Size(p.DedicatedBytes));
                if (g.Note.Length > 0) sb.AppendLine("  note: " + g.Note);
            }
            var n = s.Network;
            sb.AppendLine("[Net] total up " + Bps(n.TotalSendBps) + " down " + Bps(n.TotalReceiveBps) + " | per-process " + n.PerProcessSource + " bytes=" + n.PerProcessBytesAvailable);
            if (n.PerProcessNote.Length > 0) sb.AppendLine("  note: " + n.PerProcessNote);
            foreach (var a in n.Adapters) sb.AppendLine("  adapter " + a.Name + " (" + a.Type + ", " + (a.LinkSpeedBps / 1e6).ToString("0") + "Mbps, " + a.IPv4 + ") up " + Bps(a.SendBps) + " down " + Bps(a.ReceiveBps));
            foreach (var p in n.TopProcesses.Take(8)) sb.AppendLine("  proc " + p.Pid + " " + p.Name + " up " + Bps(p.SendBps) + " down " + Bps(p.ReceiveBps) + " total " + Fmt.Size(p.TotalSentBytes) + "/" + Fmt.Size(p.TotalReceivedBytes) + " conn " + p.Connections);
            var st = s.Storage;
            foreach (var d in st.Disks) sb.AppendLine("[Disk " + d.Number + "] " + d.Model + " | " + d.MediaType + " " + d.BusType + " | " + d.Health + " | " + Fmt.Size(d.SizeBytes) + " | " + string.Join(",", d.DriveLetters) +
                " | read " + Bps(d.ReadBps) + " write " + Bps(d.WriteBps) + " active " + N(d.ActivePercent, "%") + " | temp " + N(d.TemperatureC, "C", "0") + " wear " + N(d.WearPercent, "%", "0"));
            foreach (var v in st.Drives) sb.AppendLine("[Drive] " + v.Name + " " + v.Label + " (" + v.DriveType + ", " + v.Format + ") ready " + v.Ready + " | " + Fmt.Size(v.UsedBytes) + " / " + Fmt.Size(v.TotalBytes) + " (" + v.UsedPercent.ToString("0.0") + "%) disk " + v.DiskNumber);
            if (st.Note.Length > 0) sb.AppendLine("  note: " + st.Note);
        }
    }

    // ───────────────────────── 시스템 요약 ─────────────────────────

    sealed class SystemSummarySampler
    {
        [DllImport("kernel32.dll")] static extern ulong GetTickCount64();

        SystemSummary staticInfo;

        public SystemSummary Sample()
        {
            if (staticInfo == null) staticInfo = LoadStatic();
            return new SystemSummary
            {
                ComputerName = staticInfo.ComputerName, OsName = staticInfo.OsName, OsVersion = staticInfo.OsVersion,
                Motherboard = staticInfo.Motherboard, Bios = staticInfo.Bios, IsAdmin = staticInfo.IsAdmin,
                Uptime = TimeSpan.FromMilliseconds(GetTickCount64())
            };
        }

        static SystemSummary LoadStatic()
        {
            var s = new SystemSummary { ComputerName = Environment.MachineName };
            try { s.IsAdmin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); } catch { }
            try
            {
                Wmi.Query(null, "SELECT Caption, Version, BuildNumber FROM Win32_OperatingSystem", o =>
                {
                    s.OsName = Wmi.Str(o, "Caption");
                    s.OsVersion = Wmi.Str(o, "Version");
                });
            }
            catch { s.OsName = Environment.OSVersion.VersionString; }
            try { Wmi.Query(null, "SELECT Manufacturer, Product FROM Win32_BaseBoard", o => s.Motherboard = (Wmi.Str(o, "Manufacturer") + " " + Wmi.Str(o, "Product")).Trim()); } catch { }
            try { Wmi.Query(null, "SELECT Manufacturer, SMBIOSBIOSVersion FROM Win32_BIOS", o => s.Bios = (Wmi.Str(o, "Manufacturer") + " " + Wmi.Str(o, "SMBIOSBIOSVersion")).Trim()); } catch { }
            return s;
        }
    }
}
