using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;

namespace TwinPane;

public partial class MainWindow
{
    FilePanel _active = null!;

    // команда на F-клавішу (з модифікатором або без) разом із підписом для рядка F-клавіш
    sealed record FKeyCommand(string LabelKey, Action Run);

    const ModifierKeys BarModifiers = ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift;
    readonly Dictionary<(ModifierKeys Mods, int N), FKeyCommand> _fkeys;
    ModifierKeys _fkeyMods = ModifierKeys.None;   // для якого стану Ctrl/Alt/Shift зараз показано рядок F-клавіш

    FilePanel Other => ReferenceEquals(_active, LeftPanel) ? RightPanel : LeftPanel;

    public MainWindow()
    {
        InitializeComponent();
        Dialogs.Host = DialogHost;
        Title = $"TwinPane {App.Version}";   // за версією в заголовку видно, що запущено саме свіжу збірку
        RestoreWindowBounds();
        ThemeManager.ApplyFont(this);
        _fkeys = CreateFKeyCommands();
        BuildFKeyBar();
        Loc.Changed += BuildFKeyBar;
        PreviewKeyUp += (_, _) => UpdateFKeyBar();
        Activated += (_, _) => UpdateFKeyBar();
        Deactivated += (_, _) => ResetFKeyBar();   // клавішу відпустили в іншому вікні — ми цього не бачили

        LeftPanel.PanelActivated += SetActive;
        RightPanel.PanelActivated += SetActive;
        LeftPanel.ArchiveFileActivated += OnArchiveFile;
        RightPanel.ArchiveFileActivated += OnArchiveFile;
        ArchiveFs.CleanTemp();   // залишки розпакованих файлів від попереднього запуску
        ArchivePasswords.Provider = AskArchivePassword;
        PreviewMouseDown += BlockMouseWhenBusy;
        PreviewMouseUp += BlockMouseWhenBusy;
        PreviewMouseWheel += BlockWheelWhenBusy;

        Loaded += (_, _) =>
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var settings = AppSettings.Current;
            LeftPanel.Navigate(ResolveStartPath(settings.LeftPath, home));
            RightPanel.Navigate(ResolveStartPath(settings.RightPath, home));
            SetActive(LeftPanel);
            LeftPanel.FocusCurrent();
        };
    }

    // ───────────── збереження стану між запусками ─────────────

    /// <summary>Повертає збережене розташування й розмір вікна, якщо воно ще потрапляє на якийсь екран.</summary>
    void RestoreWindowBounds()
    {
        var s = AppSettings.Current;
        if (s.WindowLeft is not { } l || s.WindowTop is not { } t ||
            s.WindowWidth is not { } w || s.WindowHeight is not { } h) return;
        if (!double.IsFinite(l) || !double.IsFinite(t) || !double.IsFinite(w) || !double.IsFinite(h)) return;
        if (w < 400 || h < 250) return;

        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                              SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        w = Math.Min(w, screen.Width);
        h = Math.Min(h, screen.Height);

        // монітор могли відключити або змінити роздільність: вікно має лишатися досяжним
        var visible = Rect.Intersect(new Rect(l, t, w, h), screen);
        if (visible.IsEmpty || visible.Width < 100 || visible.Height < 50) return;

        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = l;
        Top = t;
        Width = w;
        Height = h;
        if (s.WindowMaximized) WindowState = WindowState.Maximized;
    }

    /// <summary>
    /// Каталог для панелі при старті: збережений, а якщо його вже немає — найближчий наявний батьківський.
    /// Мережеві шляхи не перевіряємо й не відновлюємо: звернення до недоступного ресурсу
    /// може підвісити запуск на десятки секунд.
    /// </summary>
    static string ResolveStartPath(string? saved, string home)
    {
        if (saved == null) return home;
        if (saved == "") return "";   // панель показувала список дисків

        try
        {
            if (saved.StartsWith(@"\\")) return home;
            var root = Path.GetPathRoot(saved);
            if (string.IsNullOrEmpty(root) || new DriveInfo(root).DriveType == DriveType.Network) return home;

            string? p = saved;
            while (!string.IsNullOrEmpty(p) && !Directory.Exists(p))
                p = Directory.GetParent(p)?.FullName;
            return string.IsNullOrEmpty(p) ? home : p;
        }
        catch { return home; }
    }

    void SaveSession()
    {
        var s = AppSettings.Current;
        var b = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (!b.IsEmpty)
        {
            s.WindowLeft = b.Left;
            s.WindowTop = b.Top;
            s.WindowWidth = b.Width;
            s.WindowHeight = b.Height;
        }
        s.WindowMaximized = WindowState == WindowState.Maximized;
        s.LeftPath = LeftPanel.CurrentPath;
        s.RightPath = RightPanel.CurrentPath;
        AppSettings.Save();
    }

    // Closing спрацьовує і для F10 / Alt+F4 / кнопки закриття, і при завершенні сеансу Windows.
    protected override void OnClosing(CancelEventArgs e)
    {
        DialogHost.CancelAll();   // інакше виклики, що чекають відповіді діалогу, зависли б
        Viewer.Close();
        SaveSession();
        ArchiveFs.CleanTemp();
        base.OnClosing(e);
    }

    // Поки йде операція й одразу після неї фокус тимчасово «стрибає» між панелями (вікно вимикається,
    // діалоги закриваються, список перебудовується). Якщо реагувати на кожен такий стрибок, активна панель
    // (рамка й селектор) миготить, тому на цей час зміну активної панелі блокуємо.
    bool _lockActive;

    // Під час операції ввід у головному вікні блокується, але саме вікно НЕ вимикається (IsEnabled = false):
    // вимкнене вікно перефарбовує всі панелі в «неактивні» кольори й забирає фокус.
    bool _busy;

    // Кількість відкритих запитів пароля: поки запит відкритий, діалог прогресу не показується,
    // інакше він опинився б у стеку діалогів над запитом і закрив би його.
    int _prompting;

    // Під час операції панелі заблоковано, але внутрішній діалог (запит пароля) має лишатися доступним.
    void BlockMouseWhenBusy(object sender, MouseButtonEventArgs e)
    {
        if (_busy && !DialogHost.Owns(e.OriginalSource as DependencyObject)) e.Handled = true;
    }

    void BlockWheelWhenBusy(object sender, MouseWheelEventArgs e)
    {
        if (_busy && !DialogHost.Owns(e.OriginalSource as DependencyObject)) e.Handled = true;
    }

    void SetActive(FilePanel p)
    {
        if (_lockActive) return;
        _active = p;
        LeftPanel.SetActive(p == LeftPanel);
        RightPanel.SetActive(p == RightPanel);
    }

    // у режимі переглядача на рядку F-клавіш лишаються лише «закрити» на F3 і F10
    bool _viewerMode;

    void BuildFKeyBar()
    {
        FKeyBar.Children.Clear();
        for (int i = 0; i < 10; i++)
        {
            int n = i + 1;
            var tb = new TextBlock { Padding = new Thickness(2, 1, 2, 1) };
            var num = new Run(n.ToString());
            num.SetResourceReference(TextElement.ForegroundProperty, "FKeyNumFg");
            string label = _viewerMode
                ? (n is 3 or 10 ? Loc.GetStringForKey("fkey.viewerClose") : "")
                : _fkeys.TryGetValue((_fkeyMods, n), out var command) ? Loc.GetStringForKey(command.LabelKey) : "";
            var lbl = new Run(label.PadRight(8));
            lbl.SetResourceReference(TextElement.ForegroundProperty, "FKeyLblFg");
            lbl.SetResourceReference(TextElement.BackgroundProperty, "FKeyLblBg");
            tb.Inlines.Add(num);
            tb.Inlines.Add(lbl);
            var b = new Border { Child = tb, Cursor = Cursors.Hand, Padding = new Thickness(1, 0, 1, 0) };
            b.SetResourceReference(Border.BackgroundProperty, "FKeyBarBg");
            b.MouseLeftButtonUp += (_, _) => RunFKeyFromBar(n);
            FKeyBar.Children.Add(b);
        }
    }

    /// <summary>
    /// Усі комбінації «F-клавіша + Ctrl/Alt/Shift». Це єдине джерело правди: за таблицею працюють і клавіші, і клік по
    /// рядку F-клавіш, і з неї береться підпис, який показується, поки утримується модифікатор. Комбінації, яких тут
    /// немає, нічого не роблять, а їхні клітинки на рядку порожні.
    /// </summary>
    Dictionary<(ModifierKeys, int), FKeyCommand> CreateFKeyCommands()
    {
        var d = new Dictionary<(ModifierKeys, int), FKeyCommand>();
        void Add(ModifierKeys mods, int n, string labelKey, Action run) => d[(mods, n)] = new FKeyCommand(labelKey, run);

        // без модифікаторів: звичайний рядок F1–F10
        for (int i = 1; i <= 10; i++)
        {
            int n = i;
            Add(ModifierKeys.None, n, "fkey." + n, () => RunFKey(n));
        }

        Add(ModifierKeys.Shift, 4, "fkey.shift.4", NewFile);
        Add(ModifierKeys.Shift, 6, "fkey.shift.6", Rename);
        Add(ModifierKeys.Shift, 8, "fkey.shift.8", () => RunSafe(() => DeleteAsync(true)));

        Add(ModifierKeys.Control, 3, "fkey.ctrl.3", () => _active.SetSort(SortKey.Name));
        Add(ModifierKeys.Control, 4, "fkey.ctrl.4", () => _active.SetSort(SortKey.Ext));
        Add(ModifierKeys.Control, 5, "fkey.ctrl.5", () => _active.SetSort(SortKey.Modified));
        Add(ModifierKeys.Control, 6, "fkey.ctrl.6", () => _active.SetSort(SortKey.Size));

        Add(ModifierKeys.Alt, 1, "fkey.alt.1", () => PickDrive(LeftPanel));
        Add(ModifierKeys.Alt, 2, "fkey.alt.2", () => PickDrive(RightPanel));
        Add(ModifierKeys.Alt, 7, "fkey.alt.7", FindFiles);
        return d;
    }

    /// <summary>Перемальовує рядок F-клавіш, якщо змінився стан Ctrl/Alt/Shift.</summary>
    void UpdateFKeyBar()
    {
        var mods = Keyboard.Modifiers & BarModifiers;
        if (mods == _fkeyMods) return;
        _fkeyMods = mods;
        BuildFKeyBar();
    }

    /// <summary>Повертає звичайний рядок F-клавіш (наприклад, коли вікно втратило фокус із натиснутим модифікатором).</summary>
    void ResetFKeyBar()
    {
        if (_fkeyMods == ModifierKeys.None) return;
        _fkeyMods = ModifierKeys.None;
        BuildFKeyBar();
    }

    /// <summary>Клік по рядку виконує те, що на ньому зараз написано: з утримуваним Ctrl/Alt/Shift — комбінацію.</summary>
    void RunFKeyFromBar(int n)
    {
        if (_viewerMode || Viewer.IsOpen) { RunFKey(n); return; }
        if (_fkeys.TryGetValue((_fkeyMods, n), out var command)) command.Run();
    }

    // ───────────── гарячі клавіші ─────────────

    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        UpdateFKeyBar();   // Ctrl/Alt/Shift змінюють підписи на рядку F-клавіш

        // Відкрито внутрішній діалог: усі клавіші, включно з Esc і Enter, отримує він, а не панелі.
        // Якщо фокус опинився поза діалогом (його забрала відкладена дія панелі), повертаємо його й
        // віддаємо клавішу діалогу, щоб панель під ним не відкривала файли й не рухала вибір.
        if (DialogHost.IsOpen)
        {
            if (!DialogHost.Owns(Keyboard.FocusedElement as DependencyObject))
            {
                DialogHost.FocusTop();
                DialogHost.ProcessKey(e);
                e.Handled = true;
            }
            return;
        }

        if (Viewer.IsOpen)
        {
            var viewerKey = e.Key == Key.System ? e.SystemKey : e.Key;
            if (viewerKey == Key.F4 && Keyboard.Modifiers == ModifierKeys.Alt) return;   // закриття вікна
            if (Viewer.HandleKey(viewerKey, Keyboard.Modifiers)) e.Handled = true;
            return;   // решту клавіш (прокрутка, копіювання тексту) отримує сам переглядач, а не панелі
        }

        if (_busy)
        {
            // операція триває: клавіші не обробляємо (крім Alt+F4 — закриття вікна)
            var k = e.Key == Key.System ? e.SystemKey : e.Key;
            if (!(k == Key.F4 && Keyboard.Modifiers == ModifierKeys.Alt)) e.Handled = true;
            return;
        }

        var key = e.Key == Key.System ? e.SystemKey : e.Key;   // Alt+Fx та F10 приходять як System
        var m = Keyboard.Modifiers;
        bool none = m == ModifierKeys.None, ctrl = m == ModifierKeys.Control;
        bool handled = true;

        // F-клавіші (і Del як F8) з модифікаторами чи без — за таблицею, з якої беруться й підписи рядка F-клавіш
        int fn = key == Key.Delete ? 8 : key is >= Key.F1 and <= Key.F10 ? key - Key.F1 + 1 : 0;
        if (fn > 0 && _fkeys.TryGetValue((m, fn), out var fkey))
        {
            fkey.Run();
            e.Handled = true;
            return;
        }

        switch (key)
        {
            case Key.Tab when none: Other.FocusCurrent(); break;

            case Key.T when ctrl: CycleTheme(); break;
            case Key.H when ctrl: ToggleHidden(); break;
            case Key.OemPlus when ctrl:
            case Key.Add when ctrl: ChangeFontSize(+1); break;
            case Key.OemMinus when ctrl:
            case Key.Subtract when ctrl: ChangeFontSize(-1); break;

            case Key.G when ctrl: GoTo(); break;
            case Key.U when ctrl: SwapPanels(); break;

            default: handled = false; break;
        }
        if (handled) e.Handled = true;
    }

    void RunFKey(int n)
    {
        if (Viewer.IsOpen)
        {
            if (n is 3 or 10) Viewer.Close();   // у переглядачі діють лише F3 і F10 — закрити
            return;
        }

        switch (n)
        {
            case 1: ShowHelp(); break;
            case 2: OpenTerminal(); break;
            case 3: RunSafe(ViewCurrentAsync); return;
            case 4: EditCurrent(); break;
            case 5: RunSafe(() => CopyMoveAsync(false)); return;
            case 6: RunSafe(() => CopyMoveAsync(true)); return;
            case 7: MakeDir(); break;
            case 8: RunSafe(() => DeleteAsync(false)); return;
            case 9:
            {
                bool hiddenBefore = AppSettings.Current.ShowHidden;
                int encBefore = AppSettings.Current.ArchiveCodePage;
                bool iconsBefore = AppSettings.Current.ShowIcons;
                Dialogs.Options();
                if (hiddenBefore != AppSettings.Current.ShowHidden || encBefore != AppSettings.Current.ArchiveCodePage ||
                    iconsBefore != AppSettings.Current.ShowIcons)
                    ReloadBoth();
                break;
            }
            case 10: Close(); return;
        }
        _active.FocusCurrent();
    }

    /// <summary>
    /// Запускає асинхронну команду й гарантує, що несподіваний виняток буде показано,
    /// а не загубиться в непоміченому Task.
    /// </summary>
    async void RunSafe(Func<Task> command)
    {
        try { await command(); }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Error(ex.Message);
            try
            {
                LeftPanel.Reload();
                RightPanel.Reload();
            }
            catch (Exception exception) { Error(exception.Message); }
            _active.FocusCurrent();
        }
    }

    void ShowErrors(List<string> errors)
    {
        if (errors.Count == 0) return;
        var text = string.Join("\n", errors.Take(10));
        if (errors.Count > 10) text += $"\n… (+{errors.Count - 10})";
        Error(text);
    }

    // ───────────── команди ─────────────

    void ReloadBoth()
    {
        LeftPanel.Reload();
        RightPanel.Reload();
    }

    /// <summary>Ctrl+H: показати / сховати приховані та системні файли в обох панелях.</summary>
    void ToggleHidden()
    {
        AppSettings.Current.ShowHidden = !AppSettings.Current.ShowHidden;
        AppSettings.Save();
        ReloadBoth();
        _active.FocusCurrent();
    }

    void CycleTheme()
    {
        var s = AppSettings.Current;
        s.Theme = ThemeManager.NextThemeId(s.Theme);
        ThemeManager.ApplyTheme(s.Theme);
        AppSettings.Save();
    }

    void ChangeFontSize(int delta)
    {
        var s = AppSettings.Current;
        s.FontSize = Math.Clamp(Math.Round(s.FontSize) + delta, 8, 40);
        ThemeManager.ApplyFont(this);
        AppSettings.Save();
    }

    void ShowHelp() => Dialogs.Help();

    /// <summary>F3: на каталозі — розмір, на файлі — шар переглядача (текст, hex або зображення).</summary>
    async Task ViewCurrentAsync()
    {
        if (Viewer.IsOpen) return;

        // F3 на каталозі — підрахунок його розміру
        if (_active.Current is { IsReal: true, IsDir: true } dir)
        {
            await ShowDirSizeAsync(_active, dir);
            return;
        }

        if (_active.Current is not { IsReal: true, IsDir: false } c) return;

        var panel = _active;
        string path = c.FullPath;
        if (panel.IsArchive)
        {
            // файл з архіву спершу розпаковується в тимчасову теку
            var temp = await ExtractToTempAsync(panel, c);
            if (temp == null)
            {
                panel.FocusCurrent();
                return;
            }
            path = temp;
        }

        IViewerContent content;
        string title;
        try
        {
            if (ImageViewer.IsImage(c.Ext))
            {
                // ←/→ у переглядачі перемикають зображення поточного каталогу в порядку панелі
                var images = panel.IsArchive
                    ? [path]
                    : panel.Items.Where(i => i is { IsReal: true, IsDir: false } && ImageViewer.IsImage(i.Ext)).Select(i => i.FullPath).ToList();
                var image = new ImageViewContent(path, images, panel.IsArchive ? c.FullPath : null);
                content = image;
                title = image.InitialTitle;
            }
            else
            {
                var text = new TextViewContent(path);
                content = text;
                title = panel.IsArchive ? c.FullPath : text.Title;
            }
        }
        catch (Exception ex)
        {
            Error(ex.Message);
            panel.FocusCurrent();
            return;
        }

        string? last = await OpenViewerAsync(title, content);

        // курсор панелі стає на останнє переглянуте зображення
        if (last != null && !panel.IsArchive)
        {
            var back = panel.Items.FirstOrDefault(i => string.Equals(i.FullPath, last, StringComparison.OrdinalIgnoreCase));
            if (back != null) panel.SelectItem(back);
        }
        panel.FocusCurrent();
    }

    async Task<string?> OpenViewerAsync(string title, IViewerContent content)
    {
        _viewerMode = true;
        BuildFKeyBar();
        try { return await Viewer.ShowAsync(title, content); }
        finally
        {
            _viewerMode = false;
            BuildFKeyBar();
        }
    }

    void EditCurrent()
    {
        if (_active.IsArchive) { Error(Loc.GetStringForKey("archive.noEdit")); return; }
        if (_active.Current is { IsReal: true, IsDir: false } c)
            OpenInEditor(c.FullPath);
    }

    /// <summary>Відкриває файл у зовнішньому редакторі з опцій (F9); без налаштування — у Блокноті.</summary>
    void OpenInEditor(string path)
    {
        var command = ExternalEditor.Build(AppSettings.Current.ExternalEditor, path);
        try { ExternalEditor.Start(command, path); }
        catch (Exception ex) { Error(Loc.GetStringForKey("editor.startFailed", command.FileName, ex.Message)); }
    }

    /// <summary>
    /// F2: термінал у каталозі активної панелі. Для архіву — у каталозі, де лежить архів,
    /// у списку дисків — у домашньому каталозі.
    /// </summary>
    void OpenTerminal()
    {
        var dir = _active.IsArchive ? Path.GetDirectoryName(_active.ArchivePath)! : _active.CurrentPath;
        if (dir == "") dir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        try { ExternalTerminal.Start(ExternalTerminal.Build(AppSettings.Current.ExternalTerminal, dir), dir); }
        catch (Exception ex) { Error(Loc.GetStringForKey("terminal.startFailed", ex.Message)); }
    }

    void Error(string msg) => Dialogs.Message(msg, Loc.GetStringForKey("common.error"));

    void NewFile()
    {
        if (_active.CurrentPath == "") return;
        var name = Dialogs.Prompt(Loc.GetStringForKey("cmd.newFile.title"), Loc.GetStringForKey("cmd.newFile.label"));
        if (!string.IsNullOrWhiteSpace(name))
        {
            if (_active.IsArchive)
            {
                var ap = _active;
                RunSafe(() => ArchiveCreateAsync(ap, name, isDir: false));
                return;
            }
            try
            {
                var path = Path.Combine(_active.CurrentPath, name);
                if (!File.Exists(path)) File.Create(path).Dispose();
                _active.Reload(name);
                OpenInEditor(path);
            }
            catch (Exception ex) { Error(ex.Message); }
        }
        _active.FocusCurrent();
    }

    void Rename()
    {
        if (_active.Current is not { IsReal: true } c) return;
        var name = Dialogs.Prompt(Loc.GetStringForKey("cmd.rename.title"), Loc.GetStringForKey("cmd.rename.label"), c.Name);
        if (!string.IsNullOrWhiteSpace(name) && name != c.Name)
        {
            if (_active.IsArchive)
            {
                var ap = _active;
                RunSafe(() => ArchiveRenameAsync(ap, c, name));
                return;
            }
            try
            {
                var dest = Path.Combine(Path.GetDirectoryName(c.FullPath)!, name);
                bool existsOther = (File.Exists(dest) || Directory.Exists(dest)) &&
                                   !string.Equals(dest, c.FullPath, StringComparison.OrdinalIgnoreCase);
                if (existsOther) throw new IOException(Loc.GetStringForKey("cmd.rename.exists", name));
                FileOps.Transfer(c.FullPath, dest, move: true, overwrite: false);
                _active.Reload(name);
            }
            catch (Exception ex) { Error(ex.Message); }
        }
        _active.FocusCurrent();
    }

    void MakeDir()
    {
        if (_active.CurrentPath == "") return;
        var name = Dialogs.Prompt(Loc.GetStringForKey("cmd.newDir.title"), Loc.GetStringForKey("cmd.newDir.label"));
        if (!string.IsNullOrWhiteSpace(name))
        {
            if (_active.IsArchive)
            {
                var ap = _active;
                RunSafe(() => ArchiveCreateAsync(ap, name, isDir: true));
                return;
            }
            try
            {
                Directory.CreateDirectory(Path.Combine(_active.CurrentPath, name));
                _active.Reload(name.Split('\\', '/')[0]);
            }
            catch (Exception ex) { Error(ex.Message); }
        }
        _active.FocusCurrent();
    }

    void GoTo()
    {
        var p = Dialogs.Prompt(Loc.GetStringForKey("cmd.goto.title"), Loc.GetStringForKey("cmd.goto.label"), _active.CurrentPath);
        if (!string.IsNullOrWhiteSpace(p))
        {
            p = Environment.ExpandEnvironmentVariables(p);
            if (ArchiveFs.PathExists(p)) _active.Navigate(p);
            else Error(Loc.GetStringForKey("panel.dirNotFound", p));
        }
        _active.FocusCurrent();
    }

    /// <summary>
    /// Alt+F7: вікно пошуку файлів. Початок пошуку — каталог активної панелі (у списку дисків — усі фіксовані диски).
    /// Вибраний результат відкривається в активній панелі: вона переходить у його каталог і ставить курсор на нього.
    /// </summary>
    void FindFiles()
    {
        var hit = Dialogs.Search(_active.CurrentPath);
        if (hit != null) _active.Navigate(hit.ParentPath, hit.Name);
        _active.FocusCurrent();
    }

    void SwapPanels()
    {
        string a = LeftPanel.CurrentPath, b = RightPanel.CurrentPath;
        LeftPanel.Navigate(b);
        RightPanel.Navigate(a);
        _active.FocusCurrent();
    }

    void PickDrive(FilePanel panel)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = panel,
            Placement = PlacementMode.Relative,
            HorizontalOffset = 20,
            VerticalOffset = 20,
            FontFamily = FontFamily,   // меню — окреме вікно: шрифт беремо з головного явно
            FontSize = FontSize
        };
        Grid.SetIsSharedSizeScope(menu, true);   // колонки пунктів (ім'я, мітка, тип, розмір, вільно) однакові в усіх пунктах
        // диск, на якому зараз панель (для шляху всередині архіву — диск самого архіву)
        string? currentRoot = null;
        try { currentRoot = panel.CurrentPath == "" ? null : Path.GetPathRoot(panel.CurrentPath); } catch (Exception exception) { Error(exception.Message); }

        MenuItem? current = null;
        foreach (var d in DriveInfo.GetDrives())
        {
            // колонки: диск, мітка, тип, розмір, вільно; у не готового диска (порожній привід) лише ім'я
            var cells = new[] { d.Name, "", "", "", "" };
            try
            {
                if (d.IsReady)
                {
                    cells[1] = $"[{d.VolumeLabel}]";
                    cells[2] = d.DriveType.ToString();
                    cells[3] = SizeFormat.Short(d.TotalSize);
                    cells[4] = SizeFormat.Short(d.AvailableFreeSpace) + " " + Loc.GetStringForKey("drive.free");
                }
            }
            catch (Exception exception) { Error(exception.Message); }

            var header = new Grid();
            for (int col = 0; col < cells.Length; col++)
            {
                header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, SharedSizeGroup = "drive" + col });
                var text = new TextBlock
                {
                    Text = cells[col],
                    Margin = new Thickness(0, 0, col == cells.Length - 1 ? 0 : 18, 0),
                    HorizontalAlignment = col >= 3 ? HorizontalAlignment.Right : HorizontalAlignment.Left   // розмір і вільне місце — праворуч
                };
                Grid.SetColumn(text, col);
                header.Children.Add(text);
            }
            var item = new MenuItem { Header = header };
            var root = d.Name;
            item.Click += (_, _) => panel.Navigate(root);

            if (currentRoot != null && string.Equals(root, currentRoot, StringComparison.OrdinalIgnoreCase))
            {
                item.IsChecked = true;                  // галочка біля поточного диска
                item.FontWeight = FontWeights.Bold;
                current = item;
            }
            menu.Items.Add(item);
        }

        // при відкритті меню курсор стає на поточному диску (стрілки йдуть звідти)
        if (current != null)
        {
            menu.Opened += (_, _) =>
                Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => current.Focus()));
        }
        menu.Closed += (_, _) => panel.FocusCurrent();
        menu.IsOpen = true;
    }

    // ───────────── файлові операції ─────────────

    async Task CopyMoveAsync(bool move)
    {
        var src = _active;
        var dst = Other;
        var items = src.GetTargets();
        if (items.Count == 0) return;

        if (dst.CurrentPath == "")
        {
            Error(Loc.GetStringForKey("copy.needDir"));
            src.FocusCurrent();
            return;
        }

        string what = items.Count == 1 ? $"«{items[0].Name}»" : Loc.GetStringForKey("common.itemsCount", items.Count);
        var input = Dialogs.Prompt(Loc.GetStringForKey(move ? "move.title" : "copy.title"),
            Loc.GetStringForKey(move ? "move.prompt" : "copy.prompt", what), dst.CurrentPath);
        if (string.IsNullOrWhiteSpace(input)) { src.FocusCurrent(); return; }

        // ZIP: джерело або призначення всередині архіву — окрема гілка
        string fullTarget;
        try { fullTarget = Path.GetFullPath(Path.Combine(dst.CurrentPath, Environment.ExpandEnvironmentVariables(input))); }
        catch (Exception ex) { Error(ex.Message); src.FocusCurrent(); return; }
        if (src.IsArchive || ArchiveFs.TrySplit(fullTarget, out _, out _))
        {
            await ArchiveCopyMoveAsync(move, src, items, fullTarget);
            return;
        }

        var jobs = new List<(string From, string To)>();
        try
        {
            var target = Path.GetFullPath(Path.Combine(dst.CurrentPath, Environment.ExpandEnvironmentVariables(input)));
            if (items.Count == 1 && !Directory.Exists(target))
            {
                // цільовий шлях — нове ім'я (копія/перейменування)
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                jobs.Add((items[0].FullPath, target));
            }
            else
            {
                Directory.CreateDirectory(target);
                foreach (var it in items) jobs.Add((it.FullPath, Path.Combine(target, it.Name)));
            }
        }
        catch (Exception ex) { Error(ex.Message); src.FocusCurrent(); return; }

        // про кожен елемент, що вже є в призначенні, питаємо окремо (або «Перезаписати все»);
        // решта ніщо не перезаписує, тож усі, хто лишився в jobs, обробляються з перезаписом
        string caption = Loc.GetStringForKey(move ? "op.move" : "op.copy");
        var exists = jobs.Select(j =>
            !string.Equals(Path.GetFullPath(j.From), Path.GetFullPath(j.To), StringComparison.OrdinalIgnoreCase) &&
            (File.Exists(j.To) || Directory.Exists(j.To))).ToList();
        var skip = ConflictResolver.Resolve(exists, (i, number, total) =>
            Dialogs.AskOverwrite(total > 1 ? $"{caption} ({number}/{total})" : caption,
                Path.GetFileName(jobs[i].To), Path.GetDirectoryName(jobs[i].To) ?? "",
                Directory.Exists(jobs[i].From), offerAll: number < total,
                source: FileStamp.FromPath(jobs[i].From), existing: FileStamp.FromPath(jobs[i].To)));
        if (skip == null) { src.FocusCurrent(); return; }
        jobs = jobs.Where((_, i) => !skip[i]).ToList();
        if (jobs.Count == 0) { src.FocusCurrent(); return; }

        var errors = new List<string>();
        bool cancelled = await RunOperationAsync(caption, isBytes: true, errors: errors,
            estimate: ct => FileOps.EstimateBytes(jobs, move, ct),
            work: ctx =>
            {
                ctx.ItemCount = jobs.Count;
                for (int i = 0; i < jobs.Count; i++)
                {
                    ctx.Ct.ThrowIfCancellationRequested();
                    var job = jobs[i];
                    ctx.ItemIndex = i + 1;
                    ctx.CurrentName = Path.GetFileName(job.From);
                    ctx.Report(force: true);
                    try { FileOps.Transfer(job.From, job.To, move, overwrite: true, ctx); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { errors.Add($"{Path.GetFileName(job.From)}: {ex.Message}"); }
                }
            });

        if (cancelled) errors.Insert(0, Loc.GetStringForKey("op.cancelledCopy"));
        ShowErrors(errors);
        src.Reload(keepMarks: false);   // оброблені елементи більше не позначені
        dst.Reload();
        src.FocusCurrent();
    }

    /// <summary>
    /// Виконує роботу у фоні з вікном прогресу (з'являється, якщо операція триває довше ~0,25 с).
    /// Повертає true, якщо користувач скасував операцію.
    /// </summary>
    async Task<bool> RunOperationAsync(string title, bool isBytes, Action<OpContext> work,
                                       Func<CancellationToken, long>? estimate = null,
                                       List<string>? errors = null)
    {
        using var cts = new CancellationTokenSource();
        var dlg = new ProgressDialog(title, cts);
        var ctx = new OpContext
        {
            Ct = cts.Token,
            IsBytes = isBytes,
            Errors = errors,   // помилки файлів усередині каталогів збираються сюди з фонового потоку
            Progress = new Progress<OpProgress>(dlg.Update)   // створено в UI-потоці → звіти повертаються в нього
        };

        bool cancelled = false;
        var oldTitle = Title;
        var keepActive = _active;
        _lockActive = true;
        Title = "TwinPane — " + title.ToLowerInvariant() + "…";
        _busy = true;

        var task = Task.Run(() =>
        {
            try
            {
                if (estimate != null) ctx.TotalBytes = estimate(ctx.Ct);
                work(ctx);
            }
            catch (OperationCanceledException) { cancelled = true; }
        }, cts.Token);

        try
        {
            if (await Task.WhenAny(task, Task.Delay(250, cts.Token)) != task)
            {
                // поки відкрито запит пароля, діалог прогресу не показуємо: він опинився б над запитом
                while (!task.IsCompleted && _prompting > 0) await Task.WhenAny(task, Task.Delay(100, cts.Token));
                if (!task.IsCompleted) dlg.Show();
            }
            await task;
        }
        finally
        {
            _busy = false;
            Title = oldTitle;
            dlg.Finish();

            // замок знімаємо, коли вже відпрацюють відкладені зміни фокуса (вони йдуть із пріоритетом Input),
            // і повертаємо фокус у ту саму панель, з якої почали
            await Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                _lockActive = false;
                SetActive(keepActive);
                keepActive.FocusCurrent();
            }));
        }
        return cancelled;
    }

    // ───────────── ZIP як віртуальний каталог ─────────────

    /// <summary>
    /// Запит пароля до архіву. Викликається з будь-якого потоку: з фонового (під час розпаковування)
    /// фоновий потік чекає, поки користувач закриє діалог.
    /// </summary>
    string? AskArchivePassword(string archive, bool wrong)
    {
        if (Dispatcher.CheckAccess()) return ShowPasswordDialog(archive, wrong);
        return Dispatcher.Invoke(() => ShowPasswordDialog(archive, wrong));
    }

    string? ShowPasswordDialog(string archive, bool wrong)
    {
        // Якщо діалог прогресу вже відкрито, запит пароля лягає над ним (стек діалогів); якщо ще ні — прогрес зачекає (_prompting).
        _prompting++;
        try { return Dialogs.AskArchivePassword(archive, wrong); }
        finally { _prompting--; }
    }

    /// <summary>
    /// Рахує розмір каталогу (з підкаталогами) у фоні, з прогресом і скасуванням; результат показується
    /// у повідомленні й залишається в колонці «Розмір» до оновлення панелі.
    /// </summary>
    async Task ShowDirSizeAsync(FilePanel panel, FileItem dir)
    {
        DirStats stats = default;
        string? archive = panel.ArchivePath;
        bool cancelled = await RunOperationAsync(Loc.GetStringForKey("op.dirsize"), isBytes: true, work: ctx =>
        {
            ctx.ItemCount = 1;
            ctx.ItemIndex = 1;
            ctx.CurrentName = dir.Name;
            ctx.Report(force: true);

            if (archive != null)
            {
                stats = ArchiveFs.MeasureDirectory(archive, dir.EntryName!, ctx.Ct);
                return;
            }

            // проміжний результат показуємо в рядку під смугою: загальний обсяг наперед невідомий
            stats = FileOps.MeasureDirectory(dir.FullPath, ctx.Ct, s =>
            {
                ctx.CurrentName = $"{dir.Name}   {ProgressDialog.Fmt(s.Bytes)}  ·  {s.Files:N0}";
                ctx.Report();
            });
        });

        if (cancelled)
        {
            panel.FocusCurrent();
            return;
        }

        panel.SetDirSize(dir, stats.Bytes);

        string text = Loc.GetStringForKey("dirsize.result", dir.Name, stats.Files, stats.Dirs,
                                          ProgressDialog.Fmt(stats.Bytes), stats.Bytes);
        if (stats.Skipped > 0) text += "\n\n" + Loc.GetStringForKey("dirsize.skipped", stats.Skipped);
        Dialogs.Message(text, Loc.GetStringForKey("op.dirsize"));
        panel.FocusCurrent();
    }

    /// <summary>Розпаковує файл з архіву в тимчасову теку (з прогресом). null — скасовано.</summary>
    async Task<string?> ExtractToTempAsync(FilePanel panel, FileItem c)
    {
        string arch = panel.ArchivePath!;
        string entry = c.EntryName!;
        string? result = null;
        bool cancelled = await RunOperationAsync(Loc.GetStringForKey("op.extract"), isBytes: true, work: ctx =>
        {
            ctx.ItemCount = 1;
            ctx.ItemIndex = 1;
            ctx.TotalBytes = c.Size;
            result = ArchiveFs.ExtractToTemp(arch, entry, ctx);
        });
        return cancelled ? null : result;
    }

    void OnArchiveFile(FilePanel panel, FileItem it) => RunSafe(async () =>
    {
        var temp = await ExtractToTempAsync(panel, it);
        if (temp != null) Process.Start(new ProcessStartInfo(temp) { UseShellExecute = true });
        panel.FocusCurrent();
    });

    /// <summary>Виконує зміну архіву у фоні, потім перечитує панелі.</summary>
    async Task ArchiveModifyAsync(FilePanel panel, Action<OpContext> work, string? select)
    {
        var errors = new List<string>();
        await RunOperationAsync(Loc.GetStringForKey("op.archive"), isBytes: true, errors: errors, work: work);
        ShowErrors(errors);
        panel.Reload(select);
        if (!ReferenceEquals(panel, Other)) Other.Reload();
        panel.FocusCurrent();
    }

    /// <summary>7z і RAR відкриваються лише для читання: змінювати можна тільки ZIP.</summary>
    static void EnsureWritable(FilePanel panel)
    {
        var reason = ArchiveFs.ReadOnlyReason(panel.ArchivePath!);
        if (reason != null) throw new IOException(reason);
    }

    async Task ArchiveCreateAsync(FilePanel panel, string name, bool isDir)
    {
        EnsureWritable(panel);
        string clean = name.Replace('\\', '/').Trim('/');
        if (clean.Length == 0) return;
        string arch = panel.ArchivePath!;
        string entry = ArchiveFs.JoinInner(panel.InnerPath, clean);
        await ArchiveModifyAsync(panel, ctx =>
        {
            if (isDir) ArchiveFs.MakeDir(arch, entry, ctx);
            else ArchiveFs.NewFile(arch, entry, ctx);
        }, clean.Split('/')[0]);
    }

    async Task ArchiveRenameAsync(FilePanel panel, FileItem c, string name)
    {
        EnsureWritable(panel);
        if (name.IndexOfAny(['/', '\\']) >= 0) throw new IOException(Loc.GetStringForKey("archive.badName"));
        string arch = panel.ArchivePath!;
        string oldEntry = c.EntryName!;
        string newEntry = ArchiveFs.JoinInner(panel.InnerPath, name);
        bool isDir = c.IsDir;
        await ArchiveModifyAsync(panel, ctx => ArchiveFs.Rename(arch, oldEntry, isDir, newEntry, ctx), name);
    }

    async Task DeleteInArchiveAsync(FilePanel panel, List<FileItem> items)
    {
        EnsureWritable(panel);
        string what = items.Count == 1 ? $"«{items[0].Name}»" : Loc.GetStringForKey("common.itemsCount", items.Count);
        if (!Dialogs.Confirm(Loc.GetStringForKey("delete.confirmPermanent", what), Loc.GetStringForKey("op.delete"), defaultYes: false))
        {
            panel.FocusCurrent();
            return;
        }

        string arch = panel.ArchivePath!;
        var entries = items.Select(i => (i.EntryName!, i.IsDir)).ToList();
        int idx = panel.CurrentIndex;
        var errors = new List<string>();
        await RunOperationAsync(Loc.GetStringForKey("op.delete"), isBytes: false, errors: errors, work: ctx =>
        {
            ctx.ItemCount = entries.Count;
            ctx.TotalBytes = entries.Count;
            ArchiveFs.DeleteEntries(arch, entries, ctx);
        });

        ShowErrors(errors);
        panel.Reload(keepMarks: false);
        panel.SelectIndex(idx);
        if (!ReferenceEquals(panel, Other)) Other.Reload();
    }

    /// <summary>
    /// Копіювання / переміщення, де джерело або призначення — ZIP: розпакування на диск, додавання з диска,
    /// або (між архівами) через тимчасову теку. При «переміщенні» джерело видаляється лише для тих елементів,
    /// які оброблено повністю.
    /// </summary>
    async Task ArchiveCopyMoveAsync(bool move, FilePanel src, List<FileItem> items, string target)
    {
        bool toArchive = ArchiveFs.TrySplit(target, out var tArch, out var tInner);
        string? sArch = src.ArchivePath;
        bool srcIsArchive = sArch != null;
        bool sameArchive = srcIsArchive && toArchive && (string.Equals(sArch, tArch, StringComparison.OrdinalIgnoreCase) || FileIdentity.Same(sArch!, tArch));

        // 7z, RAR і зашифровані ZIP — лише читання: з них можна копіювати (розпаковувати),
        // але не переміщувати, і не додавати в них
        string? readOnly = toArchive ? ArchiveFs.ReadOnlyReason(tArch) : null;
        if (readOnly == null && move && srcIsArchive) readOnly = ArchiveFs.ReadOnlyReason(sArch!);
        if (readOnly != null)
        {
            Error(readOnly);
            src.FocusCurrent();
            return;
        }

        // кожному елементу — призначення: шлях на диску або повне ім'я запису в архіві
        var jobs = new List<(FileItem Item, string Dest)>();
        try
        {
            bool targetIsDir = toArchive ? ArchiveFs.DirExists(tArch, tInner) : Directory.Exists(target);
            bool single = items.Count == 1 && !targetIsDir;   // цільовий шлях — нове ім'я
            if (!toArchive) Directory.CreateDirectory(single ? Path.GetDirectoryName(target)! : target);

            foreach (var it in items)
            {
                string dest = toArchive
                    ? (single ? tInner : ArchiveFs.JoinInner(tInner, it.Name))
                    : (single ? target : Path.Combine(target, it.Name));

                if (sameArchive)
                {
                    if (string.Equals(it.EntryName, dest, StringComparison.OrdinalIgnoreCase)) continue;
                    if (it.IsDir && (dest + "/").StartsWith(it.EntryName + "/", StringComparison.OrdinalIgnoreCase))
                        throw new IOException(Loc.GetStringForKey("fileops.selfCopy"));
                }
                jobs.Add((it, dest));
            }
        }
        catch (Exception ex) { Error(ex.Message); src.FocusCurrent(); return; }

        if (jobs.Count == 0) { src.FocusCurrent(); return; }

        // про кожен елемент, що вже є в призначенні, питаємо окремо (або «Перезаписати все»);
        // усі, хто лишився в jobs, або не мають конфлікту, або їх дозволено перезаписати
        string caption = Loc.GetStringForKey(move ? "op.move" : "op.copy");
        var existing = toArchive ? ArchiveFs.FindExisting(tArch, jobs.Select(j => j.Dest)) : null;
        var exists = jobs.Select(j => existing != null
            ? existing.ContainsKey(j.Dest)
            : File.Exists(j.Dest) || Directory.Exists(j.Dest)).ToList();
        var skip = ConflictResolver.Resolve(exists, (i, number, total) =>
        {
            string dest = jobs[i].Dest;
            string name, folder;
            if (toArchive)
            {
                int slash = dest.LastIndexOf('/');
                name = ArchiveFs.LastSegment(dest);
                folder = ArchiveFs.Combine(tArch, slash < 0 ? "" : dest[..slash]);
            }
            else
            {
                name = Path.GetFileName(dest);
                folder = Path.GetDirectoryName(dest) ?? "";
            }
            var existingStamp = existing != null && existing.TryGetValue(dest, out var existingEntry)
                ? FileStamp.FromEntry(existingEntry)
                : FileStamp.FromPath(dest);
            return Dialogs.AskOverwrite(total > 1 ? $"{caption} ({number}/{total})" : caption,
                name, folder, jobs[i].Item.IsDir, offerAll: number < total,
                source: FileStamp.FromItem(jobs[i].Item), existing: existingStamp);
        });
        if (skip == null) { src.FocusCurrent(); return; }
        jobs = jobs.Where((_, i) => !skip[i]).ToList();
        if (jobs.Count == 0) { src.FocusCurrent(); return; }

        var errors = new List<string>();

        long Estimate(CancellationToken ct)
        {
            long total = 0;
            if (srcIsArchive)
            {
                total = ArchiveFs.SizeOf(sArch!, jobs.Select(j => (j.Item.EntryName!, j.Item.IsDir)).ToList(), ct);
                if (toArchive) total *= 2;   // розпакування + додавання
            }
            else
            {
                foreach (var j in jobs) total += FileOps.SizeOf(j.Item.FullPath, ct);
            }
            return total;
        }

        void DeleteDone(bool[] done, OpContext ctx)
        {
            var del = jobs.Where((_, i) => done[i]).Select(j => (j.Item.EntryName!, j.Item.IsDir)).ToList();
            if (del.Count > 0) ArchiveFs.DeleteEntries(sArch!, del, ctx);
        }

        void Work(OpContext ctx)
        {
            ctx.ItemCount = jobs.Count;

            if (srcIsArchive && !toArchive)
            {
                // архів → диск
                var extractJobs = jobs.Select(j => (j.Item.EntryName!, j.Item.IsDir, j.Dest)).ToList();
                var done = ArchiveFs.Extract(sArch!, extractJobs, true, ctx, errors);
                if (move) DeleteDone(done, ctx);
            }
            else if (!srcIsArchive)
            {
                // диск → архів
                var addJobs = jobs.Select(j => (j.Item.FullPath, j.Dest)).ToList();
                var done = ArchiveFs.AddFiles(tArch, addJobs, true, ctx, errors);
                if (move)
                {
                    for (int i = 0; i < jobs.Count; i++)
                    {
                        if (!done[i]) continue;
                        try { FileOps.Delete(jobs[i].Item.FullPath, jobs[i].Item.IsDir, permanent: true, ctx); }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception ex) { errors.Add($"{jobs[i].Item.Name}: {ex.Message}"); }
                    }
                }
            }
            else
            {
                // архів → архів: через тимчасову теку
                string stage = ArchiveFs.NewStageDir();
                try
                {
                    var extractJobs = jobs.Select(j => (j.Item.EntryName!, j.Item.IsDir, Path.Combine(stage, j.Item.Name))).ToList();
                    var extracted = ArchiveFs.Extract(sArch!, extractJobs, true, ctx, errors);

                    var idx = Enumerable.Range(0, jobs.Count).Where(i => extracted[i]).ToList();
                    var addJobs = idx.Select(i => (extractJobs[i].Item3, jobs[i].Dest)).ToList();
                    var added = ArchiveFs.AddFiles(tArch, addJobs, true, ctx, errors);

                    if (move)
                    {
                        var ok = new bool[jobs.Count];
                        for (int k = 0; k < idx.Count; k++) ok[idx[k]] = added[k];
                        DeleteDone(ok, ctx);
                    }
                }
                finally { ArchiveFs.DeleteStage(stage); }
            }
        }

        bool cancelled = await RunOperationAsync(caption, isBytes: true, errors: errors, estimate: Estimate, work: Work);

        if (cancelled) errors.Insert(0, Loc.GetStringForKey("op.cancelledCopy"));
        ShowErrors(errors);
        src.Reload(keepMarks: false);
        if (!ReferenceEquals(src, Other)) Other.Reload();
        src.FocusCurrent();
    }

    async Task DeleteAsync(bool permanent)
    {
        var panel = _active;
        var items = panel.GetTargets();
        if (items.Count == 0) return;

        if (panel.IsArchive) { await DeleteInArchiveAsync(panel, items); return; }

        string what = items.Count == 1 ? $"«{items[0].Name}»" : Loc.GetStringForKey("common.itemsCount", items.Count);
        string q = Loc.GetStringForKey(permanent ? "delete.confirmPermanent" : "delete.confirmRecycle", what);
        if (!Dialogs.Confirm(q, Loc.GetStringForKey("op.delete"), defaultYes: !permanent))   // назавжди — Enter за замовчуванням «Ні»
        {
            panel.FocusCurrent();
            return;
        }

        int idx = panel.CurrentIndex;
        var errors = new List<string>();
        bool cancelled = await RunOperationAsync(Loc.GetStringForKey("op.delete"), isBytes: false, errors: errors, work: ctx =>
        {
            ctx.ItemCount = items.Count;
            ctx.TotalBytes = items.Count;
            for (int i = 0; i < items.Count; i++)
            {
                ctx.Ct.ThrowIfCancellationRequested();
                var it = items[i];
                ctx.ItemIndex = i + 1;
                ctx.DoneBytes = i;
                ctx.CurrentName = it.Name;
                ctx.Report(force: true);
                try { FileOps.Delete(it.FullPath, it.IsDir, permanent, ctx); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { errors.Add($"{it.Name}: {ex.Message}"); }
            }
        });

        if (cancelled) errors.Insert(0, Loc.GetStringForKey("op.cancelledDelete"));
        ShowErrors(errors);

        // Без повного перечитування: з наявного списку прибираємо лише те, чого вже немає на диску.
        // Дворазова перебудова обох списків (ItemsSource) і давала видиме мигтіння.
        panel.RemoveMissing(items);
        panel.SelectIndex(idx);

        // сусідню панель оновлюємо лише якщо вона показує той самий каталог або її каталог зник
        var other = Other;
        if (!ReferenceEquals(panel, other) && other.CurrentPath != "" &&
            (string.Equals(other.CurrentPath, panel.CurrentPath, StringComparison.OrdinalIgnoreCase) ||
             !ArchiveFs.PathExists(other.CurrentPath)))
            other.Reload();
    }
}
