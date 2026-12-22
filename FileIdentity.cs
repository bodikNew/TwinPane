using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace TwinPane;

/// <summary>
/// Чи ведуть два шляхи до того самого файлу або каталогу. Порівняння тексту шляхів цього не бачить
/// (junction, symlink, subst, мережевий псевдонім), тому питаємо у файлової системи номер тому й номер файлу.
/// </summary>
public static class FileIdentity
{
    /// <summary>false також тоді, коли котрогось шляху немає або система не повідомляє номер файлу.</summary>
    public static bool Same(string a, string b) => Read(a) is { } x && Read(b) is { } y && x == y;

    /// <summary>Чи path — це folder або лежить усередині нього. Частини path, яких ще немає, пропускаються.</summary>
    public static bool IsSameOrInside(string path, string folder)
    {
        if (Read(folder) is not { } target) return false;
        for (string? p = Path.GetFullPath(path); p != null; p = Path.GetDirectoryName(p))
            if (Read(p) == target) return true;
        return false;
    }

    static (uint Volume, ulong Index)? Read(string path)
    {
        // доступ 0 — лише відомості; BackupSemantics потрібен, щоб відкрити каталог. Посилання розкриваються.
        using var handle = CreateFileW(path, 0, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero,
                                       FileMode.Open, BackupSemantics, IntPtr.Zero);
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info)) return null;

        ulong index = ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow;
        return index == 0 ? null : (info.VolumeSerialNumber, index);
    }

    const uint BackupSemantics = 0x02000000;

    [StructLayout(LayoutKind.Sequential)]
    struct FileInformation
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
        public uint VolumeSerialNumber, SizeHigh, SizeLow, Links, FileIndexHigh, FileIndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, FileShare share, IntPtr security,
                                             FileMode creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation info);
}
