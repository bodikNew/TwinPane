using System.Diagnostics;
using System.IO;
using Xunit;

namespace TwinPane.Tests;

/// <summary>Випадки, у яких операції могли втратити або перезаписати дані.</summary>
public class DataSafetyTests : IDisposable
{
    readonly TempDir _t = new();
    readonly List<string> _junctions = new();

    public void Dispose()
    {
        // спершу прибираємо самі посилання, щоб очищення не заходило всередину них
        foreach (var j in _junctions)
            try { Directory.Delete(j); } catch { }
        _t.Dispose();
    }

    string Junction(string name, string target)
    {
        var link = _t.P(name);
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            CreateNoWindow = true,
            RedirectStandardOutput = true
        })!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        _junctions.Add(link);
        return link;
    }

    // ───────────── архів у самого себе ─────────────

    [Fact]
    public void AddFiles_ArchiveIntoItself_IsRefused()
    {
        var zip = _t.Zip("a.zip", ("important.txt", "data"));
        var errors = new List<string>();

        var done = ArchiveFs.AddFiles(zip, new[] { (zip, "a.zip") }, true, new OpContext(), errors);

        Assert.False(done[0]);   // «переміщення» не видалить джерело
        Assert.Single(errors);
        Assert.Equal(new[] { "important.txt" }, TestEnv.EntryNames(zip));
    }

    [Fact]
    public void AddFiles_FolderThatContainsTheArchive_IsRefused()
    {
        _t.Write("folder/f.txt");
        var zip = _t.Zip("folder/a.zip", ("important.txt", "data"));
        var errors = new List<string>();

        var done = ArchiveFs.AddFiles(zip, new[] { (_t.P("folder"), "folder") }, true, new OpContext(), errors);

        Assert.False(done[0]);
        Assert.Single(errors);
        Assert.Equal(new[] { "important.txt" }, TestEnv.EntryNames(zip));
    }

    [Fact]
    public void AddFiles_ArchiveReachedThroughJunction_IsRefused()
    {
        _t.Dir("real");
        var zip = _t.Zip("real/a.zip", ("important.txt", "data"));
        var link = Junction("link", _t.P("real"));

        var done = ArchiveFs.AddFiles(zip, new[] { (Path.Combine(link, "a.zip"), "a.zip") }, true,
                                      new OpContext(), new List<string>());

        Assert.False(done[0]);
    }

    // ───────────── той самий файл або каталог під іншим шляхом ─────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Transfer_FolderOntoItselfThroughJunction_KeepsFiles(bool move)
    {
        var file = _t.Write("real/docs/f.txt", "data");
        var link = Junction("link", _t.P("real"));

        Assert.Throws<IOException>(() =>
            FileOps.Transfer(_t.P("real", "docs"), Path.Combine(link, "docs"), move, overwrite: true));

        Assert.Equal("data", File.ReadAllText(file));
    }

    [Fact]
    public void Transfer_FolderIntoOwnSubfolderThroughJunction_IsRefused()
    {
        _t.Write("real/docs/f.txt", "data");
        _t.Dir("real/docs/sub");
        var link = Junction("link", _t.P("real"));

        Assert.Throws<IOException>(() =>
            FileOps.Transfer(_t.P("real", "docs"), Path.Combine(link, "docs", "sub", "copy"), false, overwrite: true));

        Assert.False(Directory.Exists(_t.P("real", "docs", "sub", "copy")));
    }

    [Fact]
    public void Transfer_FileOntoItselfThroughJunction_KeepsFile()
    {
        var file = _t.Write("real/f.txt", "data");
        var link = Junction("link", _t.P("real"));

        Assert.Throws<IOException>(() =>
            FileOps.Transfer(file, Path.Combine(link, "f.txt"), move: true, overwrite: true));

        Assert.Equal("data", File.ReadAllText(file));
    }

    [Fact]
    public void Transfer_MergeWhereTargetSubfolderPointsBackToSource_KeepsFiles()
    {
        var file = _t.Write("src/sub/f.txt", "data");
        _t.Dir("dst");
        Junction(Path.Combine("dst", "sub"), _t.P("src", "sub"));
        var errors = new List<string>();

        FileOps.Transfer(_t.P("src"), _t.P("dst"), move: true, overwrite: true, new OpContext { Errors = errors });

        Assert.Single(errors);
        Assert.Equal("data", File.ReadAllText(file));
    }

    // ───────────── небезпечні імена в архіві ─────────────

    [Theory]
    [InlineData("../escaped.txt")]
    [InlineData("dir/../../escaped.txt")]
    [InlineData(".. /escaped.txt")]
    public void Extract_EntryLeadingOutOfTarget_WritesNothingOutside(string entry)
    {
        var zip = _t.Zip("evil.zip", (entry, "data"));
        var target = _t.Dir("outer/target");
        var item = ArchiveFs.List(zip, "").Single();
        var errors = new List<string>();

        var done = ArchiveFs.Extract(zip, new[] { (item.EntryName!, item.IsDir, Path.Combine(target, item.Name)) },
                                     true, new OpContext(), errors);

        Assert.False(done[0]);   // «переміщення» не видалить нерозпаковане
        Assert.NotEmpty(errors);
        Assert.Empty(Directory.GetFiles(_t.P("outer"), "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("C:/file.txt")]
    [InlineData("name.txt:stream")]
    public void Extract_DriveOrStreamName_IsRefused(string entry)
    {
        var zip = _t.Zip("evil.zip", (entry, "data"));
        var item = ArchiveFs.List(zip, "").Single();
        var errors = new List<string>();

        var done = ArchiveFs.Extract(zip, new[] { (item.EntryName!, item.IsDir, _t.P("out")) },
                                     true, new OpContext(), errors);

        Assert.False(done[0]);
        Assert.Single(errors);
    }
}
