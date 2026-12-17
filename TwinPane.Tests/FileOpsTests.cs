using System.Diagnostics;
using System.IO;
using Xunit;

namespace TwinPane.Tests;

public class FileOpsTests : IDisposable
{
    readonly TempDir _t = new();
    public void Dispose() => _t.Dispose();

    // ───────────── копіювання файлів ─────────────

    [Fact]
    public void Transfer_CopiesFile_AndKeepsSource()
    {
        var src = _t.Write("a.txt", "hello");
        var dst = _t.P("b.txt");

        FileOps.Transfer(src, dst, move: false, overwrite: false);

        Assert.Equal("hello", File.ReadAllText(dst));
        Assert.True(File.Exists(src));
        Assert.False(File.Exists(dst + ".twinpane-tmp"));   // тимчасовий файл не лишається
    }

    [Fact]
    public void Transfer_CreatesMissingTargetDirectories()
    {
        var src = _t.Write("a.txt", "hello");
        var dst = _t.P("new", "deep", "b.txt");

        FileOps.Transfer(src, dst, move: false, overwrite: false);

        Assert.Equal("hello", File.ReadAllText(dst));
    }

    [Fact]
    public void Transfer_DoesNotOverwriteWithoutFlag()
    {
        var src = _t.Write("a.txt", "new");
        var dst = _t.Write("b.txt", "old");

        FileOps.Transfer(src, dst, move: false, overwrite: false);

        Assert.Equal("old", File.ReadAllText(dst));
    }

    [Fact]
    public void Transfer_OverwritesWithFlag()
    {
        var src = _t.Write("a.txt", "new");
        var dst = _t.Write("b.txt", "old");

        FileOps.Transfer(src, dst, move: false, overwrite: true);

        Assert.Equal("new", File.ReadAllText(dst));
    }

    [Fact]
    public void Transfer_OverwritesReadOnlyTarget()
    {
        var src = _t.Write("a.txt", "new");
        var dst = _t.Write("b.txt", "old");
        File.SetAttributes(dst, FileAttributes.ReadOnly);

        FileOps.Transfer(src, dst, move: false, overwrite: true);

        Assert.Equal("new", File.ReadAllText(dst));
    }

    [Fact]
    public void Transfer_PreservesLastWriteTime()
    {
        var src = _t.Write("a.txt", "hello");
        var stamp = new DateTime(2020, 5, 17, 10, 30, 0);
        File.SetLastWriteTime(src, stamp);
        var dst = _t.P("b.txt");

        FileOps.Transfer(src, dst, move: false, overwrite: false);

        Assert.Equal(stamp, File.GetLastWriteTime(dst));
    }

    [Fact]
    public void Transfer_PreservesReadOnlyAttribute()
    {
        var src = _t.Write("a.txt", "hello");
        File.SetAttributes(src, FileAttributes.ReadOnly);
        var dst = _t.P("b.txt");

        FileOps.Transfer(src, dst, move: false, overwrite: false);

        Assert.True((File.GetAttributes(dst) & FileAttributes.ReadOnly) != 0);
    }

    [Fact]
    public void Transfer_MoveFile_RemovesSource()
    {
        var src = _t.Write("a.txt", "hello");
        var dst = _t.P("sub", "b.txt");

        FileOps.Transfer(src, dst, move: true, overwrite: false);

        Assert.False(File.Exists(src));
        Assert.Equal("hello", File.ReadAllText(dst));
    }

    [Fact]
    public void Transfer_MoveFile_ToExistingWithoutOverwrite_KeepsBoth()
    {
        var src = _t.Write("a.txt", "new");
        var dst = _t.Write("b.txt", "old");

        FileOps.Transfer(src, dst, move: true, overwrite: false);

        Assert.True(File.Exists(src));
        Assert.Equal("old", File.ReadAllText(dst));
    }

    [Fact]
    public void Transfer_CaseOnlyRename_ChangesNameCase()
    {
        var src = _t.Write("File.txt", "data");
        var dst = _t.P("file.txt");

        FileOps.Transfer(src, dst, move: true, overwrite: false);

        var names = Directory.GetFiles(_t.Root).Select(Path.GetFileName).ToList();
        Assert.Contains("file.txt", names);
        Assert.DoesNotContain("File.txt", names);
        Assert.Equal("data", File.ReadAllText(dst));
    }

    [Fact]
    public void Transfer_Cancelled_ThrowsAndLeavesNothing()
    {
        var src = _t.Write("a.txt", "hello");
        var dst = _t.P("b.txt");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var ctx = new OpContext { Ct = cts.Token };

        Assert.Throws<OperationCanceledException>(() => FileOps.Transfer(src, dst, false, false, ctx));

        Assert.False(File.Exists(dst));
        Assert.True(File.Exists(src));
    }

    [Fact]
    public void Transfer_CountsCopiedBytes()
    {
        var src = _t.P("big.bin");
        var data = new byte[3 * 1024 * 1024 + 123];
        new Random(1).NextBytes(data);
        File.WriteAllBytes(src, data);
        var ctx = new OpContext();

        FileOps.Transfer(src, _t.P("copy.bin"), move: false, overwrite: false, ctx);

        Assert.Equal(data.Length, ctx.DoneBytes);
        Assert.True(TestEnv.SameBytes(src, _t.P("copy.bin")));
    }

    // ───────────── каталоги ─────────────

    [Fact]
    public void Transfer_CopiesDirectoryRecursively()
    {
        _t.Write("a/x.txt", "1");
        _t.Write("a/sub/y.txt", "2");
        _t.Dir("a/empty");

        FileOps.Transfer(_t.P("a"), _t.P("b"), move: false, overwrite: false);

        Assert.Equal("1", File.ReadAllText(_t.P("b", "x.txt")));
        Assert.Equal("2", File.ReadAllText(_t.P("b", "sub", "y.txt")));
        Assert.True(Directory.Exists(_t.P("b", "empty")));
        Assert.True(Directory.Exists(_t.P("a")));
    }

    [Fact]
    public void Transfer_CopyDirectory_MergesAndSkipsExistingFiles()
    {
        _t.Write("a/x.txt", "new");
        _t.Write("a/z.txt", "z");
        _t.Write("b/x.txt", "old");

        FileOps.Transfer(_t.P("a"), _t.P("b"), move: false, overwrite: false);

        Assert.Equal("old", File.ReadAllText(_t.P("b", "x.txt")));
        Assert.Equal("z", File.ReadAllText(_t.P("b", "z.txt")));
    }

    [Fact]
    public void Transfer_MoveDirectory_RenamesIt()
    {
        _t.Write("a/x.txt", "1");
        _t.Write("a/sub/y.txt", "2");

        FileOps.Transfer(_t.P("a"), _t.P("b"), move: true, overwrite: false);

        Assert.False(Directory.Exists(_t.P("a")));
        Assert.Equal("2", File.ReadAllText(_t.P("b", "sub", "y.txt")));
    }

    [Fact]
    public void Transfer_MoveDirectory_IntoExistingMergesAndRemovesSource()
    {
        _t.Write("a/x.txt", "1");
        _t.Write("b/y.txt", "2");

        FileOps.Transfer(_t.P("a"), _t.P("b"), move: true, overwrite: false);

        Assert.False(Directory.Exists(_t.P("a")));
        Assert.True(File.Exists(_t.P("b", "x.txt")));
        Assert.True(File.Exists(_t.P("b", "y.txt")));
    }

    [Fact]
    public void Transfer_DirectoryIntoItself_Throws()
    {
        _t.Write("a/x.txt", "1");

        Assert.Throws<IOException>(() =>
            FileOps.Transfer(_t.P("a"), _t.P("a", "inner"), move: false, overwrite: false));
        Assert.Throws<IOException>(() =>
            FileOps.Transfer(_t.P("a"), _t.P("a", "inner"), move: true, overwrite: false));
    }

    // ───────────── помилки окремих файлів ─────────────

    [Fact]
    public void Transfer_Directory_CollectsErrorsAndContinues()
    {
        _t.Write("src/ok.txt", "ok");
        var locked = _t.Write("src/locked.txt", "secret");
        using var hold = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var errors = new List<string>();

        FileOps.Transfer(_t.P("src"), _t.P("dst"), move: false, overwrite: false, new OpContext { Errors = errors });

        Assert.Equal("ok", File.ReadAllText(_t.P("dst", "ok.txt")));
        Assert.False(File.Exists(_t.P("dst", "locked.txt")));
        var error = Assert.Single(errors);
        Assert.Contains("locked.txt", error);
    }

    [Fact]
    public void Transfer_Directory_WithoutCollector_ThrowsIOException()
    {
        _t.Write("src/ok.txt", "ok");
        var locked = _t.Write("src/locked.txt", "secret");
        using var hold = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var ex = Assert.ThrowsAny<IOException>(() =>
            FileOps.Transfer(_t.P("src"), _t.P("dst"), move: false, overwrite: false));

        Assert.Contains("locked.txt", ex.Message);
    }

    [Fact]
    public void Transfer_MoveDirectory_WithFailedFile_KeepsSource()
    {
        _t.Write("src/ok.txt", "ok");
        var locked = _t.Write("src/locked.txt", "secret");
        _t.Dir("dst");   // призначення існує: Directory.Move неможливий, йде копіювання + видалення
        using var hold = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var errors = new List<string>();

        FileOps.Transfer(_t.P("src"), _t.P("dst"), move: true, overwrite: false, new OpContext { Errors = errors });

        Assert.Single(errors);
        Assert.True(Directory.Exists(_t.P("src")));       // джерело не видаляється, якщо щось не скопійовано
        Assert.True(File.Exists(_t.P("src", "locked.txt")));
        Assert.True(File.Exists(_t.P("dst", "ok.txt")));
    }

    // ───────────── видалення ─────────────

    [Fact]
    public void Delete_PermanentFile_RemovesReadOnlyFile()
    {
        var f = _t.Write("a.txt");
        File.SetAttributes(f, FileAttributes.ReadOnly);

        FileOps.Delete(f, isDir: false, permanent: true);

        Assert.False(File.Exists(f));
    }

    [Fact]
    public void Delete_PermanentDirectory_RemovesWholeTreeIncludingReadOnly()
    {
        _t.Write("d/a.txt");
        var ro = _t.Write("d/sub/b.txt");
        File.SetAttributes(ro, FileAttributes.ReadOnly);
        _t.Dir("d/emptydir");

        FileOps.Delete(_t.P("d"), isDir: true, permanent: true);

        Assert.False(Directory.Exists(_t.P("d")));
    }

    [Fact]
    public void Delete_PermanentDirectory_ContinuesAfterLockedFile()
    {
        _t.Write("d/other.txt");
        var locked = _t.Write("d/locked.txt");
        using var hold = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var errors = new List<string>();

        FileOps.Delete(_t.P("d"), isDir: true, permanent: true, new OpContext { Errors = errors });

        Assert.False(File.Exists(_t.P("d", "other.txt")));   // решта видалилась
        Assert.True(File.Exists(locked));
        Assert.True(Directory.Exists(_t.P("d")));            // каталог не порожній — лишається
        Assert.NotEmpty(errors);
        Assert.Contains(errors, e => e.Contains("locked.txt"));
    }

    [Fact]
    public void Delete_PermanentDirectory_WithoutCollector_Throws()
    {
        var locked = _t.Write("d/locked.txt");
        using var hold = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        Assert.ThrowsAny<IOException>(() => FileOps.Delete(_t.P("d"), isDir: true, permanent: true));
    }

    [Fact]
    public void Delete_Cancelled_Throws()
    {
        _t.Write("d/a.txt");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            FileOps.Delete(_t.P("d"), isDir: true, permanent: true, new OpContext { Ct = cts.Token }));
    }

    // ───────────── junction ─────────────

    static bool TryMakeJunction(string link, string target)
    {
        try
        {
            var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var p = Process.Start(psi)!;
            p.StandardOutput.ReadToEnd();
            p.StandardError.ReadToEnd();
            p.WaitForExit();
            return p.ExitCode == 0 && Directory.Exists(link);
        }
        catch { return false; }
    }

    [Fact]
    public void Delete_Junction_RemovesLinkButNotTarget()
    {
        var target = _t.Dir("target");
        var keep = _t.Write("target/keep.txt", "data");
        File.SetAttributes(keep, FileAttributes.ReadOnly);
        var link = _t.P("link");
        if (!TryMakeJunction(link, target)) return;   // у цьому середовищі junction створити не вдалося

        FileOps.Delete(link, isDir: true, permanent: true);

        Assert.False(Directory.Exists(link));
        Assert.True(File.Exists(keep));
        Assert.True((File.GetAttributes(keep) & FileAttributes.ReadOnly) != 0);   // вміст цілі не зачеплено
    }

    [Fact]
    public void Transfer_CopyDirectory_SkipsJunctions()
    {
        var other = _t.Dir("other");
        _t.Write("other/secret.txt", "s");
        _t.Write("src/real.txt", "r");
        if (!TryMakeJunction(_t.P("src", "link"), other)) return;

        FileOps.Transfer(_t.P("src"), _t.P("dst"), move: false, overwrite: false);

        Assert.True(File.Exists(_t.P("dst", "real.txt")));
        Assert.False(Directory.Exists(_t.P("dst", "link")));   // посилання не обходимо
    }

    // ───────────── розміри ─────────────

    [Fact]
    public void SizeOf_SumsFilesRecursively()
    {
        _t.Write("d/a.txt", "123");
        _t.Write("d/sub/b.txt", "45678");

        Assert.Equal(8, FileOps.SizeOf(_t.P("d"), CancellationToken.None));
        Assert.Equal(3, FileOps.SizeOf(_t.P("d", "a.txt"), CancellationToken.None));
    }

    // ───────────── підрахунок розміру каталогу (F3) ─────────────

    [Fact]
    public void MeasureDirectory_CountsBytesFilesAndSubdirectories()
    {
        _t.Write("d/a.txt", "123");
        _t.Write("d/sub/b.txt", "45678");
        _t.Write("d/sub/deep/c.txt", "9");
        _t.Dir("d/empty");

        var stats = FileOps.MeasureDirectory(_t.P("d"), CancellationToken.None);

        Assert.Equal(9, stats.Bytes);
        Assert.Equal(3, stats.Files);
        Assert.Equal(3, stats.Dirs);       // sub, deep, empty (сам каталог не рахується)
        Assert.Equal(0, stats.Skipped);
    }

    [Fact]
    public void MeasureDirectory_EmptyDirectory_IsZero()
    {
        var stats = FileOps.MeasureDirectory(_t.Dir("empty"), CancellationToken.None);

        Assert.Equal(new DirStats(0, 0, 0, 0), stats);
    }

    [Fact]
    public void MeasureDirectory_ReportsProgress()
    {
        _t.Write("d/a.txt", "123");
        _t.Write("d/sub/b.txt", "4567");
        var reports = new List<DirStats>();

        var stats = FileOps.MeasureDirectory(_t.P("d"), CancellationToken.None, reports.Add);

        Assert.NotEmpty(reports);
        Assert.Equal(stats, reports[^1]);   // останній звіт збігається з підсумком
    }

    [Fact]
    public void MeasureDirectory_Cancelled_Throws()
    {
        _t.Write("d/a.txt", "123");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() => FileOps.MeasureDirectory(_t.P("d"), cts.Token));
    }

    [Fact]
    public void MeasureDirectory_DoesNotFollowJunctions()
    {
        _t.Write("d/own.txt", "12");
        _t.Write("other/big.txt", new string('x', 1000));
        if (!TryMakeJunction(_t.P("d", "link"), _t.P("other"))) return;

        var stats = FileOps.MeasureDirectory(_t.P("d"), CancellationToken.None);

        Assert.Equal(2, stats.Bytes);   // вміст цілі junction не враховано
    }

    [Fact]
    public void EstimateBytes_MoveOnSameVolumeIsFree_CopyIsNot()
    {
        var a = _t.Write("a.txt", "12345");
        var jobs = new[] { (a, _t.P("b.txt")) };

        Assert.Equal(0, FileOps.EstimateBytes(jobs, move: true, CancellationToken.None));
        Assert.Equal(5, FileOps.EstimateBytes(jobs, move: false, CancellationToken.None));
    }

    [Fact]
    public void SameRoot_ComparesDriveRoots()
    {
        Assert.True(FileOps.SameRoot(@"C:\a\b", @"c:\x"));
        Assert.False(FileOps.SameRoot(@"C:\a", @"D:\a"));
    }
}
