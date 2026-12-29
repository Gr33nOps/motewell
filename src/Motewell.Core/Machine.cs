namespace Motewell.Core;

/// <summary>What cleaning needs to know from the system, whichever system that is.</summary>
public static class Machine
{
    /// <summary>The path a folder really has on disk, or null when it cannot be opened.</summary>
    public static string? GetFinalPath(string path) =>
        OperatingSystem.IsWindows() ? WindowsNative.GetFinalPath(path) : LinuxNative.GetFinalPath(path);

    public static bool IsAdministrator() =>
        OperatingSystem.IsWindows() ? WindowsNative.IsAdministrator() : LinuxNative.IsRoot;

    public static List<DriveSpaceInfo> GetFixedDrives() =>
        OperatingSystem.IsWindows() ? WindowsNative.GetFixedDrives() : LinuxNative.GetFixedDrives();

    public static (long Bytes, int Items) QueryTrash() =>
        OperatingSystem.IsWindows() ? WindowsNative.QueryRecycleBin() : LinuxNative.QueryTrash(LinuxNative.TrashFolder);

    public static bool EmptyTrash() =>
        OperatingSystem.IsWindows() ? WindowsNative.EmptyRecycleBin() : LinuxNative.EmptyTrash(LinuxNative.TrashFolder);

    public static MemoryStatus ReadMemory() =>
        OperatingSystem.IsWindows() ? ProcessNative.ReadMemory() : LinuxNative.ReadMemory();

    public static (long Busy, long Total) ReadCpuTimes() =>
        OperatingSystem.IsWindows() ? ProcessNative.ReadCpuTimes() : LinuxProcesses.ReadCpuTimes();

    internal static List<ProcessSample> ReadProcesses() =>
        OperatingSystem.IsWindows() ? ProcessNative.ReadProcesses() : LinuxProcesses.ReadProcesses();

    public static bool OpenFolder(string path)
    {
        if (OperatingSystem.IsWindows()) return WindowsNative.OpenInExplorer(path);
        if (path.StartsWith('/') && !Directory.Exists(path)) return false;
        try
        {
            using var opener = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("xdg-open") { ArgumentList = { path } });
            return opener is not null;
        }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    /// <summary>Rules and names are written with "\". Linux needs "/".</summary>
    internal static string Local(string relativePath) => OperatingSystem.IsWindows() ? relativePath : relativePath.Replace('\\', '/');
}
