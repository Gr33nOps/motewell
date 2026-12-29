using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Motewell.Core;

/// <summary>A process as Windows identifies it. Ids are reused, so the start time belongs to the identity.</summary>
public readonly record struct ProcessKey(int Id, long StartTime);

public sealed record ProcessSample(ProcessKey Key, string Name, int SessionId, long PrivateWorkingSet, long CpuTicks, int ParentId = 0);

public readonly record struct MemoryStatus(long TotalBytes, long AvailableBytes)
{
    public long UsedBytes => TotalBytes - AvailableBytes;
    public double UsedPercent => TotalBytes > 0 ? 100.0 * UsedBytes / TotalBytes : 0;
}

public sealed record PageFile(string Drive, long TotalBytes, long UsedBytes);

/// <summary>Windows calls for reading and adjusting running processes and memory.</summary>
[SupportedOSPlatform("windows")]
internal static class ProcessNative
{
    internal const uint QueryLimited = 0x1000, SetQuota = 0x0100, SetInformation = 0x0200, Terminate = 0x0001, Synchronize = 0x00100000;
    internal const uint NormalPriority = 0x20, BelowNormalPriority = 0x4000;

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length, Load;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile, TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottling { public uint Version, ControlMask, StateMask; }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct TokenPrivilege { public uint Count; public long Luid; public uint Attributes; }

    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(int infoClass, IntPtr buffer, int size, out int needed);

    [DllImport("ntdll.dll")]
    private static extern int NtSetSystemInformation(int infoClass, ref int command, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetSystemFileCacheSize(IntPtr minimum, IntPtr maximum, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int id);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long created, out long exited, out long kernel, out long user);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, StringBuilder path, ref int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool K32EmptyWorkingSet(SafeProcessHandle process);

    [DllImport("kernel32.dll")]
    private static extern uint GetPriorityClass(SafeProcessHandle process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetPriorityClass(SafeProcessHandle process, uint priority);

    [DllImport("kernel32.dll")]
    private static extern bool SetProcessInformation(SafeProcessHandle process, int infoClass, ref PowerThrottling info, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(SafeProcessHandle process, uint exitCode);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool LookupPrivilegeValueW(string? system, string name, out long luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(SafeAccessTokenHandle token, bool disableAll, ref TokenPrivilege state, int size, IntPtr previous, IntPtr needed);

    private delegate bool WindowCallback(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(WindowCallback callback, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLengthW(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, uint command);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out int processId);

    [DllImport("user32.dll")]
    private static extern bool PostMessageW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);

    // ---- Reading

    public static MemoryStatus ReadMemory()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        return GlobalMemoryStatusEx(ref status) ? new MemoryStatus((long)status.TotalPhysical, (long)status.AvailablePhysical) : default;
    }

    /// <summary>Busy and total processor time since Windows started, summed over all cores.</summary>
    public static (long Busy, long Total) ReadCpuTimes()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user)) return default;
        return (kernel + user - idle, kernel + user); // kernel time includes idle time
    }

    /// <summary>All processes in one call. It needs no access to each process, so protected ones are counted too.</summary>
    public static List<ProcessSample> ReadProcesses()
    {
        const int processInformation = 5, lengthMismatch = unchecked((int)0xC0000004);
        int size = 1 << 20;
        for (int attempt = 0; attempt < 6; attempt++)
        {
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                int status = NtQuerySystemInformation(processInformation, buffer, size, out int needed);
                if (status == lengthMismatch)
                {
                    size = Math.Max(needed, size) + (1 << 17); // more may start before the next try
                    continue;
                }
                return status == 0 ? ParseProcesses(buffer) : [];
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        return [];
    }

    private static List<ProcessSample> ParseProcesses(IntPtr entry)
    {
        // SYSTEM_PROCESS_INFORMATION on 64-bit Windows, the only kind Motewell supports.
        var processes = new List<ProcessSample>(256);
        while (true)
        {
            int id = (int)Marshal.ReadInt64(entry, 80);
            int nameBytes = (ushort)Marshal.ReadInt16(entry, 56);
            var namePointer = Marshal.ReadIntPtr(entry, 64);
            if (id != 0) // 0 is the idle time
            {
                processes.Add(new ProcessSample(
                    new ProcessKey(id, Marshal.ReadInt64(entry, 32)),
                    namePointer == IntPtr.Zero ? string.Empty : Marshal.PtrToStringUni(namePointer, nameBytes / 2),
                    Marshal.ReadInt32(entry, 100),
                    Marshal.ReadInt64(entry, 8),
                    Marshal.ReadInt64(entry, 40) + Marshal.ReadInt64(entry, 48)));
            }
            int next = Marshal.ReadInt32(entry);
            if (next == 0) return processes;
            entry += next;
        }
    }

    /// <summary>The page files as they are now, with the drive each is on.</summary>
    public static List<PageFile> ReadPageFiles()
    {
        const int pageFileInformation = 18, size = 1 << 16;
        var files = new List<PageFile>();
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (NtQuerySystemInformation(pageFileInformation, buffer, size, out int length) != 0 || length == 0) return files;
            for (var entry = buffer; ;)
            {
                long pages = (uint)Marshal.ReadInt32(entry, 4), used = (uint)Marshal.ReadInt32(entry, 8);
                var name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(entry, 24), (ushort)Marshal.ReadInt16(entry, 16) / 2); // \??\C:\pagefile.sys
                int colon = name.IndexOf(':');
                if (colon > 0) files.Add(new PageFile(name.Substring(colon - 1, 2), pages * Environment.SystemPageSize, used * Environment.SystemPageSize));
                int next = Marshal.ReadInt32(entry);
                if (next == 0) return files;
                entry += next;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public static string? GetPath(ProcessKey key)
    {
        using var process = Open(key, QueryLimited);
        if (process is null) return null;
        var path = new StringBuilder(1024);
        int length = path.Capacity;
        return QueryFullProcessImageNameW(process, 0, path, ref length) ? path.ToString() : null;
    }

    /// <summary>Opens the process only if it is still the one that was sampled.</summary>
    private static SafeProcessHandle? Open(ProcessKey key, uint access)
    {
        var process = OpenProcess(access | QueryLimited, false, key.Id);
        if (!process.IsInvalid && GetProcessTimes(process, out var created, out _, out _, out _) && created == key.StartTime) return process;
        process.Dispose();
        return null;
    }

    // ---- Windows of a process

    private static bool IsAppWindow(IntPtr window)
    {
        const int cloaked = 14;
        const uint owner = 4;
        return IsWindowVisible(window) && GetWindowTextLengthW(window) > 0 && GetWindow(window, owner) == IntPtr.Zero
            && !(DwmGetWindowAttribute(window, cloaked, out int hidden, sizeof(int)) == 0 && hidden != 0);
    }

    /// <summary>Visible app windows with their process, front to back.</summary>
    public static List<(IntPtr Window, int ProcessId)> ReadWindows()
    {
        var windows = new List<(IntPtr, int)>();
        EnumWindows((window, parameter) =>
        {
            if (IsAppWindow(window))
            {
                _ = GetWindowThreadProcessId(window, out int id);
                windows.Add((window, id));
            }
            return true;
        }, IntPtr.Zero);
        return windows;
    }

    /// <summary>The same as clicking a window's X: the app may still ask to save, or refuse.</summary>
    public static bool AskToClose(IntPtr window) => PostMessageW(window, 0x0010, IntPtr.Zero, IntPtr.Zero);

    // ---- Changing

    public static bool Trim(ProcessKey key)
    {
        using var process = Open(key, SetQuota);
        return process is not null && K32EmptyWorkingSet(process);
    }

    public static bool End(ProcessKey key)
    {
        using var process = Open(key, Terminate | Synchronize);
        return process is not null && TerminateProcess(process, 1) && WaitForSingleObject(process, 3000) == 0;
    }

    /// <summary>Returns the previous priority, or null when it could not be changed.</summary>
    public static uint? SetPriority(ProcessKey key, uint priority)
    {
        using var process = Open(key, SetInformation);
        if (process is null) return null;
        uint before = GetPriorityClass(process);
        if (before == 0 || !SetPriorityClass(process, priority)) return null;

        // Also asks Windows to favour efficient cores and clock speeds. Older versions ignore it.
        const int powerThrottling = 4;
        const uint executionSpeed = 1;
        bool slow = priority == BelowNormalPriority;
        var info = new PowerThrottling { Version = 1, ControlMask = slow ? executionSpeed : 0, StateMask = slow ? executionSpeed : 0 };
        _ = SetProcessInformation(process, powerThrottling, ref info, Marshal.SizeOf<PowerThrottling>());
        return before;
    }

    public static uint GetPriority(ProcessKey key)
    {
        using var process = Open(key, QueryLimited);
        return process is null ? 0 : GetPriorityClass(process);
    }

    // ---- System-wide memory lists, administrators only

    private static bool EnablePrivilege(string name)
    {
        const uint enabled = 2;
        using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query | TokenAccessLevels.AdjustPrivileges);
        if (!LookupPrivilegeValueW(null, name, out var luid)) return false;
        var state = new TokenPrivilege { Count = 1, Luid = luid, Attributes = enabled };
        // Succeeds even when the account lacks the privilege; the error code tells.
        return AdjustTokenPrivileges(identity.AccessToken, false, ref state, 0, IntPtr.Zero, IntPtr.Zero) && Marshal.GetLastWin32Error() == 0;
    }

    private static bool MemoryListCommand(int command) =>
        EnablePrivilege("SeProfileSingleProcessPrivilege") && NtSetSystemInformation(80, ref command, sizeof(int)) == 0;

    /// <summary>Writes changed pages to disk, after which Windows can hand them out.</summary>
    public static bool WriteModifiedPages() => MemoryListCommand(3);

    /// <summary>Drops the copies of files Windows keeps in unused memory.</summary>
    public static bool ClearFileCache() =>
        EnablePrivilege("SeIncreaseQuotaPrivilege") && SetSystemFileCacheSize(-1, -1, 0) && WriteModifiedPages() && MemoryListCommand(4);
}
