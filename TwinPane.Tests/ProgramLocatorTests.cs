using System.IO;
using Xunit;

namespace TwinPane.Tests;

/// <summary>Пошук редактора й термінала: файл із каталогу панелі не повинен запускатися замість програми.</summary>
public class ProgramLocatorTests : IDisposable
{
    readonly TempDir _t = new();
    public void Dispose() => _t.Dispose();

    [Fact]
    public void Find_SearchesOnlyTheGivenFolders()
    {
        var path = _t.Write("bin/tool.cmd");

        Assert.Equal(path, ProgramLocator.Find("tool", [_t.P("bin")]), ignoreCase: true);
        Assert.Null(ProgramLocator.Find("tool", [_t.Root]));
    }

    [Fact]
    public void Find_NameWithDot_GetsAnExtension()
    {
        var path = _t.Write("bin/python3.12.exe");

        Assert.Equal(path, ProgramLocator.Find("python3.12", [_t.P("bin")]), ignoreCase: true);
    }

    [Fact]
    public void Find_AsksRegisteredProgramsLast()
    {
        var path = _t.Write("bin/tool.exe");

        Assert.Equal(path, ProgramLocator.Find("tool", [_t.P("bin")], _ => @"C:\Other\tool.exe"), ignoreCase: true);
        Assert.Equal(@"C:\Other\tool.exe", ProgramLocator.Find("tool", [], _ => @"C:\Other\tool.exe"));
    }

    [Fact]
    public void Find_IgnoresTheCurrentFolder()
    {
        _t.Write("tool.cmd");
        var previous = Environment.CurrentDirectory;
        Environment.CurrentDirectory = _t.Root;
        try
        {
            Assert.Null(ProgramLocator.Find("tool.cmd", [".", ""]));
            Assert.Null(ProgramLocator.Find(@".\tool.cmd", [_t.Root]));
        }
        finally { Environment.CurrentDirectory = previous; }
    }

    [Fact]
    public void Find_KnowsTheDefaultEditor() =>
        Assert.True(File.Exists(ProgramLocator.Find(ExternalEditor.Default)));

    [Theory]
    [InlineData("twinpane-no-such-editor")]
    [InlineData(@".\twinpane-no-such-editor.cmd")]
    public void Editor_DoesNotRunAFileFromTheFolderOfTheEditedFile(string setting)
    {
        var file = _t.Write("notes.txt");
        _t.Write("twinpane-no-such-editor.cmd", "@echo ran> \"%~dp0ran.txt\"");

        Assert.Throws<FileNotFoundException>(() => ExternalEditor.Start(ExternalEditor.Build(setting, file), file));

        Assert.False(File.Exists(_t.P("ran.txt")));
    }
}
