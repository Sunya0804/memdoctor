using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;

namespace MemDoctor
{
    sealed class NetworkSampler : IDisposable
    {
        readonly Dictionary<string, long[]> prevAdapter = new Dictionary<string, long[]>(); // id → [sent, recv]
        readonly Dictionary<int, long[]> prevProcess = new Dictionary<int, long[]>();       // pid → [sent, recv]
        readonly Dictionary<int, DateTime> lastActive = new Dictionary<int, DateTime>();
        readonly EtwNetworkTrace etw;

        public NetworkSampler(bool startTrace)
        {
            if (startTrace)
            {
                etw = new EtwNetworkTrace();
                etw.Start();
            }
        }

        public NetworkInfo Sample(double interval)
        {
            var info = new NetworkInfo();
            var seenAdapters = new HashSet<string>();
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                try
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    var st = ni.GetIPStatistics();
                    var a = new NetAdapterInfo
                    {
                        Id = ni.Id, Name = ni.Name, Description = ni.Description, Type = AdapterTypeName(ni.NetworkInterfaceType),
                        LinkSpeedBps = ni.Speed, TotalSentBytes = st.BytesSent, TotalReceivedBytes = st.BytesReceived
                    };
                    // Prefer a routable address over a 169.254.x.x link-local one (VPN adapters often carry both).
                    var ip = ni.GetIPProperties().UnicastAddresses.Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork)
                        .OrderBy(u => u.Address.GetAddressBytes()[0] == 169 && u.Address.GetAddressBytes()[1] == 254 ? 1 : 0).FirstOrDefault();
                    if (ip != null) a.IPv4 = ip.Address.ToString();
                    long[] prev;
                    if (interval > 0 && prevAdapter.TryGetValue(ni.Id, out prev))
                    {
                        a.SendBps = Rate(prev[0], a.TotalSentBytes, interval);
                        a.ReceiveBps = Rate(prev[1], a.TotalReceivedBytes, interval);
                    }
                    prevAdapter[ni.Id] = new[] { a.TotalSentBytes, a.TotalReceivedBytes };
                    seenAdapters.Add(ni.Id);
                    info.Adapters.Add(a);
                }
                catch (NetworkInformationException) { }
            }
            foreach (var k in prevAdapter.Keys.Where(k => !seenAdapters.Contains(k)).ToList()) prevAdapter.Remove(k);
            info.TotalSendBps = info.Adapters.Sum(a => a.SendBps);
            info.TotalReceiveBps = info.Adapters.Sum(a => a.ReceiveBps);

            var connections = TcpTable.EstablishedByPid();
            if (etw != null && etw.Running)
            {
                info.PerProcessBytesAvailable = true;
                info.PerProcessSource = "ETW (Microsoft-Windows-Kernel-Network)";
                info.TopProcesses = ProcessRates(etw.Totals(), connections, interval);
            }
            else
            {
                info.PerProcessSource = "TCP 연결 목록";
                info.PerProcessNote = etw == null ? "프로세스별 사용량 수집이 꺼져 있습니다."
                    : etw.Error == EtwNetworkTrace.BusyError ? "다른 메모리 닥터 창이 프로세스별 송수신량을 수집하고 있어, 이 창에서는 연결 수만 표시합니다."
                    : "프로세스별 송수신량은 관리자 권한으로 실행해야 확인할 수 있습니다" + (etw.Error != null ? " (" + etw.Error + ")" : "") + ". 지금은 연결 수만 표시합니다.";
                info.TopProcesses = connections.OrderByDescending(kv => kv.Value).Take(15)
                    .Select(kv => new NetProcessUsage { Pid = kv.Key, Name = ProcessNames.Get(kv.Key), Connections = kv.Value }).ToList();
            }
            return info;
        }

        // .NET 열거형에 없는 값(예: 53 = 가상 어댑터)은 숫자로 나오므로 이름으로 바꾼다
        internal static string AdapterTypeName(NetworkInterfaceType t)
        {
            switch (t)
            {
                case NetworkInterfaceType.Ethernet: case NetworkInterfaceType.GigabitEthernet: case NetworkInterfaceType.FastEthernetT: return "이더넷";
                case NetworkInterfaceType.Wireless80211: return "Wi-Fi";
                case NetworkInterfaceType.Ppp: return "PPP";
                case NetworkInterfaceType.Tunnel: return "터널";
                case NetworkInterfaceType.Wwanpp: case NetworkInterfaceType.Wwanpp2: return "모바일";
                default: return (int)t == 53 ? "가상" : t.ToString();
            }
        }

        internal static double Rate(long before, long after, double seconds)
        {
            if (seconds <= 0 || after < before) return 0; // 카운터 초기화(어댑터 재시작)면 0
            return (after - before) / seconds;
        }

        List<NetProcessUsage> ProcessRates(Dictionary<int, long[]> totals, Dictionary<int, int> connections, double interval)
        {
            var now = DateTime.Now;
            var rows = new List<NetProcessUsage>();
            foreach (var kv in totals)
            {
                long[] prev;
                var r = new NetProcessUsage { Pid = kv.Key, TotalSentBytes = kv.Value[0], TotalReceivedBytes = kv.Value[1] };
                if (interval > 0 && prevProcess.TryGetValue(kv.Key, out prev))
                {
                    r.SendBps = Rate(prev[0], r.TotalSentBytes, interval);
                    r.ReceiveBps = Rate(prev[1], r.TotalReceivedBytes, interval);
                }
                if (r.SendBps > 0 || r.ReceiveBps > 0 || !lastActive.ContainsKey(kv.Key)) lastActive[kv.Key] = now;
                prevProcess[kv.Key] = new[] { r.TotalSentBytes, r.TotalReceivedBytes };
                int c;
                connections.TryGetValue(kv.Key, out c);
                r.Connections = c;
                rows.Add(r);
            }
            // 1분 넘게 활동이 없고 연결도 없는 PID는 목록에서 뺀다
            var top = rows.Where(r => r.Connections > 0 || (now - lastActive[r.Pid]).TotalSeconds < 60)
                .OrderByDescending(r => r.SendBps + r.ReceiveBps).ThenByDescending(r => r.TotalSentBytes + r.TotalReceivedBytes)
                .Take(15).ToList();
            foreach (var r in top) r.Name = ProcessNames.Get(r.Pid);
            return top;
        }

        public void Dispose()
        {
            if (etw != null) etw.Dispose();
        }
    }

    // ───────────────────────── TCP 연결 목록 (iphlpapi) ─────────────────────────

    static class TcpTable
    {
        [DllImport("iphlpapi.dll")] static extern int GetExtendedTcpTable(IntPtr table, ref int size, bool order, int af, int tableClass, int reserved);

        const int AfInet = 2, AfInet6 = 23, OwnerPidAll = 5, Established = 5;

        public static Dictionary<int, int> EstablishedByPid()
        {
            var counts = new Dictionary<int, int>();
            Read(AfInet, 24, 0, 20, counts);
            Read(AfInet6, 56, 48, 52, counts);
            return counts;
        }

        static void Read(int af, int rowSize, int stateOffset, int pidOffset, Dictionary<int, int> counts)
        {
            int size = 0;
            GetExtendedTcpTable(IntPtr.Zero, ref size, false, af, OwnerPidAll, 0);
            for (int attempt = 0; attempt < 4 && size > 0; attempt++)
            {
                size += 4096;
                IntPtr buf = Marshal.AllocHGlobal(size);
                try
                {
                    int st = GetExtendedTcpTable(buf, ref size, false, af, OwnerPidAll, 0);
                    if (st == 122) continue; // 그 사이 연결이 늘어 버퍼 부족
                    if (st == 0) Parse(buf, size, rowSize, stateOffset, pidOffset, counts);
                    return;
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
        }

        // MIB_TCPTABLE_OWNER_PID / MIB_TCP6TABLE_OWNER_PID: 항목 수(4바이트) 다음에 고정 크기 행. 버퍼 밖은 읽지 않는다.
        internal static void Parse(IntPtr buf, int len, int rowSize, int stateOffset, int pidOffset, Dictionary<int, int> counts)
        {
            if (len < 4) return;
            long n = (uint)Marshal.ReadInt32(buf, 0);
            long fits = (len - 4) / rowSize;
            if (n > fits) n = fits;
            for (int i = 0; i < n; i++)
            {
                int o = 4 + i * rowSize;
                if (Marshal.ReadInt32(buf, o + stateOffset) != Established) continue;
                int pid = Marshal.ReadInt32(buf, o + pidOffset);
                int c;
                counts.TryGetValue(pid, out c);
                counts[pid] = c + 1;
            }
        }
    }

    // ───────────────────────── 프로세스별 송수신량 (ETW 실시간 세션) ─────────────────────────
    // Microsoft-Windows-Kernel-Network 공급자의 TCP/UDP 송수신 이벤트를 받아 PID별 누적 바이트를 센다.
    // 세션 시작에는 관리자 권한(또는 Performance Log Users 그룹)이 필요하다.
    sealed class EtwNetworkTrace : IDisposable
    {
        public const string SessionName = "MemDoctor-KernelNetwork";
        // 세션 이름은 시스템 전체에서 하나다. 이 잠금을 가진 창만 세션을 만들거나 남은 세션을 정리할 수 있어,
        // 두 번째 창이 첫 번째 창의 세션을 멈추지 않는다.
        internal const string OwnerLockName = "MemDoctor-KernelNetwork-Owner";
        public const string BusyError = "다른 메모리 닥터 창에서 이미 수집 중";
        internal static readonly Guid Provider = new Guid("7DD42A49-5329-4832-8DFD-43D979153A88");

        [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate void EventRecordCallback(IntPtr record);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern int StartTraceW(out long handle, string name, IntPtr props);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern int ControlTraceW(long handle, string name, IntPtr props, int code);
        [DllImport("advapi32.dll")] static extern int EnableTraceEx2(long handle, ref Guid provider, int control, byte level, ulong matchAny, ulong matchAll, int timeout, IntPtr parameters);
        [DllImport("advapi32.dll", SetLastError = true)] static extern ulong OpenTraceW(IntPtr logfile);
        [DllImport("advapi32.dll")] static extern int ProcessTrace(ulong[] handles, int count, IntPtr start, IntPtr end);
        [DllImport("advapi32.dll")] static extern int CloseTrace(ulong handle);

        const int PropsHeader = 120, PropsSize = PropsHeader + 2048;
        const int LogfileSize = 448;                         // EVENT_TRACE_LOGFILEW (x64)
        const int ControlStop = 1, ErrorAlreadyExists = 183, ErrorAccessDenied = 5;
        const ulong InvalidTrace = ulong.MaxValue;

        readonly ConcurrentDictionary<int, long[]> totals = new ConcurrentDictionary<int, long[]>();
        readonly EventRecordCallback callback;
        readonly long providerLow, providerHigh;
        long session;
        ulong trace = InvalidTrace;
        IntPtr logfile, loggerName;
        Thread thread;
        Semaphore owner;
        long events;

        public bool Running { get; private set; }
        public string Error { get; private set; }
        public long EventsReceived { get { return Interlocked.Read(ref events); } }

        public EtwNetworkTrace()
        {
            callback = OnEvent; // 네이티브가 호출하는 동안 수집되지 않도록 필드에 보관
            var b = Provider.ToByteArray();
            providerLow = BitConverter.ToInt64(b, 0);
            providerHigh = BitConverter.ToInt64(b, 8);
        }

        static IntPtr BuildProperties()
        {
            IntPtr p = Marshal.AllocHGlobal(PropsSize);
            Marshal.Copy(new byte[PropsSize], 0, p, PropsSize);
            Marshal.WriteInt32(p, 0, PropsSize);                 // Wnode.BufferSize
            var g = Guid.NewGuid().ToByteArray();
            Marshal.Copy(g, 0, new IntPtr(p.ToInt64() + 24), 16); // Wnode.Guid
            Marshal.WriteInt32(p, 40, 1);                        // Wnode.ClientContext = QPC
            Marshal.WriteInt32(p, 44, 0x00020000);               // WNODE_FLAG_TRACED_GUID
            Marshal.WriteInt32(p, 48, 64);                       // BufferSize (KB)
            Marshal.WriteInt32(p, 64, 0x00000100);               // LogFileMode = EVENT_TRACE_REAL_TIME_MODE
            Marshal.WriteInt32(p, 68, 1);                        // FlushTimer (초)
            Marshal.WriteInt32(p, 116, PropsHeader);             // LoggerNameOffset
            return p;
        }

        static int Stop(long handle, string name)
        {
            IntPtr p = BuildProperties();
            try { return ControlTraceW(handle, name, p, ControlStop); }
            finally { Marshal.FreeHGlobal(p); }
        }

        // 스레드와 무관하게 해제할 수 있도록 Mutex 대신 Semaphore를 쓴다. 프로세스가 죽으면 핸들과 함께 사라진다.
        internal static Semaphore OpenOwnerLock()
        {
            try { return new Semaphore(1, 1, @"Global\" + OwnerLockName); }
            catch (UnauthorizedAccessException) { return new Semaphore(1, 1, @"Local\" + OwnerLockName); }
        }

        void ReleaseOwner()
        {
            if (owner == null) return;
            try { owner.Release(); } catch (SemaphoreFullException) { }
            owner.Dispose();
            owner = null;
        }

        public bool Start()
        {
            try
            {
                owner = OpenOwnerLock();
                if (!owner.WaitOne(0))
                {
                    owner.Dispose();
                    owner = null;
                    Error = BusyError;
                    return false;
                }
                IntPtr props = BuildProperties();
                int st;
                try
                {
                    st = StartTraceW(out session, SessionName, props);
                    if (st == ErrorAlreadyExists)
                    {
                        // 잠금을 가졌으므로 살아 있는 다른 창의 세션이 아니다: 비정상 종료로 남은 세션을 정리하고 다시 시작
                        if (Stop(0, SessionName) == ErrorAccessDenied) st = ErrorAccessDenied; // 관리자가 만든 세션은 일반 권한으로 못 멈춘다
                        else
                        {
                            Marshal.FreeHGlobal(props);
                            props = BuildProperties();
                            st = StartTraceW(out session, SessionName, props);
                        }
                    }
                }
                finally { Marshal.FreeHGlobal(props); }
                if (st != 0)
                {
                    Error = st == ErrorAccessDenied ? "권한 부족" : "ETW 세션 시작 실패 (오류 " + st + ")";
                    session = 0;
                    ReleaseOwner();
                    return false;
                }
                var guid = Provider;
                st = EnableTraceEx2(session, ref guid, 1, 5, ulong.MaxValue, 0, 0, IntPtr.Zero);
                if (st != 0) { Error = "공급자 활성화 실패 (오류 " + st + ")"; Cleanup(); return false; }

                loggerName = Marshal.StringToHGlobalUni(SessionName);
                logfile = Marshal.AllocHGlobal(LogfileSize);
                Marshal.Copy(new byte[LogfileSize], 0, logfile, LogfileSize);
                Marshal.WriteIntPtr(logfile, 8, loggerName);                                    // LoggerName
                Marshal.WriteInt32(logfile, 28, 0x00000100 | 0x10000000);                       // REAL_TIME | EVENT_RECORD
                Marshal.WriteIntPtr(logfile, 424, Marshal.GetFunctionPointerForDelegate(callback)); // EventRecordCallback
                trace = OpenTraceW(logfile);
                if (trace == InvalidTrace) { Error = "ETW 소비자 열기 실패 (오류 " + Marshal.GetLastWin32Error() + ")"; Cleanup(); return false; }

                thread = new Thread(() => { ProcessTrace(new[] { trace }, 1, IntPtr.Zero, IntPtr.Zero); Running = false; })
                { IsBackground = true, Name = "MemDoctor ETW network" };
                Running = true;
                thread.Start();
                return true;
            }
            catch (Exception ex)
            {
                Error = ex.Message;
                Cleanup();
                return false;
            }
        }

        void OnEvent(IntPtr rec)
        {
            try
            {
                // EVENT_RECORD: EventHeader.ProviderId(24), EventDescriptor.Id(40), UserDataLength(86), UserData(96)
                if (Marshal.ReadInt64(rec, 24) != providerLow || Marshal.ReadInt64(rec, 32) != providerHigh) return;
                ushort id = (ushort)Marshal.ReadInt16(rec, 40);
                int len = (ushort)Marshal.ReadInt16(rec, 86);
                IntPtr data = Marshal.ReadIntPtr(rec, 96);
                int pid, size;
                bool send;
                if (!TryParse(id, data, len, out pid, out size, out send)) return;
                Interlocked.Increment(ref events);
                var t = totals.GetOrAdd(pid, _ => new long[2]);
                Interlocked.Add(ref t[send ? 0 : 1], size);
            }
            catch { } // 네이티브 콜백에서 예외가 새어 나가면 프로세스가 종료되므로 삼킨다
        }

        // 송신: TCPv4 10, TCPv6 26, UDPv4 42, UDPv6 58 / 수신: 11, 27, 43, 59. 페이로드는 PID(4), size(4)로 시작한다.
        internal static bool TryParse(ushort id, IntPtr data, int len, out int pid, out int size, out bool send)
        {
            pid = 0; size = 0; send = false;
            switch (id)
            {
                case 10: case 26: case 42: case 58: send = true; break;
                case 11: case 27: case 43: case 59: send = false; break;
                default: return false;
            }
            if (data == IntPtr.Zero || len < 8) return false;
            pid = Marshal.ReadInt32(data, 0);
            size = Marshal.ReadInt32(data, 4);
            return pid >= 0 && size >= 0;
        }

        // PID → [누적 송신, 누적 수신] 복사본
        public Dictionary<int, long[]> Totals()
        {
            var d = new Dictionary<int, long[]>();
            foreach (var kv in totals) d[kv.Key] = new[] { Interlocked.Read(ref kv.Value[0]), Interlocked.Read(ref kv.Value[1]) };
            return d;
        }

        void Cleanup()
        {
            if (session != 0) { Stop(session, null); session = 0; }
            if (trace != InvalidTrace) { CloseTrace(trace); trace = InvalidTrace; }
            if (thread != null) { thread.Join(3000); thread = null; }
            Running = false;
            if (logfile != IntPtr.Zero) { Marshal.FreeHGlobal(logfile); logfile = IntPtr.Zero; }
            if (loggerName != IntPtr.Zero) { Marshal.FreeHGlobal(loggerName); loggerName = IntPtr.Zero; }
            ReleaseOwner();
        }

        public void Dispose() { Cleanup(); }
    }
}
