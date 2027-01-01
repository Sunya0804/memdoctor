using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;

// 저장소 분석·정리 백엔드 검증. 실제 정리 대상(임시 폴더, 휴지통 등)은 크기만 계산하고 지우지 않는다.
// 삭제 테스트는 결과 폴더 안에 만든 임시 파일에만 한다. 휴지통 모드는 사용자 휴지통에 흔적이 남아 테스트하지 않는다.
namespace MemDoctor.Tests
{
    static class StorageTests
    {
        public static IEnumerable<KeyValuePair<string, Action>> All(string outDir)
        {
            yield return T("저장소: 폴더 합계·정렬·링크 제외", () => ScanFixture(outDir));
            yield return T("저장소: 읽을 수 없는 폴더 표시", () => ScanDenied(outDir));
            yield return T("저장소: 취소하면 부분 결과", () => ScanCancelled(outDir));
            yield return T("저장소: 큰 파일 상위 목록", () => LargestFiles(outDir));
            yield return T("저장소: 보호 위치 판정", () => Protection(outDir));
            yield return T("저장소: 정리는 오래된 파일만, 링크 너머는 그대로", () => CleanFolderAge(outDir));
            yield return T("저장소: 정리 크기 계산 (병렬, 반복, 취소)", () => CleanEstimate(outDir));
            yield return T("저장소: 쓰고 있는 프로그램 찾기", () => FileLockUsers(outDir));
            yield return T("저장소: 정리와 삭제에서 쓰고 있는 프로그램", () => FileLockCleanup(outDir));
            yield return T("저장소: 정리 중 경로 바꿔치기와 정션 거부", () => SafeDeleteSafety(outDir));
            yield return T("저장소: 보호 위치 별칭과 정션 상위 Temp", () => ProtectionAliases(outDir));
            yield return T("저장소: 폴더 붙잡기와 연 뒤 보호 위치 재확인", () => PinAndRecheck(outDir));
            yield return T("저장소: 선택 삭제 (영구)", () => DeletePermanent(outDir));
            yield return T("저장소: 정리 대상 추정 (읽기만)", EstimateReal);
        }

        static KeyValuePair<string, Action> T(string n, Action a) { return new KeyValuePair<string, Action>(n, a); }
        static void Check(bool c, string m) { if (!c) throw new Exception(m); }
        static void Equal<TV>(TV e, TV a, string w) { if (!EqualityComparer<TV>.Default.Equals(e, a)) throw new Exception(w + ": expected " + e + ", actual " + a); }

        static string NewDir(string outDir, string name)
        {
            string d = Path.Combine(outDir, "storage-" + name + "-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(d);
            return d;
        }

        static void Write(string path, int bytes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, new byte[bytes]);
        }

        static void Junction(string link, string target)
        {
            var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + target + "\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true });
            p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            Check(Directory.Exists(link), "정션 생성 실패");
        }

        static void ScanFixture(string outDir)
        {
            string root = NewDir(outDir, "scan");
            Write(Path.Combine(root, "a.mp4"), 3000);
            Write(Path.Combine(root, "big", "x.zip"), 50000);
            Write(Path.Combine(root, "big", "deep", "y.txt"), 7000);
            Write(Path.Combine(root, "small", "z"), 100);
            string outside = NewDir(outDir, "outside");
            Write(Path.Combine(outside, "huge.bin"), 900000);
            Junction(Path.Combine(root, "link"), outside);

            var r = DiskUsageScanner.Scan(root, CancellationToken.None, null);
            var n = r.Root;
            Equal(60100L, n.Size, "전체 크기 (링크 너머 제외)");
            Equal(4, n.Files, "파일 수");
            Equal(4, n.Folders, "폴더 수 (big, deep, small, link)");
            Equal(3000L, n.OwnFilesSize, "바로 아래 파일");
            Equal("big", n.Children[0].Name, "큰 순 정렬");
            Equal(57000L, n.Children[0].Size, "big 합계");
            Equal(1, n.Children[0].Folders, "big 하위 폴더");
            var link = n.Children.Single(c => c.Name == "link");
            Check(link.IsLink && link.Size == 0, "링크는 따라가지 않음");
            Equal(StorageCleaner.LinkReason, link.ProtectedReason, "링크 삭제 금지");
            Check(n.Allocated >= n.Size, "디스크 사용량은 클러스터 올림");
            Check(!r.Cancelled && n.Inaccessible == 0, "정상 완료");
            Equal("압축 파일", r.Categories[0].Name, "가장 큰 종류");
            Equal(".zip", r.Extensions[0].Name, "가장 큰 확장자");
            Check(r.Extensions.Any(e => e.Name == "(확장자 없음)"), "확장자 없는 파일");
            Equal(n, n.Children[0].Parent, "부모 연결");

            string err;
            var files = DiskUsageScanner.ListFiles(Path.Combine(root, "big"), out err);
            Check(err == null && files.Count == 1 && files[0].Name == "x.zip" && files[0].Size == 50000, "폴더 파일 목록");
            DiskUsageScanner.ListFiles(Path.Combine(root, "nope"), out err);
            Check(err == null, "없는 폴더는 빈 목록");

            var progress = new List<DiskUsageProgress>();
            DiskUsageScanner.Scan(root, CancellationToken.None, progress.Add);
            Check(progress.Count >= 2 && progress.Last().Files == 4, "진행률 마지막 값");

            bool threw = false;
            try { DiskUsageScanner.Scan("relative\\path", CancellationToken.None, null); } catch (ArgumentException) { threw = true; }
            Check(threw, "상대 경로 거부");
        }

        static void ScanDenied(string outDir)
        {
            string root = NewDir(outDir, "denied");
            string locked = Path.Combine(root, "locked");
            Write(Path.Combine(locked, "secret.dat"), 1234);
            Write(Path.Combine(root, "open.dat"), 10);
            var di = new DirectoryInfo(locked);
            var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User, FileSystemRights.ListDirectory, AccessControlType.Deny);
            var sec = di.GetAccessControl();
            sec.AddAccessRule(rule);
            di.SetAccessControl(sec);
            try
            {
                var r = DiskUsageScanner.Scan(root, CancellationToken.None, null);
                var node = r.Root.Children.Single(c => c.Name == "locked");
                Check(node.ReadFailed && node.ReadError == 5, "권한 부족 표시: " + node.ReadError);
                Equal(1, r.Root.Inaccessible, "상위 합계에 반영");
                Equal(10L, r.Root.Size, "읽은 것만 합산");
                Check(r.InaccessibleSamples.Count == 1 && r.InaccessibleSamples[0].Contains("권한 부족"), "샘플 경로");
                Check(r.Note.Contains("읽지 못한 폴더 1개"), "안내 문장");
            }
            finally
            {
                sec = di.GetAccessControl();
                sec.RemoveAccessRule(rule);
                di.SetAccessControl(sec);
            }
        }

        static void ScanCancelled(string outDir)
        {
            string root = NewDir(outDir, "cancel");
            Write(Path.Combine(root, "a", "1.dat"), 10);
            var cts = new CancellationTokenSource();
            cts.Cancel();
            var r = DiskUsageScanner.Scan(root, cts.Token, null);
            Check(r.Cancelled && r.Root.NotScanned, "취소 표시");
            Check(r.Note.Contains("중간에 멈춰"), "취소 안내");
        }

        static void LargestFiles(string outDir)
        {
            string root = NewDir(outDir, "top");
            int count = DiskUsageScanner.LargestFileCount * 2 + 37;
            for (int i = 1; i <= count; i++) Write(Path.Combine(root, (i % 7).ToString(), i + ".dat"), i);
            var r = DiskUsageScanner.Scan(root, CancellationToken.None, null);
            Equal(DiskUsageScanner.LargestFileCount, r.LargestFiles.Count, "개수 제한");
            Equal((long)count, r.LargestFiles[0].Size, "가장 큰 파일");
            Equal((long)(count - DiskUsageScanner.LargestFileCount + 1), r.LargestFiles.Last().Size, "상위 N개 정확");
            for (int i = 1; i < r.LargestFiles.Count; i++) Check(r.LargestFiles[i - 1].Size >= r.LargestFiles[i].Size, "큰 순 정렬");
        }

        static void Protection(string outDir)
        {
            string win = Environment.GetEnvironmentVariable("SystemRoot");
            string profile = Environment.GetEnvironmentVariable("USERPROFILE");
            string drive = Path.GetPathRoot(win);
            Check(StorageCleaner.ProtectedReason(drive) != null, "드라이브 최상위");
            Check(StorageCleaner.ProtectedReason(drive.TrimEnd('\\')) != null, "드라이브 최상위 (C:)");
            Check(StorageCleaner.ProtectedReason(win) != null, "Windows");
            Check(StorageCleaner.ProtectedReason(Path.Combine(win, @"System32\drivers")) != null, "Windows 하위");
            Check(StorageCleaner.ProtectedReason(Environment.GetEnvironmentVariable("ProgramFiles") + @"\Foo") != null, "Program Files 하위");
            Check(StorageCleaner.ProtectedReason(Environment.GetEnvironmentVariable("ProgramData")) != null, "ProgramData");
            Check(StorageCleaner.ProtectedReason(Path.Combine(drive, "$Recycle.Bin")) != null, "$Recycle.Bin");
            Check(StorageCleaner.ProtectedReason(Path.Combine(drive, "System Volume Information")) != null, "SVI");
            Check(StorageCleaner.ProtectedReason(Path.Combine(drive, "pagefile.sys")) != null, "pagefile");
            Check(StorageCleaner.ProtectedReason(Path.GetDirectoryName(profile)) != null, "Users");
            Check(StorageCleaner.ProtectedReason(profile) != null, "프로필");
            Check(StorageCleaner.ProtectedReason(profile + "\\") != null, "프로필 (끝 \\)");
            Check(StorageCleaner.ProtectedReason(Path.Combine(profile, "Downloads")) != null, "다운로드 폴더 자체");
            Check(StorageCleaner.ProtectedReason(Path.Combine(profile, "DOWNLOADS")) != null, "대소문자 무시");
            Equal(null, StorageCleaner.ProtectedReason(Path.Combine(profile, @"Downloads\setup.exe")), "다운로드 안의 파일");
            Check(StorageCleaner.ProtectedReason(Path.Combine(profile, @"AppData\Local")) != null, "AppData\\Local 자체");
            Equal(null, StorageCleaner.ProtectedReason(Path.Combine(profile, @"AppData\Local\SomeApp")), "AppData 안의 앱 폴더");
            Check(StorageCleaner.ProtectedReason(Path.Combine(Path.GetDirectoryName(profile), @"Default\NTUSER.DAT")) != null, "기본 프로필");
            Check(StorageCleaner.ProtectedReason(Process.GetCurrentProcess().MainModule.FileName) != null, "자기 실행 파일");
            Check(StorageCleaner.ProtectedReason("relative\\x") != null, "상대 경로");
            Check(StorageCleaner.ProtectedReason(drive.Substring(0, 2) + "Users") != null, "드라이브 상대 경로 (C:Users)");
            Check(StorageCleaner.ProtectedReason(Path.Combine(outDir, "*.dat")) != null, "와일드카드");
            Check(StorageCleaner.ProtectedReason("") != null, "빈 경로");
            Equal(null, StorageCleaner.ProtectedReason(Path.Combine(outDir, "anything.dat")), "일반 위치");
        }

        static void CleanFolderAge(string outDir)
        {
            string root = NewDir(outDir, "clean");
            string old1 = Path.Combine(root, "old.tmp"), fresh = Path.Combine(root, "new.tmp"), ro = Path.Combine(root, "sub", "ro.tmp");
            Write(old1, 100); Write(fresh, 200); Write(ro, 300);
            string outside = NewDir(outDir, "clean-outside");
            string keep = Path.Combine(outside, "keep.tmp");
            Write(keep, 400);
            Junction(Path.Combine(root, "link"), outside);
            var past = DateTime.Now.AddDays(-3);
            foreach (var f in new[] { old1, ro, keep }) File.SetLastWriteTime(f, past);
            File.SetAttributes(ro, FileAttributes.ReadOnly);
            Directory.SetCreationTime(Path.Combine(root, "sub"), past);
            var cutoff = DateTime.Now.AddHours(-24);

            var dry = new TempResult(); bool denied;
            StorageCleaner.CleanFolder(root, cutoff, true, CancellationToken.None, dry, out denied);
            Check(!denied && dry.Files == 2 && dry.Bytes == 400, "추정: 오래된 2개 (" + dry.Files + ", " + dry.Bytes + ")");
            Check(File.Exists(old1) && File.Exists(ro), "추정은 지우지 않음");

            var real = new TempResult();
            StorageCleaner.CleanFolder(root, cutoff, false, CancellationToken.None, real, out denied);
            Check(real.Files == 2 && real.Failed == 0, "정리: " + real.Files + "/" + real.Failed);
            Check(!File.Exists(old1) && !File.Exists(ro), "오래된 파일 삭제 (읽기 전용 포함)");
            Check(File.Exists(fresh), "최근 파일 유지");
            Check(!Directory.Exists(Path.Combine(root, "sub")), "비워진 오래된 폴더 삭제");
            Check(File.Exists(keep), "링크 너머 파일 유지");
            Check(Directory.Exists(root), "최상위 유지");
        }

        static void CleanEstimate(string outDir)
        {
            string root = NewDir(outDir, "measure");
            var old = DateTime.Now.AddDays(-3);
            long bytes = 0; int files = 0, total = 0;
            // 깊이 4단계, 폴더 80여 개, 파일 365개. 오래된 파일과 새 파일을 섞고 빈 폴더도 둔다.
            for (int a = 0; a < 5; a++)
                for (int b = 0; b < 4; b++)
                    for (int c = 0; c < 3; c++)
                    {
                        string d = Path.Combine(root, "a" + a, "b" + b, "c" + c);
                        Directory.CreateDirectory(d);
                        for (int i = 0; i < 6; i++)
                        {
                            int size = 17 + a * 131 + b * 37 + c * 11 + i * 29;
                            string f = Path.Combine(d, "f" + i + ".bin");
                            Write(f, size); total++;
                            if ((i + a + b + c) % 2 == 0) { File.SetLastWriteTime(f, old); bytes += size; files++; }
                        }
                    }
            for (int i = 0; i < 5; i++)
            {
                string f = Path.Combine(root, "top" + i + ".tmp");
                Write(f, 5 + i); total++;
                if (i % 2 == 0) { File.SetLastWriteTime(f, old); bytes += 5 + i; files++; }
            }
            for (int i = 0; i < 4; i++) Directory.CreateDirectory(Path.Combine(root, "empty" + i, "deeper"));
            Directory.CreateDirectory(Path.Combine(root, "a0", "b0", "c0", "empty"));
            var cutoff = DateTime.Now.AddHours(-24);

            for (int round = 0; round < 4; round++)
            {
                var tr = new TempResult(); bool denied;
                StorageCleaner.CleanFolder(root, cutoff, true, CancellationToken.None, tr, out denied);
                Check(!denied, "읽을 수 있는 폴더");
                Equal(bytes, tr.Bytes, "바이트 합계 (반복 " + round + ")");
                Equal(files, tr.Files, "파일 수 (반복 " + round + ")");
                Equal(0, tr.Failed, "실패 없음");
                var direct = new TempResult();
                Cleaner.Measure(root, cutoff, CancellationToken.None, direct);
                Equal(bytes, direct.Bytes, "Measure 바이트 (반복 " + round + ")");
                Equal(files, direct.Files, "Measure 파일 수 (반복 " + round + ")");
            }
            Check(Directory.Exists(Path.Combine(root, "empty3", "deeper")) && Directory.Exists(Path.Combine(root, "a0", "b0", "c0", "empty")), "빈 폴더 유지");
            Equal(total, Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length, "추정은 파일을 지우지 않음");

            // 이미 취소된 토큰: 예외 없이 0
            var cts = new CancellationTokenSource(); cts.Cancel();
            var stopped = new TempResult(); bool stoppedDenied;
            StorageCleaner.CleanFolder(root, cutoff, true, cts.Token, stopped, out stoppedDenied);
            Check(!stoppedDenied, "취소해도 rootDenied 아님");
            Equal(0L, stopped.Bytes, "이미 취소된 토큰: 바이트 0");
            Equal(0, stopped.Files, "이미 취소된 토큰: 파일 0");
            Equal(0, stopped.Failed, "이미 취소된 토큰: 실패 0");
            var stoppedDirect = new TempResult();
            Cleaner.Measure(root, cutoff, cts.Token, stoppedDirect);
            Check(stoppedDirect.Bytes == 0 && stoppedDirect.Files == 0 && stoppedDirect.Failed == 0, "Measure 도 이미 취소된 토큰이면 0");
            Equal(total, Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length, "취소해도 파일 그대로");

            string emptyRoot = NewDir(outDir, "measure-empty");
            var empty = new TempResult(); bool emptyDenied;
            StorageCleaner.CleanFolder(emptyRoot, cutoff, true, CancellationToken.None, empty, out emptyDenied);
            Check(!emptyDenied && empty.Bytes == 0 && empty.Files == 0 && empty.Failed == 0, "빈 root 는 0");
        }

        // Restart Manager는 exe의 설명(FileDescription)을 주고, 없으면 프로세스 이름을 준다. 둘 다 현재 시험 프로세스로 본다.
        static bool HasMe(IEnumerable<string> users)
        {
            var p = Process.GetCurrentProcess();
            string proc = p.ProcessName, desc = p.MainModule.FileVersionInfo.FileDescription;
            return users.Any(u => !string.IsNullOrEmpty(u) && (u.IndexOf(proc, StringComparison.OrdinalIgnoreCase) >= 0 || (!string.IsNullOrEmpty(desc) && u.IndexOf(desc, StringComparison.OrdinalIgnoreCase) >= 0)));
        }

        static void FileLockUsers(string outDir)
        {
            Equal(0, FileLocks.Users(new List<string>()).Count, "빈 목록");
            Check(FileLocks.Users(null) != null && FileLocks.Users(null).Count == 0, "null 목록도 빈 목록");
            string missing = Path.Combine(outDir, "no-such-" + Guid.NewGuid().ToString("N") + ".tmp");
            Equal(0, FileLocks.Users(new[] { missing }).Count, "없는 파일");

            string root = NewDir(outDir, "lock-users");
            string none = Path.Combine(root, "none.tmp"), read = Path.Combine(root, "read.tmp");
            Write(none, 10); Write(read, 10);
            Equal(0, FileLocks.Users(new[] { none, read }).Count, "열지 않았을 때");
            using (var hold = new FileStream(none, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            using (var holdRead = new FileStream(read, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var locked = FileLocks.Users(new[] { none, read, none });
                Check(locked.Count > 0 && HasMe(locked), "FileShare.None/Read 로 연 파일: " + string.Join(", ", locked));
                Equal(locked.Count, locked.Distinct(StringComparer.OrdinalIgnoreCase).Count(), "대소문자 구분 없이 중복 없음");
                var single = FileLocks.Users(new[] { none });
                Check(single.Count > 0 && HasMe(single), "FileShare.None 파일만: " + string.Join(", ", single));
                var onlyRead = FileLocks.Users(new[] { read });
                Check(onlyRead.Count > 0 && HasMe(onlyRead), "FileShare.Read 파일만: " + string.Join(", ", onlyRead));
                FileLocks.Users(new[] { missing, none }); // 없는 파일이 섞여도 예외 없이
                // 260자 이상 경로가 섞여도 나머지 잠긴 파일을 찾아야 한다 (실제로 만들지 않은 긴 경로 문자열)
                string long260 = "C:\\" + new string('a', 257), longer = Path.Combine(root, new string('x', 260) + ".tmp");
                Equal(260, long260.Length, "꼭 260자 경로");
                var withLong = FileLocks.Users(new[] { long260, longer, none });
                Check(withLong.Count > 0 && HasMe(withLong), "260자 이상 경로가 섞여도 나머지를 찾음: " + string.Join(", ", withLong));
                Equal(0, FileLocks.Users(new[] { long260, longer }).Count, "긴 경로만 있으면 빈 목록");
            }
            Equal(0, FileLocks.Users(new[] { none, read }).Count, "닫은 뒤에는 빈 목록");

            // 200개와 1000개를 넘겼을 때 걸리는 시간
            string many = NewDir(outDir, "lock-many");
            var paths = new List<string>();
            for (int i = 0; i < 1000; i++) { string f = Path.Combine(many, "f" + i + ".tmp"); Write(f, 1); paths.Add(f); }
            var sw = Stopwatch.StartNew();
            FileLocks.Users(paths.Take(200).ToList());
            long ms200 = sw.ElapsedMilliseconds;
            sw.Restart();
            FileLocks.Users(paths);
            long ms1000 = sw.ElapsedMilliseconds;
            Console.WriteLine("      FileLocks.Users 200=" + ms200 + "ms 1000=" + ms1000 + "ms");
        }

        static void FileLockCleanup(string outDir)
        {
            var past = DateTime.Now.AddDays(-3);
            var cutoff = DateTime.Now.AddHours(-24);

            // CleanFolder: 오래된 잠긴 파일과 안 잠긴 파일이 섞인 폴더
            string root = NewDir(outDir, "lock-clean");
            string free = Path.Combine(root, "free.tmp"), locked1 = Path.Combine(root, "locked1.tmp"), locked2 = Path.Combine(root, "sub", "locked2.tmp"), fresh = Path.Combine(root, "fresh.tmp");
            Write(free, 100); Write(locked1, 200); Write(locked2, 300); Write(fresh, 400);
            File.SetLastWriteTime(free, past); File.SetLastWriteTime(locked1, past); File.SetLastWriteTime(locked2, past);
            bool denied;
            using (var h1 = new FileStream(locked1, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            using (var h2 = new FileStream(locked2, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var real = new TempResult();
                StorageCleaner.CleanFolder(root, cutoff, false, CancellationToken.None, real, out denied);
                Check(!denied, "rootDenied 아님");
                Check(!File.Exists(free) && File.Exists(fresh), "안 잠긴 오래된 파일만 지움");
                Check(File.Exists(locked1) && File.Exists(locked2), "잠긴 파일은 남음");
                Equal(1, real.Files, "지운 파일 수");
                Equal(100L, real.Bytes, "지운 바이트");
                Equal(2, real.Failed, "실패 개수");
                Equal(2, real.LockPaths.Count, "잠긴 경로 수");
                Check(real.LockPaths.Contains(locked1, StringComparer.OrdinalIgnoreCase) && real.LockPaths.Contains(locked2, StringComparer.OrdinalIgnoreCase), "잠긴 두 파일 경로만: " + string.Join(", ", real.LockPaths));
                var lockUsers = FileLocks.Users(real.LockPaths);
                Check(lockUsers.Count > 0 && HasMe(lockUsers), "Users(tr.LockPaths): " + string.Join(", ", lockUsers));
            }
            Equal(0, FileLocks.Users(new[] { locked1, locked2 }).Count, "닫은 뒤에는 빈 목록");

            // DeleteItems 영구 삭제: 잠긴 파일과 잠긴 파일이 든 폴더
            string root2 = NewDir(outDir, "lock-delete");
            string lf = Path.Combine(root2, "locked.tmp"), ldir = Path.Combine(root2, "locked-dir"), linner = Path.Combine(ldir, "inner.tmp"), other = Path.Combine(ldir, "gone.tmp");
            string changed = Path.Combine(root2, "changed.tmp");
            Write(lf, 10); Write(linner, 20); Write(other, 30); Write(changed, 40);
            string win = Environment.GetEnvironmentVariable("SystemRoot");
            using (var hf = new FileStream(lf, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            using (var hi = new FileStream(linner, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var reqs = new List<DeleteRequest>
                {
                    new DeleteRequest { Path = lf, ExpectedSize = 10 },
                    new DeleteRequest { Path = ldir, IsDirectory = true, ExpectedSize = 60 },
                    new DeleteRequest { Path = Path.Combine(win, "notepad.exe") },
                    new DeleteRequest { Path = Path.Combine(root2, "missing.tmp") },
                    new DeleteRequest { Path = changed, ExpectedSize = 999 },
                };
                var res = StorageCleaner.DeleteItems(reqs, false, CancellationToken.None);
                Check(!res[0].Ok && res[0].Error.Length > 0 && File.Exists(lf), "잠긴 파일 실패");
                Check(HasMe(res[0].LockedBy), "잠긴 파일 LockedBy: " + string.Join(", ", res[0].LockedBy));
                Check(!res[1].Ok && res[1].Error.StartsWith("일부를 지우지 못함") && Directory.Exists(ldir) && File.Exists(linner), "잠긴 파일이 든 폴더 실패: " + res[1].Error);
                Check(!File.Exists(other), "안 잠긴 파일은 지워짐");
                Check(HasMe(res[1].LockedBy), "폴더 LockedBy: " + string.Join(", ", res[1].LockedBy));
                Check(!res[2].Ok && res[2].Error.StartsWith("보호된 위치") && res[2].LockedBy.Count == 0, "보호 위치는 찾지 않음");
                Check(!res[3].Ok && res[3].Error == "이미 없음" && res[3].LockedBy.Count == 0, "없는 파일은 찾지 않음");
                Check(!res[4].Ok && res[4].Error.Contains("바뀌어") && res[4].LockedBy.Count == 0, "바뀐 파일은 찾지 않음");

                var cts = new CancellationTokenSource(); cts.Cancel();
                var cancelled = StorageCleaner.DeleteItems(new[] { new DeleteRequest { Path = lf, ExpectedSize = 10 } }, false, cts.Token);
                Check(!cancelled[0].Ok && cancelled[0].Error == "취소됨" && cancelled[0].LockedBy.Count == 0, "취소는 찾지 않음");
            }
        }

        static string ShortPath(string path)
        {
            var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c for %I in (\"" + path + "\") do @echo %~sI") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true });
            string s = p.StandardOutput.ReadToEnd().Trim();
            p.WaitForExit();
            return string.IsNullOrEmpty(s) ? path : s;
        }

        static void SafeDeleteSafety(string outDir)
        {
            var old = DateTime.Now.AddDays(-3);
            var cutoff = DateTime.Now.AddHours(-24);

            // 목록을 읽은 뒤 폴더가 바깥을 가리키는 정션으로 바뀌면 바깥 파일을 지우지 않는다
            string root = NewDir(outDir, "swap");
            string sub = Path.Combine(root, "sub"), oldSub = Path.Combine(root, "sub-old");
            Directory.CreateDirectory(sub);
            string victim = Path.Combine(sub, "victim.tmp");
            Write(victim, 123); File.SetLastWriteTime(victim, old);
            string outside = NewDir(outDir, "swap-outside"), outsideFile = Path.Combine(outside, "victim.tmp");
            Write(outsideFile, 456); File.SetLastWriteTime(outsideFile, old);
            bool swapped = false;
            SafeDelete.Listed = dir =>
            {
                if (swapped || !string.Equals(StorageCleaner.Normalize(dir), StorageCleaner.Normalize(sub), StringComparison.OrdinalIgnoreCase)) return;
                Directory.Move(sub, oldSub);
                Junction(sub, outside);
                swapped = true;
            };
            try
            {
                var tr = new TempResult(); bool denied;
                StorageCleaner.CleanFolder(root, cutoff, false, CancellationToken.None, tr, out denied);
                Check(swapped, "바꿔치기 시점이 불림");
                Check(File.Exists(outsideFile), "바깥 파일이 남음");
                Check(File.Exists(Path.Combine(oldSub, "victim.tmp")), "원래 폴더의 파일도 남음");
                Check(tr.Files == 0 && tr.Failed == 1, "경로가 바뀐 파일은 지우지 않고 실패로 셈 (" + tr.Files + "/" + tr.Failed + ")");
            }
            finally { SafeDelete.Listed = null; }

            // 경로 중간이 정션인 파일은 거부
            string realDir = NewDir(outDir, "mid-real"), holder = NewDir(outDir, "mid"), link = Path.Combine(holder, "link");
            string target = Path.Combine(realDir, "old.tmp");
            Write(target, 10); File.SetLastWriteTime(target, old);
            Junction(link, realDir);
            var res = StorageCleaner.DeleteItems(new[] { new DeleteRequest { Path = Path.Combine(link, "old.tmp"), ExpectedSize = 10 } }, false, CancellationToken.None);
            Check(!res[0].Ok && File.Exists(target), "경로 중간이 정션인 파일은 거부: " + res[0].Error);

            // DeleteTree는 링크만 지우고 너머는 남긴다
            string tree = NewDir(outDir, "tree-links"), outsideDir = NewDir(outDir, "tree-outside");
            string keep = Path.Combine(outsideDir, "keep.bin");
            Write(keep, 50);
            Write(Path.Combine(tree, "inner.bin"), 5);
            Write(Path.Combine(tree, "sub", "deep.bin"), 7);
            Junction(Path.Combine(tree, "link"), outsideDir);
            res = StorageCleaner.DeleteItems(new[] { new DeleteRequest { Path = tree, IsDirectory = true, ExpectedSize = 62 } }, false, CancellationToken.None);
            Check(res[0].Ok && !Directory.Exists(tree), "폴더 삭제: " + res[0].Error);
            Check(File.Exists(keep) && Directory.Exists(outsideDir), "링크만 지우고 너머는 남김");
        }

        static void PinAndRecheck(string outDir)
        {
            string dir = NewDir(outDir, "pin"), held = Path.Combine(dir, "held"), file = Path.Combine(held, "a.txt");
            Directory.CreateDirectory(held); File.WriteAllText(file, "x");
            IntPtr pin = SafeDelete.PinParent(file);
            try
            {
                Throws(() => Directory.Move(held, held + "2"), "붙잡은 폴더는 이름을 바꿀 수 없음");
                Throws(() => Directory.Move(dir, dir + "2"), "상위 폴더도 이름을 바꿀 수 없음");
            }
            finally { SafeDelete.Release(pin); }
            Directory.Move(held, held + "2"); Directory.Move(held + "2", held);

            // 검사를 통과한 뒤 상위 폴더가 Windows를 가리키게 바뀐 상황. 없는 파일 이름이라 막지 못해도 지워지는 것은 없다.
            string link = Path.Combine(dir, "link"); bool skipped;
            Junction(link, Environment.GetEnvironmentVariable("SystemRoot"));
            try
            {
                string target = Path.Combine(link, "System32", "memdoctor-none.tmp");
                Check(Throws(() => SafeDelete.DeleteFileAt(target, DateTime.MaxValue, out skipped), "파일 삭제").Contains("보호된 위치"), "연 폴더의 실제 경로로 막아야 함");
                Check(Throws(() => SafeDelete.Release(SafeDelete.PinParent(target)), "휴지통").Contains("보호된 위치"), "휴지통도 막아야 함");
            }
            finally { Directory.Delete(link); }

            // 별칭으로 사용자 기본 폴더 자체를 가리켜도 보호한다. 읽기만 한다.
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), users = Path.Combine(dir, "users");
            Junction(users, Path.GetDirectoryName(profile));
            try { Check(StorageCleaner.ProtectedReason(Path.Combine(users, Path.GetFileName(profile), "AppData")) != null, "별칭으로 본 사용자 기본 폴더"); }
            finally { Directory.Delete(users); }

            File.SetAttributes(file, FileAttributes.ReadOnly);
            Equal(1L, SafeDelete.DeleteFileAt(file, DateTime.MaxValue, out skipped), "읽기 전용 파일 삭제");
            Check(!File.Exists(file), "지워짐");
        }

        static string Throws(Action act, string what)
        {
            try { act(); } catch (Exception ex) { return ex.Message; }
            throw new Exception(what + ": 실패해야 함");
        }

        static void ProtectionAliases(string outDir)
        {
            string win = Environment.GetEnvironmentVariable("SystemRoot"), pf = Environment.GetEnvironmentVariable("ProgramFiles");
            string drive = Path.GetPathRoot(win).Substring(0, 1);
            Equal("경로가 올바르지 않음", StorageCleaner.ProtectedReason(@"\\?\" + win), @"\\?\ 경로");
            Equal("경로가 올바르지 않음", StorageCleaner.ProtectedReason(@"\\?\" + win + @"\System32\cmd.exe"), @"\\?\ 하위 경로");
            Equal("경로가 올바르지 않음", StorageCleaner.ProtectedReason(@"\\.\" + win), @"\\.\ 경로");
            Equal("경로가 올바르지 않음", StorageCleaner.ProtectedReason(@"\\localhost\" + drive + @"$\Windows"), "관리 공유");
            Equal("경로가 올바르지 않음", StorageCleaner.ProtectedReason(@"\\server\ADMIN$"), "ADMIN$ 공유");

            string holder = NewDir(outDir, "alias"), jwin = Path.Combine(holder, "win");
            Junction(jwin, win);
            Check(StorageCleaner.ProtectedReason(Path.Combine(jwin, "System32", "notepad.exe")) != null, "정션 별칭 Windows 파일");
            Check(StorageCleaner.ProtectedReason(Path.Combine(jwin, "System32")) != null, "정션 별칭 Windows 폴더");
            Equal(StorageCleaner.LinkReason, StorageCleaner.ProtectedReason(jwin), "항목 자신이 링크면 LinkReason");

            string shortPf = ShortPath(pf);
            Check(StorageCleaner.ProtectedReason(shortPf) != null, "8.3 별칭 Program Files: " + shortPf);
            Check(StorageCleaner.ProtectedReason(Path.Combine(shortPf, "Common Files")) != null, "8.3 별칭 Program Files 하위");

            // 상위 폴더가 정션인 정상 Temp는 계속 정리된다
            string realParent = NewDir(outDir, "real-parent"), realTemp = Path.Combine(realParent, "Temp");
            Directory.CreateDirectory(realTemp);
            string oldFile = Path.Combine(realTemp, "old.tmp"), freshFile = Path.Combine(realTemp, "fresh.tmp");
            Write(oldFile, 77); File.SetLastWriteTime(oldFile, DateTime.Now.AddDays(-3));
            Write(freshFile, 88);
            string linkHolder = NewDir(outDir, "link-parent"), linkParent = Path.Combine(linkHolder, "linked");
            Junction(linkParent, realParent);
            bool denied;
            var tr = new TempResult();
            StorageCleaner.CleanFolder(Path.Combine(linkParent, "Temp"), DateTime.Now.AddHours(-24), false, CancellationToken.None, tr, out denied);
            Check(!denied && tr.Files == 1 && tr.Bytes == 77 && tr.Failed == 0, "상위가 정션인 임시 폴더 정리: " + tr.Files + "/" + tr.Failed);
            Check(!File.Exists(oldFile) && File.Exists(freshFile) && Directory.Exists(realTemp), "오래된 파일만 지우고 Temp는 남김");

            // 사용자 Temp가 별칭으로 보호 하위 트리를 가리키면 읽기 계산도 하지 않는다
            var protectedDry = new TempResult(); bool pdenied;
            StorageCleaner.CleanFolder(Path.Combine(jwin, "Temp"), DateTime.Now.AddHours(-24), true, CancellationToken.None, protectedDry, out pdenied);
            Check(protectedDry.Files == 0 && protectedDry.Bytes == 0, "보호 하위 트리를 가리키는 사용자 Temp는 건너뜀");
        }

        static void DeletePermanent(string outDir)
        {
            string root = NewDir(outDir, "delete");
            string file = Path.Combine(root, "a.bin"), ro = Path.Combine(root, "ro.bin"), changed = Path.Combine(root, "changed.bin");
            string tree = Path.Combine(root, "tree"), inner = Path.Combine(tree, "inner.bin");
            Write(file, 10); Write(ro, 20); Write(changed, 30); Write(inner, 40); Write(Path.Combine(tree, "sub", "x.bin"), 5);
            File.SetAttributes(ro, FileAttributes.ReadOnly);
            File.SetAttributes(Path.Combine(tree, "sub", "x.bin"), FileAttributes.ReadOnly);
            string outside = NewDir(outDir, "delete-outside");
            string keep = Path.Combine(outside, "keep.bin");
            Write(keep, 50);
            Junction(Path.Combine(tree, "link"), outside);
            string win = Environment.GetEnvironmentVariable("SystemRoot");

            var reqs = new List<DeleteRequest>
            {
                new DeleteRequest { Path = file, ExpectedSize = 10, ExpectedLastWrite = File.GetLastWriteTime(file) },
                new DeleteRequest { Path = ro, ExpectedSize = 20 },
                new DeleteRequest { Path = changed, ExpectedSize = 999 },
                new DeleteRequest { Path = inner, ExpectedSize = 40 },                 // 상위 폴더도 선택됨
                new DeleteRequest { Path = tree, IsDirectory = true, ExpectedSize = 45 },
                new DeleteRequest { Path = Path.Combine(win, "notepad.exe") },        // 보호 위치
                new DeleteRequest { Path = Path.Combine(root, "missing.bin") },
                new DeleteRequest { Path = file + "x", IsDirectory = true },
                new DeleteRequest { Path = "relative.bin" },
            };
            var calls = new List<int>();
            var res = StorageCleaner.DeleteItems(reqs, false, CancellationToken.None, (d, t) => calls.Add(d));
            Equal(reqs.Count, res.Count, "결과 개수");
            Check(res[0].Ok && res[0].Bytes == 10 && !File.Exists(file), "파일 삭제");
            Check(res[1].Ok && !File.Exists(ro), "읽기 전용 파일 삭제");
            Check(!res[2].Ok && res[2].Error.Contains("바뀌어") && File.Exists(changed), "바뀐 파일은 건너뜀");
            Check(res[3].Ok && res[3].Note.Contains("상위 폴더"), "상위 폴더와 함께: " + res[3].Error);
            Check(res[4].Ok && res[4].Bytes == 45 && !Directory.Exists(tree), "폴더 삭제: " + res[4].Error);
            Check(File.Exists(keep), "폴더 안 링크 너머는 유지");
            Check(!res[5].Ok && res[5].Error.StartsWith("보호된 위치") && File.Exists(Path.Combine(win, "notepad.exe")), "보호 위치 거부");
            Check(!res[6].Ok && res[6].Error == "이미 없음", "없는 파일");
            Check(!res[7].Ok, "없는 폴더");
            Check(!res[8].Ok && res[8].Error.Contains("올바르지"), "상대 경로 거부");
            Check(calls.Count == reqs.Count + 1 && calls.Last() == reqs.Count, "진행률 호출");

            var cts = new CancellationTokenSource(); cts.Cancel();
            res = StorageCleaner.DeleteItems(new[] { new DeleteRequest { Path = changed, ExpectedSize = 30 } }, false, cts.Token);
            Check(!res[0].Ok && res[0].Error == "취소됨" && File.Exists(changed), "취소");
        }

        static void EstimateReal()
        {
            var list = StorageCleaner.Estimate();
            var ids = list.Select(t => t.Id).ToList();
            foreach (var id in new[] { "temp", "windows-temp", "windows-update", "error-reports", "browser-cache", "app-cache", "shader-cache", "recycle-bin" })
                Check(ids.Contains(id), "항목 " + id);
            foreach (var t in list)
            {
                Check(t.Name.Length > 0 && t.Description.Length > 0, t.Id + " 설명");
                Check(t.Bytes >= 0 && t.Files >= 0, t.Id + " 크기");
                Check(t.Available == (t.Files > 0), t.Id + " Available 일치");
                Check(t.Available || t.Note.Length > 0, t.Id + " 정리 불가 이유");
            }
            if (!StorageCleaner.IsAdmin())
                Check(list.Single(t => t.Id == "windows-temp").Note.Contains("관리자"), "비관리자: Windows 임시 파일 안내");
            var unknown = StorageCleaner.Clean(new[] { "no-such" });
            Check(unknown.Count == 1 && unknown[0].Message.StartsWith("[실패]"), "알 수 없는 항목");
        }
    }
}
