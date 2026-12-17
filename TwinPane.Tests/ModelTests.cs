using System.ComponentModel;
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
