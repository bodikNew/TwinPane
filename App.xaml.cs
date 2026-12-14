using System.Text;
using System.Windows;

namespace TwinPane;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // потрібно для кодування windows-1251 у переглядачі
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        // налаштування й кольори мають бути готові до створення головного вікна
        AppSettings.Load();
        Loc.Init(AppSettings.Current.Language);
        ThemeManager.ApplyTheme(AppSettings.Current.Theme);

        // остання страховка: непередбачений виняток у UI-потоці показуємо, а не валимо застосунок
        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(args.Exception.Message, Loc.GetStringForKey("common.error"),
                MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        base.OnStartup(e);
    }
}
