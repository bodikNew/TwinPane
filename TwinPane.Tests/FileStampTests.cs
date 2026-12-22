using System.IO;
using Xunit;

namespace TwinPane.Tests;

/// <summary>Розмір і дата для порівняння в запиті про перезапис.</summary>
public class FileStampTests : IDisposable
{
    readonly TempDir _t = new();
    public void Dispose() => _t.Dispose();

    [Fact]
    public void FromPath_File_HasSizeAndDate()
    {
        var path = _t.Write("a.txt", "12345");
        var when = new DateTime(2026, 12, 19, 10, 30, 15);
        File.SetLastWriteTime(path, when);

        var stamp = FileStamp.FromPath(path);

        Assert.Equal(5, stamp.Size);
        Assert.Equal(when, stamp.Modified);
    }

    [Fact]
    public void FromPath_Directory_HasDateButNoSize()
    {
        var dir = _t.Dir("sub");

        var stamp = FileStamp.FromPath(dir);

        Assert.Null(stamp.Size);
        Assert.NotNull(stamp.Modified);
    }

    [Fact]
    public void FromPath_Missing_IsEmpty() =>
        Assert.Equal(default, FileStamp.FromPath(_t.P("nope.txt")));

    [Fact]
    public void FromItem_FileAndFolder()
    {
        var when = new DateTime(2026, 1, 2, 3, 4, 5);
        var file = new FileItem { Name = "a.bin", Ext = "bin", Size = 99, Modified = when };
        var dir = new FileItem { Name = "d", IsDir = true, Size = 0, Modified = when };

        Assert.Equal(new FileStamp(99, when), FileStamp.FromItem(file));
        Assert.Equal(new FileStamp(null, when), FileStamp.FromItem(dir));
    }

    [Fact]
    public void FromEntry_UsesEntryData_AndTreatsMissingDateAsUnknown()
    {
        var when = new DateTime(2026, 5, 6, 7, 8, 9);

        Assert.Equal(new FileStamp(10, when), FileStamp.FromEntry(new ArchiveFs.EntryInfo("a.txt", false, 10, when)));
        Assert.Equal(new FileStamp(null, null), FileStamp.FromEntry(new ArchiveFs.EntryInfo("docs", true, 0, default)));
    }
}
