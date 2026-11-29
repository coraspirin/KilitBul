using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace KilitBul.Services;

public sealed record HandleHit(int ProcessId, string Path);

/// <summary>
/// Sistemdeki tüm açık dosya/klasör tutamaçlarını (NtQuerySystemInformation) tarar ve hedefin altındakileri döndürür.
/// Restart Manager'ın görmediği kilitleri bulur: klasör tutamaçları (ör. çalışma dizini o klasör olan bir komut
/// istemi, klasörü izleyen uygulamalar) ve boş klasörler. Yönetici değilken yalnızca erişilebilen işlemler taranır.
/// </summary>
internal static class HandleScanner
{
    private const int SystemExtendedHandleInformation = 64;
    private const uint StatusInfoLengthMismatch = 0xC0000004;
    private const uint ProcessDupHandle = 0x0040;
    private const uint DuplicateSameAccess = 0x2;
    private const uint FileTypeDisk = 0x1;

    // Ad sorgusu bu süreyi aşarsa (ör. bekleyen G/Ç'si olan senkron tutamaç) o tutamaç atlanır.
    private static readonly TimeSpan QueryTimeout = TimeSpan.FromMilliseconds(300);
    private const int MaxAbandonedWorkers = 8;

    [StructLayout(LayoutKind.Sequential)]
    private struct HandleEntry
    {
        public IntPtr Object;
        public IntPtr UniqueProcessId;
        public IntPtr HandleValue;
        public uint GrantedAccess;
        public ushort CreatorBackTraceIndex;
        public ushort ObjectTypeIndex;
        public uint HandleAttributes;
        public uint Reserved;
    }

    public static IReadOnlyList<HandleHit> Find(string targetPath, CancellationToken ct)
    {
        var target = NormalizeTarget(targetPath);
        var prefix = target.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        var (entries, fileTypeIndex) = Snapshot();
        if (fileTypeIndex < 0)
            return Array.Empty<HandleHit>();

        var hits = new List<HandleHit>();
        var seen = new HashSet<(int, string)>();
        var procHandles = new Dictionary<int, IntPtr>();
        var worker = new QueryWorker();
        int abandoned = 0;
        var self = GetCurrentProcess();

        try
        {
            foreach (var e in entries)
            {
                ct.ThrowIfCancellationRequested();
                if (e.ObjectTypeIndex != fileTypeIndex)
                    continue;
                int pid = (int)e.UniqueProcessId;
                if (pid is 0 or 4)
                    continue;

                if (!procHandles.TryGetValue(pid, out var hProc))
                {
                    hProc = OpenProcess(ProcessDupHandle, false, pid);
                    procHandles[pid] = hProc; // IntPtr.Zero = erişilemiyor, bir daha deneme
                }
                if (hProc == IntPtr.Zero)
                    continue;

                if (!DuplicateHandle(hProc, e.HandleValue, self, out var dup, 0, false, DuplicateSameAccess))
                    continue;

                var status = worker.Query(dup, QueryTimeout, out var name);
                if (status == QueryStatus.TimedOut)
                {
                    // İş parçacığı takılı kaldı; tutamacı kapatmadan bırak ve yeni bir işçiyle devam et.
                    worker = new QueryWorker();
                    if (++abandoned >= MaxAbandonedWorkers)
                        break;
                    continue;
                }
                CloseHandle(dup);

                if (name is null)
                    continue;
                var path = StripLongPrefix(name);
                if (string.Equals(path, target, StringComparison.OrdinalIgnoreCase) ||
                    path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    if (seen.Add((pid, path.ToUpperInvariant())))
                        hits.Add(new HandleHit(pid, path));
                }
            }
        }
        finally
        {
            worker.Dispose();
            foreach (var h in procHandles.Values)
                if (h != IntPtr.Zero)
                    CloseHandle(h);
        }
        return hits;
    }

    /// <summary>Tutamaç tablosunun anlık görüntüsü ve "File" nesne türünün indeksi.</summary>
    private static (List<HandleEntry> entries, int fileTypeIndex) Snapshot()
    {
        // Kendi açtığımız bir dosya tutamacının tür indeksinden "File" türünü öğren.
        using var probe = new FileStream(Environment.ProcessPath!,
            FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var probeHandle = probe.SafeFileHandle.DangerousGetHandle();
        int selfPid = Environment.ProcessId;

        int size = 1 << 20;
        IntPtr buf = IntPtr.Zero;
        try
        {
            while (true)
            {
                buf = Marshal.AllocHGlobal(size);
                uint st = NtQuerySystemInformation(SystemExtendedHandleInformation, buf, size, out int needed);
                if (st == StatusInfoLengthMismatch)
                {
                    Marshal.FreeHGlobal(buf);
                    buf = IntPtr.Zero;
                    size = Math.Max(size * 2, needed + (1 << 16));
                    if (size > 1 << 30)
                        return (new List<HandleEntry>(), -1);
                    continue;
                }
                if (st != 0)
                    return (new List<HandleEntry>(), -1);
                break;
            }

            long count = Marshal.ReadIntPtr(buf).ToInt64();
            int headerSize = IntPtr.Size * 2;
            int entrySize = Marshal.SizeOf<HandleEntry>();
            var list = new List<HandleEntry>((int)Math.Min(count, int.MaxValue));
            int fileType = -1;
            for (long i = 0; i < count; i++)
            {
                var e = Marshal.PtrToStructure<HandleEntry>(buf + headerSize + (int)(i * entrySize));
                list.Add(e);
                if (fileType < 0 && (int)e.UniqueProcessId == selfPid && e.HandleValue == probeHandle)
                    fileType = e.ObjectTypeIndex;
            }
            return (list, fileType);
        }
        finally
        {
            if (buf != IntPtr.Zero)
                Marshal.FreeHGlobal(buf);
        }
    }

    /// <summary>
    /// Hedefin gerçek yolunu döndürür (8.3 kısa adlar, junction/subst sürücüler, eşlenmiş ağ sürücüleri çözülür);
    /// böylece diğer işlemlerin tutamaçlarından gelen yollarla aynı biçimde karşılaştırılır.
    /// </summary>
    internal static string NormalizeTarget(string path)
    {
        var full = Path.GetFullPath(path);
        var h = CreateFileW(ToLongPath(full), 0, 0x7 /* tüm paylaşımlar */, IntPtr.Zero, 3 /* OPEN_EXISTING */,
            0x02000000 /* FILE_FLAG_BACKUP_SEMANTICS */, IntPtr.Zero);
        if (h == IntPtr.Zero || h == new IntPtr(-1))
            return full;
        try
        {
            var final = GetFinalPath(h);
            return final is null ? full : StripLongPrefix(final);
        }
        finally
        {
            CloseHandle(h);
        }
    }

    internal static string ToLongPath(string path)
    {
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
            return path;
        return path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
    }

    internal static string StripLongPrefix(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            return @"\\" + path[8..];
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
            return path[4..];
        return path;
    }

    private static string? GetFinalPath(IntPtr h)
    {
        var sb = new StringBuilder(512);
        uint len = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
        if (len == 0)
            return null;
        if (len >= sb.Capacity)
        {
            sb = new StringBuilder((int)len + 1);
            len = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
            if (len == 0 || len >= sb.Capacity)
                return null;
        }
        return sb.ToString();
    }

    private enum QueryStatus { Done, TimedOut }

    /// <summary>
    /// Tutamaç adlarını ayrı bir iş parçacığında sorgular. Bazı tutamaçlarda (ör. bekleyen okuması olan senkron
    /// dosyalar) sorgu süresiz bloklanabilir; zaman aşımında G/Ç iptal edilir, olmazsa iş parçacığı terk edilir.
    /// </summary>
    private sealed class QueryWorker : IDisposable
    {
        private readonly Thread _thread;
        private readonly AutoResetEvent _go = new(false);
        private readonly AutoResetEvent _done = new(false);
        private readonly ManualResetEventSlim _started = new(false);
        private IntPtr _nativeThread;
        private IntPtr _handle;
        private string? _result;
        private volatile bool _stop;

        public QueryWorker()
        {
            _thread = new Thread(Run) { IsBackground = true, Name = "KilitBul handle query" };
            _thread.Start();
            _started.Wait();
        }

        private void Run()
        {
            _nativeThread = OpenThread(0x0001 /* THREAD_TERMINATE: CancelSynchronousIo için */, false, GetCurrentThreadId());
            _started.Set();
            while (true)
            {
                _go.WaitOne();
                if (_stop)
                    break;
                string? r = null;
                try
                {
                    if (GetFileType(_handle) == FileTypeDisk)
                        r = GetFinalPath(_handle);
                }
                catch
                {
                    r = null;
                }
                _result = r;
                _done.Set();
            }
            if (_nativeThread != IntPtr.Zero)
                CloseHandle(_nativeThread);
        }

        public QueryStatus Query(IntPtr handle, TimeSpan timeout, out string? name)
        {
            _handle = handle;
            _result = null;
            _go.Set();
            if (_done.WaitOne(timeout))
            {
                name = _result;
                return QueryStatus.Done;
            }

            if (_nativeThread != IntPtr.Zero)
                CancelSynchronousIo(_nativeThread);
            if (_done.WaitOne(TimeSpan.FromMilliseconds(100)))
            {
                name = _result;
                return QueryStatus.Done;
            }
            name = null;
            return QueryStatus.TimedOut; // iş parçacığı terk edilir (arka plan iş parçacığı; çıkışı engellemez)
        }

        public void Dispose()
        {
            _stop = true;
            _go.Set();
        }
    }

    [DllImport("ntdll.dll")]
    private static extern uint NtQuerySystemInformation(int infoClass, IntPtr info, int infoLength, out int returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenThread(uint access, bool inherit, uint tid);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DuplicateHandle(IntPtr sourceProcess, IntPtr sourceHandle, IntPtr targetProcess,
        out IntPtr targetHandle, uint access, bool inherit, uint options);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll")]
    private static extern uint GetFileType(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CancelSynchronousIo(IntPtr thread);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(IntPtr handle, StringBuilder path, uint length, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition,
        uint flags, IntPtr template);
}
