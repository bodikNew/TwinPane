using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace TwinPane;

/// <summary>
/// Довідка (F1): розділи з клавішами у вигляді «клавіші — опис». Кольори беруться з поточної схеми, тексти — з мовних
/// пакетів (help.*), тож вікно перекладається й перефарбовується разом із рештою застосунку.
/// </summary>
public sealed class HelpWindow : Window
{
    sealed record HelpRow(string Keys, string DescKey);

    sealed record HelpSection(string TitleKey, HelpRow[] Rows, string[] NoteKeys);

    static readonly HelpSection[] Sections =
    {
        new("help.s.nav",
          new HelpRow[]
          {
              new("Tab", "help.d.nav.tab"),
              new("Enter", "help.d.nav.enter"),
              new("Backspace / Ctrl+↑", "help.d.nav.up"),
              new("← / →", "help.d.nav.ends"),
              new("Type letters", "help.d.nav.quick"),
              new("Ctrl+G", "help.d.nav.goto"),
              new("Alt+F1 / Alt+F2", "help.d.nav.drive"),
              new("Ctrl+\\", "help.d.nav.root"),
              new("Ctrl+U", "help.d.nav.swap"),
              new("Ctrl+R", "help.d.nav.refresh"),
              new("Shift+Enter", "help.d.nav.explorer")
          },
          new string[] {  }),
        new("help.s.mark",
          new HelpRow[]
          {
              new("Insert / Shift+↑ ↓", "help.d.mark.mark"),
              new("Num+", "help.d.mark.all"),
              new("Num-", "help.d.mark.none"),
              new("Num*", "help.d.mark.invert")
          },
          new string[] { "help.n.markNote" }),
        new("help.s.files",
          new HelpRow[]
          {
              new("F3", "help.d.files.view"),
              new("F4", "help.d.files.edit"),
              new("Shift+F4", "help.d.files.newfile"),
              new("F5", "help.d.files.copy"),
              new("F6", "help.d.files.move"),
              new("Shift+F6", "help.d.files.rename"),
              new("F7", "help.d.files.mkdir"),
              new("F8 / Del", "help.d.files.delete"),
              new("Shift+F8 / Shift+Del", "help.d.files.perm"),
              new("Esc", "help.d.files.cancel")
          },
          new string[] {  }),
        new("help.s.search",
          new HelpRow[]
          {
              new("Alt+F7", "help.d.search.find"),
              new("* ?", "help.d.search.wild"),
              new("*.cs,*.xaml", "help.d.search.multi"),
              new("*.cs|*.g.cs", "help.d.search.excl"),
              new("Enter", "help.d.search.sEnter"),
              new("Esc", "help.d.search.sEsc")
          },
          new string[] {  }),
        new("help.s.viewer",
          new HelpRow[]
          {
              new("Esc / F3 / F10", "help.d.viewer.close"),
              new("← / →", "help.d.viewer.img"),
              new("Wheel, + / -", "help.d.viewer.zoom"),
              new("0", "help.d.viewer.fit"),
              new("1", "help.d.viewer.one"),
              new("Drag with the mouse", "help.d.viewer.pan")
          },
          new string[] {  }),
        new("help.s.archive",
          new HelpRow[]
          {
              new("Enter on .zip / .7z / .rar", "help.d.archive.open"),
              new("F3, F5, F6, F7, F8, Shift+F4, Shift+F6", "help.d.archive.zip"),
              new(".7z, .rar", "help.d.archive.ro")
          },
          new string[] { "help.n.zipNote", "help.n.encNote" }),
        new("help.s.settings",
          new HelpRow[]
          {
              new("F9", "help.d.settings.options"),
              new("Ctrl+F3 … F6", "help.d.settings.sort"),
              new("Ctrl+H", "help.d.settings.hidden"),
              new("Ctrl+T", "help.d.settings.theme"),
              new("Ctrl+Num+ / Ctrl+Num-", "help.d.settings.font"),
              new("F1", "help.d.settings.help"),
              new("F10", "help.d.settings.quit")
          },
          new string[] {  })
    };

    readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

    public static void Open(Window owner) => new HelpWindow { Owner = owner }.ShowDialog();

    HelpWindow()
    {
        Title = Loc.GetStringForKey("help.title");
        Width = 800;
        Height = 700;
        MinWidth = 480;
        MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = new System.Windows.Media.FontFamily(AppSettings.Current.FontFamily);
        FontSize = AppSettings.Current.FontSize;
        SetResourceReference(BackgroundProperty, "Bg");
        SetResourceReference(ForegroundProperty, "ItemFg");

        _scroll.Content = BuildContent();

        var ok = new Button
        {
            Content = Loc.GetStringForKey("common.ok"),
            Width = 100,
            IsDefault = true,
            IsCancel = true,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 16, 12)
        };
        ok.Click += (_, _) => Close();

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_scroll, 0);
        Grid.SetRow(ok, 1);
        root.Children.Add(_scroll);
        root.Children.Add(ok);
        Content = root;

        PreviewKeyDown += OnPreviewKeyDown;
    }

    /// <summary>Усі розділи в одній сітці: колонка клавіш має спільну ширину, тож описи вирівняно по всій довідці.</summary>
    Grid BuildContent()
    {
        var grid = new Grid { Margin = new Thickness(16, 12, 16, 4) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        int row = 0;

        void Add(UIElement element, int column, int span)
        {
            Grid.SetRow(element, row);
            Grid.SetColumn(element, column);
            Grid.SetColumnSpan(element, span);
            grid.Children.Add(element);
        }

        void NewRow() => grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        bool first = true;
        foreach (var section in Sections)
        {
            NewRow();
            var title = new TextBlock
            {
                Text = Loc.GetStringForKey(section.TitleKey),
                FontWeight = FontWeights.Bold,
                Padding = new Thickness(8, 2, 8, 2)
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, "BarFg");
            var header = new Border { Child = title, Margin = new Thickness(0, first ? 0 : 18, 0, 6) };
            header.SetResourceReference(Border.BackgroundProperty, "BarBg");
            Add(header, 0, 2);
            row++;
            first = false;

            foreach (var item in section.Rows)
            {
                NewRow();
                var keys = new TextBlock
                {
                    Text = item.Keys,
                    FontWeight = FontWeights.Bold,
                    Margin = new Thickness(8, 2, 28, 2),
                    VerticalAlignment = VerticalAlignment.Top
                };
                keys.SetResourceReference(TextBlock.ForegroundProperty, "DirFg");
                Add(keys, 0, 1);

                Add(new TextBlock
                {
                    Text = Loc.GetStringForKey(item.DescKey),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2, 0, 2)
                }, 1, 1);
                row++;
            }

            foreach (var noteKey in section.NoteKeys)
            {
                NewRow();
                var note = new TextBlock
                {
                    Text = Loc.GetStringForKey(noteKey),
                    TextWrapping = TextWrapping.Wrap,
                    FontStyle = FontStyles.Italic,
                    Margin = new Thickness(8, 6, 0, 2)
                };
                note.SetResourceReference(TextBlock.ForegroundProperty, "InfoFg");
                Add(note, 0, 2);
                row++;
            }
        }
        return grid;
    }

    /// <summary>F1 закриває довідку; стрілки, PgUp/PgDn, Home/End прокручують її, навіть коли фокус на кнопці.</summary>
    void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.F1: Close(); break;
            case Key.Down: _scroll.LineDown(); break;
            case Key.Up: _scroll.LineUp(); break;
            case Key.PageDown: _scroll.PageDown(); break;
            case Key.PageUp: _scroll.PageUp(); break;
            case Key.Home: _scroll.ScrollToTop(); break;
            case Key.End: _scroll.ScrollToBottom(); break;
            default: return;
        }
        e.Handled = true;
    }
}
