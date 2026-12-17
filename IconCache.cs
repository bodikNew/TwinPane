using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TwinPane;

/// <summary>
/// Значки файлів із оболонки Windows. Значок за розширенням береться без звернення до файлу
/// (SHGFI_USEFILEATTRIBUTES), тому швидкий навіть на мережевих дисках; власні значки мають лише
/// .exe, .lnk, .ico, .scr, .cur. Усе кешується; користуватися слід у UI-потоці.
/// </summary>
public static class IconCache
{
    const uint SHGFI_ICON = 0x100;
    const uint SHGFI_SMALLICON = 0x1;
    const uint SHGFI_USEFILEATTRIBUTES = 0x10;
    const uint FILE_ATTRIBUTE_DIRECTORY = 0x10;
    const uint FILE_ATTRIBUTE_NORMAL = 0x80;
    const uint SHGSI_ICON = 0x100;
    const uint SHGSI_SMALLICON = 0x1;

    // SHSTOCKICONID
    const uint SIID_DRIVEREMOVE = 7;
    const uint SIID_DRIVEFIXED = 8;
    const uint SIID_DRIVENET = 9;
    const uint SIID_DRIVECD = 11;
    const uint SIID_DRIVERAM = 12;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHSTOCKICONINFO
    {
        public uint cbSize;
        public IntPtr hIcon;
        public int iSysImageIndex;
        public int iIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szPath;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes, ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

    [DllImport("shell32.dll")]
    static extern int SHGetStockIconInfo(uint siid, uint uFlags, ref SHSTOCKICONINFO psii);

    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr hIcon);

    static readonly HashSet<string> PerFileExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".lnk", ".ico", ".scr", ".cur"
    };

    static readonly Dictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Значок елемента списку: диск, каталог (і «..»), або файл за розширенням.</summary>
    public static ImageSource? GetIcon(FileItem item)
    {
        if (item.IsDrive) return ForDrive(item.FullPath);
        if (item.IsDir || item.IsUp) return ForFolder();

        string ext = Path.GetExtension(item.Name);
        // власні значки є лише в «справжніх» файлів на диску (не всередині архіву)
        if (item.EntryName == null && PerFileExtensions.Contains(ext))
            return ForFile(item.FullPath) ?? ForExtension(ext);
        return ForExtension(ext);
    }

    public static ImageSource? ForFolder() =>
        Cached("\\folder", () => FromShell("folder", FILE_ATTRIBUTE_DIRECTORY,
                                          SHGFI_ICON | SHGFI_SMALLICON | SHGFI_USEFILEATTRIBUTES));

    /// <summary>Значок типу файлу за розширенням (з крапкою або без неї; порожнє — файл без розширення).</summary>
    public static ImageSource? ForExtension(string ext)
    {
        ext = ext.Length > 0 && ext[0] != '.' ? "." + ext : ext;
        return Cached("ext:" + ext.ToLowerInvariant(), () =>
            FromShell("file" + ext, FILE_ATTRIBUTE_NORMAL, SHGFI_ICON | SHGFI_SMALLICON | SHGFI_USEFILEATTRIBUTES));
    }

    /// <summary>Власний значок файлу (для .exe, .lnk тощо): потребує читання файлу.</summary>
    public static ImageSource? ForFile(string path) =>
        Cached("file:" + path, () => FromShell(path, 0, SHGFI_ICON | SHGFI_SMALLICON));

    /// <summary>Значок диска за його типом (стандартні значки оболонки, без звернення до самого диска).</summary>
    public static ImageSource? ForDrive(string root)
    {
        DriveType type;
        try { type = new DriveInfo(root).DriveType; }
        catch { return ForFolder(); }

        uint id = type switch
        {
            DriveType.Removable => SIID_DRIVEREMOVE,
            DriveType.Network => SIID_DRIVENET,
            DriveType.CDRom => SIID_DRIVECD,
            DriveType.Ram => SIID_DRIVERAM,
            _ => SIID_DRIVEFIXED
        };
        return Cached("drive:" + id, () => FromStock(id)) ?? ForFolder();
    }

    static ImageSource? Cached(string key, Func<ImageSource?> create)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(key, out var hit)) return hit;
            if (Cache.Count > 4000) Cache.Clear();   // не даємо кешу рости безмежно (значки exe — по одному на файл)
        }

        var icon = create();
        lock (Cache) Cache[key] = icon;
        return icon;
    }

    static ImageSource? FromShell(string path, uint attributes, uint flags)
    {
        try
        {
            var info = new SHFILEINFO();
            var result = SHGetFileInfo(path, attributes, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), flags);
            if (result == IntPtr.Zero || info.hIcon == IntPtr.Zero) return null;
            return FromHIcon(info.hIcon);
        }
        catch { return null; }
    }

    static ImageSource? FromStock(uint id)
    {
        try
        {
            var info = new SHSTOCKICONINFO { cbSize = (uint)Marshal.SizeOf<SHSTOCKICONINFO>() };
            if (SHGetStockIconInfo(id, SHGSI_ICON | SHGSI_SMALLICON, ref info) != 0 || info.hIcon == IntPtr.Zero) return null;
            return FromHIcon(info.hIcon);
        }
        catch { return null; }
    }

    static ImageSource? FromHIcon(IntPtr handle)
    {
        try
        {
            var source = Imaging.CreateBitmapSourceFromHIcon(handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();   // заморожений значок можна безпечно ділити між елементами списку
            return source;
        }
        catch { return null; }
        finally { DestroyIcon(handle); }
    }
}
