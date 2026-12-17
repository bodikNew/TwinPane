using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace TwinPane;

/// <summary>Вміст шару переглядача (текст, hex, зображення). Це елемент керування, а не вікно.</summary>
public interface IViewerContent
{
    FrameworkElement Element { get; }

    /// <summary>Викликається, коли шар уже показано й виміряно: тут можна запускати завантаження й брати фокус.</summary>
    void Start();

    /// <summary>Обробляє клавішу. true — оброблено. Esc, F3 і F10 (закриття) шар обробляє сам.</summary>
    bool HandleKey(Key key, ModifierKeys modifiers);

    /// <summary>Вміст повідомляє нову назву (наприклад, при перемиканні зображення).</summary>
    event Action<string>? TitleChanged;

    /// <summary>Те, що повертається після закриття (останнє переглянуте зображення); null — нічого.</summary>
    string? LastPath { get; }
}

/// <summary>
/// Шар переглядача: лежить поверх панелей у тому самому вікні й займає всю їхню площу.
/// Замінює окремі діалогові вікна, тож немає ні порядку вікон, ні стрибків фокуса між вікнами.
/// </summary>
public sealed class ViewerLayer : Border
{
    readonly TextBlock _title = new() { Padding = new Thickness(6, 2, 6, 2), TextTrimming = TextTrimming.CharacterEllipsis };
    readonly Grid _body = new();
    IViewerContent? _current;
    TaskCompletionSource<string?>? _completion;

    public ViewerLayer()
    {
        Visibility = Visibility.Collapsed;
        Focusable = true;
        FocusVisualStyle = null;
        SetResourceReference(BackgroundProperty, "ViewBg");   // непрозорий фон: кліки не доходять до панелей

        var header = new Border { Child = _title };
        header.SetResourceReference(BackgroundProperty, "BarBg");
        _title.SetResourceReference(TextBlock.ForegroundProperty, "BarFg");

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_body, 1);
        root.Children.Add(header);
        root.Children.Add(_body);
        Child = root;
    }

    public bool IsOpen => _current != null;

    /// <summary>
    /// Показує вміст на всю площу шару. Завершується після закриття; результат — те, що повертає
    /// content.LastPath (наприклад, останнє переглянуте зображення).
    /// </summary>
    public Task<string?> ShowAsync(string title, IViewerContent content)
    {
        Close();

        _current = content;
        _completion = new TaskCompletionSource<string?>();
        _title.Text = title;
        content.TitleChanged += OnTitleChanged;

        _body.Children.Clear();
        _body.Children.Add(content.Element);
        Visibility = Visibility.Visible;

        // Start — після того, як елементи отримають розміри (потрібно, зокрема, для «вмістити у вікно»)
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (_current != content) return;
            Focus();
            content.Start();
        }));

        return _completion.Task;
    }

    public void Close()
    {
        if (_current == null) return;

        var content = _current;
        var completion = _completion;
        _current = null;
        _completion = null;

        content.TitleChanged -= OnTitleChanged;
        _body.Children.Clear();
        Visibility = Visibility.Collapsed;
        (content as IDisposable)?.Dispose();

        completion?.TrySetResult(content.LastPath);
    }

    /// <summary>Клавіші шару: Esc, F3 і F10 закривають, решту віддаємо вмісту.</summary>
    public bool HandleKey(Key key, ModifierKeys modifiers)
    {
        if (_current == null) return false;
        if (key is Key.Escape or Key.F3 or Key.F10)
        {
            Close();
            return true;
        }
        return _current.HandleKey(key, modifiers);
    }

    void OnTitleChanged(string title) => _title.Text = title;
}
