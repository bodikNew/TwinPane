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

    public string SizeText =>
        (IsUp ? "" : (IsDir && !IsDrive) ? Loc.GetStringForKey("list.dir") : Size.ToString("N0")).PadLeft(14);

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
