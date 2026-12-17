using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace TwinPane;

/// <summary>Текстовий переглядач: Unicode-текст, UTF-8, cp1251; для двійкових файлів — hex-дамп.</summary>
public sealed class TextViewContent : IViewerContent
{
    const int MaxViewBytes = 4 * 1024 * 1024;

    readonly TextBox _box;

    /// <summary>Заголовок: шлях (і позначка, якщо файл прочитано не повністю).</summary>
    public string Title { get; }

    /// <summary>Читає файл (до 4 МБ). Помилки читання передаються викликачеві винятком.</summary>
    public TextViewContent(string path)
    {
        byte[] data;
        bool truncated;
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            int n = (int)Math.Min(fs.Length, MaxViewBytes);
            truncated = fs.Length > MaxViewBytes;
            data = new byte[n];
            fs.ReadExactly(data);
        }

        Title = path + (truncated ? Loc.GetStringForKey("view.truncated") : "");

        _box = new TextBox
        {
            Text = Decode(data),
            IsReadOnly = true,
            FontFamily = new FontFamily(AppSettings.Current.FontFamily),
            FontSize = AppSettings.Current.FontSize,
            BorderThickness = new Thickness(0),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            TextWrapping = TextWrapping.NoWrap
        };
        _box.SetResourceReference(Control.BackgroundProperty, "ViewBg");
        _box.SetResourceReference(Control.ForegroundProperty, "ViewFg");
    }

    public FrameworkElement Element => _box;
    public string? LastPath => null;

    // назва не змінюється, але інтерфейс вимагає подію
    public event Action<string>? TitleChanged { add { } remove { } }

    public void Start() => _box.Focus();

    // прокрутку й копіювання тексту виконує сам TextBox
    public bool HandleKey(Key key, ModifierKeys modifiers) => false;

    /// <summary>
    /// Визначає кодування: BOM UTF-16 / UTF-8, наявність нульових байтів у перших 8 КБ означає двійковий файл
    /// (тоді hex-дамп перших 64 КБ), інакше суворий UTF-8 з відкатом на windows-1251.
    /// </summary>
    public static string Decode(byte[] data)
    {
        if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE) return Encoding.Unicode.GetString(data, 2, data.Length - 2);
        if (data.Length >= 2 && data[0] == 0xFE && data[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2);
        if (data.Take(8192).Contains((byte)0)) return HexDump(data.Take(64 * 1024).ToArray());

        int skip = data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF ? 3 : 0;
        try { return new UTF8Encoding(false, true).GetString(data, skip, data.Length - skip); }
        catch (DecoderFallbackException) { return Encoding.GetEncoding(1251).GetString(data); }
    }

    public static string HexDump(byte[] d)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < d.Length; i += 16)
        {
            sb.Append(i.ToString("X8")).Append("  ");
            for (int j = 0; j < 16; j++)
                sb.Append(i + j < d.Length ? d[i + j].ToString("X2") + " " : "   ");
            sb.Append(' ');
            for (int j = 0; j < 16 && i + j < d.Length; j++)
            {
                char c = (char)d[i + j];
                sb.Append(c >= 32 && c < 127 ? c : '.');
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }
}
