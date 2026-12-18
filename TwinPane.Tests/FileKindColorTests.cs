using System.Reflection;
using Xunit;

namespace TwinPane.Tests;

/// <summary>Кольори програм і архівів у схемах та класифікація файлів за розширенням.</summary>
public class FileKindColorTests
{
    static string[] ThemeKeys() =>
        (string[])typeof(ThemeManager).GetField("Keys", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;

    static IEnumerable<ThemeInfo> ColorThemes() => ThemeManager.All.Where(t => t.Id != "System");

    static string Color(ThemeInfo theme, string key) => theme.Colors[Array.IndexOf(ThemeKeys(), key)];

    static (double R, double G, double B) Rgb(string hex) =>
        (Convert.ToInt32(hex.Substring(1, 2), 16), Convert.ToInt32(hex.Substring(3, 2), 16), Convert.ToInt32(hex.Substring(5, 2), 16));

    /// <summary>Відносна яскравість за WCAG.</summary>
    static double Luminance(string hex)
    {
        static double Lin(double c)
        {
            c /= 255;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        var (r, g, b) = Rgb(hex);
        return 0.2126 * Lin(r) + 0.7152 * Lin(g) + 0.0722 * Lin(b);
    }

    static double Contrast(string a, string b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    // ───────────── схеми ─────────────

    [Fact]
    public void Keys_IncludeExecutableAndArchiveColors()
    {
        Assert.Contains("ExecFg", ThemeKeys());
        Assert.Contains("ArchiveFg", ThemeKeys());
    }

    [Fact]
    public void EveryTheme_HasRedArchiveColor()
    {
        foreach (var theme in ColorThemes())
        {
            var (r, g, b) = Rgb(Color(theme, "ArchiveFg"));
            Assert.True(r >= 190 && r > g * 1.8 && r > b * 1.8, $"{theme.Id}: ArchiveFg {Color(theme, "ArchiveFg")} не червоний");
        }
    }

    [Fact]
    public void EveryTheme_HasReadableExecutableAndArchiveColors()
    {
        foreach (var theme in ColorThemes())
        {
            string bg = Color(theme, "Bg");
            Assert.True(Contrast(bg, Color(theme, "ExecFg")) >= 4.5, $"{theme.Id}: ExecFg зливається з фоном");
            Assert.True(Contrast(bg, Color(theme, "ArchiveFg")) >= 4.5, $"{theme.Id}: ArchiveFg зливається з фоном");
        }
    }

    [Fact]
    public void EveryTheme_KeepsFileKindColorsDistinct()
    {
        string[] kinds = { "ItemFg", "DirFg", "ExecFg", "ArchiveFg", "HiddenFg", "MarkFg" };
        foreach (var theme in ColorThemes())
        {
            var colors = kinds.Select(k => Color(theme, k).ToUpperInvariant()).ToList();
            Assert.Equal(colors.Count, colors.Distinct().Count());   // жоден тип не має такого самого кольору, як інший
        }
    }

    [Fact]
    public void LightTheme_MarkColorIsNotRed_SoItCannotBeMistakenForArchives()
    {
        var light = ThemeManager.All.Single(t => t.Id == "Light");
        foreach (var key in new[] { "MarkFg", "CurMarkFg" })
        {
            var (r, g, b) = Rgb(Color(light, key));
            Assert.False(r > g * 1.8 && r > b * 1.8, $"{key} у світлій схемі червоний");
        }
    }

    // ───────────── класифікація за розширенням ─────────────

    [Theory]
    [InlineData("exe", true)]
    [InlineData("EXE", true)]
    [InlineData("bat", true)]
    [InlineData("Cmd", true)]
    [InlineData("com", false)]
    [InlineData("ps1", false)]
    [InlineData("txt", false)]
    [InlineData("", false)]
    public void IsExecutableExt_RecognisesExeBatCmd(string ext, bool expected) =>
        Assert.Equal(expected, FileItem.IsExecutableExt(ext));

    [Theory]
    [InlineData("zip", true)]
    [InlineData("ZIP", true)]
    [InlineData("7z", true)]
    [InlineData("rar", true)]
    [InlineData("tar", true)]
    [InlineData("gz", true)]
    [InlineData("tgz", true)]
    [InlineData("cab", true)]
    [InlineData("exe", false)]
    [InlineData("txt", false)]
    [InlineData("zipx.txt", false)]
    [InlineData("", false)]
    public void IsArchiveExt_RecognisesCommonArchives(string ext, bool expected) =>
        Assert.Equal(expected, FileItem.IsArchiveExt(ext));

    [Fact]
    public void FileItem_Folders_AreNeverExecutablesOrArchives()
    {
        var dir = new FileItem { Name = "tools.zip", Ext = "zip", IsDir = true };
        var exeDir = new FileItem { Name = "setup.exe", Ext = "exe", IsDir = true };

        Assert.False(dir.IsArchive);
        Assert.False(exeDir.IsExecutable);
    }

    [Fact]
    public void FileItem_Files_AreClassifiedByExtension()
    {
        Assert.True(new FileItem { Name = "setup.exe", Ext = "exe" }.IsExecutable);
        Assert.True(new FileItem { Name = "run.BAT", Ext = "BAT" }.IsExecutable);
        Assert.True(new FileItem { Name = "pack.7z", Ext = "7z" }.IsArchive);
        var plain = new FileItem { Name = "notes.txt", Ext = "txt" };
        Assert.False(plain.IsExecutable);
        Assert.False(plain.IsArchive);
        Assert.False(new FileItem { Name = "..", IsUp = true, IsDir = true }.IsArchive);
    }

    [Fact]
    public void SearchHit_UsesTheSameClassification()
    {
        static SearchHit Hit(string name, bool dir = false) => new(@"C:" + name, name, @"C:", dir, 0, DateTime.Now);

        Assert.True(Hit("setup.exe").IsExecutable);
        Assert.True(Hit("run.cmd").IsExecutable);
        Assert.True(Hit("pack.tar.gz").IsArchive);
        Assert.False(Hit("notes.txt").IsArchive);
        Assert.False(Hit("folder.zip", dir: true).IsArchive);
    }
}
