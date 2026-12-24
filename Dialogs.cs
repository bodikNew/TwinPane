using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace TwinPane;

public static class Dialogs
{
    /// <summary>Шар внутрішніх діалогів головного вікна; виставляє MainWindow. До цього (і в аварійних випадках) діалоги не показуються.</summary>
    public static DialogLayer? Host { get; set; }

    /// <summary>Чи відкрито зараз хоча б один внутрішній діалог.</summary>
    public static bool IsOpen => Host?.IsOpen == true;

    /// <summary>Створення й показ діалогу мають іти в UI-потоці: з іншого потоку виклик переносимо туди й чекаємо відповіді.</summary>
    static T OnUi<T>(DialogLayer host, Func<T> show) =>
        host.Dispatcher.CheckAccess() ? show() : host.Dispatcher.Invoke(show);

    static TextBlock Text(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    /// <summary>Повідомлення з кнопкою OK (помилка, відомості). Повертається після закриття.</summary>
    public static void Message(string text, string title)
    {
        var host = Host;
        if (host == null)
        {
            MessageBox.Show(text, title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        OnUi(host, () => host.Show(title, Text(text),
            new[] { new DialogButton<bool>(Loc.GetStringForKey("common.ok"), () => true, IsDefault: true) }, true));
    }

    /// <summary>
    /// Запитання «Так / Ні». Esc відповідає «Ні». defaultYes — яка кнопка спрацьовує на Enter: для небезпечних
    /// дій (видалення назавжди) краще false.
    /// </summary>
    public static bool Confirm(string text, string title, bool defaultYes = true)
    {
        var host = Host;
        if (host == null)
            return MessageBox.Show(text, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

        return OnUi(host, () => host.Show(title, Text(text), new[]
        {
            new DialogButton<bool>(Loc.GetStringForKey("common.yes"), () => true, defaultYes),
            new DialogButton<bool>(Loc.GetStringForKey("common.no"), () => false, !defaultYes)
        }, false));
    }

    /// <summary>Запит рядка. null — користувач скасував; інакше введений текст без крайніх пробілів.</summary>
    public static string? Prompt(string title, string label, string initial = "")
    {
        var host = Host;
        if (host == null) return null;

        return OnUi<string?>(host, () =>
        {
            var box = new TextBox { Text = initial, Margin = new Thickness(0, 8, 0, 0) };
            return host.Show<string?>(title, new StackPanel { Children = { Text(label), box } }, new[]
            {
                new DialogButton<string?>(Loc.GetStringForKey("common.ok"), () => box.Text.Trim(), true),
                new DialogButton<string?>(Loc.GetStringForKey("common.cancel"), () => null)
            }, null, focus: box, onShown: box.SelectAll);
        });
    }

    /// <summary>
    /// Запит про елемент, що вже існує в призначенні: два рядки порівняння (новий і існуючий: розмір і дата зміни;
    /// більший розмір і новіша дата виділені жирним), а далі — перезаписати, пропустити або скасувати операцію.
    /// Коли конфліктів кілька, є ще «Перезаписати все» і «Пропустити все» (вони знімають запити для решти). Esc — «Скасувати».
    /// </summary>
    public static OverwriteAnswer AskOverwrite(string title, string name, string folder, bool isDir, bool offerAll,
                                               FileStamp source, FileStamp existing)
    {
        var host = Host;
        if (host == null) return OverwriteAnswer.Cancel;

        string text = Loc.GetStringForKey(isDir ? "overwrite.dir" : "overwrite.file", name, folder);
        string question = Loc.GetStringForKey(isDir ? "overwrite.askDir" : "overwrite.askFile");
        var buttons = new List<DialogButton<OverwriteAnswer>>
        {
            new(Loc.GetStringForKey("overwrite.yes"), () => OverwriteAnswer.Overwrite, true)
        };
        if (offerAll) buttons.Add(new(Loc.GetStringForKey("overwrite.all"), () => OverwriteAnswer.OverwriteAll));
        buttons.Add(new(Loc.GetStringForKey("overwrite.skip"), () => OverwriteAnswer.Skip));
        if (offerAll) buttons.Add(new(Loc.GetStringForKey("overwrite.skipAll"), () => OverwriteAnswer.SkipAll));
        buttons.Add(new(Loc.GetStringForKey("common.cancel"), () => OverwriteAnswer.Cancel));

        return OnUi(host, () => host.Show(title, OverwriteBody(text, question, isDir, source, existing), buttons, OverwriteAnswer.Cancel));
    }

    /// <summary>Текст запиту, під ним таблиця «новий / існуючий» (розмір, дата) і запитання.</summary>
    static UIElement OverwriteBody(string text, string question, bool isDir, FileStamp source, FileStamp existing)
    {
        var grid = new Grid { Margin = new Thickness(0, 12, 0, 12) };
        for (int c = 0; c < 3; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        void Cell(int row, int col, string value, bool bold, bool right)
        {
            var t = new TextBlock
            {
                Text = value,
                FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
                HorizontalAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, col == 2 ? 0 : 20, 0)
            };
            Grid.SetRow(t, row);
            Grid.SetColumn(t, col);
            grid.Children.Add(t);
        }

        void AddRow(int row, string label, FileStamp me, FileStamp other)
        {
            bool bigger = me.Size is long a && other.Size is long b && a > b;
            bool newer = me.Modified is DateTime x && other.Modified is DateTime y && x > y;
            string size = isDir ? Loc.GetStringForKey("list.dir") : me.Size is long n ? n.ToString("N0") : "—";
            string date = me.Modified is DateTime m ? m.ToString("dd.MM.yy HH:mm:ss") : "—";
            Cell(row, 0, label, false, false);
            Cell(row, 1, size, bigger, true);
            Cell(row, 2, date, newer, false);
        }
        AddRow(0, Loc.GetStringForKey("overwrite.new"), source, existing);
        AddRow(1, Loc.GetStringForKey("overwrite.existing"), existing, source);

        return new StackPanel { Children = { Text(text), grid, Text(question) } };
    }

    /// <summary>Запит пароля до архіву. null — користувач скасував.</summary>
    public static string? AskArchivePassword(string archive, bool wrong)
    {
        var host = Host;
        if (host == null) return null;

        string text = Loc.GetStringForKey("archive.passwordPrompt", Path.GetFileName(archive));
        if (wrong) text = Loc.GetStringForKey("archive.passwordWrong", Path.GetFileName(archive)) + "\n\n" + text;

        return OnUi<string?>(host, () =>
        {
            var box = new PasswordBox { Margin = new Thickness(0, 8, 0, 0) };
            return host.Show<string?>(Loc.GetStringForKey("archive.passwordTitle"),
                new StackPanel { Children = { Text(text), box } }, new[]
                {
                    new DialogButton<string?>(Loc.GetStringForKey("common.ok"), () => box.Password, true),
                    new DialogButton<string?>(Loc.GetStringForKey("common.cancel"), () => null)
                }, null, focus: box);
        });
    }

    /// <summary>Довідка (F1) у внутрішньому діалозі: розділи з клавішами, що прокручуються; F1 і Esc закривають.</summary>
    public static void Help()
    {
        var host = Host;
        if (host == null) return;

        OnUi(host, () =>
        {
            var scroll = HelpContent.Build();
            DialogHandle<bool>? handle = null;
            handle = host.Open(Loc.GetStringForKey("help.title"), scroll,
                new[] { new DialogButton<bool>(Loc.GetStringForKey("common.ok"), () => true, IsDefault: true) }, true,
                onKey: key => HelpContent.HandleKey(scroll, key, () => handle!.Close(true)),
                minWidth: 760);
            return handle.Wait();
        });
    }

    /// <summary>
    /// Пошук файлів (Alt+F7) у внутрішньому діалозі на весь простір вікна. Повертає вибраний результат
    /// (щоб перейти до нього) або null, якщо діалог закрито без вибору.
    /// </summary>
    public static SearchHit? Search(string startPath)
    {
        var host = Host;
        if (host == null) return null;

        return OnUi<SearchHit?>(host, () =>
        {
            var view = new SearchView(startPath);
            DialogHandle<SearchHit?>? handle = null;
            handle = host.Open<SearchHit?>(Loc.GetStringForKey("search.title"), view, new[]
            {
                new DialogButton<SearchHit?>(Loc.GetStringForKey("search.start"), () => { view.StartOrStop(); return null; }, IsDefault: true, Closes: false),
                new DialogButton<SearchHit?>(Loc.GetStringForKey("search.goto"), () => view.Selected),
                new DialogButton<SearchHit?>(Loc.GetStringForKey("search.close"), () => null)
            }, null,
                focus: view.InitialFocus,
                onShown: view.SelectMask,
                onEscape: () => { if (view.IsRunning) view.Stop(); else handle!.Close(null); },   // Esc спершу зупиняє пошук, вдруге закриває
                onKey: key =>
                {
                    // Enter у списку з вибраним результатом — перейти до нього (а не почати пошук наново)
                    if (key != Key.Enter || !view.ResultIsFocused) return false;
                    handle!.Close(view.Selected);
                    return true;
                },
                minWidth: 700, fill: true);

            handle.Buttons[1].IsEnabled = false;   // «Перейти» стає доступною, коли є вибраний результат
            view.HasSelectionChanged += has => handle!.Buttons[1].IsEnabled = has;
            view.ResultActivated += () => handle!.Close(view.Selected);
            view.RunningChanged += running =>
            {
                handle!.Buttons[0].Content = Loc.GetStringForKey(running ? "search.stop" : "search.start");
                if (running) handle.Buttons[0].Focus();   // поля заблоковано: фокус лишається на кнопці «Зупинити»
            };
            handle.Closed += view.Shutdown;
            return handle.Wait();
        });
    }

    /// <summary>Діалог опцій: мова, схема, шрифт, розмір… Зміни видно одразу; «Скасувати» повертає все назад.</summary>
    public static void Options()
    {
        var host = Host;
        if (host == null) return;
        OnUi(host, () =>
        {
            OptionsCore(host);
            return true;
        });
    }

    static void OptionsCore(DialogLayer host)
    {
        var owner = Window.GetWindow(host)!;   // шар лежить у головному вікні; шрифт застосовується до нього
        var settings = AppSettings.Current;
        var backup = (settings.Theme, settings.FontFamily, settings.FontSize, settings.MonoOnly, settings.Language, settings.ShowHidden, settings.ArchiveCodePage, settings.ShowIcons);
        bool init = true;

        DialogHandle<bool>? handle = null;
        TextBlock lblLang = null!, lblTheme = null!, lblFont = null!, lblSize = null!, lblEnc = null!, lblEditor = null!, lblTerminal = null!;

        var langBox = new ComboBox { ItemsSource = Loc.Languages, DisplayMemberPath = "Name", SelectedValuePath = "Id" };
        langBox.SelectedValue = Loc.Current;
        var themeBox = new ComboBox { ItemsSource = ThemeManager.All, DisplayMemberPath = "Title", SelectedValuePath = "Id" };
        themeBox.SelectedValue = settings.Theme;
        var encBox = new ComboBox { ItemsSource = ArchiveEncodingInfo.All, DisplayMemberPath = "Title", SelectedValuePath = "Id" };
        encBox.SelectedValue = settings.ArchiveCodePage;
        var monoCheck = new CheckBox { Content = Loc.GetStringForKey("options.mono"), IsChecked = settings.MonoOnly };
        var hiddenCheck = new CheckBox { Content = Loc.GetStringForKey("options.showHidden"), IsChecked = settings.ShowHidden };
        var iconsCheck = new CheckBox { Content = Loc.GetStringForKey("options.showIcons"), IsChecked = settings.ShowIcons };
        var fontBox = new ComboBox();
        var sizeBox = new ComboBox();

        // зовнішні редактор і термінал: рядок команди + кнопка вибору програми; зберігаються за «OK»
        (TextBox Box, Button Browse, DockPanel Panel) ProgramField(string value, string hintKey, string browseKey)
        {
            var box = new TextBox
            {
                Text = value,
                VerticalContentAlignment = VerticalAlignment.Center,
                ToolTip = Loc.GetStringForKey(hintKey)
            };
            var browse = new Button
            {
                Content = "…",
                Width = 28,
                MinWidth = 28,
                Padding = new Thickness(0, 3, 0, 3),
                Margin = new Thickness(6, 0, 0, 0),
                ToolTip = Loc.GetStringForKey(browseKey)
            };
            browse.Click += (_, _) =>
            {
                var dialog = new Microsoft.Win32.OpenFileDialog
                {
                    Title = Loc.GetStringForKey(browseKey),
                    Filter = Loc.GetStringForKey("options.filterPrograms") + "|*.exe;*.bat;*.cmd|" +
                             Loc.GetStringForKey("options.filterAll") + "|*.*",
                    CheckFileExists = true
                };
                if (dialog.ShowDialog(owner) == true)
                    box.Text = dialog.FileName.Contains(' ') ? "\"" + dialog.FileName + "\"" : dialog.FileName;
            };
            var panel = new DockPanel();
            DockPanel.SetDock(browse, Dock.Right);
            panel.Children.Add(browse);
            panel.Children.Add(box);
            return (box, browse, panel);
        }
        var editor = ProgramField(settings.ExternalEditor, "options.editorHint", "options.editorBrowse");
        var terminal = ProgramField(settings.ExternalTerminal, "options.terminalHint", "options.terminalBrowse");

        void Apply()
        {
            if (init) return;
            ThemeManager.ApplyTheme(settings.Theme);
            ThemeManager.ApplyFont(owner);
        }

        void FillFonts()
        {
            fontBox.ItemsSource = ThemeManager.FontNames(monoCheck.IsChecked == true, settings.FontFamily);
            fontBox.SelectedItem = settings.FontFamily;
        }

        // Переписує тексти самого діалогу після зміни мови (заголовки схем беруться з Loc заново).
        void Retext()
        {
            bool prev = init;
            init = true;
            if (handle != null)
            {
                handle.Title = Loc.GetStringForKey("options.title");
                handle.Buttons[0].Content = Loc.GetStringForKey("common.ok");
                handle.Buttons[1].Content = Loc.GetStringForKey("common.cancel");
            }
            lblLang.Text = Loc.GetStringForKey("options.language");
            lblTheme.Text = Loc.GetStringForKey("options.theme");
            lblFont.Text = Loc.GetStringForKey("options.font");
            lblSize.Text = Loc.GetStringForKey("options.size");
            monoCheck.Content = Loc.GetStringForKey("options.mono");
            hiddenCheck.Content = Loc.GetStringForKey("options.showHidden");
            iconsCheck.Content = Loc.GetStringForKey("options.showIcons");
            lblEnc.Text = Loc.GetStringForKey("options.archiveEncoding");
            lblEditor.Text = Loc.GetStringForKey("options.editor");
            editor.Box.ToolTip = Loc.GetStringForKey("options.editorHint");
            editor.Browse.ToolTip = Loc.GetStringForKey("options.editorBrowse");
            lblTerminal.Text = Loc.GetStringForKey("options.terminal");
            terminal.Box.ToolTip = Loc.GetStringForKey("options.terminalHint");
            terminal.Browse.ToolTip = Loc.GetStringForKey("options.terminalBrowse");
            themeBox.ItemsSource = null;
            themeBox.ItemsSource = ThemeManager.All;
            themeBox.SelectedValue = settings.Theme;
            encBox.ItemsSource = null;
            encBox.ItemsSource = ArchiveEncodingInfo.All;
            encBox.SelectedValue = settings.ArchiveCodePage;
            init = prev;
        }

        langBox.SelectionChanged += (_, _) =>
        {
            if (init || langBox.SelectedValue is not string id) return;
            settings.Language = id;
            Loc.SetLanguage(id);   // MainWindow і панелі оновлюються за подією Loc.Changed
            Retext();
        };
        themeBox.SelectionChanged += (_, _) =>
        {
            if (themeBox.SelectedValue is string id) { settings.Theme = id; Apply(); }
        };
        fontBox.SelectionChanged += (_, _) =>
        {
            if (fontBox.SelectedItem is string f) { settings.FontFamily = f; Apply(); }
        };
        sizeBox.SelectionChanged += (_, _) =>
        {
            if (sizeBox.SelectedItem is double d) { settings.FontSize = d; Apply(); }
        };
        monoCheck.Click += (_, _) => { settings.MonoOnly = monoCheck.IsChecked == true; FillFonts(); };
        hiddenCheck.Click += (_, _) => settings.ShowHidden = hiddenCheck.IsChecked == true;
        iconsCheck.Click += (_, _) => settings.ShowIcons = iconsCheck.IsChecked == true;
        encBox.SelectionChanged += (_, _) =>
        {
            if (encBox.SelectedValue is int id) settings.ArchiveCodePage = id;
        };

        FillFonts();
        var sizes = new List<double> { 9, 10, 11, 12, 13, 14, 15, 16, 18, 20, 22, 24, 28, 32 };
        if (!sizes.Contains(Math.Round(settings.FontSize))) sizes.Add(Math.Round(settings.FontSize));
        sizes.Sort();
        sizeBox.ItemsSource = sizes;
        sizeBox.SelectedItem = Math.Round(settings.FontSize);
        init = false;

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int i = 0; i < 10; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        TextBlock Row(int r, string label, FrameworkElement c)
        {
            var t = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 10) };
            Grid.SetRow(t, r);
            grid.Children.Add(t);
            c.Margin = new Thickness(0, 0, 0, 10);
            Grid.SetRow(c, r);
            Grid.SetColumn(c, 1);
            grid.Children.Add(c);
            return t;
        }
        lblLang = Row(0, Loc.GetStringForKey("options.language"), langBox);
        lblTheme = Row(1, Loc.GetStringForKey("options.theme"), themeBox);
        lblFont = Row(2, Loc.GetStringForKey("options.font"), fontBox);
        Row(3, "", monoCheck);
        lblSize = Row(4, Loc.GetStringForKey("options.size"), sizeBox);
        Row(5, "", hiddenCheck);
        Row(6, "", iconsCheck);
        lblEnc = Row(7, Loc.GetStringForKey("options.archiveEncoding"), encBox);
        lblEditor = Row(8, Loc.GetStringForKey("options.editor"), editor.Panel);
        lblTerminal = Row(9, Loc.GetStringForKey("options.terminal"), terminal.Panel);

        handle = host.Open(Loc.GetStringForKey("options.title"), grid, new[]
        {
            new DialogButton<bool>(Loc.GetStringForKey("common.ok"), () => true, IsDefault: true),
            new DialogButton<bool>(Loc.GetStringForKey("common.cancel"), () => false)
        }, false, minWidth: 560);

        if (handle.Wait())
        {
            settings.ExternalEditor = editor.Box.Text.Trim();
            settings.ExternalTerminal = terminal.Box.Text.Trim();
            AppSettings.Save();
        }
        else
        {
            (settings.Theme, settings.FontFamily, settings.FontSize, settings.MonoOnly, settings.Language, settings.ShowHidden, settings.ArchiveCodePage, settings.ShowIcons) = backup;
            Loc.SetLanguage(settings.Language);
            ThemeManager.ApplyTheme(settings.Theme);
            ThemeManager.ApplyFont(owner);
        }
    }
}
