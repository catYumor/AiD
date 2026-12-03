using System.Diagnostics;
using System.Runtime.InteropServices;

namespace EsportsDirector.Diagnostics;

/// <summary>
/// 打印"我这个进程到底是谁"：会话、完整性级别、令牌标记、是否在作业对象里、父进程。
///
/// 用途：排查"同一个 exe，用户双击能用、被别的程序拉起来就不能用"这类问题。
/// 屏幕捕捉（WGC）对调用方的身份/上下文敏感，光看 HRESULT 猜不出来，必须把进程自述打出来。
/// </summary>
public static class EnvironmentProbe
{
    /// <summary>进程完整性级别。低于 Medium 的进程会被 Windows 拒绝屏幕捕捉。</summary>
    public enum IntegrityLevel
    {
        Unknown = -1,
        Untrusted = 0,
        Low = 1,
        Medium = 2,
        High = 3,
        System = 4,
        Protected = 5,
    }

    private const uint TokenQuery = 0x0008;
    private const uint ProcessQueryLimitedInformation = 0x1000;

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int infoClass, IntPtr buffer, int length, out int returned);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool IsProcessInJob(IntPtr process, IntPtr job, out bool result);

    /// <summary>
    /// 本进程的完整性级别。
    ///
    /// 为什么这个必须查：Windows 执行一个带强制完整性标签的文件时，会把进程的完整性
    /// **压到不高于该文件的标签**。DSH 的 Windows 沙箱给工作区目录打了 Low 标签，
    /// 于是工作区里编译出来的 exe 一律以 Low 运行 —— 而 Low 完整性进程会被
    /// Windows.Graphics.Capture 的代理直接拒绝（E_ACCESSDENIED），
    /// 表现为"同一份代码，挪出工作区就能用 WGC"。
    /// </summary>
    public static IntegrityLevel CurrentIntegrity
    {
        get
        {
            try
            {
                return ReadIntegrity(Process.GetCurrentProcess().Handle);
            }
            catch
            {
                return IntegrityLevel.Unknown;
            }
        }
    }

    public static bool IsBelowMedium
        => CurrentIntegrity is IntegrityLevel.Untrusted or IntegrityLevel.Low;

    /// <summary>给用户的一句话解释 + 可复制的修法。</summary>
    public static string LowIntegrityWarning =>
        "当前进程的完整性级别低于 Medium（通常是所在目录带 Low 强制完整性标签，Windows 会把进程压到该级别）。" +
        "Windows 会拒绝这类进程使用 Windows.Graphics.Capture，窗口捕捉已自动回退到 BitBlt。\n" +
        "解决办法二选一：\n" +
        "  1) 把程序拷贝到不带该标签的目录（例如 %USERPROFILE%\\AiD）再运行；\n" +
        "  2) 清除目录标签：icacls \"<程序目录>\" /setintegritylevel (OI)(CI)Medium /T";

    public static string IntegrityName(IntegrityLevel level) => level switch
    {
        IntegrityLevel.Untrusted => "Untrusted",
        IntegrityLevel.Low => "Low",
        IntegrityLevel.Medium => "Medium",
        IntegrityLevel.High => "High",
        IntegrityLevel.System => "System",
        IntegrityLevel.Protected => "Protected",
        _ => "Unknown",
    };

    public static string Describe()
    {
        var process = Process.GetCurrentProcess();
        string parent = "未知";
        try
        {
            parent = ParentProcessName(process.Id);
        }
        catch
        {
            // 拿不到就算了
        }

        return $"pid={process.Id} 会话={process.SessionId} 用户={Environment.UserName} 父进程={parent} | {DescribeTokenOf(process.Handle)}";
    }

    private static int ReadInt(IntPtr token, int infoClass)
    {
        IntPtr buffer = Marshal.AllocHGlobal(4);
        try
        {
            return GetTokenInformation(token, infoClass, buffer, 4, out _) ? Marshal.ReadInt32(buffer) : -999;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static string DescribeTokenOf(IntPtr processHandle)
    {
        if (!OpenProcessToken(processHandle, TokenQuery, out IntPtr token)) return "打不开令牌";
        try
        {
            bool appContainer = ReadInt(token, 29) == 1;      // TokenIsAppContainer
            bool hasRestrictions = ReadInt(token, 21) == 1;    // TokenHasRestrictions
            int elevation = ReadInt(token, 18);                // TokenElevationType
            string integrity = IntegrityName(ReadIntegrityFromToken(token));
            bool inJob = IsProcessInJob(processHandle, IntPtr.Zero, out bool job) && job;

            return $"AppContainer={appContainer} HasRestrictions={hasRestrictions} 完整性={integrity} " +
                   $"ElevationType={elevation} 在作业对象={inJob}";
        }
        finally
        {
            CloseHandle(token);
        }
    }

    private static IntegrityLevel ReadIntegrity(IntPtr processHandle)
    {
        if (!OpenProcessToken(processHandle, TokenQuery, out IntPtr token)) return IntegrityLevel.Unknown;
        try
        {
            return ReadIntegrityFromToken(token);
        }
        finally
        {
            CloseHandle(token);
        }
    }

    private static IntegrityLevel ReadIntegrityFromToken(IntPtr token)
    {
        GetTokenInformation(token, 25, IntPtr.Zero, 0, out int size);
        if (size <= 0) return IntegrityLevel.Unknown;

        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (!GetTokenInformation(token, 25, buffer, size, out _)) return IntegrityLevel.Unknown;
            IntPtr sid = Marshal.ReadIntPtr(buffer);
            // SID 布局：Revision(1) SubAuthorityCount(1) IdentifierAuthority(6) SubAuthority[](4*n)
            // 完整性级别存在最后一个子权威里，级别 = RID >> 12（0x1000=Low, 0x2000=Medium, 0x3000=High）
            int subAuthorityCount = Marshal.ReadByte(sid, 1);
            int rid = Marshal.ReadInt32(sid, 8 + (subAuthorityCount - 1) * 4);
            int level = rid >> 12;
            return level is >= 0 and <= 5 ? (IntegrityLevel)level : IntegrityLevel.Unknown;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>父进程名：靠 CreateToolhelp32Snapshot 找 pid 对应的父 pid，再取名字。</summary>
    private static string ParentProcessName(int pid)
    {
        int parentPid = 0;
        IntPtr snapshot = CreateToolhelp32Snapshot(0x00000002, 0);
        if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1)) return "未知";

        try
        {
            var entry = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
            if (Process32First(snapshot, ref entry))
            {
                do
                {
                    if (entry.th32ProcessID == (uint)pid)
                    {
                        parentPid = (int)entry.th32ParentProcessID;
                        break;
                    }

                    entry.dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>();
                }
                while (Process32Next(snapshot, ref entry));
            }
        }
        finally
        {
            CloseHandle(snapshot);
        }

        if (parentPid == 0) return "无";

        try
        {
            using var parent = Process.GetProcessById(parentPid);
            return $"{parent.ProcessName}({parentPid})";
        }
        catch
        {
            return $"pid:{parentPid}（已退出）";
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32First(IntPtr snapshot, ref PROCESSENTRY32 entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32Next(IntPtr snapshot, ref PROCESSENTRY32 entry);
}
