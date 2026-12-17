using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace TwinPane;

public static class Dialogs
{
    public static string? Prompt(Window owner, string title, string label, string initial = "")
    {
        var tb = new TextBox
        {
            Text = initial,
            Margin = new Thickness(0, 6, 0, 12),
            FontFamily = new FontFamily("Consolas"),
            FontSize = 14
        };
        var ok = new Button { Content = Loc.GetStringForKey("common.ok"), Width = 80, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = Loc.GetStringForKey("common.cancel"), Width = 90, IsCancel = true };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { ok, cancel }
        };
        var root = new StackPanel
        {
            Margin = new Thickness(14),
            Children = { new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap }, tb, buttons }
        };
        var win = new Window
        {
            Title = title,
            Content = root,
            Owner = owner,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.Height,
            Width = 560,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false
        };
        ok.Click += (_, _) => win.DialogResult = true;
        win.Loaded += (_, _) => { tb.Focus(); tb.SelectAll(); };
        return win.ShowDialog() == true ? tb.Text.Trim() : null;
    }

    /// <summary>Запит пароля до архіву. null — користувач скасував.</summary>
    public static string? AskArchivePassword(Window? owner, string archive, bool wrong)
    {
        string text = Loc.GetStringForKey("archive.passwordPrompt", Path.GetFileName(archive));
        if (wrong) text = Loc.GetStringForKey("archive.passwordWrong", Path.GetFileName(archive)) + "\n\n" + text;

        var pb = new PasswordBox { Margin = new Thickness(0, 6, 0, 12), FontSize = 14 };
        var ok = new Button { Content = Loc.GetStringForKey("common.ok"), Width = 80, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = Loc.GetStringForKey("common.cancel"), Width = 90, IsCancel = true };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { ok, cancel }
        };
        var root = new StackPanel
        {
            Margin = new Thickness(14),
            Children = { new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, pb, buttons }
        };
        var win = new Window
        {
            Title = Loc.GetStringForKey("archive.passwordTitle"),
            Content = root,
            Owner = owner,
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            SizeToContent = SizeToContent.Height,
            Width = 480,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false
        };
        ok.Click += (_, _) => win.DialogResult = true;
        win.Loaded += (_, _) => pb.Focus();
        return win.ShowDialog() == true ? pb.Password : null;
    }

    /// <summary>Діалог опцій: мова, схема, шрифт, розмір. Зміни видно одразу; «Скасувати» повертає все назад.</summary>
    public static void Options(Window owner)
    {
        var settings = AppSettings.Current;
        var backup = (settings.Theme, settings.FontFamily, settings.FontSize, settings.MonoOnly, settings.Language, settings.ShowHidden, settings.ArchiveCodePage, settings.ShowIcons);
        bool init = true;

        Window win = null!;
        TextBlock lblLang = null!, lblTheme = null!, lblFont = null!, lblSize = null!, lblEnc = null!;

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
        var ok = new Button { Content = Loc.GetStringForKey("common.ok"), Width = 80, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = Loc.GetStringForKey("common.cancel"), Width = 90, IsCancel = true };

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
            win.Title = Loc.GetStringForKey("options.title");
            lblLang.Text = Loc.GetStringForKey("options.language");
            lblTheme.Text = Loc.GetStringForKey("options.theme");
            lblFont.Text = Loc.GetStringForKey("options.font");
            lblSize.Text = Loc.GetStringForKey("options.size");
            monoCheck.Content = Loc.GetStringForKey("options.mono");
            hiddenCheck.Content = Loc.GetStringForKey("options.showHidden");
            iconsCheck.Content = Loc.GetStringForKey("options.showIcons");
            lblEnc.Text = Loc.GetStringForKey("options.archiveEncoding");
            ok.Content = Loc.GetStringForKey("common.ok");
            cancel.Content = Loc.GetStringForKey("common.cancel");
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

        var grid = new Grid { Margin = new Thickness(14) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int i = 0; i < 9; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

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

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { ok, cancel }
        };
        Grid.SetRow(buttons, 8);
        Grid.SetColumnSpan(buttons, 2);
        grid.Children.Add(buttons);

        win = new Window
        {
            Title = Loc.GetStringForKey("options.title"),
            Content = grid,
            Owner = owner,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.Height,
            Width = 520,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false
        };
        ok.Click += (_, _) => win.DialogResult = true;

        if (win.ShowDialog() == true)
        {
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

    const int MaxViewBytes = 4 * 1024 * 1024;

    public static void View(Window owner, string path)
    {
        byte[] data;
        bool truncated;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            int n = (int)Math.Min(fs.Length, MaxViewBytes);
            truncated = fs.Length > MaxViewBytes;
            data = new byte[n];
            fs.ReadExactly(data);
        }
        catch (Exception ex)
        {
            MessageBox.Show(owner, ex.Message, Loc.GetStringForKey("common.error"), MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        string text;
        if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE) text = Encoding.Unicode.GetString(data);
        else if (data.Length >= 2 && data[0] == 0xFE && data[1] == 0xFF) text = Encoding.BigEndianUnicode.GetString(data);
        else if (data.Take(8192).Contains((byte)0)) text = HexDump(data.Take(64 * 1024).ToArray());
        else
        {
            try { text = new UTF8Encoding(false, true).GetString(data); }
            catch (DecoderFallbackException) { text = Encoding.GetEncoding(1251).GetString(data); }
        }

        var box = new TextBox
        {
            Text = text,
            IsReadOnly = true,
            FontFamily = new FontFamily(AppSettings.Current.FontFamily),
            FontSize = AppSettings.Current.FontSize,
            BorderThickness = new Thickness(0),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            TextWrapping = TextWrapping.NoWrap
        };
        var win = new Window
        {
            Title = path + (truncated ? Loc.GetStringForKey("view.truncated") : ""),
            Content = box,
            Owner = owner,
            Width = 1000,
            Height = 700,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        box.SetResourceReference(Control.BackgroundProperty, "ViewBg");
        box.SetResourceReference(Control.ForegroundProperty, "ViewFg");
        win.PreviewKeyDown += (_, e) =>
        {
            var k = e.Key == Key.System ? e.SystemKey : e.Key;
            if (k is Key.Escape or Key.F3 or Key.F10) { win.Close(); e.Handled = true; }
        };
        win.ShowDialog();
    }

    static string HexDump(byte[] d)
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
