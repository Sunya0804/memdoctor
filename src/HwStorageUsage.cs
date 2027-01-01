using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;

namespace MemDoctor
{
    // ===== 저장소 분석·정리: 프론트엔드와 공유하는 모델 =====

    // 스캔한 폴더 하나. 파일은 수십만 개라 노드로 만들지 않고 폴더별 합계만 둔다.
    // 폴더 바로 아래 파일 목록이 필요하면 DiskUsageScanner.ListFiles(FullPath, out error)로 그때 읽는다.
    class DiskUsageNode
    {
        public string Name = "";
        public string FullPath = "";
        public DiskUsageNode Parent;
        public List<DiskUsageNode> Children = new List<DiskUsageNode>(); // 스캔이 끝나면 Allocated(실제 디스크 사용량) 큰 순
        public long Size;               // 하위 전체 논리 크기 (탐색기 "크기"와 같은 기준)
        public long Allocated;          // 하위 전체 실제 디스크 사용량 (클러스터 단위 올림, 클라우드 전용 파일은 0)
        public int Files;               // 하위 전체 파일 수
        public int Folders;             // 하위 전체 폴더 수 (자기 자신 제외)
        public long OwnFilesSize;       // 이 폴더 바로 아래 파일들만의 합계
        public long OwnFilesAllocated;
        public int OwnFiles;
        public int Inaccessible;        // 하위에서 읽지 못한 폴더 수 (자기 자신 포함)
        public bool ReadFailed;         // 이 폴더 자체를 읽지 못함 (권한 부족 등). 크기는 0으로 남는다
        public int ReadError;           // ReadFailed일 때 Win32 오류 코드 (5 = 권한 부족)
        public bool IsLink;             // 정션·심볼릭 링크 폴더: 따라가지 않으며 크기 0
        public bool NotScanned;         // 스캔을 중간에 취소해서 열어 보지 못한 폴더
        public DateTime LastWrite;

        string protectedReason; bool protectedKnown;
        // null이면 사용자가 골라 삭제할 수 있다. 아니면 삭제할 수 없는 이유 (체크 상자를 끄고 툴팁으로 보여 줄 것)
        public string ProtectedReason
        {
            get
            {
                if (!protectedKnown) { protectedReason = IsLink ? StorageCleaner.LinkReason : StorageCleaner.ProtectedReason(FullPath); protectedKnown = true; }
                return protectedReason;
            }
        }
    }

    class DiskUsageFile
    {
        public string Name = "", FullPath = "";
        public long Size, Allocated;
        public DateTime LastWrite;
        public bool CloudOnly;          // OneDrive 등에서 PC에 내려받지 않은 파일 (디스크 사용량 0)
        public string Category = "";    // DiskUsageCategory.Name과 같은 분류 이름

        string protectedReason; bool protectedKnown;
        public string ProtectedReason
        {
            get
            {
                if (!protectedKnown) { protectedReason = StorageCleaner.ProtectedReason(FullPath); protectedKnown = true; }
                return protectedReason;
            }
        }
    }

    class DiskUsageCategory
    {
        public string Name = "";        // 종류 이름 ("동영상") 또는 확장자 (".mp4", 확장자가 없으면 "(확장자 없음)")
        public long Size, Allocated;
        public int Files;
    }

    class DiskUsageProgress
    {
        public int Files, Folders, Inaccessible;
        public long Bytes;
        public string CurrentPath = "";
        public TimeSpan Elapsed;
    }

    class DiskUsageResult
    {
        public DiskUsageNode Root;
        public List<DiskUsageFile> LargestFiles = new List<DiskUsageFile>();      // Allocated 큰 순, 최대 DiskUsageScanner.LargestFileCount개
        public List<DiskUsageCategory> Categories = new List<DiskUsageCategory>(); // 종류별, Allocated 큰 순
        public List<DiskUsageCategory> Extensions = new List<DiskUsageCategory>(); // 확장자별 상위 30개, Allocated 큰 순
        public List<string> InaccessibleSamples = new List<string>();             // 읽지 못한 폴더 (최대 50개, "경로 (이유)")
        public bool Cancelled;
        public bool IsAdmin;
        public TimeSpan Elapsed;
        public long DriveTotalBytes, DriveFreeBytes;  // 스캔 위치가 드라이브 최상위일 때만 (아니면 0)
        public string Note = "";                       // 결과를 읽을 때 알아야 할 점 (한국어 문장)
    }

    // ===== 폴더 용량 스캔 =====
    // Scan()은 오래 걸린다 (C 드라이브 전체 수십 초~수 분). 반드시 백그라운드 스레드에서 부를 것.
    static class DiskUsageScanner
    {
        public const int LargestFileCount = 500;
        const int ExtensionCount = 30;

        public static DiskUsageResult Scan(string root, CancellationToken cancel, Action<DiskUsageProgress> progress)
        {
            if (string.IsNullOrWhiteSpace(root) || !Path.IsPathRooted(root)) throw new ArgumentException("스캔할 경로가 올바르지 않음: " + root);
            root = StorageCleaner.Normalize(root);
            if (root == null || !Directory.Exists(root)) throw new DirectoryNotFoundException("폴더를 찾을 수 없음: " + root);

            var sw = Stopwatch.StartNew();
            var res = new DiskUsageResult { IsAdmin = StorageCleaner.IsAdmin() };
            long cluster = ClusterSize(root);
            var top = new TopFiles(LargestFileCount);
            var exts = new Dictionary<string, DiskUsageCategory>(StringComparer.Ordinal);
            var rootNode = new DiskUsageNode { Name = root, FullPath = root };
            try { rootNode.LastWrite = Directory.GetLastWriteTime(root); } catch { }
            var all = new List<DiskUsageNode> { rootNode };
            var stack = new Stack<DiskUsageNode>();
            stack.Push(rootNode);
            int files = 0, folders = 0, inaccessible = 0; long bytes = 0;
            long nextReport = 0;

            while (stack.Count > 0)
            {
                if (cancel.IsCancellationRequested) { res.Cancelled = true; break; }
                var dir = stack.Pop();
                if (progress != null && sw.ElapsedMilliseconds >= nextReport)
                {
                    nextReport = sw.ElapsedMilliseconds + 200;
                    progress(new DiskUsageProgress { Files = files, Folders = folders, Inaccessible = inaccessible, Bytes = bytes, CurrentPath = dir.FullPath, Elapsed = sw.Elapsed });
                }

                Win.WIN32_FIND_DATA d;
                IntPtr h = Win.FindFirstFileExW(Win.LongPath(dir.FullPath).TrimEnd('\\') + @"\*", Win.FindExInfoBasic, out d, 0, IntPtr.Zero, Win.FindFirstExLargeFetch);
                if (h == Win.InvalidHandle)
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err != 2 && err != 3 && err != 18)
                    {
                        dir.ReadFailed = true; dir.ReadError = err; inaccessible++;
                        if (res.InaccessibleSamples.Count < 50) res.InaccessibleSamples.Add(dir.FullPath + " (" + ErrorText(err) + ")");
                    }
                    continue;
                }
                try
                {
                    do
                    {
                        string name = d.cFileName;
                        if (name == "." || name == "..") continue;
                        uint attrs = d.dwFileAttributes;
                        if ((attrs & Win.AttrDirectory) != 0)
                        {
                            var child = new DiskUsageNode { Name = name, FullPath = Join(dir.FullPath, name), Parent = dir, LastWrite = Win.Time(d.ftLastWriteLow, d.ftLastWriteHigh) };
                            dir.Children.Add(child);
                            all.Add(child);
                            folders++;
                            if ((attrs & Win.AttrReparsePoint) != 0) child.IsLink = true;
                            else stack.Push(child);
                            continue;
                        }
                        long size = (long)d.nFileSizeHigh << 32 | d.nFileSizeLow;
                        bool cloud = (attrs & Win.AttrCloudOnly) != 0;
                        long alloc = cloud ? 0 : (attrs & (Win.AttrCompressed | Win.AttrSparse)) != 0 ? CompressedSize(Join(dir.FullPath, name), size) : RoundUp(size, cluster);
                        dir.OwnFiles++; dir.OwnFilesSize += size; dir.OwnFilesAllocated += alloc;
                        files++; bytes += size;

                        string ext = Extension(name);
                        DiskUsageCategory e;
                        if (!exts.TryGetValue(ext, out e)) exts.Add(ext, e = new DiskUsageCategory { Name = ext });
                        e.Files++; e.Size += size; e.Allocated += alloc;

                        if (top.Wants(alloc, size))
                            top.Add(new DiskUsageFile
                            {
                                Name = name, FullPath = Join(dir.FullPath, name), Size = size, Allocated = alloc, CloudOnly = cloud,
                                LastWrite = Win.Time(d.ftLastWriteLow, d.ftLastWriteHigh), Category = CategoryOf(ext)
                            });
                    } while (Win.FindNextFileW(h, out d));
                }
                finally { Win.FindClose(h); }
            }
            foreach (var n in stack) n.NotScanned = true;

            // 자식은 항상 부모보다 뒤에 만들어지므로 거꾸로 돌면 자식 합계가 먼저 끝난다
            for (int i = all.Count - 1; i >= 0; i--)
            {
                var n = all[i];
                n.Size += n.OwnFilesSize; n.Allocated += n.OwnFilesAllocated; n.Files += n.OwnFiles;
                if (n.ReadFailed) n.Inaccessible++;
                if (n.Children.Count > 1) n.Children.Sort((a, b) => a.Allocated != b.Allocated ? b.Allocated.CompareTo(a.Allocated) : b.Size.CompareTo(a.Size));
                var p = n.Parent;
                if (p == null) continue;
                p.Size += n.Size; p.Allocated += n.Allocated; p.Files += n.Files; p.Folders += n.Folders + 1; p.Inaccessible += n.Inaccessible;
            }

            res.Root = rootNode;
            res.LargestFiles = top.Result();
            res.Extensions = exts.Values.OrderByDescending(x => x.Allocated).ThenByDescending(x => x.Size).Take(ExtensionCount)
                .Select(x => new DiskUsageCategory { Name = x.Name.Length == 0 ? "(확장자 없음)" : x.Name, Size = x.Size, Allocated = x.Allocated, Files = x.Files }).ToList();
            res.Categories = exts.Values.GroupBy(x => CategoryOf(x.Name))
                .Select(g => new DiskUsageCategory { Name = g.Key, Size = g.Sum(x => x.Size), Allocated = g.Sum(x => x.Allocated), Files = g.Sum(x => x.Files) })
                .OrderByDescending(x => x.Allocated).ThenByDescending(x => x.Size).ToList();

            if (string.Equals(root, Path.GetPathRoot(root), StringComparison.OrdinalIgnoreCase))
            {
                ulong avail, total, free;
                if (Win.GetDiskFreeSpaceExW(root, out avail, out total, out free)) { res.DriveTotalBytes = (long)total; res.DriveFreeBytes = (long)free; }
            }
            res.Elapsed = sw.Elapsed;

            var notes = new List<string>();
            if (res.Cancelled) notes.Add("스캔을 중간에 멈춰 일부 폴더만 반영된 결과입니다.");
            if (rootNode.Inaccessible > 0)
                notes.Add("읽지 못한 폴더 " + rootNode.Inaccessible + "개는 크기에 들어가지 않았습니다." + (res.IsAdmin ? "" : " 관리자 권한으로 실행하면 더 많이 읽을 수 있습니다."));
            if (rootNode.Size > rootNode.Allocated + rootNode.Allocated / 10)
                notes.Add("압축·희소 파일(가상 디스크 등)과 PC에 내려받지 않은 클라우드 파일 때문에 파일 크기 합계(" + Fmt.Size(rootNode.Size) + ")가 실제 디스크 사용량(" + Fmt.Size(rootNode.Allocated) + ")보다 큽니다. 공간 확보 기준은 디스크 사용량입니다.");
            notes.Add("정션·심볼릭 링크 폴더는 따라가지 않아 같은 용량을 두 번 세지 않습니다. 하드 링크(주로 C:\\Windows\\WinSxS)는 연결된 수만큼 중복으로 세므로 Windows 폴더는 실제보다 크게 보일 수 있습니다.");
            res.Note = string.Join(" ", notes);
            if (progress != null)
                progress(new DiskUsageProgress { Files = files, Folders = folders, Inaccessible = inaccessible, Bytes = bytes, CurrentPath = "", Elapsed = sw.Elapsed });
            return res;
        }

        // 폴더 바로 아래 파일 목록 (큰 순). 하위 폴더는 포함하지 않는다. 읽지 못하면 빈 목록과 error.
        public static List<DiskUsageFile> ListFiles(string folder, out string error)
        {
            error = null;
            var list = new List<DiskUsageFile>();
            folder = StorageCleaner.Normalize(folder);
            if (folder == null) { error = "경로가 올바르지 않음"; return list; }
            long cluster = ClusterSize(folder);
            Win.WIN32_FIND_DATA d;
            IntPtr h = Win.FindFirstFileExW(Win.LongPath(folder).TrimEnd('\\') + @"\*", Win.FindExInfoBasic, out d, 0, IntPtr.Zero, Win.FindFirstExLargeFetch);
            if (h == Win.InvalidHandle)
            {
                int err = Marshal.GetLastWin32Error();
                if (err != 2 && err != 3 && err != 18) error = ErrorText(err);
                return list;
            }
            try
            {
                do
                {
                    if ((d.dwFileAttributes & Win.AttrDirectory) != 0) continue;
                    long size = (long)d.nFileSizeHigh << 32 | d.nFileSizeLow;
                    bool cloud = (d.dwFileAttributes & Win.AttrCloudOnly) != 0;
                    string path = Join(folder, d.cFileName);
                    list.Add(new DiskUsageFile
                    {
                        Name = d.cFileName, FullPath = path, Size = size, CloudOnly = cloud, LastWrite = Win.Time(d.ftLastWriteLow, d.ftLastWriteHigh),
                        Allocated = cloud ? 0 : (d.dwFileAttributes & (Win.AttrCompressed | Win.AttrSparse)) != 0 ? CompressedSize(path, size) : RoundUp(size, cluster),
                        Category = CategoryOf(Extension(d.cFileName))
                    });
                } while (Win.FindNextFileW(h, out d));
            }
            finally { Win.FindClose(h); }
            list.Sort(TopFiles.Compare);
            return list;
        }

        static readonly Dictionary<string, string> categories = BuildCategories();
        static Dictionary<string, string> BuildCategories()
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Action<string, string> add = (cat, list) => { foreach (var e in list.Split(' ')) map["." + e] = cat; };
            add("동영상", "mp4 mkv avi mov wmv webm m4v ts mts m2ts flv mpg mpeg 3gp");
            add("사진·그림", "jpg jpeg png gif bmp heic heif webp tif tiff raw cr2 cr3 nef arw dng psd ai svg ico");
            add("음악·소리", "mp3 flac wav aac m4a ogg wma opus aiff");
            add("문서", "pdf doc docx xls xlsx ppt pptx hwp hwpx txt md csv rtf odt ods odp epub");
            add("압축 파일", "zip rar 7z tar gz tgz bz2 xz zst cab lz4");
            add("설치 파일", "exe msi msix msixbundle appx appxbundle msp msu");
            add("디스크 이미지·가상 머신", "iso img vhd vhdx vmdk vdi qcow2 avhdx wim esd");
            add("프로그램 구성 요소", "dll sys ocx mui pak bin dat jar pyd so node");
            add("게임 데이터", "pak0 ucas utoc vpk bsa ba2 forge wad");
            add("개발 파일", "obj pdb lib ipch pch class o a");
            add("로그·임시", "log tmp temp etl dmp bak old");
            add("데이터베이스·캐시", "db sqlite sqlite3 mdb accdb ldf mdf edb ost pst");
            return map;
        }

        internal static string CategoryOf(string ext)
        {
            string c;
            return ext != null && categories.TryGetValue(ext, out c) ? c : "기타";
        }

        internal static string Extension(string name)
        {
            int dot = name.LastIndexOf('.');
            return dot > 0 && dot < name.Length - 1 ? name.Substring(dot).ToLowerInvariant() : "";
        }

        internal static string Join(string dir, string name) { return dir.EndsWith("\\") ? dir + name : dir + "\\" + name; }

        static long RoundUp(long size, long cluster) { return size <= 0 ? 0 : (size + cluster - 1) / cluster * cluster; }

        static long CompressedSize(string path, long fallback)
        {
            uint high;
            uint low = Win.GetCompressedFileSizeW(Win.LongPath(path), out high);
            if (low == 0xFFFFFFFF && Marshal.GetLastWin32Error() != 0) return fallback;
            return (long)high << 32 | low;
        }

        static long ClusterSize(string path)
        {
            uint spc, bps, free, total;
            string root = Path.GetPathRoot(path);
            if (!string.IsNullOrEmpty(root) && Win.GetDiskFreeSpaceW(root.EndsWith("\\") ? root : root + "\\", out spc, out bps, out free, out total) && spc > 0 && bps > 0)
                return (long)spc * bps;
            return 4096;
        }

        internal static string ErrorText(int err)
        {
            switch (err)
            {
                case 5: return "권한 부족";
                case 21: return "장치가 준비되지 않음";
                case 32: return "다른 프로그램이 사용 중";
                case 1920: return "열 수 없는 항목";
                default: return "오류 " + err;
            }
        }

        // 상위 N개만 유지. 2N개가 쌓이면 정렬해서 잘라 기준값을 올린다.
        sealed class TopFiles
        {
            readonly int n;
            readonly List<DiskUsageFile> list = new List<DiskUsageFile>();
            long minAlloc = -1, minSize = -1;
            public TopFiles(int n) { this.n = n; }
            public static int Compare(DiskUsageFile a, DiskUsageFile b)
            {
                return a.Allocated != b.Allocated ? b.Allocated.CompareTo(a.Allocated) : b.Size.CompareTo(a.Size);
            }
            public bool Wants(long alloc, long size) { return alloc > minAlloc || (alloc == minAlloc && size > minSize); }
            public void Add(DiskUsageFile f)
            {
                list.Add(f);
                if (list.Count < 2 * n) return;
                Trim();
                minAlloc = list[n - 1].Allocated; minSize = list[n - 1].Size;
            }
            void Trim()
            {
                list.Sort(Compare);
                if (list.Count > n) list.RemoveRange(n, list.Count - n);
            }
            public List<DiskUsageFile> Result() { Trim(); return list; }
        }
    }

    // ===== 정리 =====

    class CleanupTarget
    {
        public string Id = "";          // "temp", "windows-temp", "windows-update", "error-reports", "browser-cache", "app-cache", "shader-cache", "recycle-bin"
        public string Name = "", Description = "";
        public List<string> Paths = new List<string>(); // 실제로 찾은 대상 위치 (안내용)
        public long Bytes;              // 정리할 수 있는 크기 (추정. 사용 중인 파일은 실제 정리 때 건너뛰므로 더 적을 수 있다)
        public long Files;              // 파일 수 (휴지통은 항목 수)
        public bool NeedsAdmin;         // 이 항목의 전부 또는 일부가 관리자 권한을 요구함
        public bool Available;          // 정리할 것이 있음. false면 체크 상자를 끄고 Note를 보여 줄 것
        public string Note = "";        // 건너뛴 이유 등 (예: "Chrome 실행 중이라 건너뜀")
    }

    class CleanupResult
    {
        public string Id = "", Name = "";
        public bool Ok;
        public long FreedBytes;
        public long Deleted;
        public int Failed;              // 사용 중이거나 권한이 없어 지우지 못한 파일 수
        public List<string> LockedBy = new List<string>(); // 그 파일을 쓰고 있는 프로그램. 모르면 비어 있음
        public string Message = "";     // "[완료] ..." / "[일부] ..." / "[실패] ..." 형식의 한 줄 (기존 정리 기록과 같은 형식)
    }

    // 사용자가 스캔 결과에서 체크한 항목. 스캔 때 본 값을 함께 넘기면 그 사이 바뀐 파일은 지우지 않는다.
    class DeleteRequest
    {
        public string Path = "";
        public bool IsDirectory;
        public long? ExpectedSize;      // 파일: 크기가 다르면 건너뜀. 폴더: 확보량 표시에만 쓴다
        public DateTime? ExpectedLastWrite; // 파일만 확인 (2초 오차 허용)
    }

    class DeleteResult
    {
        public string Path = "";
        public bool Ok;
        public long Bytes;              // 확보한 크기 (휴지통으로 보냈으면 휴지통을 비울 때 실제로 확보됨)
        public string Error = "";       // 실패 이유
        public List<string> LockedBy = new List<string>(); // 실패했을 때 그 항목을 쓰고 있는 프로그램. 모르면 비어 있음
        public string Note = "";        // 성공했지만 알릴 점 (예: 상위 폴더와 함께 삭제됨)
    }

    static class StorageCleaner
    {
        public const string LinkReason = "바로 가기 폴더(정션·심볼릭 링크)는 지우지 않습니다";

        sealed class Spot { public string Path; public bool IsFile, NeedsAdmin; public string Process, App; }
        sealed class Def
        {
            public string Id, Name, Description;
            public TimeSpan MinAge;
            public bool RecycleBin;
            public Func<List<Spot>> Spots;
        }

        static readonly Def[] defs =
        {
            new Def { Id = "temp", Name = "임시 파일", MinAge = TimeSpan.FromHours(24),
                Description = "프로그램이 쓰고 남긴 임시 파일입니다. 최근 24시간 안에 바뀐 파일과 사용 중인 파일은 건너뜁니다.",
                Spots = () => Spots(new Spot { Path = Path.GetTempPath() }) },
            new Def { Id = "windows-temp", Name = "Windows 임시 파일", MinAge = TimeSpan.FromHours(24),
                Description = "Windows와 설치 프로그램이 쓰는 임시 폴더입니다. 최근 24시간 안에 바뀐 파일은 건너뜁니다.",
                Spots = () => Spots(new Spot { Path = Sys("Temp"), NeedsAdmin = true }) },
            new Def { Id = "windows-update", Name = "Windows 업데이트 다운로드 파일", MinAge = TimeSpan.FromHours(24),
                Description = "업데이트 설치에 쓰고 남은 다운로드 파일입니다. 다시 필요하면 Windows가 새로 받습니다. 최근 24시간 안의 파일은 진행 중인 업데이트일 수 있어 건너뜁니다.",
                Spots = () => Spots(new Spot { Path = Sys(@"SoftwareDistribution\Download"), NeedsAdmin = true }) },
            new Def { Id = "error-reports", Name = "오류 보고서·메모리 덤프", MinAge = TimeSpan.FromHours(24),
                Description = "프로그램이나 Windows가 비정상 종료될 때 남긴 보고서와 덤프 파일입니다. 문제를 분석할 계획이 없다면 지워도 됩니다.",
                Spots = ErrorReportSpots },
            new Def { Id = "browser-cache", Name = "브라우저 캐시", MinAge = TimeSpan.Zero,
                Description = "Chrome·Edge·Whale·Brave·Vivaldi·Firefox가 웹 페이지를 빨리 띄우려고 저장한 파일입니다. 로그인과 방문 기록은 지우지 않습니다. 실행 중인 브라우저는 건너뜁니다.",
                Spots = BrowserSpots },
            new Def { Id = "app-cache", Name = "앱 캐시", MinAge = TimeSpan.Zero,
                Description = "Discord·Slack·VS Code·Spotify·Steam 등이 화면과 미디어를 빨리 띄우려고 저장한 파일입니다. 로그인·설정·대화 기록은 지우지 않습니다. 실행 중인 앱은 건너뜁니다.",
                Spots = AppCacheSpots },
            new Def { Id = "shader-cache", Name = "그래픽 셰이더 캐시", MinAge = TimeSpan.FromDays(7),
                Description = "DirectX와 그래픽 드라이버(NVIDIA·AMD·Intel)가 게임용으로 미리 만들어 둔 셰이더입니다. 지우면 다시 만들어지며, 그동안 게임 첫 실행이 잠깐 끊길 수 있습니다. 최근 7일 안에 쓴 파일은 건너뜁니다.",
                Spots = ShaderCacheSpots },
            new Def { Id = "recycle-bin", Name = "휴지통", RecycleBin = true,
                Description = "모든 드라이브의 휴지통을 비웁니다. 비운 파일은 되돌릴 수 없습니다." },
        };

        static List<Spot> Spots(params Spot[] spots) { return spots.Where(s => s.Path != null).ToList(); }

        static string Sys(string sub)
        {
            string root = Environment.GetEnvironmentVariable("SystemRoot");
            return root == null ? null : Path.Combine(root, sub);
        }

        static List<Spot> ErrorReportSpots()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            return Spots(
                new Spot { Path = Path.Combine(local, "CrashDumps") },
                new Spot { Path = Path.Combine(local, @"Microsoft\Windows\WER\ReportArchive") },
                new Spot { Path = Path.Combine(local, @"Microsoft\Windows\WER\ReportQueue") },
                new Spot { Path = Path.Combine(common, @"Microsoft\Windows\WER\ReportArchive"), NeedsAdmin = true },
                new Spot { Path = Path.Combine(common, @"Microsoft\Windows\WER\ReportQueue"), NeedsAdmin = true },
                new Spot { Path = Sys("Minidump"), NeedsAdmin = true },
                new Spot { Path = Sys("MEMORY.DMP"), IsFile = true, NeedsAdmin = true });
        }

        static List<Spot> BrowserSpots()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var list = new List<Spot>();
            var chromium = new[]
            {
                new[] { @"Google\Chrome\User Data", "chrome", "Chrome" },
                new[] { @"Microsoft\Edge\User Data", "msedge", "Edge" },
                new[] { @"Naver\Naver Whale\User Data", "whale", "Whale" },
                new[] { @"BraveSoftware\Brave-Browser\User Data", "brave", "Brave" },
                new[] { @"Vivaldi\User Data", "vivaldi", "Vivaldi" },
            };
            foreach (var b in chromium)
            {
                string data = Path.Combine(local, b[0]);
                if (!Directory.Exists(data)) continue;
                foreach (var sub in new[] { "ShaderCache", "GrShaderCache" })
                    list.Add(new Spot { Path = Path.Combine(data, sub), Process = b[1], App = b[2] });
                IEnumerable<string> profiles;
                try { profiles = Directory.EnumerateDirectories(data).Where(p => File.Exists(Path.Combine(p, "Preferences"))).ToList(); }
                catch { continue; }
                foreach (var p in profiles)
                    foreach (var sub in new[] { "Cache", "Code Cache", "GPUCache" })
                        list.Add(new Spot { Path = Path.Combine(p, sub), Process = b[1], App = b[2] });
            }
            string firefox = Path.Combine(local, @"Mozilla\Firefox\Profiles");
            if (Directory.Exists(firefox))
            {
                try
                {
                    foreach (var p in Directory.EnumerateDirectories(firefox))
                        list.Add(new Spot { Path = Path.Combine(p, "cache2"), Process = "firefox", App = "Firefox" });
                }
                catch { }
            }
            return list;
        }

        // 캐시 폴더만 지정한다 (설정·로그인·기록이 들어 있는 상위 폴더는 건드리지 않는다).
        static List<Spot> AppCacheSpots()
        {
            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var list = new List<Spot>();
            // Electron 앱: %APPDATA%\<앱>\{Cache, Code Cache, GPUCache}
            var electron = new[]
            {
                new[] { "discord", "Discord", "Discord" },
                new[] { "Slack", "slack", "Slack" },
                new[] { "Code", "Code", "VS Code" },
                new[] { "Microsoft Teams", "Teams", "Teams (클래식)" },
                new[] { "Notion", "Notion", "Notion" },
            };
            foreach (var a in electron)
            {
                string root = Path.Combine(roaming, a[0]);
                if (!Directory.Exists(root)) continue;
                foreach (var sub in new[] { "Cache", "Code Cache", "GPUCache", "DawnCache", "DawnGraphiteCache" })
                    list.Add(new Spot { Path = Path.Combine(root, sub), Process = a[1], App = a[2] });
                if (a[0] == "Code") list.Add(new Spot { Path = Path.Combine(root, "CachedData"), Process = a[1], App = a[2] });
            }
            list.Add(new Spot { Path = Path.Combine(local, @"Spotify\Data"), Process = "Spotify", App = "Spotify" });
            list.Add(new Spot { Path = Path.Combine(local, @"Steam\htmlcache"), Process = "steamwebhelper", App = "Steam" });
            return list;
        }

        static List<Spot> ShaderCacheSpots()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string low = Path.Combine(Path.GetDirectoryName(local) ?? local, "LocalLow");
            return Spots(
                new Spot { Path = Path.Combine(local, "D3DSCache") },
                new Spot { Path = Path.Combine(local, @"NVIDIA\DXCache") },
                new Spot { Path = Path.Combine(local, @"NVIDIA\GLCache") },
                new Spot { Path = Path.Combine(low, @"NVIDIA\PerDriverVersion\DXCache") },
                new Spot { Path = Path.Combine(local, @"AMD\DxCache") },
                new Spot { Path = Path.Combine(local, @"AMD\DxcCache") },
                new Spot { Path = Path.Combine(local, @"AMD\VkCache") },
                new Spot { Path = Path.Combine(local, @"AMD\GLCache") },
                new Spot { Path = Path.Combine(low, @"Intel\ShaderCache") });
        }

        // 안전한 정리 대상과 각각의 크기 (읽기만 한다). 몇 초 걸릴 수 있으니 백그라운드 스레드에서 부를 것.
        public static List<CleanupTarget> Estimate(CancellationToken cancel = default(CancellationToken))
        {
            var list = new List<CleanupTarget>();
            bool admin = IsAdmin();
            var running = RunningProcesses();
            foreach (var def in defs)
            {
                if (cancel.IsCancellationRequested) break;
                CleanupResult ignored;
                list.Add(Run(def, true, admin, running, cancel, out ignored));
            }
            return list;
        }

        // 고른 항목을 정리한다. 정리 직전에 조건(브라우저 실행 여부, 파일 나이)을 다시 확인한다.
        public static List<CleanupResult> Clean(IEnumerable<string> ids, CancellationToken cancel = default(CancellationToken))
        {
            var results = new List<CleanupResult>();
            bool admin = IsAdmin();
            var running = RunningProcesses();
            foreach (var id in ids.Distinct())
            {
                var def = defs.FirstOrDefault(d => d.Id == id);
                if (def == null) { results.Add(new CleanupResult { Id = id ?? "", Name = id ?? "", Message = "[실패] 알 수 없는 정리 항목: " + id }); continue; }
                if (cancel.IsCancellationRequested) { results.Add(new CleanupResult { Id = def.Id, Name = def.Name, Message = "[취소] " + def.Name }); continue; }
                CleanupResult r;
                Run(def, false, admin, running, cancel, out r);
                results.Add(r);
            }
            return results;
        }

        static CleanupTarget Run(Def def, bool dryRun, bool admin, HashSet<string> running, CancellationToken cancel, out CleanupResult result)
        {
            var t = new CleanupTarget { Id = def.Id, Name = def.Name, Description = def.Description };
            result = new CleanupResult { Id = def.Id, Name = def.Name };
            if (def.RecycleBin) return RecycleBin(t, dryRun, result);

            var notes = new List<string>();
            var skippedApps = new List<string>();
            var lockPaths = new List<string>();
            bool adminMissing = false;
            // windows-temp, windows-update, error-reports는 원래 시스템 위치인 대상이라 실제 경로가 보호 하위 트리 안이어도 그대로 정리한다.
            bool systemLocation = def.Id == "windows-temp" || def.Id == "windows-update" || def.Id == "error-reports";
            DateTime cutoff = def.MinAge == TimeSpan.Zero ? DateTime.MaxValue : DateTime.Now - def.MinAge;
            foreach (var s in def.Spots())
            {
                if (cancel.IsCancellationRequested) break;
                if (s.NeedsAdmin) t.NeedsAdmin = true;
                bool exists = s.IsFile ? File.Exists(s.Path) : Directory.Exists(s.Path);
                if (!exists) continue;
                // 읽기는 되지만 지우기는 안 되는 위치가 있어, 권한이 없으면 크기도 세지 않는다 (정리할 수 없는 양을 보여 주지 않도록)
                if (s.NeedsAdmin && !admin) { adminMissing = true; continue; }
                if (s.Process != null && running.Contains(s.Process))
                {
                    if (!skippedApps.Contains(s.App)) skippedApps.Add(s.App);
                    continue;
                }
                var tr = new TempResult();
                bool denied;
                if (s.IsFile) CleanFile(s.Path, cutoff, dryRun, tr, out denied, systemLocation);
                else CleanFolder(s.Path, cutoff, dryRun, cancel, tr, out denied, systemLocation);
                if (denied)
                {
                    if (s.NeedsAdmin && !admin) adminMissing = true;
                    else notes.Add(s.Path + " 을(를) 읽지 못함");
                    continue;
                }
                if (!dryRun) foreach (var p in tr.LockPaths) FileLocks.AddLockPath(lockPaths, p);
                if (!t.Paths.Contains(s.Path)) t.Paths.Add(s.Path);
                t.Bytes += tr.Bytes; t.Files += tr.Files;
                result.FreedBytes += tr.Bytes; result.Deleted += tr.Files; result.Failed += tr.Failed;
            }
            if (skippedApps.Count > 0) notes.Insert(0, string.Join(", ", skippedApps) + " 실행 중이라 건너뜀 (창을 모두 닫으면 정리할 수 있습니다" +
                (skippedApps.Contains("Edge") ? ". Edge는 백그라운드에서 계속 실행될 수 있습니다)" : skippedApps.Contains("Steam") || skippedApps.Contains("Discord") ? ". 트레이 아이콘에서도 종료해야 합니다)" : ")"));
            if (adminMissing) notes.Insert(0, t.Files > 0 ? "일부 위치는 관리자 권한으로 실행해야 정리할 수 있습니다" : "관리자 권한으로 실행해야 정리할 수 있습니다");
            if (t.Files == 0 && notes.Count == 0) notes.Add("정리할 파일이 없습니다");
            t.Note = string.Join(". ", notes);
            t.Available = t.Files > 0;

            if (!dryRun)
            {
                if (!cancel.IsCancellationRequested && lockPaths.Count > 0) result.LockedBy = FileLocks.Users(lockPaths);
                result.Ok = result.Failed == 0 && !cancel.IsCancellationRequested;
                string head = cancel.IsCancellationRequested ? "[취소] " : result.Deleted == 0 && result.Failed > 0 ? "[실패] " : result.Failed > 0 ? "[일부] " : "[완료] ";
                result.Message = head + def.Name + ": " + Fmt.Size(result.FreedBytes) + " (파일 " + result.Deleted + "개) 정리" +
                    (result.Failed > 0 ? ", " + result.Failed + "개는 사용 중이거나 권한이 없어 건너뜀" : "") + (t.Note.Length > 0 && result.Deleted == 0 ? " · " + t.Note : "");
            }
            return t;
        }

        static CleanupTarget RecycleBin(CleanupTarget t, bool dryRun, CleanupResult result)
        {
            long size, items;
            int hr = QueryRecycleBin(out size, out items);
            if (hr != 0) { t.Note = "휴지통 크기를 확인하지 못함 (0x" + hr.ToString("X8") + ")"; result.Message = "[실패] 휴지통: " + t.Note; return t; }
            t.Bytes = size; t.Files = items; t.Available = items > 0;
            if (items == 0) t.Note = "휴지통이 비어 있습니다";
            if (dryRun) return t;
            if (items == 0) { result.Ok = true; result.Message = "[완료] 휴지통: 이미 비어 있음"; return t; }
            hr = Win.SHEmptyRecycleBinW(IntPtr.Zero, null, Win.SherbNoConfirmation | Win.SherbNoProgressUi | Win.SherbNoSound);
            long after, afterItems;
            if (QueryRecycleBin(out after, out afterItems) != 0) { after = 0; afterItems = 0; }
            result.FreedBytes = Math.Max(0, size - after); result.Deleted = Math.Max(0, items - afterItems);
            result.Ok = hr == 0 && afterItems == 0;
            result.Message = (result.Ok ? "[완료] " : result.Deleted > 0 ? "[일부] " : "[실패] ") + "휴지통 비우기: " + Fmt.Size(result.FreedBytes) + " (" + result.Deleted + "개)" +
                (hr != 0 ? " · 오류 0x" + hr.ToString("X8") : "");
            return t;
        }

        static int QueryRecycleBin(out long size, out long items)
        {
            var info = new Win.SHQUERYRBINFO { cbSize = Marshal.SizeOf(typeof(Win.SHQUERYRBINFO)) };
            int hr = Win.SHQueryRecycleBinW(null, ref info);
            size = info.i64Size; items = info.i64NumItems;
            return hr;
        }

        static void CleanFile(string path, DateTime cutoff, bool dryRun, TempResult tr, out bool denied, bool allowProtectedRoot)
        {
            denied = false;
            try
            {
                if (!dryRun)
                {
                    if (!allowProtectedRoot)
                    {
                        bool link; int openError;
                        string real = SafeDelete.ResolveRealPath(Path.GetFullPath(path), out link, out openError);
                        if (link || (real != null && ProtectedRealReason(SafeDelete.Normal(real)) != null)) return;
                    }
                    long size = SafeDelete.DeleteFileAt(path, cutoff, out bool skipped, allowProtectedRoot);
                    if (skipped) return;
                    tr.Bytes += size; tr.Files++;
                    return;
                }
                var fi = new FileInfo(path);
                if (fi.LastWriteTime > cutoff) return;
                long len = fi.Length;
                tr.Bytes += len; tr.Files++;
            }
            catch (UnauthorizedAccessException ex) { if (dryRun) denied = true; else { tr.Failed++; if (FileLocks.IsLocked(ex)) FileLocks.AddLockPath(tr.LockPaths, path); } }
            catch (Exception ex) { tr.Failed++; if (!dryRun && FileLocks.IsLocked(ex)) FileLocks.AddLockPath(tr.LockPaths, path); }
        }

        // root 안에서 cutoff보다 오래된 파일을 지우고, 비워진 하위 폴더를 지운다. root 자체는 남긴다.
        // 정션·심볼릭 링크 폴더는 따라 들어가지 않는다 (링크 너머의 다른 위치 파일을 지우지 않기 위해).
        internal static void CleanFolder(string root, DateTime cutoff, bool dryRun, CancellationToken cancel, TempResult tr, out bool rootDenied, bool allowProtectedRoot = false)
        {
            rootDenied = false;
            int openError; bool isLink;
            var session = SafeDelete.OpenRoot(root, out openError, out isLink);
            if (session == null) { if (openError == 5) rootDenied = true; return; }
            using (session)
            {
                try { Directory.EnumerateFileSystemEntries(session.Path).Any(); }
                catch (UnauthorizedAccessException) { rootDenied = true; return; }
                catch { return; }
                // 사용자 폴더 쪽 최상위가 별칭이나 정션으로 Windows, Program Files, ProgramData 안을 가리키면 정리하지 않는다.
                if (!allowProtectedRoot && ProtectedRealReason(session.Path) != null) return;
                if (dryRun) { Cleaner.Measure(session.Path, cutoff, cancel, tr); return; }
                SafeDelete.CleanOld(session, cutoff, cancel, true, tr);
            }
        }

        // ----- 사용자가 고른 항목 삭제 -----

        // toRecycleBin = true면 휴지통으로 보낸다 (권장). 휴지통에 들어가지 않는 큰 항목은 Windows가 영구 삭제 여부를 묻는다.
        // 보호된 위치(ProtectedReason)는 절대 지우지 않는다. 결과는 items와 같은 순서.
        // 백그라운드 스레드에서 부를 것 (휴지통 모드는 내부에서 STA 스레드를 따로 만든다).
        public static List<DeleteResult> DeleteItems(IList<DeleteRequest> items, bool toRecycleBin, CancellationToken cancel = default(CancellationToken), Action<int, int> progress = null)
        {
            if (!toRecycleBin || Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
                return DeleteCore(items, toRecycleBin, cancel, progress);
            List<DeleteResult> results = null;
            Exception error = null;
            var t = new Thread(() => { try { results = DeleteCore(items, true, cancel, progress); } catch (Exception ex) { error = ex; } });
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
            t.Join();
            if (error != null) throw new InvalidOperationException("삭제 중 오류: " + error.Message, error);
            return results;
        }

        static List<DeleteResult> DeleteCore(IList<DeleteRequest> items, bool toRecycleBin, CancellationToken cancel, Action<int, int> progress)
        {
            var results = new DeleteResult[items.Count];
            var full = new string[items.Count];
            for (int i = 0; i < items.Count; i++)
            {
                results[i] = new DeleteResult { Path = items[i] == null ? "" : items[i].Path ?? "" };
                full[i] = items[i] == null || string.IsNullOrWhiteSpace(items[i].Path) || !Path.IsPathRooted(items[i].Path) ? null : Normalize(items[i].Path);
            }
            var deletedDirs = new List<string>();
            int done = 0;
            // 짧은 경로(상위 폴더)부터 처리해, 상위 폴더와 그 안의 항목을 함께 고른 경우 중복 삭제를 피한다
            foreach (int i in Enumerable.Range(0, items.Count).OrderBy(i => full[i] == null ? 0 : full[i].Length))
            {
                var r = results[i];
                if (progress != null) progress(done++, items.Count);
                if (cancel.IsCancellationRequested) { r.Error = "취소됨"; continue; }
                string path = full[i];
                if (path == null) { r.Error = "경로가 올바르지 않음"; continue; }
                if (deletedDirs.Any(d => IsSameOrUnder(path, d))) { r.Ok = true; r.Note = "선택한 상위 폴더와 함께 삭제됨"; continue; }
                string reason = ProtectedReason(path);
                if (reason != null) { r.Error = "보호된 위치: " + reason; continue; }
                var req = items[i];
                bool isDir = Directory.Exists(path), isFile = !isDir && File.Exists(path);
                if (!isDir && !isFile) { r.Error = "이미 없음"; continue; }
                if (isDir != req.IsDirectory) { r.Error = "검사 뒤에 종류가 바뀌어 건너뜀 (다시 검사해 주세요)"; continue; }
                long bytes = 0;
                if (isFile)
                {
                    try
                    {
                        var fi = new FileInfo(path);
                        if ((req.ExpectedSize.HasValue && fi.Length != req.ExpectedSize.Value) ||
                            (req.ExpectedLastWrite.HasValue && Math.Abs((fi.LastWriteTime - req.ExpectedLastWrite.Value).TotalSeconds) > 2))
                        { r.Error = "검사 뒤에 파일이 바뀌어 건너뜀 (다시 검사해 주세요)"; continue; }
                        bytes = fi.Length;
                    }
                    catch (Exception ex) { r.Error = ex.Message; continue; }
                }
                else bytes = req.ExpectedSize ?? 0;

                // 지우기 직전에 보호 위치를 다시 확인한다 (목록을 읽은 뒤 경로가 링크 등으로 바뀌었을 수 있다).
                reason = ProtectedReason(path);
                if (reason != null) { r.Error = "보호된 위치: " + reason; continue; }
                var errors = new List<string>();
                var failedFiles = new List<string>();
                try
                {
                    if (toRecycleBin) Recycle(path);
                    else if (isDir) SafeDelete.DeleteTree(path, errors, failedFiles);
                    else SafeDelete.DeleteFileAt(path, DateTime.MaxValue, out bool skipped);
                }
                catch (OperationCanceledException) { r.Error = "취소됨"; continue; }
                catch (Exception ex) { errors.Add(ex.Message); if (!isDir && FileLocks.IsLocked(ex)) failedFiles.Add(path); }
                r.Ok = !Directory.Exists(path) && !File.Exists(path);
                if (r.Ok) { r.Bytes = bytes; if (isDir) deletedDirs.Add(path); }
                else
                {
                    r.Error = errors.Count > 0 ? (isDir ? "일부를 지우지 못함: " : "") + errors[0] : "지우지 못함 (사용 중일 수 있음)";
                    // 실제로 삭제를 시도한 실패 항목만, 그 항목이 남긴 파일 경로로 쓰고 있는 프로그램을 찾는다.
                    if (!cancel.IsCancellationRequested)
                    {
                        var paths = new List<string>(failedFiles);
                        if (!isDir && toRecycleBin) paths.Add(path);
                        else if (isDir && toRecycleBin) CollectRemainingFiles(path, paths);
                        if (paths.Count > 0) r.LockedBy = FileLocks.Users(paths);
                    }
                }
            }
            if (progress != null) progress(items.Count, items.Count);
            return results.ToList();
        }

        static void Recycle(string path)
        {
            IntPtr parent = SafeDelete.PinParent(path);
            // 휴지통 호출은 경로만 받으므로, 부르는 동안 바로 위 폴더를 공유 삭제 없이 열어 두어 폴더가 바뀌지 않게 한다.
            try
            {
                var op = new Win.SHFILEOPSTRUCT
                {
                    wFunc = Win.FoDelete,
                    pFrom = path + "\0",
                    fFlags = Win.FofAllowUndo | Win.FofNoConfirmation | Win.FofSilent | Win.FofNoErrorUi | Win.FofWantNukeWarning,
                };
                int rc = Win.SHFileOperationW(ref op);
                if (op.fAnyOperationsAborted) throw new OperationCanceledException();
                if (rc != 0) throw new IOException("휴지통으로 옮기지 못함 (오류 0x" + rc.ToString("X") + ")");
            }
            finally { SafeDelete.Release(parent); }
        }

        // 휴지통으로 보내지 못한 폴더에 남아 있는 파일 경로를 모은다 (링크 폴더는 들어가지 않는다).
        static void CollectRemainingFiles(string root, List<string> paths)
        {
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0 && paths.Count < FileLocks.MaxLockPaths)
            {
                string d = stack.Pop();
                try
                {
                    foreach (var f in Directory.EnumerateFiles(d))
                    {
                        FileLocks.AddLockPath(paths, f);
                        if (paths.Count >= FileLocks.MaxLockPaths) break;
                    }
                    foreach (var sub in Directory.EnumerateDirectories(d))
                    {
                        if ((new DirectoryInfo(sub).Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        stack.Push(sub);
                    }
                }
                catch { }
            }
        }

        // ----- 보호 위치 -----

        // 사용자가 직접 골라도 지우지 않는 위치. null이면 지울 수 있다.
        // 폴더 "자체"만 보호하는 곳(프로필, 다운로드 등)은 그 안의 파일과 하위 폴더는 지울 수 있다.
        public static string ProtectedReason(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path) || IsDeviceOrAdminShare(path)) return "경로가 올바르지 않음";
            string full = Normalize(path);
            if (full == null || IsDeviceOrAdminShare(full)) return "경로가 올바르지 않음";
            string reason = PlaceReason(full);
            if (reason != null) return reason;
            // 실제 경로(별칭·정션을 푼 경로)로 한 번 더 확인한다. 항목 자신이 폴더 링크면 기존 LinkReason을 유지한다.
            bool link; int openError;
            string real = SafeDelete.ResolveRealPath(full, out link, out openError);
            if (link) return LinkReason;
            return real == null ? null : PlaceReason(SafeDelete.Normal(real));
        }

        // 경로 글자만 보고 판단한다. 별칭이 섞일 수 있으면 실제 경로를 얻어 넘긴다.
        internal static string PlaceReason(string full)
        {
            string root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root) || string.Equals(full, Normalize(root), StringComparison.OrdinalIgnoreCase)) return "드라이브 최상위";

            string[] parts = full.Substring(root.Length).TrimStart('\\').Split('\\');
            string first = parts[0];
            if (first.StartsWith("$") || RootSystemDirs.Contains(first)) return "Windows 시스템 영역";
            if (parts.Length == 1 && RootSystemFiles.Contains(first)) return "Windows 시스템 파일";

            foreach (var p in Places.Value.Subtrees)
                if (IsSameOrUnder(full, p.Key)) return p.Value;
            string exact;
            if (Places.Value.Exact.TryGetValue(full, out exact)) return exact;

            string users = Places.Value.UsersRoot;
            if (users != null && IsSameOrUnder(full, users))
            {
                string[] u = full.Substring(users.Length).TrimStart('\\').Split('\\');
                if (u.Length == 0 || u[0].Length == 0) return "사용자 폴더 최상위";
                if (ProfileSubtrees.Contains(u[0])) return "Windows 기본 사용자 프로필";
                if (u.Length == 1) return "사용자 프로필 폴더";
                if (u.Length == 2 && ProfileFolders.Contains(u[1])) return "사용자 기본 폴더 (안의 파일은 지울 수 있음)";
                if (u.Length == 3 && string.Equals(u[1], "AppData", StringComparison.OrdinalIgnoreCase)) return "앱 데이터 기본 폴더 (안의 항목은 지울 수 있음)";
            }
            return null;
        }

        // 실제 경로가 보호된 하위 트리(Windows, Program Files, ProgramData) 안이면 그 이유
        internal static string ProtectedRealReason(string realPath)
        {
            foreach (var p in Places.Value.Subtrees)
                if (IsSameOrUnder(realPath, p.Key)) return p.Value;
            return null;
        }

        // \\?\, \\.\ 장치 경로와 \\서버\C$ 같은 관리 공유는 별칭으로 보호 위치를 피할 수 있으므로 막는다.
        static bool IsDeviceOrAdminShare(string path)
        {
            string p = path.Trim();
            if (p.StartsWith("\\\\?\\", StringComparison.Ordinal) || p.StartsWith("\\\\.\\", StringComparison.Ordinal) || p.StartsWith("//?/", StringComparison.Ordinal) || p.StartsWith("//./", StringComparison.Ordinal)) return true;
            if (!p.StartsWith("\\\\", StringComparison.Ordinal)) return false;
            string[] parts = p.Substring(2).Split(new[] { '\\' }, 3, StringSplitOptions.RemoveEmptyEntries);
            return parts.Length >= 2 && parts[1].EndsWith("$", StringComparison.Ordinal);
        }

        static readonly HashSet<string> RootSystemDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "System Volume Information", "Recovery", "Boot", "EFI", "Config.Msi", "Documents and Settings", "PerfLogs" };
        static readonly HashSet<string> RootSystemFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "pagefile.sys", "hiberfil.sys", "swapfile.sys", "DumpStack.log", "DumpStack.log.tmp", "bootmgr", "BOOTNXT", "BOOTSECT.BAK" };
        static readonly HashSet<string> ProfileSubtrees = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "Default", "Default User", "All Users" };
        static readonly HashSet<string> ProfileFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "AppData", "Desktop", "Documents", "Downloads", "Pictures", "Music", "Videos", "Favorites", "Contacts", "Links", "Saved Games", "Searches", "OneDrive", "3D Objects", "NTUSER.DAT" };

        sealed class ProtectedPlaces
        {
            public readonly List<KeyValuePair<string, string>> Subtrees = new List<KeyValuePair<string, string>>();
            public readonly Dictionary<string, string> Exact = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public string UsersRoot;
        }

        static readonly Lazy<ProtectedPlaces> Places = new Lazy<ProtectedPlaces>(() =>
        {
            var p = new ProtectedPlaces();
            Action<string, string> sub = (path, why) => { string n = SafeNormalize(path); if (n != null) p.Subtrees.Add(new KeyValuePair<string, string>(n, why)); };
            Action<string, string> exact = (path, why) => { string n = SafeNormalize(path); if (n != null) p.Exact[n] = why; };
            sub(Environment.GetEnvironmentVariable("SystemRoot"), "Windows 폴더 (안전한 정리 항목을 이용하세요)");
            foreach (var v in new[] { "ProgramFiles", "ProgramFiles(x86)", "ProgramW6432" })
                sub(Environment.GetEnvironmentVariable(v), "설치된 프로그램 (설정 > 앱에서 제거하세요)");
            sub(Environment.GetEnvironmentVariable("ProgramData"), "프로그램 공용 데이터 (지우면 프로그램이 망가질 수 있음)");
            foreach (var v in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
                exact(Environment.GetEnvironmentVariable(v), "사용자 기본 폴더 (안의 파일은 지울 수 있음)");
            foreach (var f in new[] { Environment.SpecialFolder.Desktop, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.MyPictures,
                Environment.SpecialFolder.MyMusic, Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData })
                exact(Environment.GetFolderPath(f), "사용자 기본 폴더 (안의 파일은 지울 수 있음)");
            string self = Process.GetCurrentProcess().MainModule.FileName;
            exact(self, "메모리 닥터 실행 파일");
            exact(Path.GetDirectoryName(self), "메모리 닥터가 실행 중인 폴더");
            string profile = Environment.GetEnvironmentVariable("USERPROFILE");
            p.UsersRoot = string.IsNullOrEmpty(profile) ? null : SafeNormalize(Path.GetDirectoryName(profile));
            return p;
        });

        static string SafeNormalize(string path)
        {
            return string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path) ? null : Normalize(path);
        }

        // 절대 경로로 바꾸고 끝의 \를 뗀다 (드라이브 최상위는 "C:\" 유지). 와일드카드나 잘못된 경로는 null.
        internal static string Normalize(string path)
        {
            if (path == null || path.IndexOfAny(new[] { '*', '?' }) >= 0) return null;
            // "C:"는 그 드라이브의 현재 폴더, "C:abc"는 그 아래 상대 경로라서 그대로 두면 엉뚱한 곳을 가리킨다
            if (path.Length >= 2 && path[1] == ':')
            {
                if (path.Length == 2) path += "\\";
                else if (path[2] != '\\' && path[2] != '/') return null;
            }
            try
            {
                string full = Path.GetFullPath(path);
                string root = Path.GetPathRoot(full);
                if (full.Length > root.Length) full = full.TrimEnd('\\');
                if (full.Length == 2 && full[1] == ':') full += "\\";
                return full;
            }
            catch { return null; }
        }

        internal static bool IsSameOrUnder(string path, string dir)
        {
            return string.Equals(path, dir, StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith(dir.EndsWith("\\") ? dir : dir + "\\", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsAdmin()
        {
            try { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); } catch { return false; }
        }

        static HashSet<string> RunningProcesses()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in Process.GetProcesses())
                using (p) { try { set.Add(p.ProcessName); } catch { } }
            return set;
        }
    }

    // 개발용: MemDoctor.exe --diskscan <출력 파일> <스캔 경로>. 아무것도 지우지 않는다 (정리 대상은 크기만 계산).
    // 종료 코드: 0 = 성공, 1 = 스캔 실패, 3 = 결과 파일을 쓰지 못함
    static class DiskScanSelfTest
    {
        public static int Run(string outFile, string path)
        {
            var sb = new System.Text.StringBuilder();
            int code = 0;
            try
            {
                var r = DiskUsageScanner.Scan(path, CancellationToken.None, null);
                var n = r.Root;
                sb.AppendLine("[Scan] " + n.FullPath + " | " + r.Elapsed.TotalSeconds.ToString("0.0") + "s | admin " + r.IsAdmin);
                sb.AppendLine("  size " + Fmt.Size(n.Size) + " alloc " + Fmt.Size(n.Allocated) + " | files " + n.Files + " folders " + n.Folders + " inaccessible " + n.Inaccessible +
                    (r.DriveTotalBytes > 0 ? " | drive used " + Fmt.Size(r.DriveTotalBytes - r.DriveFreeBytes) + " / " + Fmt.Size(r.DriveTotalBytes) : ""));
                sb.AppendLine("  note: " + r.Note);
                sb.AppendLine("[Top folders]");
                foreach (var c in n.Children.Take(15)) sb.AppendLine("  " + Fmt.Size(c.Size).PadLeft(10) + "  " + c.FullPath + (c.IsLink ? " (link)" : "") + (c.ReadFailed ? " (read failed)" : "") + "  protect=" + (c.ProtectedReason ?? "-"));
                sb.AppendLine("[Largest files]");
                foreach (var f in r.LargestFiles.Take(15)) sb.AppendLine("  " + Fmt.Size(f.Size).PadLeft(10) + "  " + f.FullPath + "  [" + f.Category + "]" + (f.CloudOnly ? " (cloud)" : "") + "  protect=" + (f.ProtectedReason ?? "-"));
                sb.AppendLine("[Categories]");
                foreach (var c in r.Categories) sb.AppendLine("  " + Fmt.Size(c.Size).PadLeft(10) + "  " + c.Name + " (" + c.Files + ")");
                sb.AppendLine("[Inaccessible samples]");
                foreach (var s in r.InaccessibleSamples.Take(10)) sb.AppendLine("  " + s);
            }
            catch (Exception ex) { sb.AppendLine("[Scan] 실패: " + ex); code = 1; }
            try
            {
                sb.AppendLine("[Cleanup estimate]");
                foreach (var t in StorageCleaner.Estimate())
                    sb.AppendLine("  " + t.Id + " | " + Fmt.Size(t.Bytes) + " (" + t.Files + ") available " + t.Available + " admin " + t.NeedsAdmin + " | " + t.Note + " | " + string.Join("; ", t.Paths.Take(3)));
            }
            catch (Exception ex) { sb.AppendLine("[Cleanup estimate] 실패: " + ex); code = 1; }
            try { File.WriteAllText(outFile, sb.ToString()); } catch { return 3; }
            return code;
        }
    }

    static class Win
    {
        public static readonly IntPtr InvalidHandle = new IntPtr(-1);
        public const int FindExInfoBasic = 1, FindFirstExLargeFetch = 2;
        public const uint AttrDirectory = 0x10, AttrReparsePoint = 0x400, AttrSparse = 0x200, AttrCompressed = 0x800;
        public const uint AttrCloudOnly = 0x1000 | 0x40000 | 0x400000; // OFFLINE | RECALL_ON_OPEN | RECALL_ON_DATA_ACCESS
        public const uint SherbNoConfirmation = 1, SherbNoProgressUi = 2, SherbNoSound = 4;
        public const uint FoDelete = 3;
        public const ushort FofSilent = 0x4, FofNoConfirmation = 0x10, FofAllowUndo = 0x40, FofNoErrorUi = 0x400, FofWantNukeWarning = 0x4000;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct WIN32_FIND_DATA
        {
            public uint dwFileAttributes;
            public uint ftCreationLow, ftCreationHigh, ftLastAccessLow, ftLastAccessHigh, ftLastWriteLow, ftLastWriteHigh;
            public uint nFileSizeHigh, nFileSizeLow, dwReserved0, dwReserved1;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string cFileName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string cAlternateFileName;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            public string pFrom;
            public string pTo;
            public ushort fFlags;
            public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            public string lpszProgressTitle;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr FindFirstFileExW(string name, int infoLevel, out WIN32_FIND_DATA data, int searchOp, IntPtr filter, int flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool FindNextFileW(IntPtr h, out WIN32_FIND_DATA data);
        [DllImport("kernel32.dll")]
        public static extern bool FindClose(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern uint GetCompressedFileSizeW(string name, out uint high);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool GetDiskFreeSpaceW(string root, out uint sectorsPerCluster, out uint bytesPerSector, out uint freeClusters, out uint totalClusters);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool GetDiskFreeSpaceExW(string dir, out ulong available, out ulong total, out ulong free);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern int SHQueryRecycleBinW(string root, ref SHQUERYRBINFO info);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern int SHEmptyRecycleBinW(IntPtr hwnd, string root, uint flags);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern int SHFileOperationW(ref SHFILEOPSTRUCT op);

        public static DateTime Time(uint low, uint high)
        {
            long ft = (long)high << 32 | low;
            try { return ft <= 0 ? DateTime.MinValue : DateTime.FromFileTime(ft); } catch { return DateTime.MinValue; }
        }

        // 260자를 넘는 경로도 읽도록 \\?\ 접두사를 붙인다
        public static string LongPath(string p)
        {
            if (p.StartsWith(@"\\?\")) return p;
            if (p.StartsWith(@"\\")) return @"\\?\UNC\" + p.Substring(2);
            return @"\\?\" + p;
        }
    }
}
