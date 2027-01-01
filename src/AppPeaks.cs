using System;
using System.Collections.Generic;

namespace MemDoctor
{
    // 한 항목의 최댓값과 그 값을 처음 찍은 시각
    struct PeakValue
    {
        public double Value;
        public DateTime Time;
    }

    // 최댓값 키. 화면 코드는 이 이름으로 SessionPeaks.Get을 부른다.
    // GPU는 Luid, 디스크는 번호, 어댑터는 Id로 구분한다 (HardwareSnapshot의 같은 필드).
    static class PeakKeys
    {
        // 메모리 (바이트, CommitPercent만 0~100)
        public const string RamUsed = "mem.ram";
        public const string CommitTotal = "mem.commit";
        public const string CommitPercent = "mem.commit.pct";
        public const string Nonpaged = "mem.nonpaged";
        public const string Paged = "mem.paged";
        public const string UnknownCommit = "mem.unknown";

        // CPU
        public const string CpuUsage = "cpu.usage";          // %
        public const string CpuMhz = "cpu.mhz";              // 평균 실효 클럭
        public const string CpuMaxCoreMhz = "cpu.coremhz";   // 가장 빠른 코어 클럭
        public const string CpuTemp = "cpu.temp";            // °C
        public const string CpuPower = "cpu.power";          // W
        public static string CpuCore(int index) { return "cpu.core." + index; } // 논리 프로세서별 사용률 %

        // GPU (field: usage %, temp °C, clock MHz, memclock MHz, fan RPM, fanpct %, power W, powerpct %, dedicated/shared 바이트)
        public static string Gpu(string luid, string field) { return "gpu." + (luid ?? "") + "." + field; }

        // 네트워크 (바이트/초)
        public const string NetSend = "net.send";
        public const string NetReceive = "net.recv";
        public static string Adapter(string id, bool send) { return "net." + (id ?? "") + (send ? ".send" : ".recv"); }

        // 디스크 (field: read/write 바이트/초, active %, temp °C)
        public static string Disk(int number, string field) { return "disk." + number + "." + field; }
    }

    // 앱을 켠 뒤(또는 Reset 뒤) 본 값 중 가장 큰 값을 항목별로 기억한다. 저장하지 않으므로 앱을 끄면 사라진다.
    // 하드웨어 수집은 화면을 보지 않을 때도 돌기 때문에, 다른 화면에 있던 동안의 최댓값도 잡힌다.
    // 첫 하드웨어 표본(IntervalSeconds == 0)의 사용률·속도는 직전 값이 없어 믿을 수 없으므로 건너뛴다.
    sealed class SessionPeaks
    {
        readonly object gate = new object();
        readonly Dictionary<string, PeakValue> peaks = new Dictionary<string, PeakValue>();

        public SessionPeaks() { Since = DateTime.Now; }

        // 기록을 시작한 시각 (앱 시작 또는 마지막 Reset). 화면에 "앱 시작 이후 최고" 같은 설명을 붙일 때 쓴다.
        public DateTime Since { get; private set; }

        public int Count { get { lock (gate) return peaks.Count; } }

        public void Reset()
        {
            lock (gate) { peaks.Clear(); Since = DateTime.Now; }
        }

        public PeakValue? Get(string key)
        {
            lock (gate)
            {
                PeakValue p;
                return key != null && peaks.TryGetValue(key, out p) ? p : (PeakValue?)null;
            }
        }

        // 값이 기존 최댓값보다 크면 갱신하고 true. null·NaN·무한대·음수는 무시한다.
        public bool Observe(string key, double? value, DateTime time)
        {
            if (key == null || !value.HasValue) return false;
            double v = value.Value;
            if (double.IsNaN(v) || double.IsInfinity(v) || v < 0) return false;
            lock (gate)
            {
                PeakValue p;
                if (peaks.TryGetValue(key, out p) && p.Value >= v) return false;
                peaks[key] = new PeakValue { Value = v, Time = time };
                return true;
            }
        }

        public void Observe(Snapshot s)
        {
            if (s == null || !s.PerfOk) return;
            var t = s.Time;
            Observe(PeakKeys.RamUsed, s.PhysTotal - s.PhysAvail, t);
            Observe(PeakKeys.CommitTotal, s.CommitTotal, t);
            if (s.CommitLimit > 0) Observe(PeakKeys.CommitPercent, s.CommitTotal * 100.0 / s.CommitLimit, t);
            Observe(PeakKeys.Nonpaged, s.KernelNonpaged, t);
            Observe(PeakKeys.Paged, s.KernelPaged, t);
            Observe(PeakKeys.UnknownCommit, MemoryMath.UnknownCommit(s), t);
        }

        public void Observe(HardwareSnapshot h)
        {
            if (h == null) return;
            var t = h.Time;
            bool rates = h.IntervalSeconds > 0; // 첫 표본은 사용률·속도를 건너뛴다

            var c = h.Cpu;
            if (c != null)
            {
                if (rates)
                {
                    Observe(PeakKeys.CpuUsage, c.UsagePercent, t);
                    Observe(PeakKeys.CpuMhz, c.EffectiveMhz, t);
                    Observe(PeakKeys.CpuMaxCoreMhz, c.MaxCoreMhz, t);
                    foreach (var core in c.PerCore) Observe(PeakKeys.CpuCore(core.Index), core.UsagePercent, t);
                }
                Observe(PeakKeys.CpuTemp, c.TemperatureC, t);
                Observe(PeakKeys.CpuPower, c.PackagePowerW, t);
            }

            foreach (var g in h.Gpus)
            {
                if (g == null) continue;
                string id = g.Luid;
                if (rates) Observe(PeakKeys.Gpu(id, "usage"), g.UsagePercent, t);
                Observe(PeakKeys.Gpu(id, "temp"), g.TemperatureC, t);
                Observe(PeakKeys.Gpu(id, "clock"), g.CoreClockMhz, t);
                Observe(PeakKeys.Gpu(id, "memclock"), g.MemoryClockMhz, t);
                Observe(PeakKeys.Gpu(id, "fan"), g.FanRpm, t);
                Observe(PeakKeys.Gpu(id, "fanpct"), g.FanPercent, t);
                Observe(PeakKeys.Gpu(id, "power"), g.PowerW, t);
                Observe(PeakKeys.Gpu(id, "powerpct"), g.PowerPercent, t);
                Observe(PeakKeys.Gpu(id, "dedicated"), g.DedicatedUsedBytes, t);
                Observe(PeakKeys.Gpu(id, "shared"), g.SharedUsedBytes, t);
            }

            var n = h.Network;
            if (n != null && rates)
            {
                Observe(PeakKeys.NetSend, n.TotalSendBps, t);
                Observe(PeakKeys.NetReceive, n.TotalReceiveBps, t);
                foreach (var a in n.Adapters)
                {
                    Observe(PeakKeys.Adapter(a.Id, true), a.SendBps, t);
                    Observe(PeakKeys.Adapter(a.Id, false), a.ReceiveBps, t);
                }
            }

            if (h.Storage != null)
            {
                foreach (var d in h.Storage.Disks)
                {
                    if (rates)
                    {
                        Observe(PeakKeys.Disk(d.Number, "read"), d.ReadBps, t);
                        Observe(PeakKeys.Disk(d.Number, "write"), d.WriteBps, t);
                        Observe(PeakKeys.Disk(d.Number, "active"), d.ActivePercent, t);
                    }
                    Observe(PeakKeys.Disk(d.Number, "temp"), d.TemperatureC, t);
                }
            }
        }
    }
}
