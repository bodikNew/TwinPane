using Xunit;

namespace TwinPane.Tests;

/// <summary>Покрокове розв'язання конфліктів імен: запит для кожного дубліката й «Перезаписати все».</summary>
public class ConflictResolverTests
{
    static bool[]? Run(bool[] exists, Func<int, int, int, OverwriteAnswer> ask) => ConflictResolver.Resolve(exists, ask);

    [Fact]
    public void NoConflicts_AsksNothing_AndSkipsNothing()
    {
        int asked = 0;

        var skip = Run(new[] { false, false, false }, (_, _, _) => { asked++; return OverwriteAnswer.Cancel; });

        Assert.Equal(0, asked);
        Assert.Equal(new[] { false, false, false }, skip);
    }

    [Fact]
    public void EmptyList_IsFine() =>
        Assert.Empty(Run(Array.Empty<bool>(), (_, _, _) => OverwriteAnswer.Cancel)!);

    [Fact]
    public void AsksOncePerDuplicate_InOrder_WithNumberAndTotal()
    {
        var calls = new List<(int Index, int Number, int Total)>();

        Run(new[] { true, false, true, true }, (i, n, t) =>
        {
            calls.Add((i, n, t));
            return OverwriteAnswer.Overwrite;
        });

        Assert.Equal(new[] { (0, 1, 3), (2, 2, 3), (3, 3, 3) }, calls);
    }

    [Fact]
    public void Skip_MarksOnlyThatItem()
    {
        var answers = new Queue<OverwriteAnswer>(new[] { OverwriteAnswer.Overwrite, OverwriteAnswer.Skip, OverwriteAnswer.Overwrite });

        var skip = Run(new[] { true, true, true }, (_, _, _) => answers.Dequeue());

        Assert.Equal(new[] { false, true, false }, skip);
    }

    [Fact]
    public void OverwriteAll_StopsFurtherPrompts_AndKeepsEarlierSkips()
    {
        int asked = 0;
        var answers = new Queue<OverwriteAnswer>(new[] { OverwriteAnswer.Skip, OverwriteAnswer.OverwriteAll });

        var skip = Run(new[] { true, true, true, true }, (_, _, _) =>
        {
            asked++;
            return answers.Dequeue();
        });

        Assert.Equal(2, asked);                                  // третього й четвертого дубліката вже не питали
        Assert.Equal(new[] { true, false, false, false }, skip); // раніше пропущений лишається пропущеним
    }

    [Fact]
    public void Cancel_AbortsImmediately_AndReturnsNull()
    {
        int asked = 0;

        var skip = Run(new[] { true, true, true }, (_, _, _) =>
        {
            asked++;
            return asked == 2 ? OverwriteAnswer.Cancel : OverwriteAnswer.Overwrite;
        });

        Assert.Null(skip);
        Assert.Equal(2, asked);
    }

    [Fact]
    public void OverwriteAllIsOnlyWorthOfferingWhileMoreConflictsRemain()
    {
        var offers = new List<bool>();

        Run(new[] { true, true, true }, (_, n, t) =>
        {
            offers.Add(n < t);   // саме так вирішує діалог
            return OverwriteAnswer.Overwrite;
        });

        Assert.Equal(new[] { true, true, false }, offers);
    }

    [Fact]
    public void SkipAll_SkipsTheRestWithoutAsking_AndKeepsEarlierOverwrites()
    {
        int asked = 0;
        var answers = new Queue<OverwriteAnswer>(new[] { OverwriteAnswer.Overwrite, OverwriteAnswer.SkipAll });

        var skip = Run(new[] { true, true, true, false, true }, (_, _, _) =>
        {
            asked++;
            return answers.Dequeue();
        });

        Assert.Equal(2, asked);                                              // третього й п'ятого дубліката вже не питали
        Assert.Equal(new[] { false, true, true, false, true }, skip);        // другий — «Пропустити все», решта дублікатів — пропущені; елемент без конфлікту не чіпали
    }

    [Fact]
    public void SkipAll_OnTheFirstDuplicate_SkipsEveryDuplicate()
    {
        var skip = Run(new[] { false, true, true, true }, (_, _, _) => OverwriteAnswer.SkipAll);

        Assert.Equal(new[] { false, true, true, true }, skip);
    }

    [Fact]
    public void SkipAll_DoesNotCountSkippedDuplicates_AsPrompts()
    {
        var calls = new List<(int Number, int Total)>();

        Run(new[] { true, true, true }, (_, n, t) =>
        {
            calls.Add((n, t));
            return OverwriteAnswer.SkipAll;
        });

        Assert.Equal(new[] { (1, 3) }, calls);
    }
}
