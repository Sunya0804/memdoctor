using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace MemDoctor
{
    // GitHub Releases(공개 저장소 Sunya0804/memdoctor)의 최신 릴리스로 자기 자신을 업데이트한다.
    // 릴리스 자산: version.txt (예: "1.1.0.0"), MemDoctor.exe, MemDoctor.exe.sig (exe 바이트의 RSA-SHA256 서명).
    // 관리자 권한으로 도는 앱이라 HTTPS만 믿지 않고, 앱에 박힌 공개 키로 서명을 확인한 파일만 설치한다.
    // 서명 개인 키는 저장소 밖(%USERPROFILE%\.memdoctor\update-signing-key.xml)에만 있고 release.ps1이 쓴다.
    static class AppUpdater
    {
        public const string Repo = "Sunya0804/memdoctor";
        public const string WaitPidArgument = "--wait-pid";
        const string BaseUrl = "https://github.com/" + Repo + "/releases/latest/download/";
        const int TimeoutMs = 20000;
        const long MaxExeBytes = 64L << 20;

        internal const string PublicKeyXml = "<RSAKeyValue><Modulus>yzmJ9IlYBm1vRogMVn1oWwmD0FBUYFI+2NjYnQZbfiww3DKQb6ndbjiJzMsINB9oYlnLpAD53jyZ6WVzRCDpqSaBfhqtOnHwhG+w016b4RjiSD2H7SpUbXDtln9aqhsxH1T2Ij4l1vjZRwEZbF7EOXuqyknxl48ft8u/T0qmnJvZAJ7+4C3t3Kqa4JKcUbQa+y/wN1hUPoMz1jnLDcxMseVzZuKKJFJZ9HKrf8kwOP2zHJh+hAb+iaUY9zKfCW8x+B/7PmBrSa82xHueWbtfqeXbD5jDETUWopJw4L84Vit2bwT8ASODH2ylvhYdz0fUcTuXHiAukFvRto06SRfFKuk80V1Z8iuny56RoUNamw4RJYGcYrCgLN6/6pnpbTsMM/g4rKVzPP4gNefdJ/JEpbbB6dSJUg4z5J7dzf7ShU99b5pypCarsdzmos051VLGCICOQGvKv2kDlpENYN9ICSXUBQw91kNnCoEJhwEgjGvHC4Z6ozx0xFTULxqHchD1</Modulus><Exponent>AQAB</Exponent></RSAKeyValue>";

        public static Version Current { get { return typeof(AppUpdater).Assembly.GetName().Version; } }

        // 최신 릴리스 버전이 current보다 높으면 그 버전, 아니면 null. 네트워크 오류는 예외로 올린다 (백그라운드에서 부를 것).
        public static Version CheckLatest(Version current)
        {
            var latest = ParseVersion(Encoding.UTF8.GetString(Download(BaseUrl + "version.txt", 1024)));
            if (latest == null) throw new InvalidDataException("version.txt 형식 오류");
            return latest > current ? latest : null;
        }

        // 최신 exe와 서명을 받아 확인한 뒤 실행 파일 옆 "<exe>.new"에 저장하고 그 경로를 돌려준다. 실패하면 null + 이유. 백그라운드에서 부를 것.
        public static string DownloadVerified(Version expected, out string error)
        {
            string target = ExePath() + ".new";
            try
            {
                var exe = Download(BaseUrl + "MemDoctor.exe", MaxExeBytes);
                var sig = Download(BaseUrl + "MemDoctor.exe.sig", 4096);
                if (!Verify(exe, sig, PublicKeyXml)) { error = "서명이 맞지 않아 설치하지 않았습니다."; return null; }
                File.WriteAllBytes(target, exe);
                // 서명된 옛 버전을 다시 내미는 다운그레이드를 막기 위해 받은 파일 안의 버전도 확인한다
                var got = ParseVersion(FileVersionInfo.GetVersionInfo(target).FileVersion);
                if (got == null || got != expected || got <= Current)
                {
                    File.Delete(target);
                    error = "받은 파일의 버전(" + got + ")이 예상(" + expected + ")과 다릅니다.";
                    return null;
                }
                error = null;
                return target;
            }
            catch (Exception ex)
            {
                try { File.Delete(target); } catch { }
                error = ex.Message;
                return null;
            }
        }

        // 실행 중인 exe를 "<exe>.old"로 비키고(실행 중이어도 이름 바꾸기는 된다) 새 파일을 그 자리에 둔 뒤 새 프로세스를 띄운다.
        // true면 호출한 쪽은 곧바로 종료해야 한다. 새 프로세스는 이 프로세스가 끝날 때까지 기다렸다가 시작한다.
        public static bool ApplyAndRestart(string newPath, out string error)
        {
            string exe = ExePath();
            if (!Swap(exe, newPath, out error)) return false;
            try
            {
                Process.Start(new ProcessStartInfo(exe, WaitPidArgument + " " + Process.GetCurrentProcess().Id) { UseShellExecute = false });
                return true;
            }
            catch (Exception ex)
            {
                error = "새 버전 실행 실패: " + ex.Message;
                try { File.Delete(exe); File.Move(exe + ".old", exe); } catch { } // 옛 버전으로 되돌린다
                return false;
            }
        }

        internal static bool Swap(string exe, string newPath, out string error)
        {
            string old = exe + ".old";
            try
            {
                if (File.Exists(old)) File.Delete(old);
                File.Move(exe, old);
                try { File.Move(newPath, exe); }
                catch { File.Move(old, exe); throw; }
                error = null;
                return true;
            }
            catch (Exception ex) { error = "파일 교체 실패: " + ex.Message; return false; }
        }

        // 시작할 때: 업데이트로 재시작됐으면 옛 프로세스가 끝나길 기다리고(ETW 세션·트레이 아이콘 정리), 남은 .old/.new를 지운다.
        public static void OnStartup(string[] args)
        {
            int pid;
            if (args.Length >= 2 && args[0] == WaitPidArgument && int.TryParse(args[1], out pid))
                try { using (var p = Process.GetProcessById(pid)) p.WaitForExit(15000); } catch (ArgumentException) { } // 이미 끝남
            string exe = ExePath();
            foreach (var leftover in new[] { exe + ".old", exe + ".new" })
                try { if (File.Exists(leftover)) File.Delete(leftover); } catch { }
        }

        internal static bool Verify(byte[] data, byte[] signature, string publicKeyXml)
        {
            using (var rsa = new RSACryptoServiceProvider())
            {
                rsa.FromXmlString(publicKeyXml);
                return rsa.VerifyData(data, CryptoConfig.MapNameToOID("SHA256"), signature);
            }
        }

        internal static Version ParseVersion(string text)
        {
            Version v;
            return text != null && Version.TryParse(text.Trim().TrimStart('v', 'V'), out v) ? v : null;
        }

        static byte[] Download(string url, long maxBytes)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "MemDoctor/" + Current;
            req.Timeout = req.ReadWriteTimeout = TimeoutMs;
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var s = resp.GetResponseStream())
            using (var ms = new MemoryStream())
            {
                var buf = new byte[81920];
                int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    ms.Write(buf, 0, n);
                    if (ms.Length > maxBytes) throw new InvalidDataException("파일이 너무 큽니다: " + url);
                }
                return ms.ToArray();
            }
        }

        // 개발용 --updatetest <결과 파일>: 실제 릴리스로 확인·다운로드·서명 검증까지만 하고 받은 파일은 지운다 (설치하지 않음).
        // 종료 코드: 0 = 이미 최신이거나 새 버전을 받아 검증 성공, 1 = 실패, 3 = 결과 파일 쓰기 실패
        public static int SelfTest(string outPath)
        {
            var sb = new StringBuilder();
            int code = 0;
            try
            {
                var latest = CheckLatest(Current);
                sb.AppendLine("current " + Current + " latest " + (latest == null ? "(최신)" : latest.ToString()));
                if (latest != null)
                {
                    string error;
                    var path = DownloadVerified(latest, out error);
                    if (path == null) { code = 1; sb.AppendLine("ERROR " + error); }
                    else { sb.AppendLine("verified " + path + " " + new FileInfo(path).Length + " bytes"); File.Delete(path); }
                }
            }
            catch (Exception ex) { code = 1; sb.AppendLine("EXCEPTION " + ex.GetType().Name + ": " + ex.Message); }
            try { File.WriteAllText(outPath, "RESULT " + (code == 0 ? "OK" : "FAIL") + " exit=" + code + "\r\n" + sb, Encoding.UTF8); }
            catch { return 3; }
            return code;
        }

        static string ExePath() { return Process.GetCurrentProcess().MainModule.FileName; }
    }
}
