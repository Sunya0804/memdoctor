using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using System.Text;

namespace MemDoctor
{
    enum ElevationResult { Started, Cancelled, Failed }

    // "관리자로 다시 실행" 버튼용. 같은 exe를 runas로 새로 띄운다.
    // Started를 받으면 호출한 쪽이 설정을 저장한 뒤 자기 창을 닫아야 한다 (새 창이 설정을 읽으므로 저장을 먼저 할 것).
    static class AppElevation
    {
        const int ErrorCancelled = 1223; // ERROR_CANCELLED: UAC 창에서 "아니요"

        public static bool IsAdmin
        {
            get
            {
                using (var id = WindowsIdentity.GetCurrent())
                    return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
        }

        public static ElevationResult RelaunchAsAdmin(IList<string> args, out string error)
        {
            error = null;
            try
            {
                string exe;
                using (var self = Process.GetCurrentProcess()) exe = self.MainModule.FileName;
                var psi = new ProcessStartInfo(exe, JoinArguments(args ?? new string[0]))
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    WorkingDirectory = Environment.CurrentDirectory
                };
                using (Process.Start(psi)) { }
                return ElevationResult.Started;
            }
            catch (Win32Exception ex)
            {
                bool cancelled = ex.NativeErrorCode == ErrorCancelled;
                error = cancelled ? "관리자 권한 요청을 취소했습니다." : ex.Message;
                return cancelled ? ElevationResult.Cancelled : ElevationResult.Failed;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return ElevationResult.Failed;
            }
        }

        // CommandLineToArgvW 규칙에 맞게 인수를 하나의 문자열로 합친다.
        internal static string JoinArguments(IList<string> args)
        {
            var sb = new StringBuilder();
            foreach (string a in args)
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(Quote(a ?? ""));
            }
            return sb.ToString();
        }

        internal static string Quote(string a)
        {
            if (a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '\n', '\v', '"' }) < 0) return a;
            var sb = new StringBuilder("\"");
            int slashes = 0;
            foreach (char c in a)
            {
                if (c == '\\') { slashes++; continue; }
                if (c == '"') sb.Append('\\', slashes * 2 + 1).Append('"');
                else sb.Append('\\', slashes).Append(c);
                slashes = 0;
            }
            sb.Append('\\', slashes * 2).Append('"');
            return sb.ToString();
        }
    }
}
