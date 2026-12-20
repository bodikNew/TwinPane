using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace TwinPane;

/// <summary>
/// Вміст діалогу пошуку файлів (Alt+F7): поля пошуку, список результатів, що наповнюється під час пошуку, і рядок стану.
/// Кнопки «Шукати / Перейти / Закрити» додає шар діалогів (див. <see cref="Dialogs.Search"/>), а сам вміст повідомляє про
/// події (початок і кінець пошуку, вибір результату). Сам пошук (<see cref="FileSearch"/>) іде у фоновому потоці;
/// знахідки лягають у чергу, а таймер переносить їх у список, тож інтерфейс не завмирає навіть тоді, коли знахідок тисячі.
/// </summary>
public partial class SearchView : UserControl
{
    // текст «Містить» живе лише до виходу із застосунку: збережений на диску він збивав би з пантелику
    static string _lastText = "";

    readonly ObservableCollection<SearchHit> _hits = new();
    readonly ConcurrentQueue<SearchHit> _queue = new();
    readonly DispatcherTimer _timer;
    CancellationTokenSource? _cts;
    volatile string _currentFolder = "";
    bool _closed;

    public SearchView(string startPath)
    {
        InitializeComponent();

        LblMask.Text = Loc.GetStringForKey("search.mask");
        LblContains.Text = Loc.GetStringForKey("search.text");
        LblWhere.Text = Loc.GetStringForKey("search.where");
        CaseCheck.Content = Loc.GetStringForKey("search.matchCase");
        ArchivesCheck.Content = Loc.GetStringForKey("search.inArchives");
        ColName.Header = Loc.GetStringForKey("col.name");
        ColFolder.Header = Loc.GetStringForKey("search.col.folder");
        ColSize.Header = Loc.GetStringForKey("col.size");
        ColDate.Header = Loc.GetStringForKey("col.modified");
        MaskBox.ToolTip = Loc.GetStringForKey("search.maskHint");
        WhereBox.ToolTip = Loc.GetStringForKey("search.whereHint");
        Status.Text = Loc.GetStringForKey("search.status.idle");

        var s = AppSettings.Current;
        MaskBox.Text = string.IsNullOrWhiteSpace(s.SearchMask) ? "*" : s.SearchMask;
        ContainsBox.Text = _lastText;
        WhereBox.Text = startPath;
        CaseCheck.IsChecked = s.SearchMatchCase;
        ArchivesCheck.IsChecked = s.SearchInArchives;
        UpdateEnabled();

        ResultsList.ItemsSource = _hits;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(120) };
        _timer.Tick += (_, _) => Pump();
    }

    // ───────────── зв'язок із діалогом ─────────────

    /// <summary>Пошук почався (true) або закінчився (false): діалог міняє підпис кнопки «Шукати» / «Зупинити».</summary>
    public event Action<bool>? RunningChanged;

    /// <summary>У списку з'явився або зник вибраний результат: діалог вмикає чи вимикає кнопку «Перейти».</summary>
    public event Action<bool>? HasSelectionChanged;

    /// <summary>Результат «активовано» подвійним клацанням: діалог закривається з ним.</summary>
    public event Action? ResultActivated;

    public bool IsRunning { get; private set; }

    public SearchHit? Selected => ResultsList.SelectedItem as SearchHit;

    /// <summary>Фокус у списку з вибраним результатом: Enter тоді означає «перейти», а не «шукати».</summary>
    public bool ResultIsFocused => ResultsList.IsKeyboardFocusWithin && ResultsList.SelectedItem != null;

    public UIElement InitialFocus => MaskBox;

    public void SelectMask() => MaskBox.SelectAll();

    /// <summary>Кнопка «Шукати» / «Зупинити».</summary>
    public void StartOrStop()
    {
        if (IsRunning) Stop();
        else StartSearch();
    }

    /// <summary>Просить поточний пошук зупинитися. Безпечно, коли пошуку немає або його вже завершено.</summary>
    public void Stop()
    {
        try { _cts?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    /// <summary>Діалог закрито: зупиняє пошук і таймер (результатів уже ніхто не чекає).</summary>
    public void Shutdown()
    {
        _closed = true;
        _timer.Stop();
        Stop();
    }

    // ───────────── колонки ─────────────

    void OnLoaded(object sender, RoutedEventArgs e) => FitColumns();

    double CharWidth()
    {
        var ft = new FormattedText("0", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                                   new Typeface(FontFamily, FontStyle, FontWeight, FontStretch),
                                   FontSize, Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        return ft.WidthIncludingTrailingWhitespace;
    }

    /// <summary>Розмір і дата мають ширину в «символах» шрифта, решту ділять ім'я та каталог.</summary>
    void FitColumns()
    {
        double cw = CharWidth();
        ColSize.Width = cw * 14 + 14;
        ColDate.Width = cw * 14 + 14;
        double avail = Math.Max(200, ResultsList.ActualWidth - ColSize.Width - ColDate.Width - 34);
        ColName.Width = Math.Round(avail * 0.35);
        ColFolder.Width = avail - ColName.Width;
    }

    void ResultsList_SizeChanged(object sender, SizeChangedEventArgs e) => FitColumns();

    // ───────────── поля й список ─────────────

    /// <summary>Поки йде пошук, поля заблоковані; пошук усередині архівів стосується лише імен, тож із текстом не поєднується.</summary>
    void UpdateEnabled()
    {
        MaskBox.IsEnabled = ContainsBox.IsEnabled = WhereBox.IsEnabled = CaseCheck.IsEnabled = !IsRunning;
        ArchivesCheck.IsEnabled = !IsRunning && ContainsBox.Text.Length == 0;
    }

    void ContainsBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (ArchivesCheck != null) UpdateEnabled();
    }

    void ResultsList_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        HasSelectionChanged?.Invoke(ResultsList.SelectedItem != null);

    void ResultsList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // подвійний клік по заголовку колонки не має нікуди переходити
        if (e.OriginalSource is DependencyObject d &&
            ItemsControl.ContainerFromElement(ResultsList, d) is ListViewItem)
            ResultActivated?.Invoke();
    }

    // ───────────── пошук ─────────────

    async void StartSearch()
    {
        string where = WhereBox.Text.Trim();
        if (where.Length > 0)
        {
            where = Environment.ExpandEnvironmentVariables(where);
            bool exists;
            try { exists = ArchiveFs.PathExists(where); }
            catch { exists = false; }
            if (!exists)
            {
                Status.Text = Loc.GetStringForKey("panel.dirNotFound", where);
                WhereBox.Focus();
                return;
            }
        }

        var settings = AppSettings.Current;
        settings.SearchMask = MaskBox.Text;
        settings.SearchMatchCase = CaseCheck.IsChecked == true;
        settings.SearchInArchives = ArchivesCheck.IsChecked == true;
        AppSettings.Save();
        _lastText = ContainsBox.Text;

        string? text = ContainsBox.Text.Length > 0 ? ContainsBox.Text : null;
        var options = new SearchOptions(FileMask.Parse(MaskBox.Text), text, CaseCheck.IsChecked == true,
                                        ArchivesCheck.IsChecked == true && text == null, settings.ShowHidden);

        _hits.Clear();
        while (_queue.TryDequeue(out _)) { }
        _currentFolder = "";

        var cts = new CancellationTokenSource();
        _cts = cts;
        SetRunning(true);
        _timer.Start();

        SearchStats? stats = null;
        string? error = null;
        try
        {
            stats = await Task.Run(() =>
                FileSearch.Run(where, options, _queue.Enqueue, f => _currentFolder = f, cts.Token));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { error = ex.Message; }

        bool stopped = cts.IsCancellationRequested;
        cts.Dispose();
        if (ReferenceEquals(_cts, cts)) _cts = null;   // звільнений об'єкт не можна скасовувати (див. Stop)
        if (_closed) return;   // діалог закрили під час пошуку

        _timer.Stop();
        while (!_queue.IsEmpty) Flush();
        SetRunning(false);

        if (error != null) Status.Text = error;
        else if (stopped || stats is null) Status.Text = Loc.GetStringForKey("search.status.stopped", _hits.Count);
        else
        {
            var st = stats.Value;
            string done = Loc.GetStringForKey("search.status.done", st.Found, st.Folders, st.Files);
            if (st.Skipped > 0) done += " " + Loc.GetStringForKey("search.status.skipped", st.Skipped);
            Status.Text = done;
        }

        if (_hits.Count > 0) ResultsList.Focus();
        else MaskBox.Focus();
    }

    void SetRunning(bool running)
    {
        IsRunning = running;
        UpdateEnabled();
        RunningChanged?.Invoke(running);   // діалог переносить фокус на кнопку «Зупинити»: поля заблоковано
    }

    /// <summary>Переносить знахідки з черги в список (у UI-потоці) і виділяє першу.</summary>
    void Flush()
    {
        int n = 0;
        while (n < 2000 && _queue.TryDequeue(out var hit))
        {
            _hits.Add(hit);
            n++;
        }
        if (ResultsList.SelectedIndex < 0 && _hits.Count > 0) ResultsList.SelectedIndex = 0;
    }

    void Pump()
    {
        Flush();
        Status.Text = Loc.GetStringForKey("search.status.running", _hits.Count, _currentFolder);
    }
}
