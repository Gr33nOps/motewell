using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Motewell.Core;

[SupportedOSPlatform("windows")]
public static partial class WindowsNative
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBinW(string? rootPath, [In, Out] byte[] info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBinW(IntPtr hwnd, string? rootPath, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint size, uint flags);

    /// <summary>The path a folder really has on disk, or null when it cannot be opened.</summary>
    public static string? GetFinalPath(string path)
    {
        const uint shareAll = 7, openExisting = 3, backupSemantics = 0x02000000;
        using var handle = CreateFileW(PathGuard.ToExtended(path), 0, shareAll, IntPtr.Zero, openExisting, backupSemantics, IntPtr.Zero);
        if (handle.IsInvalid) return null;

        var buffer = new StringBuilder(512);
        var length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        if (length >= buffer.Capacity)
        {
            buffer.Capacity = (int)length + 1;
            length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        }
        return length == 0 ? null : PathGuard.Normalize(buffer.ToString());
    }

    public static (long Bytes, int Items) QueryRecycleBin()
    {
        // SHQUERYRBINFO is byte-packed on 32-bit Windows only. On 64-bit there is padding after cbSize,
        // and a wrong size makes the call fail as if the bin were empty.
        int offset = IntPtr.Size == 8 ? 8 : 4;
        var info = new byte[offset + 16];
        BitConverter.TryWriteBytes(info, info.Length);
        if (SHQueryRecycleBinW(null, info) != 0) return (0, 0);
        return (Math.Max(0, BitConverter.ToInt64(info, offset)), (int)Math.Clamp(BitConverter.ToInt64(info, offset + 8), 0, int.MaxValue));
    }

    public static bool EmptyRecycleBin()
    {
        const uint noConfirmation = 1, noProgress = 2, noSound = 4;
        int hr = SHEmptyRecycleBinW(IntPtr.Zero, null, noConfirmation | noProgress | noSound);
        return hr == 0 || hr == unchecked((int)0x8000FFFF); // E_UNEXPECTED: already empty
    }

    public static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static bool RestartAsAdministrator()
    {
        if (Environment.ProcessPath is not { Length: > 0 } exe) return false;
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas" });
            return true;
        }
        catch
        {
            return false; // the prompt was declined
        }
    }

    public static List<DriveSpaceInfo> GetFixedDrives()
    {
        var drives = new List<DriveSpaceInfo>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
                drives.Add(new DriveSpaceInfo
                {
                    Name = drive.Name.TrimEnd('\\'),
                    Label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? "Local Disk" : drive.VolumeLabel,
                    TotalBytes = drive.TotalSize,
                    FreeBytes = drive.AvailableFreeSpace
                });
            }
            catch { /* locked by BitLocker, or removed meanwhile */ }
        }
        return drives;
    }

    public static bool OpenInExplorer(string folderOrShellName)
    {
        if (!folderOrShellName.StartsWith("shell:", StringComparison.Ordinal) && !Directory.Exists(folderOrShellName)) return false;
        try
        {
            using var _ = Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { folderOrShellName } });
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool CreateDesktopShortcut(out string shortcutPath, out string? error)
    {
        shortcutPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Motewell.lnk");
        if (Environment.ProcessPath is not { Length: > 0 } exe)
        {
            error = "Windows did not report where Motewell is installed.";
            return false;
        }
        return CreateShortcut(shortcutPath, exe, out error);
    }

    /// <summary>Uses the shell directly, so it also works where PowerShell is restricted and with non-Latin paths.</summary>
    public static bool CreateShortcut(string shortcutPath, string targetPath, out string? error)
    {
        try
        {
            Guid shellLink = new("00021401-0000-0000-C000-000000000046"), wanted = typeof(IShellLinkW).GUID;
            Marshal.ThrowExceptionForHR(CoCreateInstance(shellLink, IntPtr.Zero, InProcessServer, wanted, out var link));
            link.SetPath(targetPath);
            link.SetWorkingDirectory(Path.GetDirectoryName(targetPath) ?? string.Empty);
            link.SetDescription("Clean caches and temporary files");
            ((IPersistFile)link).Save(shortcutPath, true);
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private const uint InProcessServer = 1;

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid type, IntPtr outer, uint context, in Guid wanted, out IShellLinkW result);

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16), Guid("000214F9-0000-0000-C000-000000000046")]
    internal partial interface IShellLinkW
    {
        // Order is the COM vtable; unused members only hold their slot.
        void GetPath(IntPtr file, int size, IntPtr data, uint flags);
        void GetIDList(out IntPtr idList);
        void SetIDList(IntPtr idList);
        void GetDescription(IntPtr name, int size);
        void SetDescription(string name);
        void GetWorkingDirectory(IntPtr dir, int size);
        void SetWorkingDirectory(string dir);
        void GetArguments(IntPtr args, int size);
        void SetArguments(string args);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int showCmd);
        void SetShowCmd(int showCmd);
        void GetIconLocation(IntPtr iconPath, int size, out int icon);
        void SetIconLocation(string iconPath, int icon);
        void SetRelativePath(string path, uint reserved);
        void Resolve(IntPtr hwnd, uint flags);
        void SetPath(string file);
    }

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16), Guid("0000010B-0000-0000-C000-000000000046")]
    internal partial interface IPersistFile
    {
        void GetClassID(out Guid type);
        void IsDirty();
        void Load(string file, uint mode);
        void Save(string file, [MarshalAs(UnmanagedType.Bool)] bool remember);
    }
}
