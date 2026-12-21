using System.Globalization;
using Xunit;

namespace TwinPane.Tests;

/// <summary>Скорочений запис розмірів (K, M, G, T) для колонки панелі й меню дисків.</summary>
public class SizeFormatTests
{
    static string Short(long bytes) => SizeFormat.Short(bytes, CultureInfo.InvariantCulture);

    [Theory]
    [InlineData(0, "0")]
    [InlineData(1, "1")]
    [InlineData(999, "999")]
    [InlineData(1000, "1.0K")]            // 1000 байтів уже округлюється до 1.0K, а не «1000»
    [InlineData(1023, "1.0K")]
    [InlineData(1024, "1.0K")]
    [InlineData(1536, "1.5K")]
    [InlineData(10239, "10K")]            // 9.999K після округлення стає 10K, а не «10.0K»
    [InlineData(10240, "10K")]
    [InlineData(102400, "100K")]
    [InlineData(1023487, "999K")]
    [InlineData(1023488, "1.0M")]         // 999.5K переходить у наступну одиницю: п'ятизнакового «1000K» не буває
    [InlineData(1048576, "1.0M")]
    [InlineData(5242880, "5.0M")]
    [InlineData(1073741824, "1.0G")]
    [InlineData(1099511627776, "1.0T")]
    [InlineData(16492674416640, "15T")]
    public void Short_FormatsWithBinaryUnits(long bytes, string expected) =>
        Assert.Equal(expected, Short(bytes));

    [Fact]
    public void Short_NegativeValues_AreShownAsZero() => Assert.Equal("0", Short(-5));

    [Fact]
    public void Short_NeverExceedsFiveCharacters_UpToHugeSizes()
    {
        // чотири знаки до 1000T, далі «1024T» — п'ять; жодна комірка колонки не виходить за межі п'яти знаків
        foreach (long bytes in new long[] { 0, 7, 999, 1000, 54321, 999999, 123456789, 987654321012, 1L << 40, 1L << 50 })
            Assert.True(Short(bytes).Length <= 5, $"{bytes} → {Short(bytes)}");
    }

    [Fact]
    public void Short_UsesTheDecimalSeparatorOfTheCulture()
    {
        Assert.Equal("1,5K", SizeFormat.Short(1536, new CultureInfo("uk-UA")));
        Assert.Equal("1.5K", SizeFormat.Short(1536, CultureInfo.InvariantCulture));
    }
}

/// <summary>Колонка «Розмір» у панелі: скорочений текст для файлів і каталогів.</summary>
public class ShortSizeTextTests
{
    static FileItem Make(long size) => new() { Name = "a.bin", Ext = "bin", Size = size };

    [Fact]
    public void File_ShowsAbbreviatedSize()
    {
        var item = Make(1536);

        Assert.Equal(SizeFormat.Short(1536), item.ShortSizeText);
        Assert.DoesNotContain(" ", item.ShortSizeText);   // без пробілів-розділювачів тисяч і без вирівнювання
    }

    [Fact]
    public void Directory_ShowsLabel_ThenCalculatedSize_AndNotifies()
    {
        Loc.Init("en");
        var dir = new FileItem { Name = "d", IsDir = true };
        var changes = new List<string?>();
        dir.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        Assert.Equal(Loc.GetStringForKey("list.dir"), dir.ShortSizeText);

        dir.DirSize = 5 * 1024 * 1024;

        Assert.Equal(SizeFormat.Short(5 * 1024 * 1024), dir.ShortSizeText);
        Assert.Contains(nameof(FileItem.ShortSizeText), changes);
    }

    [Fact]
    public void UpItem_IsEmpty() =>
        Assert.Equal("", new FileItem { Name = "..", IsUp = true, IsDir = true }.ShortSizeText);

    [Fact]
    public void RefreshText_NotifiesBothSizeTexts()
    {
        var item = Make(10);
        var changes = new List<string?>();
        item.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        item.RefreshText();

        Assert.Contains(nameof(FileItem.SizeText), changes);
        Assert.Contains(nameof(FileItem.ShortSizeText), changes);
    }

    [Fact]
    public void ExactSizeText_StillAvailable_ForTooltipsAndTheStatusLine()
    {
        var item = Make(1234567);

        Assert.Equal(1234567L.ToString("N0"), item.SizeText.Trim());
    }
}
