using System.IO;
using System.Text;
using Xunit;

namespace TwinPane.Tests;

/// <summary>Маски імен у стилі Far.</summary>
public class FileMaskTests
{
    [Theory]
    [InlineData("*.txt", "a.txt", true)]
    [InlineData("*.txt", "A.TXT", true)]                 // регістр не враховується
    [InlineData("*.txt", "a.txt.bak", false)]
    [InlineData("*.txt", "txt", false)]
    [InlineData("*", "anything", true)]
    [InlineData("*.*", "noext", true)]                   // як у Far: «*.*» — усі імена, навіть без крапки
    [InlineData("", "x", true)]                          // порожня маска — усе
    [InlineData("   ", "x", true)]
    [InlineData("a?c.txt", "abc.txt", true)]
    [InlineData("a?c.txt", "abbc.txt", false)]
    [InlineData("a?c.txt", "ac.txt", false)]
    [InlineData("a.txt", "a.txt", true)]
    [InlineData("a.txt", "abtxt", false)]                // крапка в масці — справжня крапка, а не будь-який символ
    [InlineData("a+b(1).txt", "a+b(1).txt", true)]       // службові символи регулярних виразів екрануються
    [InlineData("*.cs,*.xaml", "w.xaml", true)]
    [InlineData("*.cs;*.xaml", "w.cs", true)]
    [InlineData("*.cs,*.xaml", "w.txt", false)]
    [InlineData(" *.txt , *.md ", "x.md", true)]         // пробіли навколо масок не мають значення
    [InlineData("data*", "Data2026.csv", true)]
    [InlineData("*.cs|*.g.cs", "a.cs", true)]
    [InlineData("*.cs|*.g.cs", "a.g.cs", false)]         // виняток після «|»
    [InlineData("*.cs,*.h|*.g.cs,*.bak", "b.h", true)]
    [InlineData("*.cs,*.h|*.g.cs,*.bak", "b.bak", false)]
    [InlineData("|*.bak", "a.txt", true)]                // лише винятки: усе, крім них
    [InlineData("|*.bak", "a.bak", false)]
    public void IsMatch_FollowsFarStyleRules(string mask, string name, bool expected) =>
        Assert.Equal(expected, FileMask.Parse(mask).IsMatch(name));

    [Fact]
    public void Parse_Null_MatchesEverything() =>
        Assert.True(FileMask.Parse(null).IsMatch("whatever.bin"));

    [Fact]
    public void Text_KeepsTheTrimmedInput() =>
        Assert.Equal("*.cs|*.g.cs", FileMask.Parse("  *.cs|*.g.cs  ").Text);
}

/// <summary>Пошук файлів у каталогах і архівах.</summary>
public class FileSearchTests : IDisposable
{
    readonly TempDir _t = new();
    public void Dispose() => _t.Dispose();

    static List<SearchHit> Find(string root, string mask = "*", string? text = null, bool matchCase = false,
                                bool archives = false, bool hidden = false)
    {
        var hits = new List<SearchHit>();
        var options = new SearchOptions(FileMask.Parse(mask), text, matchCase, archives, hidden);
        FileSearch.Run(root, options, hits.Add, null, CancellationToken.None);
        return hits;
    }

    static string[] Names(IEnumerable<SearchHit> hits) =>
        hits.Select(h => h.Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray();

    // ───────────── за іменем ─────────────

    [Fact]
    public void FindsFilesByMask_InSubfolders()
    {
        _t.Write("a.txt");
        _t.Write("sub/b.txt");
        _t.Write("sub/deep/c.txt");
        _t.Write("sub/d.log");

        var hits = Find(_t.Root, "*.txt");

        Assert.Equal(new[] { "a.txt", "b.txt", "c.txt" }, Names(hits));
        Assert.All(hits, h => Assert.False(h.IsDir));
    }

    [Fact]
    public void FindsFoldersToo_WhenNoTextGiven()
    {
        _t.Write("docs/readme.md");
        _t.Dir("docs/images");

        var hits = Find(_t.Root, "doc*");

        var hit = Assert.Single(hits);
        Assert.True(hit.IsDir);
        Assert.Equal("docs", hit.Name);
        Assert.Equal(_t.Root, hit.ParentPath);
    }

    [Fact]
    public void ExcludeMask_RemovesMatches()
    {
        _t.Write("a.cs");
        _t.Write("a.g.cs");
        _t.Write("b.cs");

        Assert.Equal(new[] { "a.cs", "b.cs" }, Names(Find(_t.Root, "*.cs|*.g.cs")));
    }

    [Fact]
    public void Hit_HasFullPathParentSizeAndDate()
    {
        var path = _t.Write("x/y/file.txt", "12345");

        var hit = Assert.Single(Find(_t.Root, "file.txt"));

        Assert.Equal(path, hit.FullPath);
        Assert.Equal(_t.P("x", "y"), hit.ParentPath);
        Assert.Equal(5, hit.Size);
        Assert.True((DateTime.Now - hit.Modified).TotalMinutes < 5);
    }

    [Fact]
    public void Folders_AreVisitedInAlphabeticalOrder()
    {
        _t.Write("c/f.txt");
        _t.Write("a/f.txt");
        _t.Write("b/f.txt");

        var parents = Find(_t.Root, "f.txt").Select(h => Path.GetFileName(h.ParentPath)).ToArray();

        Assert.Equal(new[] { "a", "b", "c" }, parents);
    }

    [Fact]
    public void HiddenItems_AreSkipped_UnlessRequested()
    {
        _t.Write("visible.txt");
        var hidden = _t.Write("hidden.txt");
        File.SetAttributes(hidden, FileAttributes.Hidden);
        var secretDir = _t.Dir("secret");
        _t.Write("secret/inside.txt");
        new DirectoryInfo(secretDir).Attributes |= FileAttributes.Hidden;

        Assert.Equal(new[] { "visible.txt" }, Names(Find(_t.Root, "*.txt")));
        Assert.Equal(new[] { "hidden.txt", "inside.txt", "visible.txt" }, Names(Find(_t.Root, "*.txt", hidden: true)));
    }

    [Fact]
    public void Stats_CountFoldersFilesAndHits()
    {
        _t.Write("a.txt");
        _t.Write("sub/b.txt");
        _t.Write("sub/c.log");

        var stats = FileSearch.Run(_t.Root, new SearchOptions(FileMask.Parse("*.txt")), _ => { }, null, CancellationToken.None);

        Assert.Equal(2, stats.Folders);   // корінь і sub
        Assert.Equal(3, stats.Files);
        Assert.Equal(2, stats.Found);
        Assert.Equal(0, stats.Skipped);
    }

    [Fact]
    public void ReportsFolderBeingScanned()
    {
        _t.Write("sub/a.txt");
        var seen = new List<string>();

        FileSearch.Run(_t.Root, new SearchOptions(FileMask.Parse("*")), _ => { }, seen.Add, CancellationToken.None);

        Assert.Contains(_t.Root, seen);
        Assert.Contains(_t.P("sub"), seen);
    }

    [Fact]
    public void Cancelled_ThrowsOperationCanceled()
    {
        _t.Write("a.txt");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() =>
            FileSearch.Run(_t.Root, new SearchOptions(FileMask.Parse("*")), _ => { }, null, cts.Token));
    }

    [Fact]
    public void MissingRoot_IsSkippedNotThrown()
    {
        var stats = FileSearch.Run(_t.P("no-such-dir"), new SearchOptions(FileMask.Parse("*")), _ => { }, null, CancellationToken.None);

        Assert.Equal(0, stats.Found);
        Assert.Equal(1, stats.Skipped);
    }

    // ───────────── за вмістом ─────────────

    [Fact]
    public void Text_FindsOnlyFilesThatContainIt_AndNoFolders()
    {
        _t.Write("one.txt", "hello needle world");
        _t.Write("two.txt", "nothing here");
        _t.Dir("needle-folder");

        var hits = Find(_t.Root, "*", text: "needle");

        var hit = Assert.Single(hits);
        Assert.Equal("one.txt", hit.Name);
    }

    [Fact]
    public void Text_IgnoresCaseByDefault_AndHonoursMatchCase()
    {
        _t.Write("a.txt", "Hello NEEDLE");

        Assert.Single(Find(_t.Root, text: "needle"));
        Assert.Empty(Find(_t.Root, text: "needle", matchCase: true));
        Assert.Single(Find(_t.Root, text: "NEEDLE", matchCase: true));
    }

    [Fact]
    public void Text_RespectsTheMask()
    {
        _t.Write("a.txt", "needle");
        _t.Write("a.log", "needle");

        Assert.Equal(new[] { "a.txt" }, Names(Find(_t.Root, "*.txt", text: "needle")));
    }

    [Fact]
    public void Text_Utf8Cyrillic()
    {
        _t.Write("u.txt", "Привіт, світе!");

        Assert.Single(Find(_t.Root, text: "світе"));
        Assert.Single(Find(_t.Root, text: "СВІТЕ"));           // регістр кирилиці теж не враховується
        Assert.Empty(Find(_t.Root, text: "СВІТЕ", matchCase: true));
    }

    [Fact]
    public void Text_Windows1251Cyrillic()
    {
        TestEnv.Init();
        var bytes = Encoding.GetEncoding(1251).GetBytes("Привіт, світе!");
        File.WriteAllBytes(_t.P("w.txt"), bytes);

        Assert.Single(Find(_t.Root, text: "світе"));
        Assert.Empty(Find(_t.Root, text: "місяць"));
    }

    [Fact]
    public void Text_Utf16WithBom()
    {
        var bytes = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("Привіт needle")).ToArray();
        File.WriteAllBytes(_t.P("u16.txt"), bytes);

        Assert.Single(Find(_t.Root, text: "needle"));
        Assert.Single(Find(_t.Root, text: "привіт"));
    }

    [Fact]
    public void Text_SkipsBinaryFiles()
    {
        var bytes = new byte[] { 0x4D, 0x5A, 0, 0, 0 }.Concat(Encoding.ASCII.GetBytes("needle")).ToArray();
        File.WriteAllBytes(_t.P("tool.exe"), bytes);

        Assert.Empty(Find(_t.Root, text: "needle"));
    }

    [Fact]
    public void Text_EmptyFile_NeverMatches()
    {
        File.WriteAllBytes(_t.P("empty.txt"), Array.Empty<byte>());

        Assert.Empty(Find(_t.Root, text: "x"));
    }

    [Fact]
    public void Text_MatchAcrossReadBlockBoundary_IsFound()
    {
        // 64 К символів — розмір блоку читання: шукане слово лягає на його межу
        var content = new string('a', 65534) + "needle" + new string('b', 100);
        _t.Write("big.txt", content);

        Assert.Single(Find(_t.Root, text: "needle"));
    }

    [Fact]
    public void ContainsText_ReadsFilesOpenedByOtherProcesses()
    {
        var path = _t.Write("locked.txt", "needle");
        using var holder = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

        Assert.True(FileSearch.ContainsText(path, "needle", false, CancellationToken.None));
    }

    // ───────────── архіви ─────────────

    [Fact]
    public void Archives_AreIgnored_UnlessRequested()
    {
        _t.Zip("a.zip", ("docs/a.txt", "x"));

        Assert.Empty(Find(_t.Root, "*.txt"));
    }

    [Fact]
    public void Archives_NamesAreSearched_WhenRequested()
    {
        var zip = _t.Zip("a.zip", ("docs/a.txt", "x"), ("docs/sub/b.txt", "y"), ("readme.md", "z"));

        var hits = Find(_t.Root, "*.txt", archives: true);

        Assert.Equal(new[] { "a.txt", "b.txt" }, Names(hits));
        var a = hits.Single(h => h.Name == "a.txt");
        Assert.Equal(zip + @"\docs\a.txt", a.FullPath);
        Assert.Equal(zip + @"\docs", a.ParentPath);
        Assert.Equal(1, a.Size);
        var b = hits.Single(h => h.Name == "b.txt");
        Assert.Equal(zip + @"\docs\sub", b.ParentPath);
    }

    [Fact]
    public void Archives_FindFoldersThatHaveNoEntryOfTheirOwn()
    {
        // у ZIP каталог «sub» може існувати лише як частина шляху запису
        var zip = _t.Zip("a.zip", ("docs/sub/b.txt", "y"));

        var hit = Assert.Single(Find(_t.Root, "sub", archives: true));

        Assert.True(hit.IsDir);
        Assert.Equal(zip + @"\docs\sub", hit.FullPath);
        Assert.Equal(zip + @"\docs", hit.ParentPath);
    }

    [Fact]
    public void Archives_TopLevelEntry_HasArchiveAsParent()
    {
        var zip = _t.Zip("a.zip", ("readme.md", "z"));

        var hit = Assert.Single(Find(_t.Root, "*.md", archives: true));

        Assert.Equal(zip, hit.ParentPath);
    }

    [Fact]
    public void Archives_TheArchiveFileItselfMatchesByName()
    {
        _t.Zip("a.zip", ("x.txt", "1"));

        Assert.Equal(new[] { "a.zip" }, Names(Find(_t.Root, "*.zip", archives: true)));
    }

    [Fact]
    public void Archives_RootInsideArchive_LimitsSearchToThatFolder()
    {
        var zip = _t.Zip("a.zip", ("docs/a.txt", "x"), ("other/b.txt", "y"), ("c.txt", "z"));

        var hits = Find(zip + @"\docs", "*.txt");

        Assert.Equal(new[] { "a.txt" }, Names(hits));
    }

    [Fact]
    public void Archives_RootIsTheArchiveFile()
    {
        var zip = _t.Zip("a.zip", ("docs/a.txt", "x"), ("c.txt", "z"));

        Assert.Equal(new[] { "a.txt", "c.txt" }, Names(Find(zip, "*.txt")));
    }

    [Fact]
    public void Archives_AreNotSearched_WhenTextIsGiven()
    {
        _t.Zip("a.zip", ("a.txt", "needle"));

        // вміст записів архіву не переглядається, тож із текстом архіви пропускаються
        Assert.Empty(Find(_t.Root, "*.txt", text: "needle", archives: true));
    }

    [Fact]
    public void Archives_BrokenArchive_IsSkippedAndCounted()
    {
        File.WriteAllText(_t.P("broken.zip"), "this is not a zip");
        _t.Write("ok.txt");

        var hits = new List<SearchHit>();
        var stats = FileSearch.Run(_t.Root, new SearchOptions(FileMask.Parse("*.txt"), InArchives: true),
                                   hits.Add, null, CancellationToken.None);

        Assert.Equal(new[] { "ok.txt" }, Names(hits));
        Assert.Equal(1, stats.Skipped);
    }

    // ───────────── допоміжне ─────────────

    [Fact]
    public void ArchiveEnumerate_ListsEntries_AndRestoresNoPrompt()
    {
        var zip = _t.Zip("a.zip", ("docs/a.txt", "abc"), ("docs/", null));

        var entries = ArchiveFs.Enumerate(zip);

        Assert.Contains(entries, e => e.Name == "docs/a.txt" && !e.IsDir && e.Size == 3);
        Assert.Contains(entries, e => e.Name == "docs" && e.IsDir);
        Assert.False(ArchivePasswords.NoPrompt);
    }

    [Fact]
    public void ArchiveFindExisting_RecognisesFilesFoldersAndImpliedFolders()
    {
        var zip = _t.Zip("a.zip", ("docs/a.txt", "x"), ("docs/sub/b.txt", "y"), ("top.txt", "z"));

        var found = ArchiveFs.FindExisting(zip, new[] { "TOP.TXT", "docs", "docs/sub", "docs/a.txt", "docs/new.txt", "other" });

        Assert.Equal(new[] { "docs", "docs/a.txt", "docs/sub", "TOP.TXT" },
                     found.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray());
        // відомості про записи: розмір файлу, ознака каталогу; неявний каталог не має дати
        Assert.Equal(1, found["docs/a.txt"].Size);
        Assert.False(found["docs/a.txt"].IsDir);
        Assert.True(found["docs"].IsDir);
        Assert.Equal(default, found["docs"].Time);
    }

    [Fact]
    public void NoPrompt_MakesPasswordRequestACancellation()
    {
        ArchivePasswords.NoPrompt = true;
        try
        {
            Assert.Throws<OperationCanceledException>(() => ArchivePasswords.Ask("any.7z", false));
        }
        finally { ArchivePasswords.NoPrompt = false; }
    }

    [Fact]
    public void SearchHit_TextColumns()
    {
        Loc.Init("en");
        var dir = new SearchHit(@"C:\x", "x", @"C:\", true, 0, new DateTime(2026, 12, 18, 9, 5, 0));
        var file = new SearchHit(@"C:\f.txt", "f.txt", @"C:\", false, 1234567, new DateTime(2026, 12, 18, 9, 5, 0));

        Assert.Equal(14, dir.SizeText.Length);
        Assert.Equal("<DIR>", dir.SizeText.Trim());
        Assert.Equal(1234567.ToString("N0"), file.SizeText.Trim());
        Assert.StartsWith("18.12.26", file.DateText);   // роздільник часу залежить від культури
    }
}
