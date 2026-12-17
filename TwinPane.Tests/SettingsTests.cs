using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace TwinPane.Tests;

public class SettingsTests
{
    // ───────────── AppSettings ─────────────

    [Fact]
    public void Defaults_AreSensible()
    {
        var s = new AppSettings();

        Assert.Equal("uk", s.Language);
        Assert.Equal("Dark", s.Theme);
        Assert.Equal("Consolas", s.FontFamily);
        Assert.Equal(16, s.FontSize);
        Assert.True(s.MonoOnly);
        Assert.False(s.ShowHidden);          // приховані й системні файли за замовчуванням не показуються
        Assert.True(s.ShowIcons);            // значки файлів увімкнено
        Assert.Equal(0, s.ArchiveCodePage);
        Assert.Null(s.WindowLeft);
        Assert.Null(s.WindowWidth);
        Assert.False(s.WindowMaximized);
        Assert.Null(s.LeftPath);
        Assert.Null(s.RightPath);
    }

    [Fact]
    public void Json_RoundTrip_PreservesAllValues()
    {
        var s = new AppSettings
        {
            Language = "en",
            Theme = "Classic",
            FontFamily = "Courier New",
            FontSize = 20,
            MonoOnly = false,
            ShowHidden = true,
            ShowIcons = false,
            ArchiveCodePage = 866,
            WindowLeft = 10.5,
            WindowTop = 20,
            WindowWidth = 1200,
            WindowHeight = 800,
            WindowMaximized = true,
            LeftPath = @"C:\Users",
            RightPath = ""
        };

        var back = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(s))!;

        Assert.Equal("en", back.Language);
        Assert.Equal("Classic", back.Theme);
        Assert.Equal("Courier New", back.FontFamily);
        Assert.Equal(20, back.FontSize);
        Assert.False(back.MonoOnly);
        Assert.True(back.ShowHidden);
        Assert.False(back.ShowIcons);
        Assert.Equal(866, back.ArchiveCodePage);
        Assert.Equal(10.5, back.WindowLeft);
        Assert.Equal(1200, back.WindowWidth);
        Assert.True(back.WindowMaximized);
        Assert.Equal(@"C:\Users", back.LeftPath);
    }

    [Fact]
    public void Json_DistinguishesEmptyPath_FromMissingPath()
    {
        // "" — панель показувала список дисків; null — шлях не зберігався
        var s = new AppSettings { LeftPath = "", RightPath = null };

        var back = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(s))!;

        Assert.Equal("", back.LeftPath);
        Assert.Null(back.RightPath);
    }

    [Fact]
    public void Json_OldSettingsFile_GetsDefaultsForNewFields()
    {
        var back = JsonSerializer.Deserialize<AppSettings>("""{ "Language": "en", "FontSize": 18 }""")!;

        Assert.Equal("en", back.Language);
        Assert.Equal(18, back.FontSize);
        Assert.False(back.ShowHidden);
        Assert.True(back.ShowIcons);         // у старому файлі значків не було: лишаються увімкненими
        Assert.Equal(0, back.ArchiveCodePage);
        Assert.Null(back.WindowLeft);
        Assert.Null(back.LeftPath);
    }

    [Fact]
    public void Current_IsNeverNull()
    {
        Assert.NotNull(AppSettings.Current);
    }

    // ───────────── теми ─────────────

    static string[] ThemeKeys() =>
        (string[])typeof(ThemeManager).GetField("Keys", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;

    [Fact]
    public void Themes_HaveUniqueIds_AndIncludeBuiltIns()
    {
        var ids = ThemeManager.All.Select(t => t.Id).ToList();

        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Contains("Classic", ids);
        Assert.Contains("Light", ids);
        Assert.Contains("Dark", ids);
        Assert.Contains("System", ids);
    }

    [Fact]
    public void ThemeKeys_AreUnique()
    {
        var keys = ThemeKeys();
        Assert.Equal(keys.Length, keys.Distinct().Count());
    }

    [Fact]
    public void EveryColorTheme_DefinesEveryKey_WithValidHexColors()
    {
        var keys = ThemeKeys();
        var hex = new Regex("^#[0-9A-Fa-f]{6}$");

        foreach (var theme in ThemeManager.All.Where(t => t.Id != "System"))
        {
            Assert.Equal(keys.Length, theme.Colors.Length);
            Assert.All(theme.Colors, c => Assert.Matches(hex, c));
        }
    }

    [Fact]
    public void ThemeTitles_ExistInLanguagePacks()
    {
        Loc.Init("en");
        foreach (var theme in ThemeManager.All)
            Assert.NotEqual(theme.TitleKey, Loc.GetStringForKey(theme.TitleKey));
    }

    [Fact]
    public void NextThemeId_CyclesThroughAllThemes()
    {
        var start = ThemeManager.All[0].Id;
        var seen = new List<string> { start };

        var id = ThemeManager.NextThemeId(start);
        while (id != start && seen.Count <= ThemeManager.All.Count)
        {
            seen.Add(id);
            id = ThemeManager.NextThemeId(id);
        }

        Assert.Equal(ThemeManager.All.Count, seen.Count);
        Assert.Equal(start, id);
    }

    [Fact]
    public void NextThemeId_UnknownId_StartsFromFirst()
    {
        Assert.Equal(ThemeManager.All[0].Id, ThemeManager.NextThemeId("no-such-theme"));
    }

    // ───────────── кодування імен у ZIP ─────────────

    [Fact]
    public void ArchiveEncodings_OfferAutoAnd866And1251()
    {
        Loc.Init("en");

        Assert.Equal(new[] { 0, 866, 1251 }, ArchiveEncodingInfo.All.Select(e => e.Id).ToArray());
        Assert.Equal("866 (DOS)", ArchiveEncodingInfo.All.Single(e => e.Id == 866).Title);
        Assert.Equal("1251 (Windows)", ArchiveEncodingInfo.All.Single(e => e.Id == 1251).Title);
        Assert.NotEqual("options.encAuto", ArchiveEncodingInfo.All.Single(e => e.Id == 0).Title);
    }
}
