using System.IO;
using Xunit;

namespace TwinPane.Tests;

/// <summary>Команда запуску термінала для F2.</summary>
public class ExternalTerminalTests : IDisposable
{
    readonly TempDir _t = new();
    public void Dispose() => _t.Dispose();

    static string? Fake(string name) => @"C:\Tools\" + Path.GetFileNameWithoutExtension(name) + ".exe";

    [Fact]
    public void Empty_UsesWindowsTerminalInCurrentFolder()
    {
        var c = ExternalTerminal.Build("", @"C:\Work", Fake);

        Assert.Equal(@"C:\Tools\wt.exe", c.FileName);
        Assert.Equal("-d .", c.Arguments);
    }

    [Fact]
    public void Empty_WithoutWindowsTerminal_UsesPowerShellByFullPath()
    {
        var c = ExternalTerminal.Build(null, @"C:\Work", _ => null);

        Assert.True(Path.IsPathFullyQualified(c.FileName));
        Assert.EndsWith("powershell.exe", c.FileName);
        Assert.Equal("", c.Arguments);
    }

    [Theory]
    [InlineData("cmd.exe", "")]
    [InlineData("wt", "-d .")]
    [InlineData("wt -d . -p \"Command Prompt\"", "-d . -p \"Command Prompt\"")]
    [InlineData("term.exe --cwd {dir}", "--cwd \"C:\\My Work\"")]
    [InlineData("term.exe --cwd=\"{DIR}\"", "--cwd=\"C:\\My Work\"")]
    public void CustomCommand_BuildsArguments(string setting, string expected)
    {
        var c = ExternalTerminal.Build(setting, @"C:\My Work", Fake);

        Assert.Equal(expected, c.Arguments);
    }

    [Fact]
    public void DriveRoot_DoesNotEscapeTheClosingQuote()
    {
        var c = ExternalTerminal.Build("term.exe {dir}", @"C:\", Fake);

        Assert.Equal("\"C:\\\\\"", c.Arguments);
    }

    [Fact]
    public void UnknownProgram_Throws() =>
        Assert.Throws<FileNotFoundException>(() => ExternalTerminal.Build("nothing", @"C:\Work", _ => null));

}
