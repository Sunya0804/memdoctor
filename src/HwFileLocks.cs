using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace MemDoctor
{
    // 지우지 못한 파일을 지금 쓰고 있는 프로그램을 찾는다. Windows Restart Manager로 읽기만 한다.
    static class FileLocks
    {
        const int ErrorMoreData = 234, MaxListTries = 5, SessionKeyChars = 33;

        // 한 정리 항목에서 프로그램을 찾아볼 지우지 못한 파일 경로의 한도
        // shortcut: 1000개, 프로그램을 더 찾아야 하면 늘린다
        internal const int MaxLockPaths = 1000;

        [StructLayout(LayoutKind.Sequential)]
        struct RmUniqueProcess { public uint ProcessId, StartLow, StartHigh; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct RmProcessInfo
        {
            public RmUniqueProcess Process;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string AppName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string ServiceName;
            public int AppType;
            public uint AppStatus, SessionId;
            public int Restartable;
        }

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        static extern int RmStartSession(out uint session, int flags, StringBuilder sessionKey);
        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        static extern int RmRegisterResources(uint session, uint nFiles, string[] files, uint nApplications, RmUniqueProcess[] applications, uint nServices, string[] services);
        [DllImport("rstrtmgr.dll")]
        static extern int RmGetList(uint session, out uint needed, ref uint count, [In, Out] RmProcessInfo[] apps, out uint rebootReasons);
        [DllImport("rstrtmgr.dll")]
        static extern int RmEndSession(uint session);

        // 지우지 못한 파일 경로를 한도 안에서 모은다.
        internal static void AddLockPath(List<string> paths, string path)
        {
            if (paths.Count < MaxLockPaths) paths.Add(path);
        }

        // 공유 위반(32), 잠금 위반(33), 액세스 거부(5)로 실패한 것만 잠금 후보로 본다. 실행 중인 exe와 dll은 5로 실패한다.
        internal static bool IsLocked(Exception ex)
        {
            if (ex == null) return false;
            int code = ex.HResult & 0xFFFF;
            return code == 5 || code == 32 || code == 33;
        }

        // 파일들을 쓰고 있는 프로그램 이름 (중복 없이). 찾지 못하면 빈 목록. 예외를 던지지 않는다.
        public static List<string> Users(IList<string> files)
        {
            var names = new List<string>();
            if (files == null) return names;
            // Restart Manager는 260자 이상인 경로가 하나라도 섞이면 등록 전체를 거부하므로(오류 29) 그런 경로는 빼고 등록한다.
            string[] paths = files.Where(f => !string.IsNullOrWhiteSpace(f) && f.Length < 260).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (paths.Length == 0) return names;
            try
            {
                uint session;
                if (RmStartSession(out session, 0, new StringBuilder(SessionKeyChars)) != 0) return names;
                try
                {
                    if (RmRegisterResources(session, (uint)paths.Length, paths, 0, null, 0, null) != 0) return new List<string>();
                    uint needed = 0, count = 0, reboot = 0;
                    int rc = RmGetList(session, out needed, ref count, null, out reboot), size = 0;
                    // 목록을 읽는 사이 프로세스가 늘면 ERROR_MORE_DATA가 오므로 크기를 늘려 정해진 횟수만 다시 부른다.
                    for (int tries = 0; rc == ErrorMoreData && tries < MaxListTries; tries++)
                    {
                        size = (int)Math.Min(int.MaxValue, Math.Max((long)size * 2, needed));
                        if (size <= 0) return new List<string>();
                        var infos = new RmProcessInfo[size];
                        count = (uint)size; reboot = 0;
                        rc = RmGetList(session, out needed, ref count, infos, out reboot);
                        if (rc != 0) continue;
                        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        for (int i = 0; i < count && i < infos.Length; i++)
                        {
                            string name = infos[i].AppName;
                            if (string.IsNullOrWhiteSpace(name)) name = ProcessName((int)infos[i].Process.ProcessId);
                            if (string.IsNullOrWhiteSpace(name)) continue;
                            if (seen.Add(name)) names.Add(name);
                        }
                    }
                    if (rc != 0) return new List<string>();
                }
                finally { RmEndSession(session); }
            }
            catch { return new List<string>(); }
            return names;
        }

        static string ProcessName(int pid)
        {
            try { using (var p = Process.GetProcessById(pid)) return p.ProcessName; }
            catch { return null; }
        }

        // "Chrome, Code, Steam 외 2개". 비어 있으면 빈 문자열.
        public static string Names(IEnumerable<string> users)
        {
            var all = users.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return string.Join(", ", all.Take(3)) + (all.Count > 3 ? " 외 " + (all.Count - 3) + "개" : "");
        }
    }
}
