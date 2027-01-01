using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

// 하드웨어 모니터 백엔드 검증. BackendTests.Main에서 함께 실행된다.
namespace MemDoctor.Tests
{
    static class HwTests
    {
        public static IEnumerable<KeyValuePair<string, Action>> All(string outDir)
        {
            yield return T("HW: CPU 인스턴스 이름 해석", CpuInstance);
            yield return T("HW: CPU 온도 센서 선택", CpuTemperaturePick);
            yield return T("HW: 디스크 인스턴스 이름 해석", DiskInstance);
            yield return T("HW: GPU LUID 정규화", GpuLuid);
            yield return T("HW: GPU 엔진·프로세스 집계", GpuAggregate);
            yield return T("HW: GPU 제조사 판별", GpuVendor);
            yield return T("HW: 전송 속도 계산", NetRate);
            yield return T("HW: TCP 연결 표 파서 경계", TcpParse);
            yield return T("HW: ETW 네트워크 이벤트 해석", EtwParse);
            yield return T("HW: ETW 세션 시작/정리", EtwSession);
            yield return T("HW: ETW 두 번째 창은 세션을 빼앗지 않음", EtwOwnerLock);
            yield return T("HW: PDH 카운터 읽기 (실제)", PdhReader);
            yield return T("HW: 실제 측정 2회", () => RealSample(outDir));
            yield return T("HW: Sample 동시 호출", ConcurrentSample);
            yield return T("HW: 프로세스 목록 파서", ProcessParse);
            yield return T("HW: 프로세스 비율 계산", ProcessRates);
            yield return T("HW: 프로세스 표본 첫 표본과 짧은 간격", ProcessSamplerStates);
            yield return T("HW: 같은 이름 프로그램 묶기", ProcessGrouping);
            yield return T("HW: 프로그램 상위 10개 추리기", ProcessTop10);
            yield return T("HW: 프로세스 실제 수집", () => ProcessReal(outDir));
            yield return T("HW: Dispose 후 Sample 거부", DisposedSample);
            yield return T("HW: --hwtest 쓰기 실패 → 3", () => HwSelfTestWriteFailure(outDir));
        }

        static KeyValuePair<string, Action> T(string n, Action a) { return new KeyValuePair<string, Action>(n, a); }
        static void Check(bool c, string m) { if (!c) throw new Exception(m); }
        static void Equal<TV>(TV e, TV a, string w) { if (!EqualityComparer<TV>.Default.Equals(e, a)) throw new Exception(w + ": expected " + e + ", actual " + a); }

        static void CpuInstance()
        {
            var k = CpuSampler.ParseInstance("1,15");
            Check(k != null && k[0] == 1 && k[1] == 15, "그룹,번호");
            Check(CpuSampler.ParseInstance("_Total") == null, "_Total 제외");
            Check(CpuSampler.ParseInstance("0,_Total") == null, "그룹 합계 제외");
        }

        static void CpuTemperaturePick()
        {
            var t = new List<KeyValuePair<string, double>>
            {
                new KeyValuePair<string, double>("CCD1 (Tdie)", 61),
                new KeyValuePair<string, double>("Core (Tctl/Tdie)", 65),
                new KeyValuePair<string, double>("Bogus", 300),
            };
            Equal("Core (Tctl/Tdie)", CpuSampler.PickCpuTemperature(t).Value.Key, "Tctl/Tdie 우선");
            t = new List<KeyValuePair<string, double>> { new KeyValuePair<string, double>("Core #1", 50), new KeyValuePair<string, double>("Core #2", 55) };
            Equal(55.0, CpuSampler.PickCpuTemperature(t).Value.Value, "이름 일치 없으면 최댓값");
            Check(CpuSampler.PickCpuTemperature(new List<KeyValuePair<string, double>> { new KeyValuePair<string, double>("x", -1) }) == null, "유효값 없음");
        }

        static void DiskInstance()
        {
            int n;
            var l = StorageSampler.ParseDiskInstance("1 d: E:", out n);
            Check(n == 1 && l.SequenceEqual(new[] { "D:", "E:" }), "번호·문자");
            l = StorageSampler.ParseDiskInstance("2", out n);
            Check(n == 2 && l.Count == 0, "문자 없는 디스크");
            Check(StorageSampler.ParseDiskInstance("_Total", out n) == null, "_Total 제외");
        }

        static void GpuLuid()
        {
            Equal("0x00000000_0x0001160A", GpuCounterMath.LuidOf("pid_1_luid_0x00000000_0x0001160a_phys_0_eng_0_engtype_3D"), "소문자 → 대문자 8자리");
            Equal("0x00000000_0x0001160A", GpuCounterMath.LuidOf("luid_0x0_0x1160A_phys_0"), "짧은 hex");
            Check(GpuCounterMath.LuidOf("garbage") == null, "형식 불일치");
        }

        static Dictionary<string, double> U(double v) { return new Dictionary<string, double> { { "Utilization Percentage", v } }; }

        static void GpuAggregate()
        {
            const string L = "luid_0x00000000_0x0000AAAA_phys_0";
            var rows = new Dictionary<string, Dictionary<string, double>>
            {
                { "pid_999901_" + L + "_eng_0_engtype_3D", U(30) },
                { "pid_999902_" + L + "_eng_0_engtype_3D", U(25) },
                { "pid_999902_" + L + "_eng_1_engtype_Copy", U(5) },
                { "pid_999903_" + L + "_eng_2_engtype_VideoDecode", U(80) },
                { "pid_999903_" + L + "_eng_0_engtype_3D", U(70) },  // 3D 합 125 → 100으로 제한
                { "not_an_engine_instance", U(99) },
            };
            var mem = new Dictionary<string, Dictionary<string, double>>
            {
                { "pid_999902_" + L, new Dictionary<string, double> { { "Dedicated Usage", 1024 } } },
            };
            var r = GpuCounterMath.Aggregate(rows, mem);
            Check(r.Count == 1, "어댑터 1개");
            var u = r["0x00000000_0x0000AAAA"];
            Equal(100.0, u.UsagePercent, "가장 바쁜 엔진(3D 합 125 → 100)");
            Equal("3D", u.Engines[0].EngineType, "엔진 정렬");
            Equal(80.0, u.Engines.First(e => e.EngineType == "VideoDecode").UsagePercent, "VideoDecode");
            var p3 = u.Processes.First(p => p.Pid == 999903);
            Equal(80.0, p3.UsagePercent, "프로세스는 최대 엔진 값");
            Equal(1024L, u.Processes.First(p => p.Pid == 999902).DedicatedBytes, "전용 메모리 연결");
            Equal(999903, u.Processes[0].Pid, "사용률 높은 순");
            Check(GpuCounterMath.Aggregate(null, null).Count == 0, "카운터 없음");
        }

        static void GpuVendor()
        {
            Equal("NVIDIA", D3dkmtAdapter.VendorOf("NVIDIA GeForce RTX 4070 Ti SUPER"), "NVIDIA");
            Equal("AMD", D3dkmtAdapter.VendorOf("AMD Radeon(TM) Graphics"), "AMD");
            Equal("Intel", D3dkmtAdapter.VendorOf("Intel(R) UHD Graphics 770"), "Intel");
            Equal("", D3dkmtAdapter.VendorOf("Virtual Display"), "기타");
        }

        static void NetRate()
        {
            Equal(500.0, NetworkSampler.Rate(1000, 2000, 2), "기본");
            Equal(0.0, NetworkSampler.Rate(2000, 1000, 2), "카운터 초기화");
            Equal(0.0, NetworkSampler.Rate(0, 1000, 0), "간격 0");
        }

        static void TcpParse()
        {
            IntPtr b = Marshal.AllocHGlobal(4 + 24 * 3);
            try
            {
                Marshal.Copy(new byte[4 + 24 * 3], 0, b, 4 + 24 * 3);
                Marshal.WriteInt32(b, 0, 1000); // 항목 수 과대 보고
                for (int i = 0; i < 3; i++)
                {
                    Marshal.WriteInt32(b, 4 + i * 24, i == 2 ? 2 : 5);   // 상태 (2 = LISTEN)
                    Marshal.WriteInt32(b, 4 + i * 24 + 20, i == 0 ? 77 : 88);
                }
                var counts = new Dictionary<int, int>();
                TcpTable.Parse(b, 4 + 24 * 3, 24, 0, 20, counts);
                Check(counts.Count == 2 && counts[77] == 1 && counts[88] == 1, "ESTABLISHED만, 버퍼 안만: " + string.Join(",", counts));
                counts.Clear();
                TcpTable.Parse(b, 3, 24, 0, 20, counts);
                Check(counts.Count == 0, "짧은 버퍼");
            }
            finally { Marshal.FreeHGlobal(b); }
        }

        static void EtwParse()
        {
            IntPtr b = Marshal.AllocHGlobal(16);
            try
            {
                Marshal.WriteInt32(b, 0, 1234);
                Marshal.WriteInt32(b, 4, 1500);
                int pid, size; bool send;
                Check(EtwNetworkTrace.TryParse(10, b, 16, out pid, out size, out send) && send && pid == 1234 && size == 1500, "TCPv4 송신");
                Check(EtwNetworkTrace.TryParse(43, b, 16, out pid, out size, out send) && !send, "UDPv4 수신");
                Check(EtwNetworkTrace.TryParse(59, b, 16, out pid, out size, out send) && !send, "UDPv6 수신");
                Check(!EtwNetworkTrace.TryParse(12, b, 16, out pid, out size, out send), "연결 이벤트는 무시");
                Check(!EtwNetworkTrace.TryParse(10, b, 7, out pid, out size, out send), "짧은 페이로드");
                Check(!EtwNetworkTrace.TryParse(10, IntPtr.Zero, 16, out pid, out size, out send), "널 페이로드");
            }
            finally { Marshal.FreeHGlobal(b); }
        }

        static void EtwSession()
        {
            using (var t = new EtwNetworkTrace())
            {
                bool ok = t.Start();
                Console.WriteLine("      etw running=" + t.Running + " error=" + t.Error);
                Check(ok == t.Running, "Start 반환값과 Running 일치");
                if (!ok) Check(!string.IsNullOrEmpty(t.Error), "실패 이유 기록");
            }
            // 정리 뒤 다시 시작할 수 있어야 한다 (세션이 남아 있지 않음)
            using (var t = new EtwNetworkTrace())
            {
                bool ok = t.Start();
                Check(ok || t.Error != null, "재시작");
            }
        }

        static void EtwOwnerLock()
        {
            // 다른 창이 잠금을 가진 상황: 세션을 건드리지 않고 이유만 남겨야 한다
            using (var other = EtwNetworkTrace.OpenOwnerLock())
            {
                Check(other.WaitOne(15000), "테스트용 잠금 획득"); // 동시에 도는 다른 묶음이 잠깐 쥐고 있을 수 있다
                using (var t = new EtwNetworkTrace())
                {
                    Check(!t.Start() && !t.Running, "잠금이 있으면 시작하지 않음");
                    Check(t.Error == EtwNetworkTrace.BusyError, "이유: " + t.Error);
                }
                other.Release();
            }
            // 실제 두 인스턴스: 첫 번째가 돌고 있으면 두 번째는 실패하고 첫 번째는 계속 돈다
            using (var first = new EtwNetworkTrace())
            {
                bool ok = first.Start();
                using (var second = new EtwNetworkTrace())
                {
                    bool ok2 = second.Start();
                    if (ok)
                    {
                        Check(!ok2 && second.Error == EtwNetworkTrace.BusyError, "두 번째 창 거부: " + second.Error);
                        Check(first.Running, "첫 번째 세션 유지");
                    }
                    else Check(second.Error != EtwNetworkTrace.BusyError, "실패한 첫 번째가 잠금을 풀어야 함");
                }
            }
            // 정리 뒤에는 잠금이 풀려 있어야 한다
            using (var again = EtwNetworkTrace.OpenOwnerLock())
            {
                Check(again.WaitOne(0), "Dispose 뒤 잠금 해제");
                again.Release();
            }
        }

        static void PdhReader()
        {
            var r = new PerfCategoryReader("Processor Information", "% Processor Time", "Processor Frequency");
            var first = r.Read();
            Check(first != null && r.Error == null, "첫 읽기: " + r.Error);
            Check(first.Values.Any(row => row.ContainsKey("Processor Frequency")), "순간값 카운터는 첫 읽기부터");
            Check(!first.Values.Any(row => row.ContainsKey("% Processor Time")), "비율형 카운터는 첫 읽기에 없음");
            System.Threading.Thread.Sleep(300);
            var second = r.Read();
            Check(second.ContainsKey("_Total") && second["_Total"].ContainsKey("% Processor Time"), "두 번째 읽기에 _Total 사용률");
            Check(second.Keys.Count(k => CpuSampler.ParseInstance(k) != null) == Environment.ProcessorCount, "논리 프로세서 수만큼 인스턴스");
            var missing = new PerfCategoryReader("MemDoctor No Such Category", "X");
            Check(missing.Read() == null && missing.Error != null, "없는 범주는 null + 이유");
        }

        static void RealSample(string outDir)
        {
            using (var m = new HardwareMonitor())
            {
                var a = m.Sample();
                System.Threading.Thread.Sleep(1200);
                var s = m.Sample();
                Check(s.Errors.Count == 0, "섹션 오류: " + string.Join(" / ", s.Errors));
                Check(s.IntervalSeconds > 1, "측정 간격");
                Check(s.Cpu.UsagePercent.HasValue && s.Cpu.PerCore.Count == s.Cpu.LogicalProcessors, "CPU 사용률·코어 수 " + s.Cpu.PerCore.Count + "/" + s.Cpu.LogicalProcessors);
                Check(s.Cpu.EffectiveMhz > 100, "CPU 클럭");
                Check(s.Cpu.TemperatureC.HasValue || s.Cpu.TemperatureNote.Length > 0, "CPU 온도 또는 이유");
                Check(s.Storage.Drives.Any(d => d.Name.StartsWith("C", StringComparison.OrdinalIgnoreCase) && d.Ready && d.TotalBytes > 0), "C: 드라이브");
                Check(s.Storage.Disks.Count > 0 && s.Storage.Disks.All(d => d.ReadBps.HasValue), "물리 디스크·활동");
                Check(s.Network.Adapters.Count > 0, "네트워크 어댑터");
                Check(s.System.OsName.Length > 0 && s.System.Uptime.TotalSeconds > 0, "시스템 요약");
                foreach (var g in s.Gpus) Check(g.Name.Length > 0 && g.Luid.Length > 0, "GPU 이름·LUID");
                Console.WriteLine("      first " + a.CollectMilliseconds.ToString("0") + "ms, second " + s.CollectMilliseconds.ToString("0") + "ms, gpus " + s.Gpus.Count +
                    ", cpu " + s.Cpu.UsagePercent.Value.ToString("0") + "% " + s.Cpu.EffectiveMhz.Value.ToString("0") + "MHz");
            }
        }

        static void ConcurrentSample()
        {
            using (var m = new HardwareMonitor(false))
            {
                var tasks = Enumerable.Range(0, 4).Select(i => Task.Run(() =>
                {
                    for (int k = 0; k < 3; k++)
                    {
                        var s = m.Sample();
                        if (s.Errors.Count > 0) throw new Exception(string.Join(" / ", s.Errors));
                    }
                })).ToArray();
                Task.WaitAll(tasks);
            }
        }

        static void DisposedSample()
        {
            var m = new HardwareMonitor(false);
            m.Dispose();
            m.Dispose(); // 두 번 불러도 안전
            try { m.Sample(); }
            catch (ObjectDisposedException) { return; }
            throw new Exception("예외가 나야 함");
        }

        static void HwSelfTestWriteFailure(string outDir)
        {
            string bad = Path.Combine(outDir, "no-such-" + Guid.NewGuid().ToString("N"), "x", "hw.txt");
            Equal(3, HwSelfTest.Run(bad, "0.2"), "쓰기 실패 코드");
        }

        // ───────── 프로세스별 자원 사용 ─────────

        sealed class ProcBuf : IDisposable
        {
            public readonly IntPtr Ptr; public readonly int Len; readonly long addr;
            public ProcBuf(int len) { Len = len; Ptr = Marshal.AllocHGlobal(len); Marshal.Copy(new byte[len], 0, Ptr, len); addr = Ptr.ToInt64(); }
            public void WriteEntry(int off, int next, int pid, string name, long create, long cpu, long priv, long? read, long? write, int threads = 1, bool nameInDiskSlot = false)
            {
                IntPtr p = new IntPtr(addr + off);
                Marshal.WriteInt32(p, 0, next); Marshal.WriteInt32(p, 4, threads);
                Marshal.WriteInt64(p, 8, priv); Marshal.WriteInt64(p, 32, create);
                Marshal.WriteInt64(p, 40, cpu); Marshal.WriteInt64(p, 48, 0);
                int diskOff = ProcessSampler.HeaderSize + threads * ProcessSampler.ThreadEntrySize;
                int nameOff = nameInDiskSlot ? diskOff : diskOff + 16;
                int nameBytes = (name.Length + 1) * 2;
                if (name.Length > 0) Marshal.Copy(name.ToCharArray(), 0, new IntPtr(addr + off + nameOff), name.Length);
                Marshal.WriteInt16(p, 56, (short)nameBytes); Marshal.WriteIntPtr(p, 64, new IntPtr(addr + off + nameOff));
                Marshal.WriteInt64(p, 80, pid); Marshal.WriteInt64(p, 88, 0);
                if (!nameInDiskSlot)
                {
                    if (read.HasValue) Marshal.WriteInt64(new IntPtr(addr + off + diskOff), read.Value);
                    if (write.HasValue) Marshal.WriteInt64(new IntPtr(addr + off + diskOff + 8), write.Value);
                }
            }
            public void Dispose() { Marshal.FreeHGlobal(Ptr); }
        }

        static void ProcessParse()
        {
            using (var b = new ProcBuf(1024))
            {
                b.WriteEntry(0, 512, 123, "alpha.exe", 111, 10000000, 500000, 1111, 2222);
                b.WriteEntry(512, 0, 456, "beta.exe", 222, 20000000, 700000, 3333, 4444, 2);
                var list = new List<RawProcess>(); bool truncated = true;
                ProcessSampler.Parse(b.Ptr, b.Len, list, out truncated);
                Check(!truncated, "정상 목록이 잘렸다고 표시함");
                Equal(2, list.Count, "항목 수");
                Equal(123, list[0].Pid, "첫 PID"); Equal("alpha.exe", list[0].Name, "첫 이름"); Equal(111L, list[0].CreateTime, "첫 생성 시각");
                Equal(10000000L, list[0].CpuTime, "첫 CPU 시간"); Equal(500000L, list[0].PrivateBytes, "첫 메모리");
                Check(list[0].ReadBytes == 1111 && list[0].WriteBytes == 2222, "첫 디스크 값: " + list[0].ReadBytes + "/" + list[0].WriteBytes);
                Equal(456, list[1].Pid, "둘째 PID"); Equal("beta.exe", list[1].Name, "둘째 이름"); Equal(20000000L, list[1].CpuTime, "둘째 CPU 시간");
                Check(list[1].ReadBytes == 3333 && list[1].WriteBytes == 4444, "둘째 디스크 값: " + list[1].ReadBytes + "/" + list[1].WriteBytes);
            }
            using (var b = new ProcBuf(512))
            {
                b.WriteEntry(0, 0, 7, "range.exe", 1, 2, 3, null, null, 1, true);
                var list = new List<RawProcess>(); bool truncated = true;
                ProcessSampler.Parse(b.Ptr, b.Len, list, out truncated);
                Check(!truncated, "범위 밖 확장 값은 잘림이 아님");
                Equal(1, list.Count, "범위 밖 항목 수"); Equal("range.exe", list[0].Name, "범위 밖 이름");
                Check(!list[0].ReadBytes.HasValue && !list[0].WriteBytes.HasValue, "범위 밖 확장 값은 null");
            }
            using (var b = new ProcBuf(100))
            {
                var list = new List<RawProcess>(); bool truncated = false;
                ProcessSampler.Parse(b.Ptr, b.Len, list, out truncated);
                Check(truncated && list.Count == 0, "짧은 버퍼는 잘림");
            }
            using (var b = new ProcBuf(1024))
            {
                b.WriteEntry(0, 512, 123, "alpha.exe", 111, 1, 2, 3, 4);
                var list = new List<RawProcess>(); bool truncated = false;
                ProcessSampler.Parse(b.Ptr, 612, list, out truncated);
                Check(truncated && list.Count == 1, "둘째 항목이 잘리면 첫 항목만 남음");
            }
            using (var b = new ProcBuf(512))
            {
                b.WriteEntry(0, 100, 123, "alpha.exe", 111, 1, 2, 3, 4);
                var list = new List<RawProcess>(); bool truncated = false;
                ProcessSampler.Parse(b.Ptr, b.Len, list, out truncated);
                Check(truncated && list.Count == 1, "작은 next 값은 잘림");
            }
        }

        static RawProcess Proc(int pid, string name, long create, long cpu, long priv, long? read, long? write)
        {
            return new RawProcess { Pid = pid, Name = name, CreateTime = create, CpuTime = cpu, PrivateBytes = priv, ReadBytes = read, WriteBytes = write };
        }

        static Dictionary<string, RawProcess> Index(List<RawProcess> list)
        {
            var map = new Dictionary<string, RawProcess>();
            foreach (var p in list) if (p.Pid != 0) map[p.Pid + ":" + p.CreateTime] = p;
            return map;
        }

        static void ProcessRates()
        {
            int logical = Environment.ProcessorCount;
            long cpuDelta = 2500000L * logical; // 1초에 25%
            var prev = new List<RawProcess>
            {
                Proc(10, "app.exe", 100, 1000000, 1000, 1000, 2000),
                Proc(20, "reuse.exe", 200, 50000000, 4000, 5000, 6000),
                Proc(30, "down.exe", 300, 50000000, 500, 5000, 6000)
            };
            var cur = new List<RawProcess>
            {
                Proc(10, "app.exe", 100, 1000000 + cpuDelta, 1000, 3000, 6000),
                Proc(20, "reuse.exe", 900, 90000000, 4000, 9000, 9000),
                Proc(30, "down.exe", 300, 1000000, 500, 1000, 2000)
            };
            var result = ProcessSampler.Calculate(Index(prev), cur, 1.0, logical);
            var app = result.Single(x => x.Name == "app.exe");
            Check(Math.Abs(app.CpuPercent - 25.0) < 0.001, "CPU 25%여야 함: " + app.CpuPercent);
            Equal(2000.0, app.ReadBps.Value, "읽기 속도"); Equal(4000.0, app.WriteBps.Value, "쓰기 속도");
            var reuse = result.Single(x => x.Name == "reuse.exe");
            Equal(0.0, reuse.CpuPercent, "PID 재사용 CPU"); Equal(0.0, reuse.ReadBps.Value, "PID 재사용 읽기"); Equal(0.0, reuse.WriteBps.Value, "PID 재사용 쓰기");
            var down = result.Single(x => x.Name == "down.exe");
            Equal(0.0, down.CpuPercent, "줄어든 CPU"); Equal(0.0, down.ReadBps.Value, "줄어든 읽기"); Equal(0.0, down.WriteBps.Value, "줄어든 쓰기");
            var none = ProcessSampler.Calculate(Index(new List<RawProcess> { Proc(40, "nodev.exe", 1, 0, 100, 100, 100) }),
                new List<RawProcess> { Proc(40, "nodev.exe", 1, 0, 100, null, null) }, 1.0, logical).Single();
            Check(!none.ReadBps.HasValue && !none.WriteBps.HasValue, "디스크 값을 모르면 null");
            var zero = ProcessSampler.Calculate(Index(new List<RawProcess> { Proc(50, "idle.exe", 1, 0, 100, 100, 100) }),
                new List<RawProcess> { Proc(0, "Idle", 0, 99999999, 9, 99, 99), Proc(50, "idle.exe", 1, 0, 100, 100, 100) }, 1.0, logical);
            Check(zero.Count == 1 && zero[0].Name == "idle.exe", "PID 0 제외");
        }

        static void ProcessSamplerStates()
        {
            double t = 0; int reads = 0;
            var current = new List<RawProcess> { Proc(4, "app.exe", 100, 1000000, 1000, 1000, 2000) };
            var sampler = new ProcessSampler(() => { reads++; return current; }, () => t);
            Check(sampler.Sample() == null, "첫 표본은 측정 중");
            Equal(1, reads, "첫 표본만 읽음");
            current = new List<RawProcess> { Proc(4, "app.exe", 100, 1000000 + 10000000, 1000, 1000, 2000) };
            t = 0.1;
            Check(sampler.Sample() == null, "짧은 간격은 앞 결과 유지");
            Equal(1, reads, "짧은 간격은 다시 읽지 않음");
            t = 1.0;
            var first = sampler.Sample();
            Check(first != null && first.Count == 1, "두 번째 표본 계산");
            Check(Math.Abs(first[0].CpuPercent - 100.0 / Environment.ProcessorCount) < 0.001, "CPU 비율: " + first[0].CpuPercent);
            Equal(2, reads, "두 번째 표본 읽음");
            t = 1.1;
            var again = sampler.Sample();
            Check(ReferenceEquals(first, again), "0.2초 미만이면 앞 결과 그대로");
            Equal(2, reads, "짧은 간격은 다시 읽지 않음");
        }

        static void ProcessGrouping()
        {
            long cpuOne = 2000000L; // 논리 프로세서 4개, 1초에 5%
            var prev = new List<RawProcess>
            {
                Proc(10, "app.exe", 100, 0, 100, 100, 200),
                Proc(11, "APP.EXE", 200, 0, 300, 400, 800),
                Proc(12, "other.exe", 300, 0, 50, 0, 0)
            };
            var cur = new List<RawProcess>
            {
                Proc(10, "app.exe", 100, cpuOne, 100, 300, 1000),
                Proc(11, "APP.EXE", 200, cpuOne, 300, 1400, 2800),
                Proc(12, "other.exe", 300, 0, 50, 0, 0)
            };
            var result = ProcessSampler.Calculate(Index(prev), cur, 1.0, 4);
            var app = result.Single(x => string.Equals(x.Name, "app.exe", StringComparison.OrdinalIgnoreCase));
            Equal(2, app.Count, "같은 이름 묶인 수"); Equal(400L, app.PrivateBytes, "메모리 합계");
            Equal(11, app.Pid, "대표 PID는 메모리가 큰 쪽");
            Check(Math.Abs(app.CpuPercent - 10.0) < 0.001, "CPU 합계: " + app.CpuPercent);
            Equal(1200.0, app.ReadBps.Value, "읽기 합계"); Equal(2800.0, app.WriteBps.Value, "쓰기 합계");
            Check(result.Any(x => x.Name == "other.exe"), "다른 이름은 따로");
        }

        static void AddSample(List<RawProcess> prev, List<RawProcess> cur, int pid, string name, long cpuDelta, long priv, long readDelta)
        {
            prev.Add(Proc(pid, name, 1, 0, priv, 0, 0));
            cur.Add(Proc(pid, name, 1, cpuDelta, priv, readDelta, 0));
        }

        static void ProcessTop10()
        {
            var prev = new List<RawProcess>(); var cur = new List<RawProcess>(); int pid = 1000;
            for (int i = 0; i < 11; i++)
            {
                AddSample(prev, cur, pid++, "cpu" + i.ToString("00") + ".exe", (55 - i * 5) * 100000L, 1, 0);
                AddSample(prev, cur, pid++, "mem" + i.ToString("00") + ".exe", 0, 1000000 + (i + 1) * 100000L, 0);
                AddSample(prev, cur, pid++, "disk" + i.ToString("00") + ".exe", 0, 1, (i + 1) * 1000000L);
            }
            var result = ProcessSampler.Calculate(Index(prev), cur, 1.0, 1);
            Equal(30, result.Count, "상위 10개 합집합 수");
            Check(result.Any(x => x.Name == "cpu00.exe") && !result.Any(x => x.Name == "cpu10.exe"), "CPU 상위 10개");
            Check(result.Any(x => x.Name == "mem10.exe") && !result.Any(x => x.Name == "mem00.exe"), "메모리 상위 10개");
            Check(result.Any(x => x.Name == "disk10.exe") && !result.Any(x => x.Name == "disk00.exe"), "디스크 상위 10개");
            Check(result.Any(x => x.Name == "disk10.exe" && x.CpuPercent == 0), "디스크만 쓰는 프로그램도 남음");
        }

        static void ProcessReal(string outDir)
        {
            var sampler = new ProcessSampler();
            Check(sampler.Sample() == null, "첫 표본은 측정 중");
            System.Threading.Thread.Sleep(300);
            var baseline = sampler.Sample();
            Check(baseline != null && baseline.Count > 0, "두 번째 표본");
            int pid = Process.GetCurrentProcess().Id;
            string expected = AppInfo.Describe(ProcessNames.Get(pid), ProcessNames.PathOf(pid));
            string path = Path.Combine(outDir, "proc-write-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.WriteThrough))
                {
                    var chunk = new byte[262144];
                    for (int written = 0; written < 16 * 1024 * 1024; written += chunk.Length) fs.Write(chunk, 0, chunk.Length);
                    fs.Flush(true);
                }
                System.Threading.Thread.Sleep(300);
                var after = sampler.Sample();
                Check(after != null, "쓰기 뒤 표본");
                var mine = after.FirstOrDefault(x => string.Equals(x.Name, expected, StringComparison.OrdinalIgnoreCase));
                Check(mine != null, "자기 프로그램 묶음이 없음: " + expected);
                Check(mine.WriteBps.HasValue, "디스크 쓰기 값을 읽지 못함");
                if (ProcessSampler.ReadNative().All(p => p.ReadBytes == 0 && p.WriteBytes == 0))
                {
                    Console.WriteLine("      이 Windows는 프로세스별 디스크 사용량을 세지 않음 (서버용 Windows)");
                    return;
                }
                Check(mine.WriteBps.Value > 1024 * 1024, "임시 파일 쓰기 속도가 너무 작음: " + mine.WriteBps.Value);
                Console.WriteLine("      self " + expected + " processes " + mine.Count + ", write " + mine.WriteBps.Value.ToString("0") + " B/s, cpu " + mine.CpuPercent.ToString("0.0") + "%");
            }
            finally { try { if (File.Exists(path)) File.Delete(path); } catch { } }
        }
    }
}
