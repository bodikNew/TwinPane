using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace TwinPane;

public enum SortKey { Name, Ext, Modified, Size }

public partial class FilePanel
{
    public ObservableCollection<FileItem> Items { get; private set; } = new();
    public string CurrentPath { get; private set; } = "";
    public event Action<FilePanel>? PanelActivated;

    /// <summary>Enter / подвійний клік на файлі всередині архіву: MainWindow розпакує його й відкриє.</summary>
    public event Action<FilePanel, FileItem>? ArchiveFileActivated;

    /// <summary>Якщо панель показує вміст ZIP — шлях до файлу архіву, інакше null.</summary>
    public string? ArchivePath { get; private set; }

    /// <summary>Шлях усередині архіву (через '/', без крайніх слешів); порожній — корінь архіву.</summary>
    public string InnerPath { get; private set; } = "";

    public bool IsArchive => ArchivePath != null;

    // підраховані розміри каталогів (F3): зберігаються, поки панель оновлюється в тому самому каталозі
    readonly Dictionary<string, long> _dirSizes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Запам'ятовує підрахований розмір каталогу й показує його в колонці «Розмір».</summary>
    public void SetDirSize(FileItem dir, long size)
    {
        _dirSizes[dir.FullPath] = size;
        dir.DirSize = size;
    }

    public static readonly DependencyProperty IsActivePanelProperty =
        DependencyProperty.Register(nameof(IsActivePanel), typeof(bool), typeof(FilePanel), new PropertyMetadata(false));

    /// <summary>Чи це активна панель: лише в ній показується селектор (курсор).</summary>
    public bool IsActivePanel
    {
        get => (bool)GetValue(IsActivePanelProperty);
        private set => SetValue(IsActivePanelProperty, value);
    }

    SortKey _sort = SortKey.Name;
    bool _desc;

    // заголовки колонок: текст + стан сортування (підсвітка й стрілка напряму)
    readonly ColumnHeader _hName = new(), _hExt = new(), _hSize = new(), _hDate = new();
    string _typed = "";
    DateTime _typedAt = DateTime.MinValue;

    public FilePanel()
    {
        InitializeComponent();
        ColName.Header = _hName;
        ColExt.Header = _hExt;
        ColSize.Header = _hSize;
        ColDate.Header = _hDate;
        Lv.ItemsSource = Items;
        GotKeyboardFocus += (_, _) => PanelActivated?.Invoke(this);
        Lv.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(Header_Click));
        SizeChanged += (_, _) => FitNameColumn();
        ThemeManager.FontApplied += FitNameColumn;
        Loc.Changed += OnLanguageChanged;
        ApplyLanguage();
    }

    void ApplyLanguage()
    {
        _hName.Text = Loc.GetStringForKey("col.name");
        _hExt.Text = Loc.GetStringForKey("col.type");
        _hSize.Text = Loc.GetStringForKey("col.size");
        _hDate.Text = Loc.GetStringForKey("col.modified");
        UpdateSortHeaders();
    }

    /// <summary>Підсвічує заголовок колонки, за якою відсортовано список, і показує напрям стрілкою.</summary>
    void UpdateSortHeaders()
    {
        _hName.SetSort(_sort == SortKey.Name, _desc);
        _hExt.SetSort(_sort == SortKey.Ext, _desc);
        _hSize.SetSort(_sort == SortKey.Size, _desc);
        _hDate.SetSort(_sort == SortKey.Modified, _desc);
    }

    void OnLanguageChanged()
    {
        ApplyLanguage();
        FitNameColumn();   // заголовок «Розмір» іншою мовою має іншу довжину
        if (CurrentPath == "") PathText.Text = Loc.GetStringForKey("panel.drives");
        foreach (var it in Items) it.RefreshText();   // «<DIR>» у колонці розміру
        UpdateInfo();
    }

    public FileItem? Current => Lv.SelectedItem as FileItem;
    public int CurrentIndex => Lv.SelectedIndex;

    public void SetActive(bool active)
    {
        IsActivePanel = active;
        FrameBorder.SetResourceReference(Border.BorderBrushProperty, active ? "BorderOn" : "BorderOff");
    }

    double CharWidth()
    {
        var ft = new FormattedText("0", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(FontFamily, FontStyle, FontWeight, FontStretch), FontSize, Brushes.Black,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        return ft.WidthIncludingTrailingWhitespace;
    }

    /// <summary>Ширина колонок залежить від шрифта: рахуємо в «символах».</summary>
    void FitNameColumn()
    {
        double cw = CharWidth();
        ColExt.Width = cw * 5 + 14;
        // «Розмір» шириною із заголовок (плюс місце під стрілку сортування), але не вужча за «<DIR>» і «999K»
        ColSize.Width = cw * Math.Max(_hSize.Text.Length + 2, 5) + 14;
        ColDate.Width = cw * 14 + 14;
        ColName.Width = Math.Max(120, Lv.ActualWidth - ColExt.Width - ColSize.Width - ColDate.Width - 30);

        double arrow = Math.Max(6, Math.Round(FontSize * 0.55));   // стрілка напряму сортування росте разом зі шрифтом
        foreach (var h in new[] { _hName, _hExt, _hSize, _hDate }) h.ArrowSize = arrow;
    }

    // ───────────── навігація ─────────────

    /// <summary>keepMarks — перенести позначення на нову колекцію, якщо шлях той самий (оновлення, сортування).</summary>
    public bool Navigate(string path, string? select = null, bool keepMarks = false)
    {
        bool hadFocus = IsKeyboardFocusWithin;
        var list = new List<FileItem>();
        string newPath;
        string? newArchive = null;
        string newInner = "";

        try
        {
            if (string.IsNullOrEmpty(path))
            {
                newPath = "";
                foreach (var d in DriveInfo.GetDrives())
                {
                    long free = 0;
                    try { if (d.IsReady) free = d.AvailableFreeSpace; }
                    catch(Exception ex)
                    {
                        Dialogs.Message(ex.Message, Loc.GetStringForKey("common.error"));
                    }

                    list.Add(new FileItem { Name = d.Name, FullPath = d.Name, IsDir = true, IsDrive = true, Size = free });
                }
            }
            else if (ArchiveFs.TrySplit(path, out var arch, out var inner))
            {
                // ZIP як віртуальний каталог
                // пароль (для архівів із зашифрованими іменами) ArchiveFs питає сам, через ArchivePasswords.Provider
                if (!ArchiveFs.DirExists(arch, inner))
                    throw new DirectoryNotFoundException(Loc.GetStringForKey("panel.dirNotFound", path));
                var archiveItems = ArchiveFs.List(arch, inner);
                newPath = ArchiveFs.Combine(arch, inner);
                newArchive = arch;
                newInner = inner;

                string parentPath = inner.Length == 0
                    ? Path.GetDirectoryName(arch) ?? ""
                    : ArchiveFs.Combine(arch, inner.Contains('/') ? inner[..inner.LastIndexOf('/')] : "");
                list.Add(new FileItem { Name = "..", FullPath = parentPath, IsDir = true, IsUp = true });
                list.AddRange(Sort(archiveItems));
            }
            else
            {
                var di = new DirectoryInfo(path);
                if (!di.Exists) throw new DirectoryNotFoundException(Loc.GetStringForKey("panel.dirNotFound", path));
                newPath = di.FullName;

                var entries = di.EnumerateFileSystemInfos().ToList();
                var tmp = new List<FileItem>();
                bool showHidden = AppSettings.Current.ShowHidden;
                foreach (var e in entries)
                {
                    try
                    {
                        bool hidden = (e.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0;
                        if (hidden && !showHidden) continue;   // приховані та системні за замовчуванням не показуємо
                        bool dir = e is DirectoryInfo;
                        tmp.Add(new FileItem
                        {
                            Name = e.Name,
                            Ext = dir ? "" : e.Extension.TrimStart('.'),
                            FullPath = e.FullName,
                            IsDir = dir,
                            IsHidden = hidden,
                            Size = dir ? 0 : ((FileInfo)e).Length,
                            Modified = e.LastWriteTime
                        });
                    }
                    catch { /* недоступний елемент — пропускаємо */ }
                }

                list.Add(new FileItem { Name = "..", FullPath = di.Parent?.FullName ?? "", IsDir = true, IsUp = true });
                list.AddRange(Sort(tmp));
            }
        }
        catch (OperationCanceledException)
        {
            // пароль не введено: лишаємось на місці без повідомлення
            if (hadFocus) FocusCurrent();
            return false;
        }
        catch (Exception ex)
        {
            Dialogs.Message(ex.Message, Loc.GetStringForKey("common.error"));
            if (hadFocus) FocusCurrent();
            return false;
        }

        if (keepMarks && string.Equals(newPath, CurrentPath, StringComparison.OrdinalIgnoreCase))
        {
            var marked = Items.Where(i => i.IsMarked).Select(i => i.Name)
                              .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (marked.Count > 0)
                foreach (var it in list)
                    if (it.IsReal && marked.Contains(it.Name)) it.IsMarked = true;

            // повернути підраховані розміри каталогів; за сортування за розміром порядок треба оновити
            bool anySizes = false;
            foreach (var it in list)
                if (it is { IsDir: true, IsReal: true } && _dirSizes.TryGetValue(it.FullPath, out var size)) { it.DirSize = size; anySizes = true; }
            if (anySizes && _sort == SortKey.Size)
            {
                var up = list.Where(i => i.IsUp).ToList();
                up.AddRange(Sort(list.Where(i => !i.IsUp).ToList()));
                list = up;
            }
        }
        else
        {
            _dirSizes.Clear();   // інший каталог або оновлення після змін: старі розміри невірогідні
        }

        CurrentPath = newPath;
        ArchivePath = newArchive;
        InnerPath = newInner;
        Items = new ObservableCollection<FileItem>(list);
        Lv.ItemsSource = Items;
        PathText.Text = newPath == "" ? Loc.GetStringForKey("panel.drives") : newPath;

        var sel = select == null ? null
            : Items.FirstOrDefault(i => string.Equals(i.Name, select, StringComparison.OrdinalIgnoreCase));
        Lv.SelectedItem = sel ?? Items.FirstOrDefault();
        if (Lv.SelectedItem != null) Lv.ScrollIntoView(Lv.SelectedItem);
        UpdateInfo();
        if (hadFocus) FocusCurrent();
        return true;
    }

    public void Reload(string? select = null, bool keepMarks = true)
    {
        var p = CurrentPath;
        var name = select ?? Current?.Name;
        while (p != "" && !ArchiveFs.PathExists(p))
            p = Directory.GetParent(p)?.FullName ?? "";
        Navigate(p, name, keepMarks);
    }

    public void GoUp()
    {
        if (CurrentPath == "") return;
        var parent = Directory.GetParent(CurrentPath)?.FullName ?? "";
        var name = parent == "" ? CurrentPath : Path.GetFileName(CurrentPath.TrimEnd('\\'));
        Navigate(parent, name);
    }

    void Open(FileItem? it)
    {
        if (it == null) return;
        if (it.IsUp) { GoUp(); return; }
        if (it.IsDir) { Navigate(it.FullPath); return; }
        if (IsArchive) { ArchiveFileActivated?.Invoke(this, it); return; }   // розпакувати й відкрити
        if (ArchiveFs.IsArchiveName(it.Name)) { Navigate(it.FullPath); return; }   // .zip відкриваємо як каталог
        try
        {
            Process.Start(new ProcessStartInfo(it.FullPath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Dialogs.Message(ex.Message, Loc.GetStringForKey("common.error"));
        }
    }

    // ───────────── сортування ─────────────

    public void SetSort(SortKey key)
    {
        if (_sort == key) _desc = !_desc;
        else { _sort = key; _desc = false; }
        UpdateSortHeaders();
        Reload();
    }

    IOrderedEnumerable<FileItem> Then<T>(IOrderedEnumerable<FileItem> o, Func<FileItem, T> k, IComparer<T>? c) =>
        _desc ? o.ThenByDescending(k, c) : o.ThenBy(k, c);

    IEnumerable<FileItem> Sort(List<FileItem> src)
    {
        var o = src.OrderByDescending(i => i.IsDir);
        o = _sort switch
        {
            SortKey.Ext => Then(o, i => i.Ext, StringComparer.CurrentCultureIgnoreCase),
            SortKey.Modified => Then(o, i => i.Modified, null),
            SortKey.Size => Then(o, i => i.IsDir ? i.DirSize ?? 0 : i.Size, null),
            _ => Then(o, i => i.Name, StringComparer.CurrentCultureIgnoreCase)
        };
        return o.ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase);
    }

    void Header_Click(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not GridViewColumnHeader h || h.Column == null) return;
        if (h.Column == ColName) SetSort(SortKey.Name);
        else if (h.Column == ColExt) SetSort(SortKey.Ext);
        else if (h.Column == ColSize) SetSort(SortKey.Size);
        else if (h.Column == ColDate) SetSort(SortKey.Modified);
    }

    // ───────────── вибір, фокус, позначення ─────────────

    /// <summary>
    /// Прибирає зі списку елементи, яких уже немає на диску (після видалення), без перечитування каталогу.
    /// </summary>
    public void RemoveMissing(IEnumerable<FileItem> candidates)
    {
        foreach (var it in candidates.ToList())
        {
            bool exists = it.IsDir ? Directory.Exists(it.FullPath) : File.Exists(it.FullPath);
            if (!exists) Items.Remove(it);
        }
        UpdateInfo();
    }

    public void SelectItem(FileItem it)
    {
        Lv.SelectedItem = it;
        FocusCurrent();
    }

    public void SelectIndex(int i)
    {
        if (Items.Count == 0) return;
        SelectItem(Items[Math.Clamp(i, 0, Items.Count - 1)]);
    }

    public void FocusCurrent()
    {
        // Поки відкрито внутрішній діалог, фокус належить йому. Це стосується й відкладеного виклику нижче:
        // він міг бути поставлений у чергу ще до появи діалогу (завершення операції) і забрав би фокус назад.
        if (Dialogs.IsOpen) return;
        if (Lv.SelectedItem == null) { Lv.Focus(); return; }
        Lv.ScrollIntoView(Lv.SelectedItem);
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (Dialogs.IsOpen) return;
            if (Lv.SelectedItem != null &&
                Lv.ItemContainerGenerator.ContainerFromItem(Lv.SelectedItem) is ListViewItem c)
                c.Focus();
            else
                Lv.Focus();
        }));
    }

    /// <summary>Позначені елементи, а якщо немає — поточний.</summary>
    public List<FileItem> GetTargets()
    {
        var marked = Items.Where(i => i is { IsMarked: true, IsReal: true }).ToList();
        if (marked.Count > 0) return marked;
        return Current is { IsReal: true } c ? [c] : new List<FileItem>();
    }

    void UpdateInfo()
    {
        var marked = Items.Where(i => i.IsMarked).ToList();
        if (marked.Count > 0)
            InfoText.Text = Loc.GetStringForKey("info.marked", marked.Count, marked.Where(i => !i.IsDir).Sum(i => i.Size));
        else if (Current is { IsReal: true } c)
            InfoText.Text = c.IsDir
                ? c.Name + "   " + Loc.GetStringForKey("list.dir") + "   " + c.Modified.ToString("dd.MM.yyyy HH:mm")
                : $"{c.Name}   {c.Size:N0}   {c.Modified:dd.MM.yyyy HH:mm}";
        else
            InfoText.Text = "";
    }

    void MoveSelection(int delta)
    {
        int i = Lv.SelectedIndex + delta;
        if (i >= 0 && i < Items.Count) SelectItem(Items[i]);
    }

    // ───────────── події ─────────────

    void Lv_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateInfo();

    void Lv_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(Lv, d) is ListViewItem)
        {
            Open(Current);
            e.Handled = true;
        }
    }

    void Lv_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (e.Text.Length == 0 || char.IsControl(e.Text[0])) return;
        if ((DateTime.Now - _typedAt).TotalSeconds > 1.2) _typed = "";
        _typedAt = DateTime.Now;
        _typed += e.Text;
        var hit = Items.FirstOrDefault(i => !i.IsUp &&
            i.Name.StartsWith(_typed, StringComparison.CurrentCultureIgnoreCase));
        if (hit != null) SelectItem(hit);
        e.Handled = true;
    }

    void Lv_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var m = Keyboard.Modifiers;
        var cur = Current;

        switch (e.Key)
        {
            case Key.Enter when m == ModifierKeys.None:
                Open(cur);
                e.Handled = true;
                break;

            case Key.Enter when m == ModifierKeys.Shift:
                if (CurrentPath != "")
                {
                    var shown = IsArchive ? Path.GetDirectoryName(ArchivePath)! : CurrentPath;
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{shown}\"") { UseShellExecute = true });
                }
                e.Handled = true;
                break;

            case Key.Back when m == ModifierKeys.None:
                GoUp();
                e.Handled = true;
                break;

            case Key.Left when m == ModifierKeys.None:    // селектор на самий верх панелі
                if (Items.Count > 0) SelectItem(Items[0]);
                e.Handled = true;
                break;

            case Key.Right when m == ModifierKeys.None:   // селектор на самий низ панелі
                if (Items.Count > 0) SelectItem(Items[^1]);
                e.Handled = true;
                break;

            case Key.Up when m == ModifierKeys.Control:   // на рівень вище
                GoUp();
                e.Handled = true;
                break;

            case Key.Up when m == ModifierKeys.Shift:     // позначити / зняти позначення й піти далі
            case Key.Down when m == ModifierKeys.Shift:
                if (cur is { IsReal: true }) cur.IsMarked = !cur.IsMarked;
                UpdateInfo();
                MoveSelection(e.Key == Key.Down ? +1 : -1);
                e.Handled = true;
                break;

            case Key.Insert when m == ModifierKeys.None:
                if (cur is { IsReal: true }) cur.IsMarked = !cur.IsMarked;
                UpdateInfo();
                MoveSelection(+1);
                e.Handled = true;
                break;

            case Key.Add when m == ModifierKeys.None:
                foreach (var i in Items.Where(i => i.IsReal)) i.IsMarked = true;
                UpdateInfo();
                e.Handled = true;
                break;

            case Key.Subtract when m == ModifierKeys.None:
                foreach (var i in Items) i.IsMarked = false;
                UpdateInfo();
                e.Handled = true;
                break;

            case Key.Multiply when m == ModifierKeys.None:
                foreach (var i in Items.Where(i => i.IsReal)) i.IsMarked = !i.IsMarked;
                UpdateInfo();
                e.Handled = true;
                break;

            case Key.Oem5 when m == ModifierKeys.Control: // Ctrl+\ — корінь диска
                if (CurrentPath != "") Navigate(Path.GetPathRoot(CurrentPath) ?? "");
                e.Handled = true;
                break;

            case Key.R when m == ModifierKeys.Control:
                Reload();
                e.Handled = true;
                break;
        }
    }
}
