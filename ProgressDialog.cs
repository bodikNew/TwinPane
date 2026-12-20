using System.Windows;
using System.Windows.Controls;

namespace TwinPane;

/// <summary>
/// Прогрес операції з кнопкою «Скасувати» — внутрішній діалог головного вікна (див. <see cref="DialogLayer"/>).
/// Esc і кнопка лише просять скасувати операцію; закриває діалог <see cref="Finish"/>, коли операція справді зупинилась.
/// </summary>
public sealed class ProgressDialog
{
    readonly CancellationTokenSource _cts;
    readonly string _title;
    readonly TextBlock _item = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock _info = new() { Margin = new Thickness(0, 6, 0, 0), MinHeight = 18 };
    readonly ProgressBar _bar = new() { Height = 16, IsIndeterminate = true, Margin = new Thickness(0, 8, 0, 0) };
    DialogHandle<bool>? _handle;
    bool _finished;

    public ProgressDialog(string title, CancellationTokenSource cts)
    {
        _title = title;
        _cts = cts;
        _item.Text = Loc.GetStringForKey("progress.preparing");
    }

    /// <summary>Показує діалог, не блокуючи виклик. Повторний виклик і виклик після завершення нічого не роблять.</summary>
    public void Show()
    {
        var host = Dialogs.Host;
        if (host == null || _finished || _handle != null) return;

        var body = new StackPanel { Children = { _item, _bar, _info } };
        var cancel = new DialogButton<bool>(Loc.GetStringForKey("common.cancel"), () => { RequestCancel(); return false; },
                                            IsDefault: true, Closes: false);
        _handle = host.Open(_title, body, new[] { cancel }, false, onEscape: RequestCancel, minWidth: 480);
        // діалог закрили примусово (закривається вікно) — операцію теж треба зупинити
        _handle.Closed += () => { if (!_finished) RequestCancel(); };
    }

    void RequestCancel()
    {
        if (_cts.IsCancellationRequested) return;
        _cts.Cancel();
        if (_handle is { IsClosed: false } handle) handle.Buttons[0].IsEnabled = false;
        _info.Text = Loc.GetStringForKey("progress.cancelling");
    }

    /// <summary>Операцію завершено (успішно, зі скасуванням чи з помилкою) — закрити діалог.</summary>
    public void Finish()
    {
        _finished = true;
        _handle?.Close(false);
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
