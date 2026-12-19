using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace TwinPane;

/// <summary>
/// Заголовок колонки списку: текст і стан сортування. Шаблон заголовка (FilePanel.xaml) за цим станом малює біля колонки,
/// за якою відсортовано список, стрілку напряму: ▲ за зростанням, ▼ за спаданням (кольором тексту заголовка).
/// </summary>
public sealed class ColumnHeader : INotifyPropertyChanged
{
    string _text = "";
    bool _isSorted;
    bool _isDescending;
    double _arrowSize = 8;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Text
    {
        get => _text;
        set => Set(ref _text, value);
    }

    /// <summary>Список відсортовано за цією колонкою.</summary>
    public bool IsSorted
    {
        get => _isSorted;
        private set
        {
            if (!Set(ref _isSorted, value)) return;
            Raise(nameof(IsAscending));
            Raise(nameof(IsDescending));
        }
    }

    /// <summary>Сортування за зростанням (стрілка ▲).</summary>
    public bool IsAscending => _isSorted && !_isDescending;

    /// <summary>Сортування за спаданням (стрілка ▼).</summary>
    public bool IsDescending => _isSorted && _isDescending;

    /// <summary>Ширина стрілки в пікселях; залежить від розміру шрифта.</summary>
    public double ArrowSize
    {
        get => _arrowSize;
        set => Set(ref _arrowSize, value);
    }

    /// <summary>Задає, чи відсортовано за цією колонкою, і в який бік.</summary>
    public void SetSort(bool isSorted, bool descending)
    {
        if (_isDescending != descending)
        {
            _isDescending = descending;
            Raise(nameof(IsAscending));
            Raise(nameof(IsDescending));
        }
        IsSorted = isSorted;
    }

    bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }

    void Raise(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
