using System.Windows.Input;
using Xunit;

namespace TwinPane.Tests;

/// <summary>Стек внутрішніх діалогів: клавіші діють лише на верхній, скасування всіх іде від найновішого.</summary>
public class DialogStackTests
{
    /// <summary>Запис, що веде журнал викликів. Як справжній діалог, скасований він сам виходить зі стека.</summary>
    sealed class Probe
    {
        public readonly List<string> Log;
        public readonly string Name;
        public DialogStack.Entry Entry { get; }

        public Probe(DialogStack stack, string name, List<string> log, bool hasAccept = true, bool removeOnClose = true)
        {
            Name = name;
            Log = log;
            Entry = new DialogStack.Entry(
                cancel: () => { log.Add("cancel " + name); if (removeOnClose) stack.Remove(Entry!); },
                accept: hasAccept ? () => { log.Add("accept " + name); if (removeOnClose) stack.Remove(Entry!); } : null);
        }
    }

    [Fact]
    public void Empty_HandlesNothing()
    {
        var stack = new DialogStack();

        Assert.True(stack.IsEmpty);
        Assert.Null(stack.Top);
        Assert.False(stack.HandleEscape());
        Assert.False(stack.HandleEnter());
    }

    [Fact]
    public void LastPushed_IsOnTop()
    {
        var stack = new DialogStack();
        var log = new List<string>();
        var a = new Probe(stack, "a", log);
        var b = new Probe(stack, "b", log);

        stack.Push(a.Entry);
        stack.Push(b.Entry);

        Assert.Same(b.Entry, stack.Top);
        Assert.Equal(2, stack.Count);
    }

    [Fact]
    public void Escape_CancelsOnlyTheTopDialog()
    {
        var stack = new DialogStack();
        var log = new List<string>();
        var a = new Probe(stack, "a", log);
        var b = new Probe(stack, "b", log);
        stack.Push(a.Entry);
        stack.Push(b.Entry);

        Assert.True(stack.HandleEscape());

        Assert.Equal(new[] { "cancel b" }, log);
        Assert.Same(a.Entry, stack.Top);
    }

    [Fact]
    public void Enter_AcceptsTheTopDialog()
    {
        var stack = new DialogStack();
        var log = new List<string>();
        var a = new Probe(stack, "a", log);
        var b = new Probe(stack, "b", log);
        stack.Push(a.Entry);
        stack.Push(b.Entry);

        Assert.True(stack.HandleEnter());

        Assert.Equal(new[] { "accept b" }, log);
    }

    [Fact]
    public void Enter_IsNotHandled_WhenTheTopDialogHasNoDefaultButton()
    {
        var stack = new DialogStack();
        var log = new List<string>();
        var a = new Probe(stack, "a", log, hasAccept: false);
        stack.Push(a.Entry);

        Assert.False(stack.HandleEnter());   // клавіша піде далі, а не «з'їдається» діалогом без кнопки за замовчуванням
        Assert.Empty(log);
        Assert.Equal(1, stack.Count);
    }

    [Fact]
    public void Remove_TakesOutAnyEntry_AndKeepsTheOrderOfTheOthers()
    {
        var stack = new DialogStack();
        var log = new List<string>();
        var a = new Probe(stack, "a", log);
        var b = new Probe(stack, "b", log);
        var c = new Probe(stack, "c", log);
        stack.Push(a.Entry);
        stack.Push(b.Entry);
        stack.Push(c.Entry);

        Assert.True(stack.Remove(b.Entry));
        Assert.False(stack.Remove(b.Entry));   // другий раз його вже немає

        Assert.Equal(2, stack.Count);
        Assert.Same(c.Entry, stack.Top);
        stack.HandleEscape();
        Assert.Same(a.Entry, stack.Top);
    }

    [Fact]
    public void CancelAll_CancelsNewestFirst_AndEmptiesTheStack()
    {
        var stack = new DialogStack();
        var log = new List<string>();
        foreach (var name in new[] { "a", "b", "c" })
            stack.Push(new Probe(stack, name, log).Entry);

        stack.CancelAll();

        Assert.Equal(new[] { "cancel c", "cancel b", "cancel a" }, log);
        Assert.True(stack.IsEmpty);
    }

    [Fact]
    public void CancelAll_CallsEveryCancelExactlyOnce_EvenIfTheyDoNotRemoveThemselves()
    {
        var stack = new DialogStack();
        var log = new List<string>();
        stack.Push(new Probe(stack, "a", log, removeOnClose: false).Entry);
        stack.Push(new Probe(stack, "b", log, removeOnClose: false).Entry);

        stack.CancelAll();

        Assert.Equal(new[] { "cancel b", "cancel a" }, log);
    }

    [Fact]
    public void CancelAll_OnEmptyStack_IsHarmless()
    {
        var stack = new DialogStack();

        stack.CancelAll();

        Assert.True(stack.IsEmpty);
    }

    // ───────────── Abort і обробник клавіш ─────────────

    [Fact]
    public void CancelAll_UsesAbort_WhenTheEntryHasOne()
    {
        // вікно прогресу: Esc лише просить скасувати операцію, а при закритті вікна діалог закривається примусово
        var stack = new DialogStack();
        var log = new List<string>();
        DialogStack.Entry entry = null!;
        entry = new DialogStack.Entry(
            cancel: () => log.Add("escape"),
            accept: null,
            abort: () => { log.Add("abort"); stack.Remove(entry); });
        stack.Push(entry);

        stack.HandleEscape();
        Assert.Equal(1, stack.Count);   // Esc діалог не закрив

        stack.CancelAll();

        Assert.Equal(new[] { "escape", "abort" }, log);
        Assert.True(stack.IsEmpty);
    }

    [Fact]
    public void HandleKey_GoesToTheTopDialogOnly()
    {
        var stack = new DialogStack();
        var seen = new List<string>();
        stack.Push(new DialogStack.Entry(() => { }, null, keyHandler: k => { seen.Add("lower " + k); return true; }));
        stack.Push(new DialogStack.Entry(() => { }, null, keyHandler: k => { seen.Add("top " + k); return k == Key.F1; }));

        Assert.True(stack.HandleKey(Key.F1));
        Assert.False(stack.HandleKey(Key.Down));   // верхній не оброблює — нижній діалог ключа не отримує

        Assert.Equal(new[] { "top F1", "top Down" }, seen);
    }

    [Fact]
    public void HandleKey_IsNotHandled_WithoutAHandlerOrDialogs()
    {
        var stack = new DialogStack();
        Assert.False(stack.HandleKey(Key.F1));

        stack.Push(new DialogStack.Entry(() => { }, null));
        Assert.False(stack.HandleKey(Key.F1));
    }

    // ───────────── повернення фокуса ─────────────

    [Fact]
    public void FocusTop_AsksTheTopDialogToTakeTheFocusBack()
    {
        var stack = new DialogStack();
        var log = new List<string>();
        stack.Push(new DialogStack.Entry(() => { }, null, focus: () => log.Add("lower")));
        stack.Push(new DialogStack.Entry(() => { }, null, focus: () => log.Add("top")));

        Assert.True(stack.FocusTop());

        Assert.Equal(new[] { "top" }, log);   // нижній діалог фокуса не бере
    }

    [Fact]
    public void FocusTop_WithoutDialogs_ReportsNothingToFocus()
    {
        Assert.False(new DialogStack().FocusTop());
    }

    [Fact]
    public void FocusTop_IsHarmless_WhenTheDialogHasNoFocusAction()
    {
        var stack = new DialogStack();
        stack.Push(new DialogStack.Entry(() => { }, null));

        Assert.True(stack.FocusTop());
    }
}
