using System.ComponentModel;

namespace TwinPane;

public class FileItem : INotifyPropertyChanged
{
    public string Name { get; init; } = "";
    public string Ext { get; init; } = "";
    public string FullPath { get; init; } = "";
    public bool IsDir { get; init; }
    public bool IsUp { get; init; }
    public bool IsDrive { get; init; }
    public bool IsHidden { get; init; }
    public long Size { get; init; }
    public DateTime Modified { get; init; }

    /// <summary>Ім'я запису всередині ZIP (через '/'); null для елементів файлової системи.</summary>
    public string? EntryName { get; init; }

    static readonly HashSet<string> ExecutableExts = new(StringComparer.OrdinalIgnoreCase) { "exe", "bat", "cmd" };

    static readonly HashSet<string> ArchiveExts = new(StringComparer.OrdinalIgnoreCase)
    {
        "zip", "7z", "rar", "tar", "gz", "tgz", "bz2", "tbz2", "xz", "txz", "zst", "cab", "arj", "lzh", "lzma", "z"
    };

    /// <summary>Розширення (без крапки) програм і скриптів, які в списку виділяються кольором ExecFg.</summary>
    public static bool IsExecutableExt(string ext) => ExecutableExts.Contains(ext);

    /// <summary>Розширення (без крапки) архівів, які в списку виділяються кольором ArchiveFg.</summary>
    public static bool IsArchiveExt(string ext) => ArchiveExts.Contains(ext);

    /// <summary>Файл .exe, .bat або .cmd.</summary>
    public bool IsExecutable => !IsDir && IsExecutableExt(Ext);

    /// <summary>Файл-архів (zip, 7z, rar, tar, gz тощо); панель відкриває як каталог лише zip, 7z і rar.</summary>
    public bool IsArchive => !IsDir && IsArchiveExt(Ext);

    /// <summary>Не ".." і не диск — тобто з елементом можна щось робити.</summary>
    public bool IsReal => !IsUp && !IsDrive;

    bool _marked;
    public bool IsMarked
    {
        get => _marked;
        set
        {
            if (_marked == value) return;
            _marked = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsMarked)));
        }
    }

    long? _dirSize;

    /// <summary>Підрахований розмір каталогу (F3 на каталозі); null — ще не рахували.</summary>
    public long? DirSize
    {
        get => _dirSize;
        set
        {
            if (_dirSize == value) return;
            _dirSize = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SizeText)));
        }
    }

    public string SizeText =>
        (IsUp ? "" :
         (IsDir && !IsDrive) ? (DirSize.HasValue ? DirSize.Value.ToString("N0") : Loc.GetStringForKey("list.dir")) :
         Size.ToString("N0")).PadLeft(14);

    /// <summary>Значок для колонки «Ім'я»; null, якщо значки вимкнено в опціях.</summary>
    public System.Windows.Media.ImageSource? Icon =>
        AppSettings.Current.ShowIcons ? IconCache.GetIcon(this) : null;

    public string DateText =>
        (IsUp || IsDrive) ? "" : Modified.ToString("dd.MM.yy HH:mm");

    /// <summary>Перечитати тексти, що залежать від мови (після її зміни).</summary>
    public void RefreshText()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SizeText)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DateText)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
