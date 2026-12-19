using System.IO;
using Xunit;

namespace TwinPane.Tests;

/// <summary>Командний рядок зовнішнього редактора: розбір на програму й аргументи та підстановка шляху до файлу.</summary>
public class ExternalEditorTests : IDisposable
{
    readonly TempDir _t = new();
    public void Dispose() => _t.Dispose();

    const string File1 = @"C:\work\notes.txt";
    const string Quoted = "\"" + File1 + "\"";

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Empty_UsesNotepad(string? setting)
    {
        var c = ExternalEditor.Build(setting, File1);

        Assert.Equal("notepad.exe", c.FileName);
        Assert.Equal(Quoted, c.Arguments);
    }

    [Fact]
    public void ProgramOnly_GetsTheFileAppended()
    {
        var c = ExternalEditor.Build("notepad++.exe", File1);

        Assert.Equal("notepad++.exe", c.FileName);
        Assert.Equal(Quoted, c.Arguments);
    }

    [Fact]
    public void QuotedProgramWithSpaces_IsSplitCorrectly()
    {
        var c = ExternalEditor.Build("\"C:\\Program Files\\Ed\\ed.exe\"", File1);

        Assert.Equal(@"C:\Program Files\Ed\ed.exe", c.FileName);
        Assert.Equal(Quoted, c.Arguments);
    }

    [Fact]
    public void Placeholder_IsReplacedInPlace_AndTheFileIsNotAppended()
    {
        var c = ExternalEditor.Build("code -g {file}:1 --reuse-window", File1);

        Assert.Equal("code", c.FileName);
        Assert.Equal($"-g {Quoted}:1 --reuse-window", c.Arguments);
    }

    [Fact]
    public void Placeholder_AlreadyInQuotes_IsNotQuotedTwice()
    {
        var c = ExternalEditor.Build("ed.exe /open \"{file}\"", File1);

        Assert.Equal($"/open {Quoted}", c.Arguments);
    }

    [Fact]
    public void Placeholder_IsCaseInsensitive_AndMayRepeat()
    {
        var c = ExternalEditor.Build("diff.exe {FILE} {file}", File1);

        Assert.Equal($"{Quoted} {Quoted}", c.Arguments);
    }

    [Fact]
    public void ArgumentsWithoutPlaceholder_KeepTheFileAtTheEnd()
    {
        var c = ExternalEditor.Build("ed.exe /readonly", File1);

        Assert.Equal("ed.exe", c.FileName);
        Assert.Equal($"/readonly {Quoted}", c.Arguments);
    }

    [Fact]
    public void FilePathWithSpaces_IsAlwaysQuoted()
    {
        var c = ExternalEditor.Build("ed.exe", @"C:\my docs\a b.txt");

        Assert.Equal("\"C:\\my docs\\a b.txt\"", c.Arguments);
    }

    [Fact]
    public void EnvironmentVariables_AreExpanded_InTheSettingButNotInTheFilePath()
    {
        Environment.SetEnvironmentVariable("TWINPANE_TEST_ED", @"C:\Tools");
        try
        {
            var c = ExternalEditor.Build(@"%TWINPANE_TEST_ED%\ed.exe {file}", @"C:\100%\a.txt");

            Assert.Equal(@"C:\Tools\ed.exe", c.FileName);
            Assert.Equal("\"C:\\100%\\a.txt\"", c.Arguments);
        }
        finally { Environment.SetEnvironmentVariable("TWINPANE_TEST_ED", null); }
    }

    [Fact]
    public void UnquotedPathWithSpaces_IsRecognisedWhenTheFileExists()
    {
        var exe = _t.Write("My Editor/ed.exe");

        var plain = ExternalEditor.Build(exe, File1);
        var withArgs = ExternalEditor.Build(exe + " --new {file}", File1);

        Assert.Equal(exe, plain.FileName);
        Assert.Equal(Quoted, plain.Arguments);
        Assert.Equal(exe, withArgs.FileName);
        Assert.Equal($"--new {Quoted}", withArgs.Arguments);
    }

    [Fact]
    public void UnquotedPathWithSpaces_ThatDoesNotExist_FallsBackToTheFirstWord()
    {
        var c = ExternalEditor.Build(@"C:\No Such Dir\ed.exe {file}", File1);

        Assert.Equal(@"C:\No", c.FileName);   // тож користувач побачить зрозумілу помилку запуску й візьме шлях у лапки
    }

    [Fact]
    public void UnbalancedQuote_TakesTheRestAsTheProgram()
    {
        var c = ExternalEditor.Build("\"C:\\Tools\\ed.exe", File1);

        Assert.Equal(@"C:\Tools\ed.exe", c.FileName);
        Assert.Equal(Quoted, c.Arguments);
    }

    [Fact]
    public void Setting_DefaultsToEmpty_MeaningNotepad() =>
        Assert.Equal("", new AppSettings().ExternalEditor);
}
