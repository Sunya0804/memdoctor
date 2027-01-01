using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace MemDoctor
{
    // GPU 정보: 제조사와 무관한 D3DKMT(작업 관리자와 같은 출처: 온도·팬·클럭)와 성능 카운터(사용률·메모리),
    // NVIDIA는 NVML(드라이버에 포함된 nvml.dll)로 온도·클럭·팬·전력을 보강한다.
    sealed class GpuSampler : IDisposable
    {
        readonly PerfCategoryReader engines = new PerfCategoryReader("GPU Engine", "Utilization Percentage");
        readonly PerfCategoryReader adapterMem = new PerfCategoryReader("GPU Adapter Memory", "Dedicated Usage", "Shared Usage");
        readonly PerfCategoryReader processMem = new PerfCategoryReader("GPU Process Memory", "Dedicated Usage");
        List<D3dkmtAdapter> adapters;
        DateTime adaptersTime = DateTime.MinValue;
        NvmlSession nvml;

        public List<GpuInfo> Sample()
        {
            if (adapters == null || (DateTime.Now - adaptersTime).TotalMinutes > 5)
            {
                if (adapters != null) foreach (var a in adapters) a.Dispose();
                adapters = D3dkmtAdapter.Enumerate();
                adaptersTime = DateTime.Now;
            }
            if (nvml == null) nvml = NvmlSession.Open();

            var engineRows = engines.Read();
            var memRows = adapterMem.Read();
            var procMemRows = processMem.Read();
            var usage = GpuCounterMath.Aggregate(engineRows, procMemRows);

            var list = new List<GpuInfo>();
            foreach (var a in adapters)
            {
                var g = new GpuInfo { Name = a.Name, Vendor = a.Vendor, Luid = a.Luid, IsIntegrated = a.IsIntegrated };
                var sources = new List<string>();
                var notes = new List<string>();
                g.DedicatedTotalBytes = a.DedicatedTotal > 0 ? (long?)a.DedicatedTotal : null;
                g.SharedTotalBytes = a.SharedTotal > 0 ? (long?)a.SharedTotal : null;

                if (a.ReadPerf(g)) sources.Add("D3DKMT");

                AdapterUsage u;
                if (usage.TryGetValue(a.Luid, out u))
                {
                    g.UsagePercent = u.UsagePercent;
                    g.Engines = u.Engines;
                    g.TopProcesses = u.Processes;
                    sources.Add("성능 카운터");
                }
                var mem = memRows == null ? null : memRows.Where(kv => GpuCounterMath.LuidOf(kv.Key) == a.Luid).Select(kv => kv.Value).ToList();
                if (mem != null && mem.Count > 0)
                {
                    g.DedicatedUsedBytes = (long)mem.Sum(r => PerfCategoryReader.Get(r, "Dedicated Usage", 0));
                    g.SharedUsedBytes = (long)mem.Sum(r => PerfCategoryReader.Get(r, "Shared Usage", 0));
                }

                if (nvml != null && a.Vendor == "NVIDIA")
                {
                    var dev = nvml.Find(a.Bus, a.Name, adapters.Count(x => x.Vendor == "NVIDIA"));
                    if (dev != null && nvml.Read(dev, g)) sources.Add("NVML");
                }
                else if (a.Vendor == "NVIDIA" && NvmlSession.LastError != null) notes.Add("NVML 사용 불가: " + NvmlSession.LastError);

                if (g.TemperatureC == null) notes.Add("드라이버가 온도를 제공하지 않습니다.");
                if (g.FanRpm == null && g.FanPercent == null && !g.IsIntegrated) notes.Add("팬 속도를 제공하지 않습니다.");
                if (g.PowerW == null && a.Vendor != "NVIDIA") notes.Add("전력(W)은 NVIDIA GPU에서만 표시됩니다.");
                g.Source = string.Join(", ", sources);
                g.Note = string.Join(" ", notes);
                list.Add(g);
            }
            return list;
        }

        public void Dispose()
        {
            if (adapters != null) foreach (var a in adapters) a.Dispose();
            adapters = null;
            if (nvml != null) nvml.Dispose();
            nvml = null;
        }
    }

    class AdapterUsage
    {
        public double UsagePercent;
        public List<GpuEngineUsage> Engines = new List<GpuEngineUsage>();
        public List<GpuProcessUsage> Processes = new List<GpuProcessUsage>();
    }

    // GPU 성능 카운터 인스턴스 이름 해석과 집계 (테스트 가능한 순수 함수)
    static class GpuCounterMath
    {
        // pid_1234_luid_0x00000000_0x0000D1B5_phys_0_eng_3_engtype_3D
        static readonly Regex EngineName = new Regex(@"^pid_(\d+)_luid_(0x[0-9a-fA-F]+)_(0x[0-9a-fA-F]+)_phys_(\d+)_eng_(\d+)_engtype_(.*)$", RegexOptions.Compiled);
        static readonly Regex LuidPart = new Regex(@"luid_(0x[0-9a-fA-F]+)_(0x[0-9a-fA-F]+)", RegexOptions.Compiled);
        static readonly Regex PidPart = new Regex(@"^pid_(\d+)_", RegexOptions.Compiled);

        public static string FormatLuid(uint high, uint low) { return "0x" + high.ToString("X8") + "_0x" + low.ToString("X8"); }

        public static string LuidOf(string instance)
        {
            var m = LuidPart.Match(instance);
            if (!m.Success) return null;
            uint hi, lo;
            if (!TryHex(m.Groups[1].Value, out hi) || !TryHex(m.Groups[2].Value, out lo)) return null;
            return FormatLuid(hi, lo);
        }

        static bool TryHex(string s, out uint v)
        {
            return uint.TryParse(s.Substring(2), System.Globalization.NumberStyles.HexNumber, null, out v);
        }

        // 엔진별로 모든 프로세스 사용률을 더하고, 어댑터 사용률 = 가장 바쁜 엔진 (작업 관리자 방식).
        // 프로세스 사용률 = 그 프로세스가 가장 많이 쓴 엔진의 값.
        public static Dictionary<string, AdapterUsage> Aggregate(Dictionary<string, Dictionary<string, double>> engineRows,
            Dictionary<string, Dictionary<string, double>> processMemRows)
        {
            var result = new Dictionary<string, AdapterUsage>();
            if (engineRows == null) return result;
            var perEngine = new Dictionary<string, Dictionary<string, double>>();   // luid → (phys_eng → 합)
            var engineType = new Dictionary<string, string>();                       // luid|phys_eng → engtype
            var perProcess = new Dictionary<string, Dictionary<int, double>>();      // luid → (pid → 최대 엔진 값)
            foreach (var kv in engineRows)
            {
                var m = EngineName.Match(kv.Key);
                if (!m.Success) continue;
                string luid = LuidOf(kv.Key);
                if (luid == null) continue;
                int pid = int.Parse(m.Groups[1].Value);
                string engine = m.Groups[4].Value + "_" + m.Groups[5].Value;
                double v = PerfCategoryReader.Get(kv.Value, "Utilization Percentage", 0);
                Dictionary<string, double> eng;
                if (!perEngine.TryGetValue(luid, out eng)) perEngine[luid] = eng = new Dictionary<string, double>();
                double cur;
                eng.TryGetValue(engine, out cur);
                eng[engine] = cur + v;
                engineType[luid + "|" + engine] = m.Groups[6].Value;
                Dictionary<int, double> procs;
                if (!perProcess.TryGetValue(luid, out procs)) perProcess[luid] = procs = new Dictionary<int, double>();
                double pv;
                procs.TryGetValue(pid, out pv);
                if (v > pv) procs[pid] = v;
            }
            var dedicated = new Dictionary<string, Dictionary<int, long>>();
            if (processMemRows != null)
                foreach (var kv in processMemRows)
                {
                    var pm = PidPart.Match(kv.Key);
                    string luid = LuidOf(kv.Key);
                    if (!pm.Success || luid == null) continue;
                    Dictionary<int, long> d;
                    if (!dedicated.TryGetValue(luid, out d)) dedicated[luid] = d = new Dictionary<int, long>();
                    int pid = int.Parse(pm.Groups[1].Value);
                    long cur;
                    d.TryGetValue(pid, out cur);
                    d[pid] = cur + (long)PerfCategoryReader.Get(kv.Value, "Dedicated Usage", 0);
                }

            foreach (var kv in perEngine)
            {
                var u = new AdapterUsage { UsagePercent = Math.Min(100, kv.Value.Count == 0 ? 0 : kv.Value.Values.Max()) };
                u.Engines = kv.Value
                    .GroupBy(e => engineType[kv.Key + "|" + e.Key])
                    .Select(g => new GpuEngineUsage { EngineType = g.Key, UsagePercent = Math.Min(100, g.Max(e => e.Value)) })
                    .OrderByDescending(e => e.UsagePercent).ThenBy(e => e.EngineType).ToList();
                Dictionary<int, long> mem;
                dedicated.TryGetValue(kv.Key, out mem);
                u.Processes = perProcess[kv.Key]
                    .Select(p =>
                    {
                        long b = 0;
                        if (mem != null) mem.TryGetValue(p.Key, out b);
                        return new GpuProcessUsage { Pid = p.Key, UsagePercent = Math.Min(100, p.Value), DedicatedBytes = b };
                    })
                    .Where(p => p.UsagePercent >= 0.05 || p.DedicatedBytes > 0)
                    .OrderByDescending(p => p.UsagePercent).ThenByDescending(p => p.DedicatedBytes)
                    .Take(10).ToList();
                foreach (var p in u.Processes) p.Name = ProcessNames.Get(p.Pid);
                result[kv.Key] = u;
            }
            return result;
        }
    }

    // ───────────────────────── D3DKMT (gdi32) ─────────────────────────

    sealed class D3dkmtAdapter : IDisposable
    {
        const int KmtqAdapterRegistryInfo = 8, KmtqAdapterAddress = 6, KmtqSegmentSize = 3, KmtqAdapterType = 15;
        const int KmtqNodePerfData = 61, KmtqAdapterPerfData = 62, KmtqAdapterPerfDataCaps = 63;

        [StructLayout(LayoutKind.Sequential)]
        struct QUERYADAPTERINFO { public uint hAdapter; public int Type; public IntPtr pData; public uint DataSize; }

        [StructLayout(LayoutKind.Sequential)]
        struct ENUMADAPTERS2 { public uint NumAdapters; public IntPtr pAdapters; }

        [DllImport("gdi32.dll")] static extern int D3DKMTEnumAdapters2(ref ENUMADAPTERS2 p);
        [DllImport("gdi32.dll")] static extern int D3DKMTQueryAdapterInfo(ref QUERYADAPTERINFO p);
        [DllImport("gdi32.dll")] static extern int D3DKMTCloseAdapter(ref uint hAdapter);

        public uint Handle;
        public string Name = "", Vendor = "", Luid = "";
        public uint Bus = uint.MaxValue;
        public long DedicatedTotal, SharedTotal;
        public bool IsIntegrated;
        int nodeCount = -1;

        const int AdapterInfoSize = 20; // D3DKMT_ADAPTERINFO: hAdapter(4) + LUID(8) + NumOfSources(4) + bPrecisePresentRegionsPreferred(4)

        public static List<D3dkmtAdapter> Enumerate()
        {
            var list = new List<D3dkmtAdapter>();
            var e = new ENUMADAPTERS2();
            if (D3DKMTEnumAdapters2(ref e) != 0 || e.NumAdapters == 0 || e.NumAdapters > 64) return list;
            IntPtr buf = Marshal.AllocHGlobal((int)(AdapterInfoSize * e.NumAdapters));
            try
            {
                e.pAdapters = buf;
                if (D3DKMTEnumAdapters2(ref e) != 0) return list;
                var seen = new HashSet<string>();
                for (int i = 0; i < e.NumAdapters; i++)
                {
                    int o = i * AdapterInfoSize;
                    var a = new D3dkmtAdapter { Handle = (uint)Marshal.ReadInt32(buf, o) };
                    uint low = (uint)Marshal.ReadInt32(buf, o + 4), high = (uint)Marshal.ReadInt32(buf, o + 8);
                    a.Luid = GpuCounterMath.FormatLuid(high, low);
                    if (!seen.Add(a.Luid) || !a.Init()) { a.Dispose(); continue; }
                    list.Add(a);
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
            return list;
        }

        int Query(int type, IntPtr data, int size)
        {
            var q = new QUERYADAPTERINFO { hAdapter = Handle, Type = type, pData = data, DataSize = (uint)size };
            return D3DKMTQueryAdapterInfo(ref q);
        }

        // 지정 크기 버퍼를 0으로 채워 넘기고, 성공하면 read를 호출한다. prepare로 입력 필드를 채울 수 있다.
        bool Query(int type, int size, Action<IntPtr> prepare, Action<IntPtr> read)
        {
            IntPtr p = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.Copy(new byte[size], 0, p, size);
                if (prepare != null) prepare(p);
                if (Query(type, p, size) != 0) return false;
                read(p);
                return true;
            }
            finally { Marshal.FreeHGlobal(p); }
        }

        bool Init()
        {
            // 렌더링을 못 하는 어댑터, 소프트웨어(Microsoft Basic Render), 간접 디스플레이 어댑터는 제외
            uint flags = 0;
            if (Query(KmtqAdapterType, 4, null, p => flags = (uint)Marshal.ReadInt32(p)))
            {
                bool render = (flags & 1) != 0, software = (flags & 4) != 0, indirect = (flags & 0x40) != 0;
                if (!render || software || indirect) return false;
            }
            Query(KmtqAdapterRegistryInfo, 260 * 2 * 4, null, p => Name = Marshal.PtrToStringUni(p, 260).TrimEnd('\0').Trim());
            if (Name.IndexOf("Basic Render", StringComparison.OrdinalIgnoreCase) >= 0) return false;
            if (Name.Length == 0) Name = "GPU " + Luid;
            Vendor = VendorOf(Name);
            Query(KmtqAdapterAddress, 12, null, p => Bus = (uint)Marshal.ReadInt32(p, 0));
            Query(KmtqSegmentSize, 24, null, p =>
            {
                DedicatedTotal = Marshal.ReadInt64(p, 0);
                SharedTotal = Marshal.ReadInt64(p, 16);
            });
            IsIntegrated = Vendor == "Intel" || DedicatedTotal < (1L << 30);
            return true;
        }

        internal static string VendorOf(string name)
        {
            if (name.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("GeForce", StringComparison.OrdinalIgnoreCase) >= 0) return "NVIDIA";
            if (name.IndexOf("AMD", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("Radeon", StringComparison.OrdinalIgnoreCase) >= 0) return "AMD";
            if (name.IndexOf("Intel", StringComparison.OrdinalIgnoreCase) >= 0) return "Intel";
            return "";
        }

        // 온도·팬·메모리 클럭(ADAPTERPERFDATA), 경고 온도(CAPS), 코어 클럭(NODEPERFDATA). WDDM 2.4+ 드라이버 필요.
        public bool ReadPerf(GpuInfo g)
        {
            bool any = false;
            ulong maxFanRpm = 0;
            Query(KmtqAdapterPerfDataCaps, 40, null, p =>
            {
                maxFanRpm = (uint)Marshal.ReadInt32(p, 24);
                uint warn = (uint)Marshal.ReadInt32(p, 32);
                if (warn > 0 && warn < 2000) g.TemperatureWarningC = warn / 10.0;
            });
            if (Query(KmtqAdapterPerfData, 64, null, p =>
            {
                long memHz = Marshal.ReadInt64(p, 8);
                uint fan = (uint)Marshal.ReadInt32(p, 48), power = (uint)Marshal.ReadInt32(p, 52), temp = (uint)Marshal.ReadInt32(p, 56);
                if (temp > 0 && temp < 2000) g.TemperatureC = temp / 10.0;
                if (fan > 0 || maxFanRpm > 0) g.FanRpm = fan;
                if (memHz > 0) g.MemoryClockMhz = memHz / 1e6;
                if (power > 0 && power <= 1500) g.PowerPercent = power / 10.0;
            })) any = true;

            // 노드(엔진)별 클럭: 0번 노드(보통 3D)를 코어 클럭으로 쓰고, 없으면 가장 높은 값
            double? first = null, firstMax = null, best = null, bestMax = null;
            int limit = nodeCount >= 0 ? nodeCount : 32;
            int found = 0;
            for (int node = 0; node < limit; node++)
            {
                int n = node;
                bool ok = Query(KmtqNodePerfData, 56, p => Marshal.WriteInt32(p, 0, n), p =>
                {
                    long f = Marshal.ReadInt64(p, 8), fmax = Marshal.ReadInt64(p, 16);
                    if (f <= 0) return;
                    double mhz = f / 1e6, maxMhz = fmax > 0 ? fmax / 1e6 : 0;
                    if (n == 0) { first = mhz; firstMax = maxMhz > 0 ? (double?)maxMhz : null; }
                    if (best == null || mhz > best) { best = mhz; bestMax = maxMhz > 0 ? (double?)maxMhz : null; }
                });
                if (!ok) break;
                found = node + 1;
            }
            if (nodeCount < 0) nodeCount = found;
            if (first.HasValue || best.HasValue)
            {
                g.CoreClockMhz = first ?? best;
                g.MaxCoreClockMhz = first.HasValue ? firstMax : bestMax;
                any = true;
            }
            return any;
        }

        public void Dispose()
        {
            if (Handle == 0) return;
            uint h = Handle;
            Handle = 0;
            try { D3DKMTCloseAdapter(ref h); } catch { }
        }
    }

    // ───────────────────────── NVML (nvml.dll, NVIDIA 드라이버 포함) ─────────────────────────

    sealed class NvmlDevice
    {
        public IntPtr Handle;
        public uint Bus;
        public string Name = "";
    }

    sealed class NvmlSession : IDisposable
    {
        [DllImport("nvml.dll")] static extern int nvmlInit_v2();
        [DllImport("nvml.dll")] static extern int nvmlShutdown();
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetCount_v2(out uint count);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
        [DllImport("nvml.dll", CharSet = CharSet.Ansi)] static extern int nvmlDeviceGetName(IntPtr device, StringBuilder name, uint length);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetPciInfo_v3(IntPtr device, IntPtr pci);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetTemperature(IntPtr device, int sensor, out uint temp);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetClockInfo(IntPtr device, int type, out uint mhz);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetMaxClockInfo(IntPtr device, int type, out uint mhz);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetFanSpeed(IntPtr device, out uint percent);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetEnforcedPowerLimit(IntPtr device, out uint milliwatts);

        const int ClockGraphics = 0, ClockMem = 2, TempGpu = 0;
        public static string LastError;
        readonly List<NvmlDevice> devices = new List<NvmlDevice>();
        static DateTime nextTry = DateTime.MinValue;

        public static NvmlSession Open()
        {
            if (DateTime.Now < nextTry) return null;
            nextTry = DateTime.Now.AddMinutes(1);
            try
            {
                int st = nvmlInit_v2();
                if (st != 0) { LastError = "초기화 실패 (코드 " + st + ")"; return null; }
                var s = new NvmlSession();
                uint count;
                if (nvmlDeviceGetCount_v2(out count) == 0)
                    for (uint i = 0; i < count && i < 16; i++)
                    {
                        IntPtr h;
                        if (nvmlDeviceGetHandleByIndex_v2(i, out h) != 0) continue;
                        var d = new NvmlDevice { Handle = h, Bus = uint.MaxValue };
                        var sb = new StringBuilder(96);
                        if (nvmlDeviceGetName(h, sb, (uint)sb.Capacity) == 0) d.Name = sb.ToString();
                        IntPtr pci = Marshal.AllocHGlobal(256);
                        try
                        {
                            Marshal.Copy(new byte[256], 0, pci, 256);
                            // nvmlPciInfo_t: busIdLegacy[16], domain, bus(오프셋 20), device, ...
                            if (nvmlDeviceGetPciInfo_v3(h, pci) == 0) d.Bus = (uint)Marshal.ReadInt32(pci, 20);
                        }
                        catch (EntryPointNotFoundException) { }
                        finally { Marshal.FreeHGlobal(pci); }
                        s.devices.Add(d);
                    }
                LastError = null;
                return s;
            }
            catch (DllNotFoundException) { LastError = "nvml.dll 없음"; }
            catch (EntryPointNotFoundException ex) { LastError = "지원하지 않는 드라이버 (" + ex.Message + ")"; }
            catch (Exception ex) { LastError = ex.Message; }
            return null;
        }

        // PCI 버스 번호로 찾고, 실패하면 이름, NVIDIA 어댑터가 하나뿐이면 첫 장치
        public NvmlDevice Find(uint bus, string name, int nvidiaAdapters)
        {
            var hit = devices.FirstOrDefault(d => bus != uint.MaxValue && d.Bus == bus);
            if (hit != null) return hit;
            hit = devices.FirstOrDefault(d => d.Name.Length > 0 && name.IndexOf(d.Name, StringComparison.OrdinalIgnoreCase) >= 0);
            if (hit != null) return hit;
            return nvidiaAdapters == 1 && devices.Count == 1 ? devices[0] : null;
        }

        public bool Read(NvmlDevice d, GpuInfo g)
        {
            bool any = false;
            uint v;
            if (nvmlDeviceGetTemperature(d.Handle, TempGpu, out v) == 0 && v > 0 && v < 150) { g.TemperatureC = v; any = true; }
            if (nvmlDeviceGetClockInfo(d.Handle, ClockGraphics, out v) == 0) { g.CoreClockMhz = v; any = true; }
            if (nvmlDeviceGetMaxClockInfo(d.Handle, ClockGraphics, out v) == 0 && v > 0) g.MaxCoreClockMhz = v;
            if (nvmlDeviceGetClockInfo(d.Handle, ClockMem, out v) == 0 && v > 0) g.MemoryClockMhz = v;
            if (nvmlDeviceGetFanSpeed(d.Handle, out v) == 0 && v <= 100) g.FanPercent = v;
            if (nvmlDeviceGetPowerUsage(d.Handle, out v) == 0) g.PowerW = v / 1000.0;
            if (nvmlDeviceGetEnforcedPowerLimit(d.Handle, out v) == 0 && v > 0) g.PowerLimitW = v / 1000.0;
            return any;
        }

        public void Dispose()
        {
            try { nvmlShutdown(); } catch { }
        }
    }
}
