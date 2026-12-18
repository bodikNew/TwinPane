using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace TwinPane;

/// <summary>
/// Вікно пошуку файлів (Alt+F7): поля пошуку, список результатів, що наповнюється під час пошуку, і перехід до вибраного.
/// Сам пошук (<see cref="FileSearch"/>) іде у фоновому потоці; знахідки лягають у чергу, а таймер переносить їх у список,
/// тож інтерфейс не завмирає навіть тоді, коли знахідок тисячі.
/// </summary>
public partial class SearchWindow
{
    // текст «Містить» живе лише до виходу із застосунку: збережений на диску він збивав би з пантелику
    static string _lastText = "";

    readonly ObservableCollection<SearchHit> _hits = new();
    readonly ConcurrentQueue<SearchHit> _queue = new();
    readonly DispatcherTimer _timer;
    CancellationTokenSource? _cts;
    volatile string _currentFolder = "";
    SearchHit? _result;
    bool _running, _closed;

    /// <summary>Показує вікно як діалог. Повертає вибраний результат або null, якщо вікно закрито без вибору.</summary>
    public static SearchHit? Open(Window owner, string startPath)
    {
        var win = new SearchWindow(startPath) { Owner = owner };
        win.ShowDialog();
        return win._result;
    }

    SearchWindow(string startPath)
    {
        InitializeComponent();
        FontFamily = new FontFamily(AppSettings.Current.FontFamily);
        FontSize = AppSettings.Current.FontSize;

        Title = Loc.GetStringForKey("search.title");
        LblMask.Text = Loc.GetStringForKey("search.mask");
        LblContains.Text = Loc.GetStringForKey("search.text");
        LblWhere.Text = Loc.GetStringForKey("search.where");
        CaseCheck.Content = Loc.GetStringForKey("search.matchCase");
        ArchivesCheck.Content = Loc.GetStringForKey("search.inArchives");
        BtnStart.Content = Loc.GetStringForKey("search.start");
        BtnGoTo.Content = Loc.GetStringForKey("search.goto");
        BtnClose.Content = Loc.GetStringForKey("search.close");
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

    // ───────────── вікно ─────────────

    void Window_Loaded(object sender, RoutedEventArgs e)
    {
        FitColumns();
        MaskBox.Focus();
        MaskBox.SelectAll();
    }

    void Window_Closing(object? sender, CancelEventArgs e)
    {
        _closed = true;
        _timer.Stop();
        StopSearch();   // фоновий пошук зупиниться сам, а результатів ніхто вже не чекає
    }

    /// <summary>Просить поточний пошук зупинитися. Безпечно, коли пошуку немає або його вже завершено.</summary>
    void StopSearch()
    {
        try { _cts?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                if (_running) StopSearch();   // Esc спершу зупиняє пошук, а вже вдруге закриває вікно
                else Close();
                e.Handled = true;
                break;

            case Key.Enter when ResultsList.IsKeyboardFocusWithin && ResultsList.SelectedItem != null:
                GoToSelected();
                e.Handled = true;
                break;
        }
    }

    // ───────────── колонки ─────────────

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

    // ───────────── поля й кнопки ─────────────

    /// <summary>Поки йде пошук, поля заблоковані; пошук усередині архівів стосується лише імен, тож із текстом не поєднується.</summary>
    void UpdateEnabled()
    {
        MaskBox.IsEnabled = ContainsBox.IsEnabled = WhereBox.IsEnabled = CaseCheck.IsEnabled = !_running;
        ArchivesCheck.IsEnabled = !_running && ContainsBox.Text.Length == 0;
    }

    void ContainsBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (ArchivesCheck != null) UpdateEnabled();
    }

    void BtnStart_Click(object sender, RoutedEventArgs e)
    {
        if (_running) StopSearch();
        else StartSearch();
    }

    void BtnGoTo_Click(object sender, RoutedEventArgs e) => GoToSelected();

    void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    void ResultsList_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        BtnGoTo.IsEnabled = ResultsList.SelectedItem != null;

    void ResultsList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // подвійний клік по заголовку колонки не має нікуди переходити
        if (e.OriginalSource is DependencyObject d &&
            ItemsControl.ContainerFromElement(ResultsList, d) is ListViewItem)
            GoToSelected();
    }

    void GoToSelected()
    {
        if (ResultsList.SelectedItem is not SearchHit hit) return;
        _result = hit;
        Close();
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
                MessageBox.Show(this, Loc.GetStringForKey("panel.dirNotFound", where),
                                Loc.GetStringForKey("common.error"), MessageBoxButton.OK, MessageBoxImage.Warning);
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
        if (ReferenceEquals(_cts, cts)) _cts = null;   // звільнений об'єкт не можна скасовувати (див. Window_Closing)
        if (_closed) return;   // вікно закрили під час пошуку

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
        _running = running;
        BtnStart.Content = Loc.GetStringForKey(running ? "search.stop" : "search.start");
        UpdateEnabled();
        if (running) BtnStart.Focus();   // поля заблоковано: фокус лишається на кнопці «Зупинити»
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
