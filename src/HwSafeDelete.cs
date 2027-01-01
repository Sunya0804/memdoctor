using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace MemDoctor
{
    // 지울 때마다 핸들을 열어 실제 경로가 정리 최상위 폴더 안인지 확인하고 그 핸들로만 지운다.
    // 경로로 지우는 File.Delete, Directory.Delete, FileInfo.Delete를 대신한다.
    internal static class SafeDelete
    {
        internal sealed class Root : IDisposable
        {
            public string Final, Path;   // Final: GetFinalPathNameByHandle 형식(\\?\...), Path: 일반 형식
            internal IntPtr Handle;
            public void Dispose() { Close(Handle); Handle = IntPtr.Zero; }
        }

        const uint FILE_LIST_DIRECTORY = 1, DELETE = 0x00010000, FILE_READ_ATTRIBUTES = 0x80, FILE_WRITE_ATTRIBUTES = 0x100;
        const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, FILE_SHARE_DELETE = 4;
        const uint OPEN_EXISTING = 3, FILE_FLAG_BACKUP_SEMANTICS = 0x02000000, FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
        const uint FILE_ATTRIBUTE_READONLY = 1, FILE_ATTRIBUTE_DIRECTORY = 0x10, FILE_ATTRIBUTE_REPARSE_POINT = 0x400;
        const int FileBasicInfo = 0, FileDispositionInfo = 4, FileDispositionInfoEx = 21, ERROR_NOT_EMPTY = 145;
        static readonly IntPtr Invalid = new IntPtr(-1);

        // 시험용: 폴더 하나의 목록을 읽은 뒤 지우기 전에 그 경로로 불린다. 평소에는 null.
        internal static Action<string> Listed;

        [StructLayout(LayoutKind.Sequential)] struct FILETIME { public uint Low, High; }

        [StructLayout(LayoutKind.Sequential)]
        struct BY_HANDLE_FILE_INFORMATION
        {
            public uint FileAttributes;
            public FILETIME CreationTime, LastAccessTime, LastWriteTime;
            public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct FILE_BASIC_INFO { public long CreationTime, LastAccessTime, LastWriteTime, ChangeTime; public uint FileAttributes; }

        [StructLayout(LayoutKind.Sequential)] struct FILE_DISPOSITION_INFO_EX { public uint Flags; }
        [StructLayout(LayoutKind.Sequential)] struct FILE_DISPOSITION_INFO { public byte DeleteFile; }

        struct Info { public uint Attributes; public long Size; public DateTime Creation, LastWrite; }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandle(IntPtr h, out BY_HANDLE_FILE_INFORMATION info);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetFinalPathNameByHandleW(IntPtr h, StringBuilder path, uint chars, uint flags);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetFileInformationByHandle(IntPtr h, int infoClass, ref FILE_BASIC_INFO info, uint size);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetFileInformationByHandle(IntPtr h, int infoClass, ref FILE_DISPOSITION_INFO_EX info, uint size);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetFileInformationByHandle(IntPtr h, int infoClass, ref FILE_DISPOSITION_INFO info, uint size);

        static void Close(IntPtr h) { if (h != IntPtr.Zero && h != Invalid) CloseHandle(h); }

        internal static Exception Error(int code) { return Marshal.GetExceptionForHR(unchecked((int)(0x80070000u | (uint)code))); }

        static Exception Changed() { return new IOException("경로가 바뀌어 지우지 않음"); }

        static IntPtr Open(string fullPath, uint access, uint share, uint flags, out int error)
        {
            IntPtr h = CreateFileW(Win.LongPath(fullPath), access, share, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS | flags, IntPtr.Zero);
            error = h == Invalid ? Marshal.GetLastWin32Error() : 0;
            return h;
        }

        static string FinalOf(IntPtr h)
        {
            var sb = new StringBuilder(512);
            uint n = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
            if (n == 0) return null;
            if (n >= sb.Capacity)
            {
                sb = new StringBuilder((int)n + 2);
                n = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
                if (n == 0 || n >= sb.Capacity) return null;
            }
            string p = sb.ToString();
            // 드라이브 최상위(\\?\C:\)가 아니면 끝의 \를 뗀다.
            if (p.Length > 4 && p.EndsWith("\\") && !(p.StartsWith("\\\\?\\", StringComparison.Ordinal) && p.Length <= 7)) p = p.TrimEnd('\\');
            return p;
        }

        // GetFinalPathNameByHandle 결과(\\?\C:\..., \\?\UNC\...)를 일반 경로로 바꾼다.
        internal static string Normal(string final)
        {
            if (string.IsNullOrEmpty(final)) return final;
            if (final.StartsWith("\\\\?\\UNC\\", StringComparison.OrdinalIgnoreCase)) return "\\\\" + final.Substring(8);
            if (final.StartsWith("\\\\?\\", StringComparison.Ordinal)) return final.Substring(4);
            return final;
        }

        static string JoinFinal(string rootFinal, string relative) { return rootFinal.EndsWith("\\") ? rootFinal + relative : rootFinal + "\\" + relative; }
        static string JoinPath(string dir, string name) { return dir.EndsWith("\\") ? dir + name : dir + "\\" + name; }

        static bool ReadInfo(IntPtr h, out Info info)
        {
            BY_HANDLE_FILE_INFORMATION b;
            if (!GetFileInformationByHandle(h, out b)) { info = new Info(); return false; }
            info = new Info
            {
                Attributes = b.FileAttributes,
                Size = ((long)b.FileSizeHigh << 32) | b.FileSizeLow,
                Creation = Win.Time(b.CreationTime.Low, b.CreationTime.High),
                LastWrite = Win.Time(b.LastWriteTime.Low, b.LastWriteTime.High)
            };
            return true;
        }

        // 정리할 최상위 폴더를 연다. 링크이거나 폴더가 아니면 null(error 0). 실패하면 error에 Win32 오류 코드.
        internal static Root OpenRoot(string path, out int error, out bool isLink)
        {
            error = 0; isLink = false;
            IntPtr h = CreateFileW(Win.LongPath(path), FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
            if (h == Invalid) { error = Marshal.GetLastWin32Error(); return null; }
            Info info;
            if (!ReadInfo(h, out info)) { error = Marshal.GetLastWin32Error(); Close(h); return null; }
            if ((info.Attributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0 || (info.Attributes & FILE_ATTRIBUTE_DIRECTORY) == 0) { isLink = (info.Attributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0; Close(h); return null; }
            string final = FinalOf(h);
            if (final == null) { error = Marshal.GetLastWin32Error(); Close(h); return null; }
            return new Root { Handle = h, Final = final, Path = Normal(final) };
        }

        // 항목 자신(없으면 가장 가까운 상위 폴더 + 나머지 이름)으로 실제 경로를 얻는다. 8.3 이름과 중간 정션을 푼 경로다.
        // 항목 자신이 폴더 링크면 link=true를 돌려주고 null. 열지 못하면 null.
        internal static string ResolveRealPath(string full, out bool link, out int error)
        {
            link = false; error = 0;
            IntPtr h = CreateFileW(Win.LongPath(full), FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
            if (h != Invalid)
            {
                try
                {
                    Info info;
                    if (ReadInfo(h, out info))
                    {
                        if ((info.Attributes & FILE_ATTRIBUTE_DIRECTORY) != 0 && (info.Attributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0) { link = true; return null; }
                        return FinalOf(h);
                    }
                    error = Marshal.GetLastWin32Error();
                }
                finally { Close(h); }
                return null;
            }
            int err = Marshal.GetLastWin32Error();
            if (err != 2 && err != 3) { error = err; return null; }
            // 없는 경로면 가장 가까운 상위 폴더를 따라가며 연다. 그 폴더가 링크면 너머의 실제 경로를 얻기 위해 링크를 따라 연다.
            string p = Path.GetDirectoryName(full);
            while (!string.IsNullOrEmpty(p))
            {
                h = CreateFileW(Win.LongPath(p), FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
                if (h != Invalid)
                {
                    try { string real = FinalOf(h); return real == null ? null : JoinFinal(real, full.Substring(p.Length).TrimStart('\\')); }
                    finally { Close(h); }
                }
                err = Marshal.GetLastWin32Error();
                if (err != 2 && err != 3) { error = err; return null; }
                string up = Path.GetDirectoryName(p);
                if (string.IsNullOrEmpty(up) || string.Equals(up, p, StringComparison.OrdinalIgnoreCase)) break;
                p = up;
            }
            return null;
        }

        // 핸들에 삭제 표시를 한다. 읽기 전용이면 FileDispositionInfoEx의 무시 플래그를 쓰고, 안 되면 그 핸들로 읽기 전용 속성을 지운 뒤 다시 지운다.
        static int MarkDelete(IntPtr h, string fullPath, string expectedFinal)
        {
            var ex = new FILE_DISPOSITION_INFO_EX { Flags = 1 | 0x10 };
            if (SetFileInformationByHandle(h, FileDispositionInfoEx, ref ex, 4)) return 0;
            int err = Marshal.GetLastWin32Error();
            if (err == ERROR_NOT_EMPTY) return err;
            int attrErr;
            IntPtr attr = Open(fullPath, FILE_WRITE_ATTRIBUTES | FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, FILE_FLAG_OPEN_REPARSE_POINT, out attrErr); // h가 DELETE로 열려 있어 삭제도 공유해야 열린다
            if (attr != Invalid)
            {
                try
                {
                    string final = FinalOf(attr);
                    Info info;
                    if (final != null && string.Equals(final, expectedFinal, StringComparison.OrdinalIgnoreCase) && ReadInfo(attr, out info) && (info.Attributes & FILE_ATTRIBUTE_READONLY) != 0)
                    {
                        uint rest = info.Attributes & ~FILE_ATTRIBUTE_READONLY;
                        var basic = new FILE_BASIC_INFO { FileAttributes = rest == 0 ? 0x80 : rest }; // 0은 "바꾸지 않음"이라 NORMAL을 쓴다
                        SetFileInformationByHandle(attr, FileBasicInfo, ref basic, (uint)Marshal.SizeOf(typeof(FILE_BASIC_INFO)));
                    }
                }
                finally { Close(attr); }
            }
            ex = new FILE_DISPOSITION_INFO_EX { Flags = 1 | 0x10 };
            if (SetFileInformationByHandle(h, FileDispositionInfoEx, ref ex, 4)) return 0;
            int err2 = Marshal.GetLastWin32Error();
            var plain = new FILE_DISPOSITION_INFO { DeleteFile = 1 };
            if (SetFileInformationByHandle(h, FileDispositionInfo, ref plain, 1)) return 0;
            int err3 = Marshal.GetLastWin32Error();
            return err3 != 0 ? err3 : err2;
        }

        // root 안의 파일 하나. 핸들의 실제 경로가 root.Final + relative인지, cutoff보다 오래됐는지와 크기를 그 핸들로 확인한 뒤 지운다.
        // 지우면 true, 최근 파일이라 건너뛰면 false. 실패는 Win32 오류 코드를 담은 예외.
        internal static bool DeleteOldFile(Root root, string relative, DateTime cutoff, out long size)
        {
            size = 0;
            string expected = JoinFinal(root.Final, relative), full = JoinPath(root.Path, relative);
            int err;
            IntPtr h = Open(full, DELETE | FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE, FILE_FLAG_OPEN_REPARSE_POINT, out err);
            if (h == Invalid) throw Error(err);
            try
            {
                string final = FinalOf(h);
                if (final == null || !string.Equals(final, expected, StringComparison.OrdinalIgnoreCase)) throw Changed();
                Info info;
                if (!ReadInfo(h, out info)) throw Error(Marshal.GetLastWin32Error());
                if ((info.Attributes & FILE_ATTRIBUTE_DIRECTORY) != 0) throw Changed();
                if (info.LastWrite > cutoff) return false;
                size = info.Size;
                err = MarkDelete(h, full, expected);
                if (err != 0) throw Error(err);
                return true;
            }
            finally { Close(h); }
        }

        // root 안의 빈 폴더 하나를 지운다(오래된 것만). 핸들로 경로·만든 시각·링크 아님을 확인하고 삭제 표시가 될 때만 지운다.
        // 지우면 true. 오래되지 않았거나 비어 있지 않거나 링크이거나 다른 오류면 false (기존처럼 조용히 넘어간다).
        internal static bool DeleteOldEmptyDirectory(Root root, string relative, DateTime cutoff, bool inclusive)
        {
            string expected = JoinFinal(root.Final, relative), full = JoinPath(root.Path, relative);
            int err;
            IntPtr h = Open(full, DELETE | FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE, FILE_FLAG_OPEN_REPARSE_POINT, out err);
            if (h == Invalid) return false;
            try
            {
                string final = FinalOf(h);
                if (final == null || !string.Equals(final, expected, StringComparison.OrdinalIgnoreCase)) return false;
                Info info;
                if (!ReadInfo(h, out info)) return false;
                if ((info.Attributes & FILE_ATTRIBUTE_DIRECTORY) == 0 || (info.Attributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0) return false;
                if (inclusive ? info.Creation > cutoff : info.Creation >= cutoff) return false;
                return MarkDelete(h, full, expected) == 0;
            }
            finally { Close(h); }
        }

        // 안전한 정리: root 아래에서 cutoff보다 오래된 파일을 지우고 비워진 오래된 폴더를 지운다. root 자체는 남긴다.
        // 폴더마다 목록을 읽은 뒤 Listed 훅을 부르고, 파일마다 핸들로 경로·나이·크기를 다시 확인한다.
        internal static void CleanOld(Root root, DateTime cutoff, CancellationToken cancel, bool dirInclusive, TempResult res)
        {
            var dirs = new List<string>();
            var stack = new Stack<string>();
            stack.Push("");
            while (stack.Count > 0 && !cancel.IsCancellationRequested)
            {
                string relDir = stack.Pop(), dirPath = relDir.Length == 0 ? root.Path : JoinPath(root.Path, relDir);
                List<string> files, subs;
                try { files = Directory.EnumerateFiles(dirPath).ToList(); subs = Directory.EnumerateDirectories(dirPath).ToList(); }
                catch { continue; }
                if (Listed != null) Listed(dirPath);
                foreach (var f in files)
                {
                    string name = Path.GetFileName(f), rel = relDir.Length == 0 ? name : relDir + "\\" + name;
                    try
                    {
                        long len;
                        if (!DeleteOldFile(root, rel, cutoff, out len)) continue;
                        res.Bytes += len; res.Files++;
                    }
                    catch (Exception ex) { res.Failed++; if (FileLocks.IsLocked(ex)) FileLocks.AddLockPath(res.LockPaths, f); }
                }
                foreach (var sub in subs)
                {
                    try
                    {
                        if ((new DirectoryInfo(sub).Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        string name = Path.GetFileName(sub), rel = relDir.Length == 0 ? name : relDir + "\\" + name;
                        stack.Push(rel); dirs.Add(rel);
                    }
                    catch { }
                }
            }
            foreach (var rel in dirs.OrderByDescending(x => x.Length))
            {
                try { DeleteOldEmptyDirectory(root, rel, cutoff, dirInclusive); }
                catch { }
            }
        }

        // 바로 위 폴더를 열어 둔다. 속성만 여는 핸들은 공유 검사를 받지 않으므로 FILE_LIST_DIRECTORY로 열어야 이름 바꾸기와 삭제가 막힌다.
        // 경로를 검사한 뒤 바뀌었을 수 있으므로, 연 폴더의 실제 경로로 보호 위치를 다시 확인한다.
        static IntPtr Pin(string path, bool allowProtected, out string expected)
        {
            string full = Path.GetFullPath(path), name = Path.GetFileName(full), parentPath = Path.GetDirectoryName(full);
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(parentPath)) throw new IOException("경로가 올바르지 않음");
            int err;
            IntPtr parent = Open(parentPath, FILE_LIST_DIRECTORY | FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE, FILE_FLAG_OPEN_REPARSE_POINT, out err);
            if (parent == Invalid) throw Error(err);
            try
            {
                string parentFinal = FinalOf(parent);
                Info info;
                if (parentFinal == null || !ReadInfo(parent, out info) || (info.Attributes & FILE_ATTRIBUTE_DIRECTORY) == 0) throw Changed();
                expected = JoinFinal(parentFinal, name);
                if (!allowProtected) RefuseProtected(expected);
                return parent;
            }
            catch { Close(parent); throw; }
        }

        static void RefuseProtected(string final)
        {
            string reason = StorageCleaner.PlaceReason(Normal(final));
            if (reason != null) throw new IOException("보호된 위치: " + reason);
        }

        // 선택한 파일 하나. 바로 위 폴더를 붙잡아 두고, 그 실제 경로 + 파일 이름과 파일 핸들의 실제 경로가 같은지 확인한 뒤 지운다.
        // 지우면 크기를 돌려주고 skipped=false. cutoff보다 최근이면 skipped=true. 실패는 예외.
        internal static long DeleteFileAt(string path, DateTime cutoff, out bool skipped, bool allowProtected = false)
        {
            skipped = false;
            int err;
            string full = Path.GetFullPath(path), expected;
            IntPtr parent = Pin(path, allowProtected, out expected);
            try
            {
                IntPtr h = Open(full, DELETE | FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE, FILE_FLAG_OPEN_REPARSE_POINT, out err);
                if (h == Invalid) throw Error(err);
                try
                {
                    string final = FinalOf(h);
                    if (final == null || !string.Equals(final, expected, StringComparison.OrdinalIgnoreCase)) throw Changed();
                    Info info;
                    if (!ReadInfo(h, out info)) throw Error(Marshal.GetLastWin32Error());
                    if ((info.Attributes & FILE_ATTRIBUTE_DIRECTORY) != 0) throw Changed();
                    if (info.LastWrite > cutoff) { skipped = true; return 0; }
                    err = MarkDelete(h, full, expected);
                    if (err != 0) throw Error(err);
                    return info.Size;
                }
                finally { Close(h); }
            }
            finally { Close(parent); }
        }

        // 선택한 폴더 하나와 그 안을 지운다. root 자신이 링크이거나 폴더가 아니면 예외.
        // 링크인 하위 항목은 링크 자체만 지우고 너머는 건드리지 않는다. errors에는 앞쪽 다섯 개 실패 이유, failedFiles에는 사용 중이라 실패한 파일 경로가 쌓인다.
        internal static void DeleteTree(string path, List<string> errors, List<string> failedFiles)
        {
            int err;
            IntPtr root = Open(path, DELETE | FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE, FILE_FLAG_OPEN_REPARSE_POINT, out err);
            if (root == Invalid) throw Error(err);
            try
            {
                Info info;
                if (!ReadInfo(root, out info)) throw Error(Marshal.GetLastWin32Error());
                if ((info.Attributes & FILE_ATTRIBUTE_DIRECTORY) == 0) throw Changed();
                if ((info.Attributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0) throw new IOException(StorageCleaner.LinkReason);
                string final = FinalOf(root);
                if (final == null) throw Changed();
                RefuseProtected(final);
                DeleteDir(root, final, Normal(final), errors, failedFiles);
                err = MarkDelete(root, Normal(final), final);
                if (err != 0) throw Error(err);
            }
            finally { Close(root); }
        }

        static void DeleteDir(IntPtr dirHandle, string dirFinal, string dirPath, List<string> errors, List<string> failedFiles)
        {
            FileSystemInfo[] entries = new DirectoryInfo(dirPath).GetFileSystemInfos();
            foreach (var e in entries)
            {
                string name = e.Name, full = JoinPath(dirPath, name), expected = JoinFinal(dirFinal, name);
                bool isFile = !(e is DirectoryInfo);
                IntPtr h = Invalid;
                try
                {
                    int err;
                    h = Open(full, DELETE | FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE, FILE_FLAG_OPEN_REPARSE_POINT, out err);
                    if (h == Invalid) throw Error(err);
                    string final = FinalOf(h);
                    if (final == null || !string.Equals(final, expected, StringComparison.OrdinalIgnoreCase)) throw Changed();
                    Info info;
                    if (!ReadInfo(h, out info)) throw Error(Marshal.GetLastWin32Error());
                    if ((info.Attributes & FILE_ATTRIBUTE_DIRECTORY) == 0)
                    {
                        err = MarkDelete(h, full, expected);
                        if (err != 0) throw Error(err);
                    }
                    else if ((info.Attributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
                    {
                        // 링크 폴더는 링크 자체만 지우고 너머로 들어가지 않는다.
                        err = MarkDelete(h, full, expected);
                        if (err != 0) throw Error(err);
                    }
                    else
                    {
                        DeleteDir(h, expected, full, errors, failedFiles);
                        err = MarkDelete(h, full, expected);
                        if (err != 0) throw Error(err);
                    }
                }
                catch (Exception ex)
                {
                    if (errors.Count < 5) errors.Add(name + ": " + ex.Message);
                    if (isFile && FileLocks.IsLocked(ex)) FileLocks.AddLockPath(failedFiles, full);
                }
                finally { Close(h); }
            }
        }

        // 휴지통 호출은 경로만 받으므로, 그동안 바로 위 폴더를 공유 삭제 없이 열어 둔다.
        internal static IntPtr PinParent(string path) { string expected; return Pin(path, false, out expected); }

        internal static void Release(IntPtr h) { Close(h); }
    }
}
