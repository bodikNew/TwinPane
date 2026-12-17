using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace TwinPane;

/// <summary>Немодальне вікно прогресу з кнопкою «Скасувати». Закриття вікна = скасування операції.</summary>
public sealed class ProgressDialog : Window
{
    readonly CancellationTokenSource _cts;
    readonly TextBlock _item = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock _info = new() { Margin = new Thickness(0, 6, 0, 12) };
    readonly ProgressBar _bar = new() { Height = 16, IsIndeterminate = true };
    readonly Button _cancel = new() { Content = Loc.GetStringForKey("common.cancel"), Width = 100, IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right };
    bool _finished, _shown;

    public ProgressDialog(Window owner, string title, CancellationTokenSource cts)
    {
        _cts = cts;
        Title = title;
        Owner = owner;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        SizeToContent = SizeToContent.Height;
        Width = 480;
        FontFamily = new FontFamily(AppSettings.Current.FontFamily);
        FontSize = AppSettings.Current.FontSize;
        SetResourceReference(BackgroundProperty, "Bg");
        SetResourceReference(ForegroundProperty, "ItemFg");

        _item.Text = Loc.GetStringForKey("progress.preparing");
        _bar.Margin = new Thickness(0, 8, 0, 0);
        Content = new StackPanel
        {
            Margin = new Thickness(14),
            Children = { _item, _bar, _info, _cancel }
        };

        _cancel.Click += (_, _) => RequestCancel();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { RequestCancel(); e.Handled = true; }
        };
        Closing += (_, e) =>
        {
            if (_finished) return;
            e.Cancel = true;          // не закриваємо самі: чекаємо, поки операція зупиниться
            RequestCancel();
        };
        Loaded += (_, _) => _cancel.Focus();
    }

    void RequestCancel()
    {
        if (_cts.IsCancellationRequested) return;
        _cts.Cancel();
        _cancel.IsEnabled = false;
        _info.Text = Loc.GetStringForKey("progress.cancelling");
    }

    public new void Show()
    {
        _shown = true;
        base.Show();
    }

    /// <summary>Операцію завершено (успішно, зі скасуванням чи з помилкою) — закрити вікно.</summary>
    public void Finish()
    {
        _finished = true;
        if (_shown) Close();
    }

    public void Update(OpProgress p)
    {
        if (_finished || _cts.IsCancellationRequested) return;

        _item.Text = p.Item;
        if (p.Total > 0)
        {
            _bar.IsIndeterminate = false;
            _bar.Maximum = p.Total;
            _bar.Value = Math.Min(p.Done, p.Total);
        }
        else _bar.IsIndeterminate = true;

        string amount = p.Total > 0
            ? (p.IsBytes ? Loc.GetStringForKey("progress.of", Fmt(p.Done), Fmt(p.Total)) : Loc.GetStringForKey("progress.of", p.Done, p.Total))
            : "";
        string items = p.ItemCount > 1 && p.IsBytes ? Loc.GetStringForKey("progress.item", p.ItemIndex, p.ItemCount) : "";
        _info.Text = string.Join("   ·   ", new[] { amount, items }.Where(s => s.Length > 0));
    }

    internal static string Fmt(long b)
    {
        string[] u = { Loc.GetStringForKey("unit.b"), Loc.GetStringForKey("unit.kb"), Loc.GetStringForKey("unit.mb"), Loc.GetStringForKey("unit.gb"), Loc.GetStringForKey("unit.tb") };
        double v = b;
        int i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return i == 0 ? $"{b} {u[0]}" : $"{v:0.#} {u[i]}";
    }
}
