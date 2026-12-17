using System.IO;
using System.Security.Cryptography;
using Xunit;

namespace TwinPane.Tests;

/// <summary>Додавання, видалення, перейменування, створення в ZIP.</summary>
public class ArchiveModifyTests : IDisposable
{
    readonly TempDir _t = new();
    public void Dispose() => _t.Dispose();

    static OpContext Ctx() => new();

    // ───────────── додавання ─────────────

    [Fact]
    public void AddFiles_AddsFileAndKeepsExistingEntries()
    {
        var zip = _t.Zip("a.zip", ("old.txt", "old"));
        var src = _t.Write("new.txt", "new");
        var errors = new List<string>();

        var done = ArchiveFs.AddFiles(zip, new[] { (src, "added/new.txt") }, false, Ctx(), errors);

        Assert.True(done[0]);
        Assert.Empty(errors);
        Assert.Equal("new", TestEnv.ReadEntry(zip, "added/new.txt"));
        Assert.Equal("old", TestEnv.ReadEntry(zip, "old.txt"));
        Assert.False(File.Exists(zip + ".twinpane-tmp"));
    }

    [Fact]
    public void AddFiles_AddsDirectoryRecursivelyWithEmptySubdirectories()
    {
        var zip = _t.Zip("a.zip", ("old.txt", "old"));
        _t.Write("src/a.txt", "A");
        _t.Write("src/sub/b.txt", "B");
        _t.Dir("src/empty");

        var done = ArchiveFs.AddFiles(zip, new[] { (_t.P("src"), "dst") }, false, Ctx(), new List<string>());

        Assert.True(done[0]);
        Assert.Equal("A", TestEnv.ReadEntry(zip, "dst/a.txt"));
        Assert.Equal("B", TestEnv.ReadEntry(zip, "dst/sub/b.txt"));
        Assert.Contains("dst/empty/", TestEnv.EntryNames(zip));
    }

    [Fact]
    public void AddFiles_ExistingEntry_IsSkippedWithoutOverwrite_AndReplacedWithIt()
    {
        var zip = _t.Zip("a.zip", ("a.txt", "old"));
        var src = _t.Write("src.txt", "new");

        var skipped = ArchiveFs.AddFiles(zip, new[] { (src, "a.txt") }, false, Ctx(), new List<string>());
        Assert.False(skipped[0]);
        Assert.Equal("old", TestEnv.ReadEntry(zip, "a.txt"));

        var replaced = ArchiveFs.AddFiles(zip, new[] { (src, "a.txt") }, true, Ctx(), new List<string>());
        Assert.True(replaced[0]);
        Assert.Equal("new", TestEnv.ReadEntry(zip, "a.txt"));
        Assert.Single(TestEnv.EntryNames(zip));   // дубля запису немає
    }

    [Fact]
    public void AddFiles_PreservesFileTimestamp()
    {
        var zip = _t.Zip("a.zip", ("old.txt", "old"));
        var src = _t.Write("src.txt", "x");
        File.SetLastWriteTime(src, new DateTime(2019, 6, 7, 8, 9, 10));

        ArchiveFs.AddFiles(zip, new[] { (src, "src.txt") }, false, Ctx(), new List<string>());

        var item = ArchiveFs.List(zip, "").Single(i => i.Name == "src.txt");
        Assert.Equal(2019, item.Modified.Year);
        Assert.Equal(6, item.Modified.Month);
    }

    [Fact]
    public void AddFiles_MissingSource_ReportsErrorAndKeepsArchive()
    {
        var zip = _t.Zip("a.zip", ("old.txt", "old"));
        var errors = new List<string>();

        var done = ArchiveFs.AddFiles(zip, new[] { (_t.P("missing.txt"), "missing.txt") }, false, Ctx(), errors);

        Assert.False(done[0]);
        Assert.Single(errors);
        Assert.Equal(new[] { "old.txt" }, TestEnv.EntryNames(zip));   // половинчастого запису не лишилось
    }

    [Fact]
    public void AddFiles_TypeConflicts_AreRejected()
    {
        var zip = _t.Zip("a.zip", ("name", "file"), ("folder/", null));
        var srcDir = _t.Dir("srcdir");
        var srcFile = _t.Write("srcfile.txt", "x");

        var errors1 = new List<string>();
        var dirOverFile = ArchiveFs.AddFiles(zip, new[] { (srcDir, "name") }, true, Ctx(), errors1);
        var errors2 = new List<string>();
        var fileOverDir = ArchiveFs.AddFiles(zip, new[] { (srcFile, "folder") }, true, Ctx(), errors2);

        Assert.False(dirOverFile[0]);
        Assert.False(fileOverDir[0]);
        Assert.Single(errors1);
        Assert.Single(errors2);
        Assert.Equal("file", TestEnv.ReadEntry(zip, "name"));   // наявні записи не зіпсовано
        Assert.Contains("folder/", TestEnv.EntryNames(zip));
    }

    [Fact]
    public void AddFiles_Cancelled_LeavesArchiveUntouched()
    {
        var zip = _t.Zip("a.zip", ("old.txt", "old"));
        var before = File.ReadAllBytes(zip);
        var src = _t.Write("new.txt", "new");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            ArchiveFs.AddFiles(zip, new[] { (src, "new.txt") }, false, new OpContext { Ct = cts.Token }, new List<string>()));

        Assert.Equal(before, File.ReadAllBytes(zip));
        Assert.False(File.Exists(zip + ".twinpane-tmp"));
    }

    [Fact]
    public void AddFiles_CountsBytesInContext()
    {
        var zip = _t.Zip("a.zip", ("old.txt", "old"));
        var src = _t.Write("new.txt", "12345");
        var ctx = Ctx();

        ArchiveFs.AddFiles(zip, new[] { (src, "new.txt") }, false, ctx, new List<string>());

        Assert.Equal(5, ctx.DoneBytes);
    }

    // ───────────── видалення ─────────────

    [Fact]
    public void DeleteEntries_RemovesFilesAndWholeDirectories()
    {
        var zip = _t.Zip("a.zip", ("keep.txt", "k"), ("gone.txt", "g"), ("dir/a.txt", "a"), ("dir/sub/b.txt", "b"), ("dir/", null));

        ArchiveFs.DeleteEntries(zip, new[] { ("gone.txt", false), ("dir", true) }, Ctx());

        Assert.Equal(new[] { "keep.txt" }, TestEnv.EntryNames(zip));
    }

    [Fact]
    public void DeleteEntries_DoesNotTouchSimilarNames()
    {
        var zip = _t.Zip("a.zip", ("dir/a.txt", "a"), ("dir2/b.txt", "b"), ("dir.txt", "c"));

        ArchiveFs.DeleteEntries(zip, new[] { ("dir", true) }, Ctx());

        Assert.Equal(new[] { "dir.txt", "dir2/b.txt" }, TestEnv.EntryNames(zip));
    }

    [Fact]
    public void DeleteEntries_Cancelled_LeavesArchiveUntouched()
    {
        var zip = _t.Zip("a.zip", ("a.txt", "a"));
        var before = File.ReadAllBytes(zip);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            ArchiveFs.DeleteEntries(zip, new[] { ("a.txt", false) }, new OpContext { Ct = cts.Token }));

        Assert.Equal(before, File.ReadAllBytes(zip));
    }

    // ───────────── перейменування ─────────────

    [Fact]
    public void Rename_File_KeepsContent()
    {
        var zip = _t.Zip("a.zip", ("docs/a.txt", "hello"), ("other.txt", "o"));

        ArchiveFs.Rename(zip, "docs/a.txt", isDir: false, "docs/b.txt", Ctx());

        Assert.Equal(new[] { "docs/b.txt", "other.txt" }, TestEnv.EntryNames(zip));
        Assert.Equal("hello", TestEnv.ReadEntry(zip, "docs/b.txt"));
    }

    [Fact]
    public void Rename_Directory_RenamesAllEntriesInside()
    {
        var zip = _t.Zip("a.zip", ("docs/a.txt", "A"), ("docs/sub/b.txt", "B"), ("docs/", null), ("docsx/c.txt", "C"));

        ArchiveFs.Rename(zip, "docs", isDir: true, "papers", Ctx());

        var names = TestEnv.EntryNames(zip);
        Assert.Contains("papers/a.txt", names);
        Assert.Contains("papers/sub/b.txt", names);
        Assert.Contains("papers/", names);
        Assert.Contains("docsx/c.txt", names);      // схожа назва не зачеплена
        Assert.DoesNotContain(names, n => n.StartsWith("docs/"));
        Assert.Equal("B", TestEnv.ReadEntry(zip, "papers/sub/b.txt"));
    }

    [Fact]
    public void Rename_ImplicitDirectory_WorksWithoutDirectoryEntry()
    {
        var zip = _t.Zip("a.zip", ("docs/a.txt", "A"));

        ArchiveFs.Rename(zip, "docs", isDir: true, "papers", Ctx());

        Assert.Equal(new[] { "papers/a.txt" }, TestEnv.EntryNames(zip));
    }

    [Fact]
    public void Rename_ToExistingName_ThrowsAndLeavesArchiveUntouched()
    {
        var zip = _t.Zip("a.zip", ("a.txt", "A"), ("b.txt", "B"));
        var before = File.ReadAllBytes(zip);

        Assert.Throws<IOException>(() => ArchiveFs.Rename(zip, "a.txt", isDir: false, "b.txt", Ctx()));

        Assert.Equal(before, File.ReadAllBytes(zip));
    }

    [Fact]
    public void Rename_CaseOnlyChange_IsAllowed()
    {
        var zip = _t.Zip("a.zip", ("a.txt", "A"));

        ArchiveFs.Rename(zip, "a.txt", isDir: false, "A.txt", Ctx());

        Assert.Equal(new[] { "A.txt" }, TestEnv.EntryNames(zip));
    }

    // ───────────── створення ─────────────

    [Fact]
    public void MakeDir_AddsDirectoryEntry_AndRejectsDuplicates()
    {
        var zip = _t.Zip("a.zip", ("a.txt", "A"));

        ArchiveFs.MakeDir(zip, "new/deep", Ctx());

        Assert.Contains("new/deep/", TestEnv.EntryNames(zip));
        Assert.True(ArchiveFs.DirExists(zip, "new/deep"));
        Assert.Throws<IOException>(() => ArchiveFs.MakeDir(zip, "new/deep", Ctx()));
    }

    [Fact]
    public void NewFile_AddsEmptyEntry_AndRejectsDuplicates()
    {
        var zip = _t.Zip("a.zip", ("a.txt", "A"));

        ArchiveFs.NewFile(zip, "docs/empty.txt", Ctx());

        Assert.Equal("", TestEnv.ReadEntry(zip, "docs/empty.txt"));
        Assert.Throws<IOException>(() => ArchiveFs.NewFile(zip, "docs/empty.txt", Ctx()));
        Assert.Throws<IOException>(() => ArchiveFs.NewFile(zip, "a.txt", Ctx()));
    }

    // ───────────── цілісність ─────────────

    [Fact]
    public void Modifications_ProduceValidArchiveThatOtherTools_CanRead()
    {
        var zip = _t.Zip("a.zip", ("a.txt", "A"));
        var src = _t.Write("b.txt", "B");

        ArchiveFs.AddFiles(zip, new[] { (src, "b.txt") }, false, Ctx(), new List<string>());
        ArchiveFs.Rename(zip, "a.txt", false, "c.txt", Ctx());
        ArchiveFs.MakeDir(zip, "d", Ctx());

        // стандартний ZipFile читає змінений архів без помилок
        using var z = System.IO.Compression.ZipFile.OpenRead(zip);
        Assert.Equal(new[] { "b.txt", "c.txt", "d/" }, z.Entries.Select(e => e.FullName).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.NotEmpty(SHA256.HashData(File.ReadAllBytes(zip)));
    }
}
