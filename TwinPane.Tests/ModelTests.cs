using System.ComponentModel;
using System.IO;
using Xunit;

namespace TwinPane.Tests;

public class FileItemTests
{
    [Fact]
    public void IsReal_IsFalseForUpAndDriveItems()
    {
        Assert.True(new FileItem { Name = "a.txt" }.IsReal);
        Assert.True(new FileItem { Name = "dir", IsDir = true }.IsReal);
        Assert.False(new FileItem { Name = "..", IsUp = true, IsDir = true }.IsReal);
        Assert.False(new FileItem { Name = @"C:\", IsDrive = true, IsDir = true }.IsReal);
    }

    [Fact]
    public void SizeText_FormatsThousandsAndPadsToFixedWidth()
    {
        var item = new FileItem { Name = "a.bin", Size = 1234567 };

        Assert.Equal(1234567L.ToString("N0"), item.SizeText.Trim());
        Assert.Equal(14, item.SizeText.Length);
    }

    [Fact]
    public void SizeText_ForDirectory_IsDirLabel()
    {
        var dir = new FileItem { Name = "d", IsDir = true };

        Assert.Equal(Loc.GetStringForKey("list.dir"), dir.SizeText.Trim());
    }

    [Fact]
    public void SizeText_ForDirectory_ShowsCalculatedSizeOnceKnown()
    {
        var dir = new FileItem { Name = "d", IsDir = true };
        var changes = new List<string?>();
        dir.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        dir.DirSize = 1234567;

        Assert.Equal(1234567L.ToString("N0"), dir.SizeText.Trim());
        Assert.Equal(14, dir.SizeText.Length);
        Assert.Contains(nameof(FileItem.SizeText), changes);

        dir.DirSize = 1234567;   // те саме значення — подій немає
        Assert.Equal(new [] {"SizeText", "ShortSizeText"}, changes);
    }

    [Fact]
    public void SizeText_ForUpItem_IsEmpty()
    {
        Assert.Equal("", new FileItem { Name = "..", IsUp = true, IsDir = true }.SizeText.Trim());
    }

    [Fact]
    public void DateText_UsesCompactFormat_AndIsEmptyForUpAndDrives()
    {
        var item = new FileItem { Name = "a", Modified = new DateTime(2026, 12, 14, 19, 5, 0) };

        Assert.Equal("14.12.26 19:05", item.DateText);
        Assert.Equal("", new FileItem { IsUp = true }.DateText);
        Assert.Equal("", new FileItem { IsDrive = true }.DateText);
    }

    [Fact]
    public void IsMarked_RaisesPropertyChangedOnlyOnRealChange()
    {
        var item = new FileItem { Name = "a" };
        var changes = new List<string?>();
        item.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        item.IsMarked = true;
        item.IsMarked = true;     // те саме значення — подій немає
        item.IsMarked = false;

        Assert.Equal(new[] { nameof(FileItem.IsMarked), nameof(FileItem.IsMarked) }, changes);
        Assert.False(item.IsMarked);
    }

    [Fact]
    public void RefreshText_NotifiesSizeAndDateTexts()
    {
        var item = new FileItem { Name = "a" };
        var changes = new List<string?>();
        item.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        item.RefreshText();

        Assert.Contains(nameof(FileItem.SizeText), changes);
        Assert.Contains(nameof(FileItem.DateText), changes);
    }

    [Fact]
    public void ArchiveItems_CarryEntryName()
    {
        Assert.Null(new FileItem { Name = "a" }.EntryName);
        Assert.Equal("d/a", new FileItem { Name = "a", EntryName = "d/a" }.EntryName);
    }
}

public class ImageViewerTests
{
    [Theory]
    [InlineData("png")]
    [InlineData(".PNG")]
    [InlineData("jpg")]
    [InlineData("jpeg")]
    [InlineData("gif")]
    [InlineData("bmp")]
    [InlineData("webp")]
    [InlineData("ico")]
    public void IsImage_RecognizesImageExtensions(string ext) => Assert.True(ImageViewer.IsImage(ext));

    [Theory]
    [InlineData("txt")]
    [InlineData("zip")]
    [InlineData("")]
    [InlineData("pngx")]
    public void IsImage_RejectsOtherExtensions(string ext) => Assert.False(ImageViewer.IsImage(ext));
}

public class OpContextTests
{
    sealed class Capture : IProgress<OpProgress>
    {
        public List<OpProgress> Reports { get; } = new();
        public void Report(OpProgress value) => Reports.Add(value);
    }

    [Fact]
    public void Report_WithoutProgress_DoesNothing()
    {
        var ctx = new OpContext();
        ctx.Report(force: true);   // не повинно кидати винятків
    }

    [Fact]
    public void Report_ForcedAlwaysDelivers_AndCarriesCounters()
    {
        var capture = new Capture();
        var ctx = new OpContext { Progress = capture, IsBytes = true };
        ctx.TotalBytes = 100;
        ctx.DoneBytes = 40;
        ctx.ItemIndex = 2;
        ctx.ItemCount = 5;
        ctx.CurrentName = "file.txt";

        ctx.Report(force: true);

        var r = Assert.Single(capture.Reports);
        Assert.Equal("file.txt", r.Item);
        Assert.Equal(40, r.Done);
        Assert.Equal(100, r.Total);
        Assert.Equal(2, r.ItemIndex);
        Assert.Equal(5, r.ItemCount);
        Assert.True(r.IsBytes);
    }

    [Fact]
    public void Report_IsThrottled_UnlessForced()
    {
        var capture = new Capture();
        var ctx = new OpContext { Progress = capture };

        ctx.Report(force: true);
        for (int i = 0; i < 20; i++) ctx.Report();   // майже одразу після попереднього — відкидаються

        Assert.True(capture.Reports.Count < 5);
    }
}

public class ProgressFileStreamTests : IDisposable
{
    readonly TempDir _t = new();
    public void Dispose() => _t.Dispose();

    string MakeFile(int size)
    {
        var path = _t.P("data.bin");
        var data = new byte[size];
        new Random(7).NextBytes(data);
        File.WriteAllBytes(path, data);
        return path;
    }

    [Fact]
    public void Read_ReportsPositionInArchive_WhenSourceProgressIsOn()
    {
        var path = MakeFile(100_000);
        var ctx = new OpContext { SourceProgress = true };
        using var stream = new ProgressFileStream(path, ctx);
        var buf = new byte[30_000];

        int n = stream.Read(buf, 0, buf.Length);

        Assert.Equal(30_000, n);
        Assert.Equal(30_000, ctx.DoneBytes);   // прогрес = позиція в архіві
        stream.Seek(10_000, SeekOrigin.Begin);
        stream.Read(buf, 0, 5_000);
        Assert.Equal(15_000, ctx.DoneBytes);   // після повернення назад лічильник теж іде назад
    }

    [Fact]
    public void Read_DoesNotTouchCounters_WhenSourceProgressIsOff()
    {
        var path = MakeFile(10_000);
        var ctx = new OpContext();
        using var stream = new ProgressFileStream(path, ctx);

        stream.Read(new byte[5_000], 0, 5_000);

        Assert.Equal(0, ctx.DoneBytes);
        Assert.False(ctx.SourceProgress);
    }

    [Fact]
    public void Read_AfterCancellation_Throws()
    {
        var path = MakeFile(10_000);
        using var cts = new CancellationTokenSource();
        var ctx = new OpContext { Ct = cts.Token };
        using var stream = new ProgressFileStream(path, ctx);
        stream.Read(new byte[100], 0, 100);

        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() => stream.Read(new byte[100], 0, 100));
    }

    [Fact]
    public void Stream_IsSeekableAndReadOnly()
    {
        var path = MakeFile(1_000);
        using var stream = new ProgressFileStream(path, new OpContext());

        Assert.True(stream.CanRead);
        Assert.True(stream.CanSeek);
        Assert.False(stream.CanWrite);
        Assert.Equal(1_000, stream.Length);
        stream.Position = 400;
        Assert.Equal(400, stream.Position);
        Assert.Throws<NotSupportedException>(() => stream.Write(new byte[1], 0, 1));
    }

    [Fact]
    public void Stream_ReleasesFileOnDispose()
    {
        var path = MakeFile(1_000);
        var stream = new ProgressFileStream(path, new OpContext());

        stream.Dispose();

        File.Delete(path);   // файл не заблоковано
        Assert.False(File.Exists(path));
    }
}

public class IconCacheTests
{
    [Fact]
    public void ForExtension_IsCachedPerExtension_CaseInsensitively()
    {
        var a = IconCache.ForExtension(".txt");
        var b = IconCache.ForExtension(".TXT");
        var c = IconCache.ForExtension("txt");

        if (a == null) return;   // у цьому середовищі оболонка значків не віддала
        Assert.Same(a, b);
        Assert.Same(a, c);
    }

    [Fact]
    public void ForFolder_IsCached()
    {
        var a = IconCache.ForFolder();
        var b = IconCache.ForFolder();

        if (a == null) return;
        Assert.Same(a, b);
    }

    [Fact]
    public void ForDrive_FallsBackToFolderIcon_ForInvalidRoot()
    {
        var folder = IconCache.ForFolder();
        var invalid = IconCache.ForDrive("not-a-drive");

        if (folder == null) return;
        Assert.Same(folder, invalid);
    }

    [Fact]
    public void FileItemIcon_IsNull_WhenIconsAreDisabled()
    {
        var settings = AppSettings.Current;
        bool before = settings.ShowIcons;
        try
        {
            settings.ShowIcons = false;
            Assert.Null(new FileItem { Name = "a.txt", Ext = "txt" }.Icon);
        }
        finally { settings.ShowIcons = before; }
    }

    [Fact]
    public void GetIcon_UsesFolderIconForDirectories_AndExtensionIconForArchiveEntries()
    {
        var folder = IconCache.ForFolder();
        if (folder == null) return;

        Assert.Same(folder, IconCache.GetIcon(new FileItem { Name = "d", IsDir = true }));
        Assert.Same(folder, IconCache.GetIcon(new FileItem { Name = "..", IsUp = true, IsDir = true }));
        // .exe всередині архіву не читається з диска, а береться за розширенням
        var inArchive = IconCache.GetIcon(new FileItem { Name = "a.exe", FullPath = @"C:\x\a.zip\a.exe", EntryName = "a.exe" });
        Assert.Same(IconCache.ForExtension(".exe"), inArchive);
    }
}
