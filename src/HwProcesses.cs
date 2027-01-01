using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace MemDoctor
{
    // SYSTEM_PROCESS_INFORMATION(x64) 한 항목에서 읽은 원시 값. 디스크 값은 문서에 없는 자리라 범위를 확인할 수 없으면 null이다.
    sealed class RawProcess
    {
        public int Pid;
        public long CreateTime, CpuTime, PrivateBytes;
        public long? ReadBytes, WriteBytes;
        public string Name = "";
    }

    // 프로세스별 CPU·물리 메모리·실제 디스크 사용량을 NtQuerySystemInformation 한 번으로 읽어 프로그램별로 묶는다.
    sealed class ProcessSampler
    {
        internal const int HeaderSize = 256;      // x64에서 스레드 배열이 시작하는 위치
        internal const int ThreadEntrySize = 80;
        const double MinIntervalSeconds = 0.2;

        readonly Func<List<RawProcess>> read;
        readonly Func<double> now;
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly int logicalProcessors = Environment.ProcessorCount;
        Dictionary<string, RawProcess> previous;
        double lastSeconds;
        List<ProgramUsage> last;

        public ProcessSampler() : this(ReadNative, null) { }

        // 테스트에서 가짜 표본과 시계를 넣을 수 있는 내부 구현
        internal ProcessSampler(Func<List<RawProcess>> read, Func<double> now)
        {
            this.read = read;
            this.now = now ?? (() => clock.Elapsed.TotalSeconds);
        }

        public List<ProgramUsage> Sample()
        {
            double seconds = now();
            if (previous != null && seconds - lastSeconds < MinIntervalSeconds) return last;
            var current = read();
            var names = new Dictionary<int, string>(current.Count);
            foreach (var p in current) if (p.Name.Length > 0) names[p.Pid] = p.Name;
            ProcessNames.Listed = names;
            if (previous == null)
            {
                previous = Index(current);
                lastSeconds = seconds;
                last = null; // 첫 표본은 측정 중
                return null;
            }
            double elapsed = seconds - lastSeconds;
            if (elapsed < MinIntervalSeconds) return last;
            var result = Calculate(previous, current, elapsed, logicalProcessors);
            foreach (var p in result) p.Name = AppInfo.Describe(p.Name, ProcessNames.PathOf(p.Pid));
            previous = Index(current);
            lastSeconds = seconds;
            last = result;
            return result;
        }

        static Dictionary<string, RawProcess> Index(List<RawProcess> list)
        {
            var map = new Dictionary<string, RawProcess>(list.Count);
            foreach (var p in list) if (p.Pid != 0) map[p.Pid + ":" + p.CreateTime] = p;
            return map;
        }

        internal static List<RawProcess> ReadNative()
        {
            var list = new List<RawProcess>();
            bool truncated = false;
            int status;
            if (!Native.Query(Native.SystemProcessInformation, 1 << 20, (b, len) => Parse(b, len, list, out truncated), out status))
                throw new InvalidOperationException("프로세스 목록 조회 실패 " + Native.Hex(status));
            return list;
        }

        // SYSTEM_PROCESS_INFORMATION 목록을 읽는다. 버퍼 밖은 읽지 않고, 구조가 깨지면 거기서 멈춰 truncated를 true로 한다.
        internal static void Parse(IntPtr b, int len, List<RawProcess> into, out bool truncated)
        {
            truncated = false;
            long baseAddr = b.ToInt64(), end = baseAddr + len, off = 0;
            for (int guard = 0; ; guard++)
            {
                if (guard >= 1 << 20 || off < 0 || off + HeaderSize > len) { truncated = true; return; }
                long start = baseAddr + off;
                IntPtr p = new IntPtr(start);
                int next = Marshal.ReadInt32(p, 0);
                int threads = Marshal.ReadInt32(p, 4);
                var r = new RawProcess();
                r.PrivateBytes = Marshal.ReadInt64(p, 8);
                r.CreateTime = Marshal.ReadInt64(p, 32);
                r.CpuTime = Marshal.ReadInt64(p, 40) + Marshal.ReadInt64(p, 48);
                int nameLen = (ushort)Marshal.ReadInt16(p, 56);
                long nameBuf = Marshal.ReadIntPtr(p, 64).ToInt64();
                r.Pid = (int)Marshal.ReadInt64(p, 80);
                long limit = end;
                if (next >= HeaderSize)
                {
                    long nextPos = start + next;
                    if (nextPos <= end) limit = nextPos;
                }
                if (nameBuf == 0) r.Name = r.Pid == 0 ? "Idle" : "";
                else if (nameBuf >= baseAddr && nameBuf <= end && nameLen <= end - nameBuf && nameLen % 2 == 0)
                {
                    if (nameLen > 0) r.Name = Marshal.PtrToStringUni(new IntPtr(nameBuf), nameLen / 2).TrimEnd('\0');
                    if (nameBuf >= start && nameBuf < limit) limit = nameBuf;
                }
                else r.Name = ""; // 이름 포인터가 버퍼 밖을 가리키면 읽지 않는다
                if (threads >= 0)
                {
                    long disk = start + HeaderSize + (long)threads * ThreadEntrySize;
                    if (disk >= start && disk + 16 <= limit)
                    {
                        r.ReadBytes = Marshal.ReadInt64(new IntPtr(disk), 0);
                        r.WriteBytes = Marshal.ReadInt64(new IntPtr(disk), 8);
                    }
                }
                into.Add(r);
                if (next == 0) return;
                if (next < HeaderSize) { truncated = true; return; }
                off += next;
            }
        }

        // 두 표본의 누적 값 차이를 실제로 지난 시간으로 나눠 프로그램별로 묶는다. PID와 CreateTime이 다르면 다른 프로세스다.
        internal static List<ProgramUsage> Calculate(Dictionary<string, RawProcess> previous, List<RawProcess> current, double elapsedSeconds, int logicalProcessors)
        {
            if (elapsedSeconds <= 0) elapsedSeconds = 1;
            if (logicalProcessors < 1) logicalProcessors = 1;
            var groups = new Dictionary<string, ProgramUsage>(StringComparer.OrdinalIgnoreCase);
            var representativeBytes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in current)
            {
                if (p.Pid == 0) continue;
                string exe = string.IsNullOrEmpty(p.Name) ? ProcessNames.Get(p.Pid) : p.Name;
                RawProcess prev = null;
                if (previous != null) previous.TryGetValue(p.Pid + ":" + p.CreateTime, out prev);
                double cpu = 0;
                if (prev != null)
                {
                    long delta = p.CpuTime - prev.CpuTime;
                    if (delta > 0) cpu = Math.Min(100.0, delta / 10000000.0 / (elapsedSeconds * logicalProcessors) * 100.0);
                }
                double? read = Delta(prev == null ? null : prev.ReadBytes, p.ReadBytes, elapsedSeconds);
                double? write = Delta(prev == null ? null : prev.WriteBytes, p.WriteBytes, elapsedSeconds);
                ProgramUsage g;
                if (!groups.TryGetValue(exe, out g))
                {
                    g = new ProgramUsage { Name = exe, Pid = p.Pid };
                    groups.Add(exe, g);
                    representativeBytes[exe] = p.PrivateBytes;
                }
                else if (p.PrivateBytes > representativeBytes[exe] || (p.PrivateBytes == representativeBytes[exe] && p.Pid < g.Pid))
                {
                    g.Pid = p.Pid;
                    representativeBytes[exe] = p.PrivateBytes;
                }
                g.Count++;
                g.CpuPercent += cpu;
                g.PrivateBytes += p.PrivateBytes;
                if (read.HasValue) g.ReadBps = (g.ReadBps ?? 0) + read.Value;
                if (write.HasValue) g.WriteBps = (g.WriteBps ?? 0) + write.Value;
            }
            var all = groups.Values.ToList();
            foreach (var g in all) if (g.CpuPercent > 100) g.CpuPercent = 100;
            var keep = new HashSet<ProgramUsage>();
            foreach (var g in all.OrderByDescending(x => x.CpuPercent).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Take(10)) keep.Add(g);
            foreach (var g in all.OrderByDescending(x => x.PrivateBytes).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Take(10)) keep.Add(g);
            foreach (var g in all.OrderByDescending(x => (x.ReadBps ?? 0) + (x.WriteBps ?? 0)).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Take(10)) keep.Add(g);
            return keep.OrderByDescending(x => x.CpuPercent).ThenByDescending(x => x.PrivateBytes).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        static double? Delta(long? before, long? after, double seconds)
        {
            if (!after.HasValue) return null;
            if (!before.HasValue) return 0;
            long d = after.Value - before.Value;
            return d > 0 ? d / seconds : 0;
        }
    }
}
