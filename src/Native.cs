using System;
using System.Runtime.InteropServices;
using System.Text;

namespace MemDoctor
{
    static class Native
    {
        public const int SystemProcessInformation = 5;
        public const int SystemFileCacheInformation = 21;
        public const int SystemPoolTagInformation = 22;
        public const int SystemMemoryListInformation = 80;

        [DllImport("ntdll.dll")]
        public static extern int NtQuerySystemInformation(int infoClass, IntPtr info, int length, out int returnLength);

        [DllImport("ntdll.dll")]
        public static extern int NtSetSystemInformation(int infoClass, IntPtr info, int length);

        // GR_GDIOBJECTS = 0, GR_USEROBJECTS = 1. PROCESS_QUERY_LIMITED_INFORMATION 핸들이면 된다.
        [DllImport("user32.dll")]
        public static extern int GetGuiResources(IntPtr process, int flags);

        [StructLayout(LayoutKind.Sequential)]
        public struct PERFORMANCE_INFORMATION
        {
            public uint cb;
            public UIntPtr CommitTotal, CommitLimit, CommitPeak, PhysicalTotal, PhysicalAvailable,
                SystemCache, KernelTotal, KernelPaged, KernelNonpaged, PageSize;
            public uint HandleCount, ProcessCount, ThreadCount;
        }

        [DllImport("kernel32.dll", EntryPoint = "K32GetPerformanceInfo", SetLastError = true)]
        public static extern bool GetPerformanceInfo(out PERFORMANCE_INFORMATION pi, uint cb);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

        [DllImport("kernel32.dll")]
        public static extern bool CloseHandle(IntPtr h);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder sb, ref int size);

        [DllImport("kernel32.dll")]
        public static extern bool IsProcessCritical(IntPtr h, out bool critical);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetProcessTimes(IntPtr h, out long creation, out long exit, out long kernel, out long user);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool TerminateProcess(IntPtr h, uint code);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool SetSystemFileCacheSize(IntPtr min, IntPtr max, int flags);

        [DllImport("psapi.dll", SetLastError = true)]
        public static extern bool EnumDeviceDrivers([Out] IntPtr[] addrs, int cb, out int needed);

        [DllImport("psapi.dll", CharSet = CharSet.Unicode)]
        public static extern int GetDeviceDriverFileName(IntPtr addr, StringBuilder sb, int size);

        [DllImport("dwmapi.dll")]
        public static extern int DwmFlush();
        [DllImport("user32.dll")]
        public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool OpenProcessToken(IntPtr h, uint access, out IntPtr token);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool LookupPrivilegeValue(string system, string name, out long luid);

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        struct TOKEN_PRIVILEGES { public int Count; public long Luid; public int Attributes; }

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TOKEN_PRIVILEGES state, int len, IntPtr prev, IntPtr retLen);

        [DllImport("kernel32.dll")]
        static extern IntPtr GetCurrentProcess();

        public static bool EnablePrivilege(string name)
        {
            IntPtr token;
            if (!OpenProcessToken(GetCurrentProcess(), 0x20 | 0x8, out token)) return false;
            try
            {
                long luid;
                if (!LookupPrivilegeValue(null, name, out luid)) return false;
                var tp = new TOKEN_PRIVILEGES { Count = 1, Luid = luid, Attributes = 2 };
                if (!AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero)) return false;
                return Marshal.GetLastWin32Error() == 0; // 1300 = 일부 권한 없음
            }
            finally { CloseHandle(token); }
        }

        // Query 재시도를 모두 써 버렸을 때의 상태 값
        public const int StatusRetriesExhausted = -1;
        // 호출은 성공했지만 돌려받은 데이터가 예상 구조보다 짧거나 깨졌을 때 쓰는 상태 값 (NTSTATUS 고객 정의 영역)
        public const int StatusMalformedData = unchecked((int)0xE0000001);
        const int MaxQueryBuffer = 256 << 20;

        public delegate int QueryFn(int infoClass, IntPtr info, int length, out int returnLength);

        public static string Hex(int status) { return "0x" + status.ToString("X8"); }

        // 권한 부족으로 실패했는지 (선택 기능 실패와 필수 수집 실패를 구분할 때 사용)
        public static bool IsAccessDenied(int status)
        {
            uint u = unchecked((uint)status);
            return u == 0xC0000022 || u == 0xC0000061; // ACCESS_DENIED, PRIVILEGE_NOT_HELD
        }

        // 버퍼 크기를 늘려가며 NtQuerySystemInformation을 호출하고, 성공하면 parse에 버퍼를 넘긴다.
        public static bool Query(int infoClass, int initialSize, Action<IntPtr, int> parse, out int status)
        {
            return Query(infoClass, initialSize, parse, out status, NtQuerySystemInformation, MaxQueryBuffer);
        }

        // 테스트에서 가짜 조회 함수와 작은 최대 버퍼를 넣을 수 있는 내부 구현
        internal static bool Query(int infoClass, int initialSize, Action<IntPtr, int> parse, out int status, QueryFn query, int maxBuffer)
        {
            long size = Math.Min(Math.Max(16, initialSize), maxBuffer);
            for (int attempt = 0; attempt < 8; attempt++)
            {
                IntPtr buf = Marshal.AllocHGlobal((int)size);
                try
                {
                    int ret = 0;
                    status = query(infoClass, buf, (int)size, out ret);
                    if (status == 0)
                    {
                        parse(buf, ret > 0 && ret <= size ? ret : (int)size);
                        return true;
                    }
                    uint u = unchecked((uint)status);
                    if (u == 0xC0000004 || u == 0xC0000023 || u == 0x80000005)
                    {
                        if (size >= maxBuffer) return false;
                        size = Math.Min(Math.Max(size * 2, (long)Math.Max(ret, 0) + 65536), maxBuffer);
                        continue;
                    }
                    return false;
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            status = StatusRetriesExhausted;
            return false;
        }
    }
}
