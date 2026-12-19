using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Xunit;

namespace TwinPane.Tests;

/// <summary>Підписи рядка F-клавіш, у тому числі ті, що з'являються, поки утримується Ctrl, Alt або Shift.</summary>
public class FKeyBarTests
{
    // комбінації, що є в таблиці MainWindow.CreateFKeyCommands: для кожної потрібен підпис
    static readonly string[] ModifierLabelKeys =
    {
        "fkey.shift.4", "fkey.shift.6", "fkey.shift.8",
        "fkey.ctrl.3", "fkey.ctrl.4", "fkey.ctrl.5", "fkey.ctrl.6",
        "fkey.alt.1", "fkey.alt.2", "fkey.alt.7"
    };

    static string ProjectDir([CallerFilePath] string testFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(testFile)!, ".."));

    public static IEnumerable<object[]> Packs() =>
        Directory.GetFiles(Path.Combine(ProjectDir(), "Lang"), "*.json")
                 .Select(f => new object[] { Path.GetFileNameWithoutExtension(f) });

    static Dictionary<string, string> Load(string id) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(
            File.ReadAllText(Path.Combine(ProjectDir(), "Lang", id + ".json")))!;

    [Theory]
    [MemberData(nameof(Packs))]
    public void EveryModifierCombination_HasALabel(string id)
    {
        var pack = Load(id);

        foreach (var key in ModifierLabelKeys)
        {
            Assert.True(pack.TryGetValue(key, out var text), $"{id}: немає {key}");
            Assert.False(string.IsNullOrWhiteSpace(text), $"{id}: порожній {key}");
        }
    }

    [Theory]
    [MemberData(nameof(Packs))]
    public void Labels_FitTheCellOfTheBar(string id)
    {
        // клітинка рядка розрахована на підпис до 8 символів (див. BuildFKeyBar): довший виліз би за клітинку
        foreach (var (key, text) in Load(id).Where(p => p.Key.StartsWith("fkey.")))
            Assert.True(text.Length <= 8, $"{id}: підпис {key} = «{text}» довший за 8 символів");
    }

    [Theory]
    [MemberData(nameof(Packs))]
    public void LabelsOfOneRow_AreDistinct(string id)
    {
        var pack = Load(id);
        var rows = new[]
        {
            Enumerable.Range(1, 10).Select(n => $"fkey.{n}"),
            ModifierLabelKeys.Where(k => k.StartsWith("fkey.shift.")),
            ModifierLabelKeys.Where(k => k.StartsWith("fkey.ctrl.")),
            ModifierLabelKeys.Where(k => k.StartsWith("fkey.alt."))
        };

        foreach (var row in rows)
        {
            var labels = row.Select(k => pack[k]).Where(t => t != "_").ToList();   // «_» — порожнє місце на F2
            Assert.Equal(labels.Count, labels.Distinct().Count());
        }
    }
}
