using System.IO;
using System.IO.Compression;
using System.Text;
using Xunit;

namespace TwinPane.Tests;

/// <summary>Шляхи, список, наявність і розпаковування (читання архівів).</summary>
public class ArchiveFsTests : IDisposable
{
    readonly TempDir _t = new();
    public void Dispose() => _t.Dispose();

    // ───────────── шляхи ─────────────

    [Theory]
    [InlineData("a.zip", true)]
    [InlineData("A.ZIP", true)]
    [InlineData("b.7z", true)]
    [InlineData("c.rar", true)]
    [InlineData("d.txt", false)]
    [InlineData("zip", false)]
    [InlineData("e.zip.txt", false)]
    public void IsArchiveName_RecognizesSupportedFormats(string name, bool expected) =>
        Assert.Equal(expected, ArchiveFs.IsArchiveName(name));

    [Fact]
    public void TrySplit_SplitsArchiveAndInnerPath()
    {
        var zip = _t.Zip("a.zip", ("docs/x.txt", "1"));

        Assert.True(ArchiveFs.TrySplit(zip + @"\docs\x.txt", out var archive, out var inner));
        Assert.Equal(zip, archive);
        Assert.Equal("docs/x.txt", inner);
    }

    [Fact]
    public void TrySplit_ArchiveRoot_HasEmptyInnerPath()
    {
        var zip = _t.Zip("a.zip", ("x.txt", "1"));

        Assert.True(ArchiveFs.TrySplit(zip, out var archive, out var inner));
        Assert.Equal(zip, archive);
        Assert.Equal("", inner);

        Assert.True(ArchiveFs.TrySplit(zip + "\\", out _, out var inner2));
        Assert.Equal("", inner2);
    }

    [Fact]
    public void TrySplit_AcceptsForwardSlashes()
    {
        var zip = _t.Zip("a.zip", ("docs/x.txt", "1"));

        Assert.True(ArchiveFs.TrySplit(zip.Replace('\\', '/') + "/docs", out var archive, out var inner));
        Assert.Equal(zip, archive);
        Assert.Equal("docs", inner);
    }

    [Fact]
    public void TrySplit_ReturnsFalseForPlainPathsAndMissingArchives()
    {
        _t.Dir("plain");
        _t.Dir("dir.zip");   // каталог із назвою «.zip» архівом не є
        _t.Write("dir.zip/file.txt");

        Assert.False(ArchiveFs.TrySplit(_t.P("plain"), out _, out _));
        Assert.False(ArchiveFs.TrySplit(_t.P("dir.zip", "file.txt"), out _, out _));
        Assert.False(ArchiveFs.TrySplit(_t.P("missing.zip", "x"), out _, out _));
        Assert.False(ArchiveFs.TrySplit("", out _, out _));
    }

    [Fact]
    public void PathHelpers_BuildAndSplitNames()
    {
        Assert.Equal(@"C:\a.zip", ArchiveFs.Combine(@"C:\a.zip", ""));
        Assert.Equal(@"C:\a.zip\x\y", ArchiveFs.Combine(@"C:\a.zip", "x/y"));
        Assert.Equal("x", ArchiveFs.JoinInner("", "x"));
        Assert.Equal("d/x", ArchiveFs.JoinInner("d", "x"));
        Assert.Equal("c.txt", ArchiveFs.LastSegment("a/b/c.txt"));
        Assert.Equal("c.txt", ArchiveFs.LastSegment("c.txt"));
    }

    [Fact]
    public void PathExists_WorksForDirectoriesAndInnerPaths()
    {
        var zip = _t.Zip("a.zip", ("docs/x.txt", "1"));

        Assert.True(ArchiveFs.PathExists(_t.Root));
        Assert.True(ArchiveFs.PathExists(zip));
        Assert.True(ArchiveFs.PathExists(zip + @"\docs"));
        Assert.False(ArchiveFs.PathExists(zip + @"\nope"));
        Assert.False(ArchiveFs.PathExists(_t.P("missing")));
    }

    // ───────────── список ─────────────

    [Fact]
    public void List_Root_ShowsFilesAndDirectories()
    {
        var zip = _t.Zip("a.zip",
            ("readme.txt", "hello"),
            ("docs/a.txt", "A"),
            ("docs/img/b.png", "BB"),
            ("empty/", null));

        var items = ArchiveFs.List(zip, "");

        Assert.Equal(new[] { "docs", "empty" }, items.Where(i => i.IsDir).Select(i => i.Name).OrderBy(n => n).ToArray());
        var file = Assert.Single(items.Where(i => !i.IsDir));
        Assert.Equal("readme.txt", file.Name);
        Assert.Equal("txt", file.Ext);
        Assert.Equal(5L, file.Size);
        Assert.Equal("readme.txt", file.EntryName);
        Assert.Equal(zip + @"\readme.txt", file.FullPath);
        Assert.All(items, i => Assert.True(i.IsReal));
    }

    [Fact]
    public void List_InnerDirectory_ShowsImplicitSubdirectories()
    {
        var zip = _t.Zip("a.zip", ("docs/a.txt", "A"), ("docs/img/b.png", "BB"), ("other/c.txt", "C"));

        var items = ArchiveFs.List(zip, "docs");

        var dir = Assert.Single(items.Where(i => i.IsDir));
        Assert.Equal("img", dir.Name);          // каталог без власного запису, лише з імен файлів
        Assert.Equal("docs/img", dir.EntryName);
        Assert.Equal(zip + @"\docs\img", dir.FullPath);
        var file = Assert.Single(items.Where(i => !i.IsDir));
        Assert.Equal("a.txt", file.Name);
        Assert.Equal("docs/a.txt", file.EntryName);
    }

    [Fact]
    public void List_SetsModifiedFromEntryTime()
    {
        var zip = _t.P("a.zip");
        using (var fs = new FileStream(zip, FileMode.Create))
        using (var z = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var e = z.CreateEntry("x.txt");
            e.LastWriteTime = new DateTimeOffset(2021, 3, 4, 10, 20, 30, TimeSpan.Zero);
            using var w = new StreamWriter(e.Open());
            w.Write("x");
        }

        var item = Assert.Single(ArchiveFs.List(zip, ""));

        Assert.Equal(2021, item.Modified.Year);
        Assert.Equal(3, item.Modified.Month);
    }

    [Fact]
    public void List_EmptyArchive_IsEmpty()
    {
        var zip = _t.Zip("empty.zip");
        Assert.Empty(ArchiveFs.List(zip, ""));
    }

    [Fact]
    public void List_CyrillicNamesInUtf8Archive()
    {
        var zip = _t.Zip("a.zip", ("папка/файл.txt", "x"));

        var dir = Assert.Single(ArchiveFs.List(zip, ""));
        Assert.Equal("папка", dir.Name);
        var file = Assert.Single(ArchiveFs.List(zip, "папка"));
        Assert.Equal("файл.txt", file.Name);
    }

    [Fact]
    public void List_UsesConfiguredCodePageForLegacyArchives()
    {
        var zip = _t.P("legacy.zip");
        var cp866 = Encoding.GetEncoding(866);
        using (var fs = new FileStream(zip, FileMode.Create))
        using (var z = new ZipArchive(fs, ZipArchiveMode.Create, false, cp866))
        {
            var e = z.CreateEntry("файл.txt");
            using var w = new StreamWriter(e.Open());
            w.Write("x");
        }

        var settings = AppSettings.Current;
        int before = settings.ArchiveCodePage;
        try
        {
            settings.ArchiveCodePage = 866;
            var item = Assert.Single(ArchiveFs.List(zip, ""));
            Assert.Equal("файл.txt", item.Name);
        }
        finally { settings.ArchiveCodePage = before; }
    }

    // ───────────── наявність, розмір ─────────────

    [Fact]
    public void DirExists_And_EntryExists()
    {
        var zip = _t.Zip("a.zip", ("docs/a.txt", "A"), ("empty/", null), ("top.txt", "T"));

        Assert.True(ArchiveFs.DirExists(zip, ""));
        Assert.True(ArchiveFs.DirExists(zip, "docs"));
        Assert.True(ArchiveFs.DirExists(zip, "empty"));
        Assert.False(ArchiveFs.DirExists(zip, "top.txt"));
        Assert.False(ArchiveFs.DirExists(zip, "nope"));

        Assert.True(ArchiveFs.EntryExists(zip, "docs"));
        Assert.True(ArchiveFs.EntryExists(zip, "docs/a.txt"));
        Assert.True(ArchiveFs.EntryExists(zip, "TOP.TXT"));   // без урахування регістру
        Assert.False(ArchiveFs.EntryExists(zip, "docs/b.txt"));
    }

    [Fact]
    public void SizeOf_SumsSelectedEntries()
    {
        var zip = _t.Zip("a.zip", ("docs/a.txt", "aaa"), ("docs/sub/b.txt", "bbbbb"), ("c.txt", "cc"));

        var docs = ArchiveFs.SizeOf(zip, new[] { ("docs", true) }, CancellationToken.None);
        var both = ArchiveFs.SizeOf(zip, new[] { ("docs", true), ("c.txt", false) }, CancellationToken.None);

        Assert.Equal(8, docs);
        Assert.Equal(10, both);
    }

    [Fact]
    public void MeasureDirectory_InsideArchive_CountsFilesDirectoriesAndBytes()
    {
        var zip = _t.Zip("a.zip", ("docs/a.txt", "aaa"), ("docs/sub/b.txt", "bbbbb"), ("docs/sub/deep/c.txt", "c"),
                         ("docs/empty/", null), ("other/x.txt", "xxxxxxxxxx"));

        var stats = ArchiveFs.MeasureDirectory(zip, "docs", CancellationToken.None);

        Assert.Equal(9, stats.Bytes);
        Assert.Equal(3, stats.Files);
        Assert.Equal(3, stats.Dirs);       // sub, sub/deep, empty (проміжні каталоги без власного запису теж)
    }

    [Fact]
    public void MeasureDirectory_InsideArchive_UnknownDirectory_IsEmpty()
    {
        var zip = _t.Zip("a.zip", ("a.txt", "x"));

        Assert.Equal(new DirStats(0, 0, 0, 0), ArchiveFs.MeasureDirectory(zip, "nope", CancellationToken.None));
    }

    // ───────────── розпаковування ─────────────

    [Fact]
    public void Extract_File_WritesContent()
    {
        var zip = _t.Zip("a.zip", ("docs/a.txt", "hello"));
        var dest = _t.P("out", "a.txt");
        var errors = new List<string>();

        var done = ArchiveFs.Extract(zip, new[] { ("docs/a.txt", false, dest) }, false, new OpContext(), errors);

        Assert.True(done[0]);
        Assert.Empty(errors);
        Assert.Equal("hello", File.ReadAllText(dest));
        Assert.False(File.Exists(dest + ".twinpane-tmp"));
    }

    [Fact]
    public void Extract_Directory_RecreatesTreeAndEmptyDirectories()
    {
        var zip = _t.Zip("a.zip", ("docs/a.txt", "A"), ("docs/sub/b.txt", "B"), ("docs/empty/", null), ("other.txt", "O"));
        var errors = new List<string>();

        var done = ArchiveFs.Extract(zip, new[] { ("docs", true, _t.P("out", "docs")) }, false, new OpContext(), errors);

        Assert.True(done[0]);
        Assert.Equal("A", File.ReadAllText(_t.P("out", "docs", "a.txt")));
        Assert.Equal("B", File.ReadAllText(_t.P("out", "docs", "sub", "b.txt")));
        Assert.True(Directory.Exists(_t.P("out", "docs", "empty")));
        Assert.False(File.Exists(_t.P("out", "other.txt")));
    }

    [Fact]
    public void Extract_ExistingFile_IsSkippedWithoutOverwrite_AndReplacedWithIt()
    {
        var zip = _t.Zip("a.zip", ("a.txt", "new"));
        var dest = _t.Write("out/a.txt", "old");
        var errors = new List<string>();

        var skipped = ArchiveFs.Extract(zip, new[] { ("a.txt", false, dest) }, false, new OpContext(), errors);
        Assert.False(skipped[0]);              // «не оброблено повністю» — при переміщенні джерело зберігається
        Assert.Equal("old", File.ReadAllText(dest));

        var replaced = ArchiveFs.Extract(zip, new[] { ("a.txt", false, dest) }, true, new OpContext(), errors);
        Assert.True(replaced[0]);
        Assert.Equal("new", File.ReadAllText(dest));
        Assert.Empty(errors);
    }

    [Fact]
    public void Extract_MissingEntry_ReportsErrorWithoutThrowing()
    {
        var zip = _t.Zip("a.zip", ("a.txt", "x"));
        var errors = new List<string>();

        var done = ArchiveFs.Extract(zip, new[] { ("nope.txt", false, _t.P("out", "nope.txt")) }, false, new OpContext(), errors);

        Assert.False(done[0]);
        Assert.Single(errors);
    }

    [Fact]
    public void Extract_BlocksPathTraversalInEntryNames()
    {
        var zip = _t.Zip("evil.zip", ("docs/ok.txt", "ok"), ("docs/../../evil.txt", "bad"));
        var errors = new List<string>();

        var done = ArchiveFs.Extract(zip, new[] { ("docs", true, _t.P("out", "docs")) }, false, new OpContext(), errors);

        Assert.False(done[0]);
        Assert.Single(errors);
        Assert.False(File.Exists(_t.P("evil.txt")));                       // за межі призначення не виходимо
        Assert.Equal("ok", File.ReadAllText(_t.P("out", "docs", "ok.txt")));   // решта розпакувалась
    }

    [Fact]
    public void Extract_Cancelled_Throws()
    {
        var zip = _t.Zip("a.zip", ("a.txt", "x"));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            ArchiveFs.Extract(zip, new[] { ("a.txt", false, _t.P("a.txt")) }, false,
                new OpContext { Ct = cts.Token }, new List<string>()));
    }

    [Fact]
    public void Extract_CountsBytesInContext()
    {
        var zip = _t.Zip("a.zip", ("a.txt", "12345"), ("b.txt", "678"));
        var ctx = new OpContext();

        ArchiveFs.Extract(zip, new[] { ("a.txt", false, _t.P("o", "a.txt")), ("b.txt", false, _t.P("o", "b.txt")) },
            false, ctx, new List<string>());

        Assert.Equal(8, ctx.DoneBytes);
    }

    [Fact]
    public void ExtractToTemp_ReturnsFileWithContent()
    {
        var zip = _t.Zip("a.zip", ("docs/a.txt", "hello"));

        var temp = ArchiveFs.ExtractToTemp(zip, "docs/a.txt", new OpContext());
        try
        {
            Assert.Equal("a.txt", Path.GetFileName(temp));
            Assert.Equal("hello", File.ReadAllText(temp));
        }
        finally { ArchiveFs.DeleteStage(Path.GetDirectoryName(temp)!); }
    }

    // ───────────── режим «лише читання», паролі ─────────────

    [Fact]
    public void ReadOnlyReason_ZipIsWritable_OtherFormatsAreNot()
    {
        var zip = _t.Zip("a.zip", ("a.txt", "x"));

        Assert.Null(ArchiveFs.ReadOnlyReason(zip));
        Assert.True(ArchiveFs.CanWrite(zip));

        Assert.NotNull(ArchiveFs.ReadOnlyReason(_t.P("a.7z")));
        Assert.NotNull(ArchiveFs.ReadOnlyReason(_t.P("a.rar")));
        Assert.False(ArchiveFs.CanWrite(_t.P("a.7z")));
    }

    [Fact]
    public void Passwords_AreStoredPerArchive_CaseInsensitively()
    {
        var path = _t.P("secret-" + Guid.NewGuid().ToString("N") + ".7z");

        Assert.Null(ArchivePasswords.Get(path));
        ArchivePasswords.Set(path, "p@ss");
        Assert.Equal("p@ss", ArchivePasswords.Get(path.ToUpperInvariant()));
        ArchivePasswords.Set(path, "other");
        Assert.Equal("other", ArchivePasswords.Get(path));
    }

    [Fact]
    public void Passwords_CanBeRemoved()
    {
        var path = _t.P("secret-" + Guid.NewGuid().ToString("N") + ".7z");
        ArchivePasswords.Set(path, "p");

        ArchivePasswords.Remove(path);

        Assert.Null(ArchivePasswords.Get(path));
    }

    /// <summary>Підміняє Provider на час тесту й повертає старий.</summary>
    static IDisposable UseProvider(Func<string, bool, string?>? provider)
    {
        var old = ArchivePasswords.Provider;
        ArchivePasswords.Provider = provider;
        return new Restore(() => ArchivePasswords.Provider = old);
    }

    sealed class Restore : IDisposable
    {
        readonly Action _action;
        public Restore(Action action) => _action = action;
        public void Dispose() => _action();
    }

    [Fact]
    public void Ask_UsesProvider_StoresPassword_AndPassesWrongFlag()
    {
        var path = _t.P("secret-" + Guid.NewGuid().ToString("N") + ".7z");
        var calls = new List<(string Archive, bool Wrong)>();
        using var restore = UseProvider((archive, wrong) =>
        {
            calls.Add((archive, wrong));
            return "secret";
        });

        var password = ArchivePasswords.Ask(path, wrong: true);

        Assert.Equal("secret", password);
        Assert.Equal("secret", ArchivePasswords.Get(path));   // запам'ятано до виходу
        var call = Assert.Single(calls);
        Assert.Equal(path, call.Archive);
        Assert.True(call.Wrong);
    }

    [Fact]
    public void Ask_WhenUserCancels_ThrowsOperationCanceled_AndStoresNothing()
    {
        var path = _t.P("secret-" + Guid.NewGuid().ToString("N") + ".7z");
        using var restore = UseProvider((_, _) => null);

        Assert.Throws<OperationCanceledException>(() => ArchivePasswords.Ask(path, wrong: false));
        Assert.Null(ArchivePasswords.Get(path));
    }

    [Fact]
    public void Ask_WithoutProvider_ThrowsIOException()
    {
        var path = _t.P("secret-" + Guid.NewGuid().ToString("N") + ".7z");
        using var restore = UseProvider(null);

        var ex = Assert.Throws<IOException>(() => ArchivePasswords.Ask(path, wrong: false));

        Assert.False(string.IsNullOrWhiteSpace(ex.Message));
    }

    [Fact]
    public void Provider_CanBeCalledFromBackgroundThread()
    {
        var path = _t.P("secret-" + Guid.NewGuid().ToString("N") + ".7z");
        int threadOfCall = -1;
        using var restore = UseProvider((_, _) =>
        {
            threadOfCall = Environment.CurrentManagedThreadId;
            return "pw";
        });

        string? result = null;
        var worker = Task.Run(() => result = ArchivePasswords.Ask(path, false));
        worker.Wait();

        Assert.Equal("pw", result);
        Assert.NotEqual(-1, threadOfCall);
    }
}
