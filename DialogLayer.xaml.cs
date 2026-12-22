using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace TwinPane;

/// <summary>
/// Кнопка діалогу. Result обчислюється в момент натискання, тож може читати поля діалогу (текст, пароль).
/// Closes = false: кнопка лише виконує дію й діалог не закриває (скасування в вікні прогресу).
/// </summary>
public sealed record DialogButton<T>(string Text, Func<T> Result, bool IsDefault = false, bool Closes = true);

/// <summary>Відкритий діалог: дає змінити заголовок і кнопки, закрити його з коду й дочекатися закриття.</summary>
public sealed class DialogHandle<T>
{
    readonly Action<T> _close;
    readonly Action<string> _setTitle;

    internal DialogHandle(Action<T> close, T initial, Action<string> setTitle)
    {
        _close = close;
        _setTitle = setTitle;
        Result = initial;
    }

    /// <summary>Елементи кнопок у порядку, в якому їх передано (щоб змінити підпис після зміни мови).</summary>
    public IReadOnlyList<Button> Buttons { get; internal set; } = Array.Empty<Button>();

    public bool IsClosed { get; private set; }

    /// <summary>Результат: значення натиснутої кнопки або «скасовано». Дійсний, коли діалог закрито.</summary>
    public T Result { get; private set; }

    public string Title { set => _setTitle(value); }

    /// <summary>Виникає один раз, коли діалог закрито (будь-яким способом).</summary>
    public event Action? Closed;

    public void Close(T value) => _close(value);

    internal void MarkClosed(T value)
    {
        if (IsClosed) return;
        IsClosed = true;
        Result = value;
        Closed?.Invoke();
    }

    /// <summary>Чекає закриття у вкладеному циклі повідомлень (як ShowDialog) і повертає результат.</summary>
    public T Wait()
    {
        if (IsClosed) return Result;
        var frame = new DispatcherFrame();
        Closed += () => frame.Continue = false;
        Dispatcher.PushFrame(frame);
        return Result;
    }
}

/// <summary>
/// Шар внутрішніх діалогів у головному вікні: затемнений підложок на все вікно й картка в кольорах схеми.
/// <see cref="Show{T}"/> чекає відповіді у вкладеному циклі повідомлень (як ShowDialog), тож виклик синхронний;
/// <see cref="Open{T}"/> лише показує діалог і повертає керування (вікно прогресу, поки йде операція).
/// Відкритих діалогів може бути кілька (стек): наприклад, запит пароля поверх вікна прогресу.
/// Esc скасовує верхній діалог, Enter натискає кнопку за замовчуванням (або ту, що має фокус); Tab не виходить за картку.
/// </summary>
public partial class DialogLayer : UserControl
{
    readonly DialogStack _stack = new();

    public DialogLayer()
    {
        InitializeComponent();
        PreviewKeyDown += OnPreviewKeyDown;
    }

    public bool IsOpen => !_stack.IsEmpty;

    /// <summary>Закриває всі відкриті діалоги (їхні виклики повертають значення «скасовано»).</summary>
    public void CancelAll() => _stack.CancelAll();

    /// <summary>Чи лежить елемент усередині цього шару (щоб головне вікно не блокувало клацання по діалогу).</summary>
    public bool Owns(DependencyObject? element)
    {
        while (element != null)
        {
            if (ReferenceEquals(element, this)) return true;
            element = element switch
            {
                Visual or System.Windows.Media.Media3D.Visual3D => VisualTreeHelper.GetParent(element),
                ContentElement ce => ContentOperations.GetParent(ce) ?? LogicalTreeHelper.GetParent(ce),
                _ => LogicalTreeHelper.GetParent(element)
            };
        }
        return false;
    }

    /// <summary>Показує діалог і чекає відповіді. Повертає результат натиснутої кнопки або cancelValue (Esc, CancelAll).</summary>
    public T Show<T>(string title, UIElement body, IReadOnlyList<DialogButton<T>> buttons, T cancelValue,
                     UIElement? focus = null, Action? onShown = null, double minWidth = 460) =>
        Open(title, body, buttons, cancelValue, focus, onShown, minWidth: minWidth).Wait();

    /// <summary>
    /// Показує діалог і повертає керування. focus — елемент, що отримає фокус на початку (за замовчуванням кнопка
    /// за замовчуванням); onShown викликається після виставлення фокуса; onEscape замінює закриття на Esc;
    /// onKey отримує інші клавіші діалогу (true — оброблено); fill розтягує картку на весь простір вікна (вікно пошуку).
    /// </summary>
    public DialogHandle<T> Open<T>(string title, UIElement body, IReadOnlyList<DialogButton<T>> buttons, T cancelValue,
                                   UIElement? focus = null, Action? onShown = null, Action? onEscape = null,
                                   Func<Key, bool>? onKey = null, double minWidth = 460, bool fill = false)
    {
        bool closed = false;
        var previousFocus = Keyboard.FocusedElement;
        var defaultButton = buttons.FirstOrDefault(b => b.IsDefault) ?? buttons.FirstOrDefault();

        var overlay = new Grid { Background = new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)) };
        KeyboardNavigation.SetTabNavigation(overlay, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetControlTabNavigation(overlay, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetDirectionalNavigation(overlay, KeyboardNavigationMode.Contained);

        DialogHandle<T> handle = null!;
        DialogStack.Entry entry = null!;

        void Close(T value)
        {
            if (closed) return;
            closed = true;
            _stack.Remove(entry);
            Root.Children.Remove(overlay);
            if (_stack.IsEmpty) Visibility = Visibility.Collapsed;
            if (previousFocus is UIElement { IsVisible: true } element) Keyboard.Focus(element);
            handle.MarkClosed(value);
        }

        Button? defaultElement = null;
        var elements = new List<Button>();
        // WrapPanel: коли кнопок багато (запит про перезапис), вони переносяться на другий рядок, а не вилазять за картку
        var buttonRow = new WrapPanel
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(16, 11, 16, 11)
        };
        foreach (var b in buttons)
        {
            var button = new Button { Content = b.Text };
            if (ReferenceEquals(b, defaultButton))
            {
                button.Tag = "default";
                defaultElement = button;
            }
            button.Click += (_, _) =>
            {
                var value = b.Result();
                if (b.Closes) Close(value);
            };
            elements.Add(button);
            buttonRow.Children.Add(button);
        }

        void Accept()
        {
            var value = defaultButton!.Result();
            if (defaultButton.Closes) Close(value);
        }

        entry = new DialogStack.Entry(
            cancel: onEscape ?? (() => Close(cancelValue)),
            accept: defaultButton == null ? null : Accept,
            abort: () => Close(cancelValue),
            keyHandler: onKey,
            focus: () => (focus ?? defaultElement)?.Focus());

        var titleText = new TextBlock
        {
            Text = title,
            FontWeight = FontWeights.Bold,
            Padding = new Thickness(12, 5, 12, 5),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        titleText.SetResourceReference(TextBlock.ForegroundProperty, "BarFg");
        var titleBar = new Border { Child = titleText };
        titleBar.SetResourceReference(Border.BackgroundProperty, "BarBg");

        // рядки картки: заголовок, вміст (займає решту висоти, тож довгий вміст прокручується), кнопки
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var bodyHost = new Border { Child = body, Margin = new Thickness(16, 14, 16, 0) };
        Grid.SetRow(titleBar, 0);
        Grid.SetRow(bodyHost, 1);
        Grid.SetRow(buttonRow, 2);
        layout.Children.Add(titleBar);
        layout.Children.Add(bodyHost);
        layout.Children.Add(buttonRow);

        var card = new Border
        {
            Child = layout,
            BorderThickness = new Thickness(1),
            MinWidth = minWidth,
            MaxWidth = Math.Max(760, minWidth),
            Margin = new Thickness(24),
            HorizontalAlignment = fill ? HorizontalAlignment.Stretch : HorizontalAlignment.Center,
            VerticalAlignment = fill ? VerticalAlignment.Stretch : VerticalAlignment.Center,
            SnapsToDevicePixels = true
        };
        if (fill) card.MaxWidth = double.PositiveInfinity;
        card.SetResourceReference(Border.BackgroundProperty, "Bg");
        card.SetResourceReference(Border.BorderBrushProperty, "BorderOn");
        card.SetResourceReference(TextElement.ForegroundProperty, "ItemFg");
        overlay.Children.Add(card);

        handle = new DialogHandle<T>(Close, cancelValue, text => titleText.Text = text) { Buttons = elements };

        _stack.Push(entry);
        Root.Children.Add(overlay);
        Visibility = Visibility.Visible;

        // фокус виставляємо, коли картку виміряно й показано; раніше елемент ще не може його взяти
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (closed) return;
            (focus ?? defaultElement)?.Focus();
            onShown?.Invoke();
        }));

        return handle;
    }

    /// <summary>Фокус у відкритому списку ComboBox: Esc і Enter належать йому (закрити список, вибрати пункт), а не діалогу.</summary>
    static bool InOpenDropDown() =>
        Keyboard.FocusedElement is ComboBox { IsDropDownOpen: true } or ComboBoxItem;

    void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ProcessKey(e)) e.Handled = true;
    }

    /// <summary>Повертає клавіатурний фокус у верхній діалог (див. <see cref="DialogStack.FocusTop"/>).</summary>
    public void FocusTop() => _stack.FocusTop();

    /// <summary>
    /// Обробляє клавішу для верхнього діалогу: його власні клавіші, Esc, Enter. true — клавішу оброблено.
    /// Викликається шаром (коли фокус у діалозі) і головним вікном (коли фокус довелося повернути в діалог).
    /// </summary>
    public bool ProcessKey(KeyEventArgs e)
    {
        if (_stack.IsEmpty) return false;
        if (_stack.HandleKey(e.Key)) return true;
        if (InOpenDropDown()) return false;

        switch (e.Key)
        {
            case Key.Escape:
                return _stack.HandleEscape();

            case Key.Enter:
                // кнопка з фокусом натискається сама; в іншому разі — кнопка за замовчуванням (Enter у полі вводу)
                if (Keyboard.FocusedElement is Button focused)
                {
                    focused.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    return true;
                }
                return _stack.HandleEnter();
        }
        return false;
    }
}
