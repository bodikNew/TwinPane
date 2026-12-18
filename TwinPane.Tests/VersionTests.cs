using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace TwinPane.Tests;

public class VersionTests
{
    static string ProjectDir([CallerFilePath] string testFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(testFile)!, ".."));

    [Fact]
    public void AppVersion_MatchesVersionInCsproj()
    {
        var csproj = File.ReadAllText(Path.Combine(ProjectDir(), "TwinPane.csproj"));
        var expected = Regex.Match(csproj, @"<Version>([^<]+)</Version>").Groups[1].Value;

        Assert.False(string.IsNullOrWhiteSpace(expected));
        Assert.Equal(expected, App.Version);   // розбіжність означає, що тестується (або запущена) стара збірка
    }
}
