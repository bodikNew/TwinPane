using System.Windows.Input;

namespace TwinPane;

/// <summary>
/// Стек відкритих діалогів шару <see cref="DialogLayer"/>: найновіший зверху, клавіші діють лише на нього.
/// Не залежить від UI-елементів, тому перевіряється тестами. Кожен запис знає, що робити на Esc (Cancel),
/// на Enter (Accept), як закритися примусово (Abort — коли закривається вікно) і, за потреби, як обробити інші клавіші.
/// </summary>
public sealed class DialogStack
{
    public sealed class Entry
    {
        public Entry(Action cancel, Action? accept, Action? abort = null, Func<Key, bool>? keyHandler = null, Action? focus = null)
        {
            Cancel = cancel;
            Accept = accept;
            Abort = abort;
            KeyHandler = keyHandler;
            Focus = focus;
        }

        /// <summary>Esc. Зазвичай закриває діалог зі значенням «скасовано», але може лише попросити скасувати (вікно прогресу).</summary>
        public Action Cancel { get; }

        /// <summary>Enter: закрити діалог кнопкою за замовчуванням; null — такої кнопки немає.</summary>
        public Action? Accept { get; }

        /// <summary>Примусове закриття (CancelAll); null — достатньо Cancel.</summary>
        public Action? Abort { get; }

        /// <summary>Додаткові клавіші діалогу (наприклад, прокручування довідки); true — клавішу оброблено.</summary>
        public Func<Key, bool>? KeyHandler { get; }

        /// <summary>Повертає клавіатурний фокус у діалог (на елемент, що отримує його на початку).</summary>
        public Action? Focus { get; }
    }

    readonly List<Entry> _items = new();

    public bool IsEmpty => _items.Count == 0;
    public int Count => _items.Count;
    public Entry? Top => _items.Count == 0 ? null : _items[^1];

    public void Push(Entry entry) => _items.Add(entry);

    public bool Remove(Entry entry) => _items.Remove(entry);

    /// <summary>Esc: Cancel верхнього діалогу. true — клавішу оброблено.</summary>
    public bool HandleEscape()
    {
        var top = Top;
        if (top == null) return false;
        top.Cancel();
        return true;
    }

    /// <summary>Enter: Accept верхнього діалогу. true — клавішу оброблено.</summary>
    public bool HandleEnter()
    {
        var accept = Top?.Accept;
        if (accept == null) return false;
        accept();
        return true;
    }

    /// <summary>Інші клавіші: віддає їх обробнику верхнього діалогу, якщо він є. true — клавішу оброблено.</summary>
    public bool HandleKey(Key key) => Top?.KeyHandler?.Invoke(key) ?? false;

    /// <summary>
    /// Повертає фокус у верхній діалог. Потрібне, якщо його (випадково, відкладеною дією панелі) забрав хтось інший:
    /// інакше клавіші діставалися б панелям під діалогом. false — діалогів немає.
    /// </summary>
    public bool FocusTop()
    {
        var top = Top;
        if (top == null) return false;
        top.Focus?.Invoke();
        return true;
    }

    /// <summary>Закриває всі діалоги примусово (Abort, а якщо його немає — Cancel), найновіші першими.</summary>
    public void CancelAll()
    {
        foreach (var entry in _items.AsEnumerable().Reverse().ToList())
            (entry.Abort ?? entry.Cancel)();
    }
}
