using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

// 백엔드 검증. 프로세스 종료, 파일 삭제, 페이지 파일 변경, 드라이버 조작은 하지 않는다.
// 실행: tests\backend\run-tests.ps1
namespace MemDoctor.Tests
{
    static class BackendTests
    {
        static int passed, failed;
        static string outDir;

        static int Main(string[] args)
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            outDir = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "memdoctor-backend-tests");
            Directory.CreateDirectory(outDir);
            outDir = Path.GetFullPath(outDir); // GitHub의 TEMP는 짧은 이름(RUNNER~1)이라 만든 뒤 긴 이름으로 푼다
            var tests = new List<KeyValuePair<string, Action>>
            {
                T("Query: 재시도 한도에서 멈춤 (ret=0)", Query_RetriesExhausted),
                T("Query: 거대한 요구 크기는 최대 버퍼로 제한", Query_HugeReturnLengthClamped),
                T("Query: 성공 시 길이를 버퍼 크기로 제한", Query_SuccessClampsLength),
                T("Query: 재시도 불가 오류는 즉시 실패", Query_NonRetryableFails),
                T("Processes: 정상 2개 항목", Processes_TwoEntries),
                T("Processes: 다음 항목이 버퍼 밖", Processes_NextBeyondBuffer),
                T("Processes: 버퍼가 항목보다 짧음", Processes_BufferTooShort),
                T("Processes: 이름 포인터가 버퍼 밖", Processes_NamePointerOutside),
                T("Processes: 음수/작은 next 값", Processes_BadNextOffsets),
                T("Pools: 정상 항목", Pools_Valid),
                T("Pools: 항목 수가 버퍼보다 큼", Pools_CountTooLarge),
                T("Pools: 음수 항목 수 / 짧은 버퍼", Pools_Malformed),
                T("MemoryLists: 짧은 버퍼 거부", MemoryLists_Short),
                T("UnicodeString: 버퍼 경계 검증", UnicodeString_Bounds),
                T("Kill 판정: PID 재사용·생성 시각 실패", VerifyIdentity_Cases),
                T("좀비 부모: PID 재사용 판정", ParentReuse_Cases),
                T("좀비 완전성 판정", ZombieCompleteness_Cases),
                T("SelfTest: 필수 실패 → 비정상 종료 코드", SelfTest_RequiredFailureCode),
                T("SelfTest: 결과 파일 쓰기 실패 → 3", SelfTest_WriteFailure),
                T("SelfTest: 실제 실행", SelfTest_RealRun),
                T("동시성: AppInfo 캐시", Concurrency_AppInfo),
                T("동시성: 같은 Collector의 Take 동시 호출", Concurrency_Collector),
                T("실제 수집: 상태 필드", Real_SnapshotStatus),
                T("실제 좀비 검사: 메타데이터·비용", Real_ZombieScan),
            };
            tests.AddRange(HwTests.All(outDir));
            tests.AddRange(StorageTests.All(outDir));
            tests.AddRange(AppTests.All(outDir));
            tests.AddRange(Stage3Tests.All(outDir));
            tests.AddRange(Stage4Tests.All(outDir));
            // 인수 "k/n": n개로 나눈 묶음 중 k번째(0부터)만 실행한다. run-tests.ps1 -Parts가 쓴다.
            if (args.Length > 1)
            {
                var part = args[1].Split('/').Select(int.Parse).ToArray();
                tests = tests.Where((t, i) => i % part[1] == part[0]).ToList();
            }
            foreach (var t in tests)
            {
                var sw = Stopwatch.StartNew();
                try
                {
                    t.Value();
                    passed++;
                    Console.WriteLine("PASS  " + t.Key + "  (" + sw.ElapsedMilliseconds + "ms)");
                }
                catch (Exception ex)
                {
                    failed++;
                    Console.WriteLine("FAIL  " + t.Key + "\n      " + ex.Message.Replace("\n", "\n      "));
                }
            }
            Console.WriteLine();
            Console.WriteLine("passed " + passed + ", failed " + failed);
            return failed == 0 ? 0 : 1;
        }

        static KeyValuePair<string, Action> T(string name, Action a) { return new KeyValuePair<string, Action>(name, a); }

        static void Check(bool cond, string msg) { if (!cond) throw new Exception(msg); }
        static void Equal<TV>(TV expected, TV actual, string what)
        {
            if (!EqualityComparer<TV>.Default.Equals(expected, actual)) throw new Exception(what + ": expected " + expected + ", actual " + actual);
        }

        // ───────── Native.Query ─────────

        const int TooSmall = unchecked((int)0xC0000004);

        static void Query_RetriesExhausted()
        {
            int calls = 0, parsed = 0, st;
            // 크기: 16 → 64K → 128K → … → 4M (8회). 최대 버퍼(64MB)에 닿기 전에 재시도 한도로 멈춰야 한다.
            bool ok = Native.Query(5, 16, (b, l) => parsed++, out st, (int c, IntPtr b, int len, out int ret) => { calls++; ret = 0; return TooSmall; }, 1 << 26);
            Check(!ok, "실패해야 함");
            Equal(8, calls, "호출 횟수");
            Equal(0, parsed, "parse 호출");
            Equal(Native.StatusRetriesExhausted, st, "상태");
        }

        static void Query_HugeReturnLengthClamped()
        {
            int calls = 0, maxLen = 0, st;
            bool ok = Native.Query(5, 16, (b, l) => { }, out st, (int c, IntPtr b, int len, out int ret) =>
            {
                calls++; maxLen = Math.Max(maxLen, len); ret = int.MaxValue; return TooSmall;
            }, 1 << 16);
            Check(!ok, "실패해야 함");
            Check(maxLen <= 1 << 16, "최대 버퍼 초과: " + maxLen);
            Check(calls <= 2, "최대 버퍼 도달 후 계속 재시도함: " + calls);
            Equal(TooSmall, st, "상태");
        }

        static void Query_SuccessClampsLength()
        {
            int got = -1, st;
            bool ok = Native.Query(5, 1024, (b, l) => got = l, out st, (int c, IntPtr b, int len, out int ret) => { ret = len * 10; return 0; }, 1 << 20);
            Check(ok, "성공해야 함");
            Equal(1024, got, "parse 길이");
            ok = Native.Query(5, 1024, (b, l) => got = l, out st, (int c, IntPtr b, int len, out int ret) => { ret = 100; return 0; }, 1 << 20);
            Equal(100, got, "보고된 길이 사용");
        }

        static void Query_NonRetryableFails()
        {
            int calls = 0, parsed = 0, st;
            bool ok = Native.Query(5, 64, (b, l) => parsed++, out st, (int c, IntPtr b, int len, out int ret) => { calls++; ret = 0; return unchecked((int)0xC0000022); }, 1 << 20);
            Check(!ok && calls == 1 && parsed == 0, "즉시 실패해야 함");
            Check(Native.IsAccessDenied(st), "권한 부족으로 분류돼야 함");
        }

        // ───────── 프로세스 목록 파서 ─────────

        const int Entry = 256;

        class Buf : IDisposable
        {
            public IntPtr Ptr; public int Len;
            public Buf(int len) { Len = len; Ptr = Marshal.AllocHGlobal(len); Marshal.Copy(new byte[len], 0, Ptr, len); }
            public long Addr { get { return Ptr.ToInt64(); } }
            public void I32(int off, int v) { Marshal.WriteInt32(Ptr, off, v); }
            public void I64(int off, long v) { Marshal.WriteInt64(Ptr, off, v); }
            public void Str(int off, string s) { var b = Encoding.Unicode.GetBytes(s); Marshal.Copy(b, 0, new IntPtr(Addr + off), b.Length); }
            public void Dispose() { Marshal.FreeHGlobal(Ptr); }
        }

        static void WriteProc(Buf b, int off, int next, int pid, string name, int nameOff)
        {
            b.I32(off, next);
            b.I64(off + 8, 111);
            b.I64(off + 32, 1000 + pid);
            if (name != null)
            {
                Marshal.WriteInt16(b.Ptr, off + 56, (short)(name.Length * 2));
                Marshal.WriteInt16(b.Ptr, off + 58, (short)(name.Length * 2));
                b.I64(off + 64, b.Addr + nameOff);
                b.Str(nameOff, name);
            }
            b.I64(off + 80, pid);
            b.I64(off + 88, 4);
            b.I32(off + 96, 7);
            b.I64(off + 144, 222);
            b.I64(off + 184, 333);
        }

        static List<ProcInfo> Parse(Buf b, int len, out bool truncated)
        {
            var list = new List<ProcInfo>();
            Collector.ParseProcesses(b.Ptr, len, list, out truncated);
            return list;
        }

        static void Processes_TwoEntries()
        {
            using (var b = new Buf(Entry * 2 + 64))
            {
                WriteProc(b, 0, Entry, 100, "a.exe", Entry * 2);
                WriteProc(b, Entry, 0, 200, "bb.exe", Entry * 2 + 16);
                bool tr;
                var l = Parse(b, b.Len, out tr);
                Check(!tr, "잘림 표시가 없어야 함");
                Equal(2, l.Count, "개수");
                Equal("a.exe", l[0].Name, "이름1");
                Equal("bb.exe", l[1].Name, "이름2");
                Equal(200, l[1].Pid, "PID");
                Equal(333L, l[1].Commit, "커밋");
                Equal(1200L, l[1].CreateTime, "생성 시각");
            }
        }

        static void Processes_NextBeyondBuffer()
        {
            using (var b = new Buf(Entry + 64))
            {
                WriteProc(b, 0, Entry * 4, 100, "a.exe", Entry);
                bool tr;
                var l = Parse(b, b.Len, out tr);
                Check(tr, "잘림 표시가 있어야 함");
                Equal(1, l.Count, "개수");
            }
        }

        static void Processes_BufferTooShort()
        {
            using (var b = new Buf(Entry))
            {
                WriteProc(b, 0, 0, 100, null, 0);
                bool tr;
                var l = Parse(b, Collector.ProcEntryMinSize - 1, out tr);
                Check(tr, "잘림 표시가 있어야 함");
                Equal(0, l.Count, "개수");
                l = Parse(b, 0, out tr);
                Check(tr && l.Count == 0, "빈 버퍼");
            }
        }

        static void Processes_NamePointerOutside()
        {
            using (var b = new Buf(Entry))
            {
                WriteProc(b, 0, 0, 100, null, 0);
                Marshal.WriteInt16(b.Ptr, 56, 64);
                b.I64(64, b.Addr + Entry - 8); // 이름 끝이 버퍼 밖
                bool tr;
                var l = Parse(b, b.Len, out tr);
                Equal(1, l.Count, "개수");
                Equal("", l[0].Name, "이름");
                b.I64(64, 0x10); // 완전히 엉뚱한 주소
                l = Parse(b, b.Len, out tr);
                Equal("", l[0].Name, "이름");
                Marshal.WriteInt16(b.Ptr, 56, 3); // 홀수 길이
                b.I64(64, b.Addr + 200);
                l = Parse(b, b.Len, out tr);
                Equal("", l[0].Name, "홀수 길이 이름");
            }
        }

        static void Processes_BadNextOffsets()
        {
            foreach (int next in new[] { -Entry, 8, 1 })
                using (var b = new Buf(Entry * 4))
                {
                    WriteProc(b, 0, next, 100, null, 0);
                    bool tr;
                    var l = Parse(b, b.Len, out tr);
                    Check(tr, "next=" + next + " 잘림 표시");
                    Equal(1, l.Count, "next=" + next + " 개수");
                }
        }

        // ───────── 풀 태그 / 메모리 목록 ─────────

        static void WritePool(Buf b, int i, string tag, long paged, long nonPaged)
        {
            int o = 8 + i * 40;
            b.I32(o, BitConverter.ToInt32(Encoding.ASCII.GetBytes(tag), 0));
            b.I32(o + 4, 10); b.I32(o + 8, 4);
            b.I64(o + 16, paged);
            b.I32(o + 24, 5); b.I32(o + 28, 2);
            b.I64(o + 32, nonPaged);
        }

        static void Pools_Valid()
        {
            using (var b = new Buf(8 + 3 * 40))
            {
                b.I32(0, 3);
                WritePool(b, 0, "Abcd", 100, 0);
                WritePool(b, 1, "Zero", 0, 0);
                WritePool(b, 2, "Np  ", 0, 50);
                bool tr;
                var l = Collector.ParsePools(b.Ptr, b.Len, out tr);
                Check(l != null && !tr, "정상 파싱");
                Equal(2, l.Count, "0바이트 태그 제외 개수");
                Equal("Abcd", l[0].Tag, "태그");
                Equal(9L, l[0].Outstanding, "미해제 할당 수");
            }
        }

        static void Pools_CountTooLarge()
        {
            using (var b = new Buf(8 + 2 * 40 + 20))
            {
                b.I32(0, 1000000);
                WritePool(b, 0, "Aaaa", 1, 1);
                WritePool(b, 1, "Bbbb", 1, 1);
                bool tr;
                var l = Collector.ParsePools(b.Ptr, b.Len, out tr);
                Check(l != null && tr, "잘림 표시");
                Equal(2, l.Count, "버퍼에 들어 있는 만큼만");
            }
        }

        static void Pools_Malformed()
        {
            using (var b = new Buf(64))
            {
                b.I32(0, -5);
                bool tr;
                Check(Collector.ParsePools(b.Ptr, b.Len, out tr) == null, "음수 항목 수는 null");
                b.I32(0, 1);
                Check(Collector.ParsePools(b.Ptr, 4, out tr) == null, "8바이트 미만은 null");
            }
        }

        static void MemoryLists_Short()
        {
            using (var b = new Buf(104))
            {
                for (int i = 0; i < 13; i++) b.I64(i * 8, 1);
                var s = new Snapshot();
                Check(!Collector.ParseMemoryLists(b.Ptr, 103, 4096, s), "짧은 버퍼 거부");
                Equal(0L, s.Standby, "값을 쓰지 않음");
                Check(Collector.ParseMemoryLists(b.Ptr, 104, 4096, s), "정상 버퍼");
                Equal(8L * 4096, s.Standby, "대기 목록 합계");
            }
        }

        static void UnicodeString_Bounds()
        {
            using (var b = new Buf(128))
            {
                Marshal.WriteInt16(b.Ptr, 0, 8);
                b.I64(8, b.Addr + 16);
                b.Str(16, "abcd");
                Equal("abcd", Zombies.ReadUnicodeStringInBuffer(b.Ptr, b.Len), "정상");
                b.I64(8, b.Addr + 124); // 끝이 버퍼 밖
                Check(Zombies.ReadUnicodeStringInBuffer(b.Ptr, b.Len) == null, "버퍼 밖");
                b.I64(8, b.Addr + 4); // 헤더와 겹침
                Check(Zombies.ReadUnicodeStringInBuffer(b.Ptr, b.Len) == null, "헤더 겹침");
                b.I64(8, 0);
                Check(Zombies.ReadUnicodeStringInBuffer(b.Ptr, b.Len) == null, "널 포인터");
                Check(Zombies.ReadUnicodeStringInBuffer(b.Ptr, 8) == null, "짧은 버퍼");
            }
        }

        // ───────── PID 재사용 방어 ─────────

        static void VerifyIdentity_Cases()
        {
            Check(Cleaner.VerifyIdentity(true, 0, 500, 500) == null, "같은 프로세스는 허용");
            Check(Cleaner.VerifyIdentity(true, 0, 501, 500) != null, "생성 시각 다르면 거부");
            Check(Cleaner.VerifyIdentity(false, 5, 0, 500) != null, "생성 시각 조회 실패면 거부");
            Check(Cleaner.VerifyIdentity(true, 0, 500, 0) != null, "기대 생성 시각 없으면 거부");
        }

        static void ParentReuse_Cases()
        {
            Check(!Zombies.ParentPidReused(100, 200), "부모가 먼저 생성 → 재사용 아님");
            Check(!Zombies.ParentPidReused(200, 200), "같은 시각 → 재사용 아님");
            Check(Zombies.ParentPidReused(300, 200), "부모가 나중 생성 → 재사용");
            Check(!Zombies.ParentPidReused(300, 0), "자식 시각 모름 → 판단 안 함");
        }

        static void ZombieCompleteness_Cases()
        {
            var r = new ZombieReport { HadSnapshot = true, ScanPidEnd = 2000000, HighestZombiePid = 1000 };
            Zombies.Finish(r);
            Check(r.Complete && r.IncompleteReasons.Count == 0, "완전");
            r.AccessDenied = 3; Zombies.Finish(r);
            Check(!r.Complete && r.IncompleteReasons.Count == 1, "권한 부족 → 불완전");
            r = new ZombieReport { HadSnapshot = true, ScanPidEnd = 2000000, HighestZombiePid = 1950000 };
            Zombies.Finish(r);
            Check(!r.Complete, "범위 끝 근처 좀비 → 불완전");
            r = new ZombieReport { HadSnapshot = false, ScanPidEnd = 2000000 };
            Zombies.Finish(r);
            Check(!r.Complete, "스냅샷 없음 → 불완전");
            var snap = new Snapshot();
            snap.Procs.Add(new ProcInfo { Pid = 3000000 });
            Equal(3500000, Zombies.ScanEnd(snap), "큰 PID 기준 범위");
            Equal(2000000, Zombies.ScanEnd(null), "기본 범위");
        }

        // ───────── SelfTest ─────────

        static void SelfTest_RequiredFailureCode()
        {
            var s = new Snapshot { PerfOk = false, PerfError = 87, ProcsOk = true };
            s.Procs.Add(new ProcInfo { Pid = 8 });
            var req = SelfTest.RequiredFailures(s);
            Equal(1, req.Count, "필수 실패 수");
            Equal(SelfTest.ExitRequiredFailed, SelfTest.ExitCodeFor(req, false), "종료 코드");

            s = new Snapshot { PerfOk = true, ProcsOk = false, ProcStatus = unchecked((int)0xC0000022) };
            Check(SelfTest.RequiredFailures(s).Count == 1, "프로세스 목록 실패");
            s = new Snapshot { PerfOk = true, ProcsOk = true, ProcsTruncated = true };
            Check(SelfTest.RequiredFailures(s).Count == 1, "프로세스 목록 잘림");

            // 선택 기능 실패만 있으면 성공
            s = new Snapshot { PerfOk = true, ProcsOk = true, HasLists = false, ListStatus = unchecked((int)0xC0000061) };
            s.Procs.Add(new ProcInfo { Pid = 8 });
            Equal(0, SelfTest.RequiredFailures(s).Count, "필수 실패 없음");
            var warn = SelfTest.OptionalWarnings(s);
            Check(warn.Any(w => w.Contains("권한 부족")), "권한 부족 경고: " + string.Join(" / ", warn));
            Equal(SelfTest.ExitOk, SelfTest.ExitCodeFor(new List<string>(), false), "성공 코드");
            Equal(SelfTest.ExitUnexpected, SelfTest.ExitCodeFor(new List<string>(), true), "예기치 못한 예외 코드");
        }

        static void SelfTest_WriteFailure()
        {
            string bad = Path.Combine(outDir, "no-such-dir-" + Guid.NewGuid().ToString("N"), "x", "out.txt");
            Equal(SelfTest.ExitWriteFailed, SelfTest.Run(bad), "쓰기 실패 코드");
        }

        static void SelfTest_RealRun()
        {
            string path = Path.Combine(outDir, "selftest.txt");
            int code = SelfTest.Run(path);
            var text = File.ReadAllText(path);
            Console.WriteLine("      selftest exit=" + code + ", " + text.Split('\n').First().Trim());
            Check(text.StartsWith("RESULT "), "결과 헤더");
            Equal(SelfTest.ExitOk, code, "실제 환경 필수 수집 (결과: " + path + ")");
        }

        // ───────── 동시성 ─────────

        static void Concurrency_AppInfo()
        {
            var sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
            var files = Directory.GetFiles(sys, "*.exe").Take(60).ToArray();
            Check(files.Length > 10, "테스트용 exe 부족");
            var errors = new List<Exception>();
            var results = new System.Collections.Concurrent.ConcurrentDictionary<string, string>();
            var threads = Enumerable.Range(0, 16).Select(t => new Thread(() =>
            {
                try
                {
                    for (int i = 0; i < 400; i++)
                    {
                        string f = files[(i * 7 + t) % files.Length];
                        string d = AppInfo.Describe(Path.GetFileName(f), f);
                        string c = AppInfo.Company(f);
                        string prev = results.GetOrAdd(f, d + "|" + c);
                        if (prev != d + "|" + c) throw new Exception("값 불일치: " + f);
                    }
                }
                catch (Exception ex) { lock (errors) errors.Add(ex); }
            })).ToList();
            threads.ForEach(x => x.Start());
            threads.ForEach(x => x.Join());
            Check(errors.Count == 0, string.Join("\n", errors.Take(3).Select(e => e.ToString())));
        }

        static void Concurrency_Collector()
        {
            var c = new Collector();
            var tasks = Enumerable.Range(0, 8).Select(i => Task.Run(() =>
            {
                for (int k = 0; k < 4; k++)
                {
                    var s = c.Take(k % 2 == 0);
                    if (!s.ProcsOk || s.Procs.Count == 0) throw new Exception("프로세스 수집 실패");
                    if (s.Procs.Count(p => p.Pid > 4 && p.Path != null) == 0) throw new Exception("경로 캐시 손상");
                }
            })).ToArray();
            Task.WaitAll(tasks);
        }

        // ───────── 실제 환경 ─────────

        static void Real_SnapshotStatus()
        {
            var s = new Collector().Take(true);
            Check(s.PerfOk && s.PhysTotal > 0, "성능 정보");
            Check(s.ProcsOk && !s.ProcsTruncated && s.Procs.Count > 10, "프로세스 목록");
            Check(s.Procs.Any(p => p.Pid == Process.GetCurrentProcess().Id), "자기 자신 포함");
            // 선택 항목은 성공하거나, 실패하면 상태 코드가 남아 있어야 한다
            Check(s.HasLists || s.ListStatus != 0, "메모리 목록 상태");
            Check(s.FileCacheOk || s.FileCacheStatus != 0, "파일 캐시 상태");
            Check(s.Pools != null || s.PoolStatus != 0, "풀 상태");
            Console.WriteLine("      lists=" + s.HasLists + "(" + Native.Hex(s.ListStatus) + ") fileCache=" + s.FileCacheOk + " pools=" + (s.Pools != null) + "(" + Native.Hex(s.PoolStatus) + ") pathFailures=" + s.PathFailures);
        }

        static void Real_ZombieScan()
        {
            var s = new Collector().Take(false);
            var z = Zombies.Scan(s);
            Check(z.HadSnapshot, "스냅샷 사용");
            Check(z.ScanPidEnd >= s.Procs.Max(p => p.Pid), "범위가 최대 PID를 포함");
            Equal((z.ScanPidEnd - z.ScanPidStart) / 4 + 1, z.PidsProbed, "검사한 PID 수");
            Equal(z.IncompleteReasons.Count == 0, z.Complete, "Complete 일관성");
            Check(z.Seconds > 0, "소요 시간");
            Console.WriteLine("      zombies=" + z.Count + " probed=" + z.PidsProbed + " denied=" + z.AccessDenied + " highest=" + z.HighestZombiePid +
                " complete=" + z.Complete + " " + z.Seconds.ToString("0.00") + "s" + (z.Complete ? "" : " (" + string.Join("; ", z.IncompleteReasons) + ")"));
        }
    }
}
