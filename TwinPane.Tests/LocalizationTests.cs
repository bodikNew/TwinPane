using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace TwinPane.Tests;

public class LocalizationTests
{
    static readonly Regex Placeholder = new(@"\{(\d+)(?:[:,][^}]*)?\}", RegexOptions.Compiled);

    static Dictionary<string, Dictionary<string, string>> EmbeddedPacks()
    {
        var asm = typeof(Loc).Assembly;
        var result = new Dictionary<string, Dictionary<string, string>>();
        foreach (var name in asm.GetManifestResourceNames()
                     .Where(n => n.StartsWith("TwinPane.Lang.") && n.EndsWith(".json")))
        {
            string id = name["TwinPane.Lang.".Length..^".json".Length];
            using var stream = asm.GetManifestResourceStream(name)!;
            result[id] = JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
        }
        return result;
    }

    static string ProjectDir([CallerFilePath] string testFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(testFile)!, ".."));

    // ───────────── мовні пакети ─────────────

    [Fact]
    public void EmbeddedPacks_IncludeEnglishAndUkrainian()
    {
        var packs = EmbeddedPacks();
        Assert.Contains("en", packs.Keys);
        Assert.Contains("uk", packs.Keys);
    }

    [Fact]
    public void Packs_HaveIdenticalKeySets()
    {
        var packs = EmbeddedPacks();
        var en = packs["en"].Keys.ToHashSet();
        var uk = packs["uk"].Keys.ToHashSet();

        Assert.Empty(en.Except(uk));   // є в англійському, немає в українському
        Assert.Empty(uk.Except(en));
    }

    [Fact]
    public void Packs_HaveNoEmptyValues()
    {
        foreach (var (id, pack) in EmbeddedPacks())
            foreach (var (key, value) in pack)
                Assert.False(string.IsNullOrWhiteSpace(value), $"{id}: порожнє значення для «{key}»");
    }

    [Fact]
    public void Packs_UsePlaceholdersConsistently()
    {
        var packs = EmbeddedPacks();
        foreach (var (key, en) in packs["en"])
        {
            var enSet = Placeholder.Matches(en).Select(m => m.Groups[1].Value).ToHashSet();
            var ukSet = Placeholder.Matches(packs["uk"][key]).Select(m => m.Groups[1].Value).ToHashSet();
            Assert.True(enSet.SetEquals(ukSet), $"Різні параметри {{n}} у ключі «{key}»");
        }
    }

    [Fact]
    public void Packs_ContainFunctionKeyLabelsAndLanguageNames()
    {
        foreach (var (id, pack) in EmbeddedPacks())
        {
            for (int n = 1; n <= 10; n++)
                Assert.True(pack.ContainsKey("fkey." + n), $"{id}: немає fkey.{n}");
            Assert.True(pack.ContainsKey("meta.name"), $"{id}: немає meta.name");
        }
    }

    [Fact]
    public void EveryKeyUsedInSourceExistsInPacks()
    {
        var keys = EmbeddedPacks()["en"].Keys.ToHashSet();
        var prefixes = keys.Select(k => k.Split('.')[0]).ToHashSet();
        var literal = new Regex("\"([a-z]+\\.[A-Za-z0-9.]+)\"");
        var missing = new List<string>();

        var files = Directory.EnumerateFiles(ProjectDir(), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "TwinPane.Tests" + Path.DirectorySeparatorChar) &&
                        !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) &&
                        !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar));
        foreach (var file in files)
        {
            foreach (Match m in literal.Matches(File.ReadAllText(file)))
            {
                string key = m.Groups[1].Value;
                if (key.EndsWith('.')) continue;                          // префікс динамічного ключа
                if (!prefixes.Contains(key.Split('.')[0])) continue;      // не ключ мовного пакета
                if (!keys.Contains(key)) missing.Add($"{Path.GetFileName(file)}: {key}");
            }
        }

        Assert.Empty(missing);
    }

    // ───────────── Loc ─────────────

    [Fact]
    public void Loc_ReturnsKeyForUnknownKey_AndFormatsArguments()
    {
        Loc.Init("en");

        Assert.Equal("no.such.key", Loc.GetStringForKey("no.such.key"));
        Assert.Contains("5", Loc.GetStringForKey("common.itemsCount", 5));
        Assert.NotEqual("col.name", Loc.GetStringForKey("col.name"));
    }

    [Fact]
    public void Loc_SwitchesLanguage_AndRaisesChanged()
    {
        Loc.Init("en");
        string english = Loc.GetStringForKey("col.name");
        int changed = 0;
        void Handler() => changed++;
        Loc.Changed += Handler;
        try
        {
            Loc.SetLanguage("uk");

            Assert.Equal("uk", Loc.Current);
            Assert.NotEqual(english, Loc.GetStringForKey("col.name"));
            Assert.Equal(1, changed);
        }
        finally
        {
            Loc.Changed -= Handler;
            Loc.SetLanguage("en");
        }
    }

    [Fact]
    public void Loc_UnknownLanguage_FallsBackToEnglish()
    {
        Loc.Init("en");

        Loc.SetLanguage("xx");

        Assert.Equal("en", Loc.Current);
    }

    [Fact]
    public void Loc_ListsAvailableLanguages()
    {
        Loc.Init("en");

        Assert.Contains(Loc.Languages, l => l.Id == "en");
        Assert.Contains(Loc.Languages, l => l.Id == "uk");
        Assert.All(Loc.Languages, l => Assert.False(string.IsNullOrWhiteSpace(l.Name)));
    }
}
