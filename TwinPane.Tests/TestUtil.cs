using System.IO;
using System.IO.Compression;
using System.Text;

namespace TwinPane.Tests;

/// <summary>Спільна ініціалізація тестового середовища.</summary>
static class TestEnv
{
    static TestEnv()
    {
        // у застосунку це робить App.OnStartup; потрібно для кодових сторінок 866 / 1251
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    /// <summary>Виклик запускає статичний конструктор.</summary>
    public static void Init() { }

    public static string ReadEntry(string zipPath, string entryName)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var e = zip.GetEntry(entryName) ?? throw new FileNotFoundException(entryName);
        using var reader = new StreamReader(e.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    public static List<string> EntryNames(string zipPath)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        return zip.Entries.Select(e => e.FullName).OrderBy(n => n, StringComparer.Ordinal).ToList();
    }

    public static bool SameBytes(string a, string b) =>
        File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));
}

/// <summary>Унікальна тимчасова папка, яка видаляється після тесту (разом із файлами «лише читання»).</summary>
public sealed class TempDir : IDisposable
{
    public string Root { get; }

    public TempDir()
    {
        TestEnv.Init();
        Root = Path.Combine(Path.GetTempPath(), "TwinPaneTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    /// <summary>Шлях усередині папки.</summary>
    public string P(params string[] parts) => Path.Combine(new[] { Root }.Concat(parts).ToArray());

    /// <summary>Створює файл (разом із проміжними каталогами); relative — через / або \.</summary>
    public string Write(string relative, string content = "x")
    {
        var path = P(relative.Split('/', '\\'));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, new UTF8Encoding(false));
        return path;
    }

    public string Dir(string relative)
    {
        var path = P(relative.Split('/', '\\'));
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>Створює ZIP. Запис, ім'я якого закінчується на «/», — каталог (Content = null).</summary>
    public string Zip(string relative, params (string Name, string? Content)[] entries)
    {
        var path = P(relative.Split('/', '\\'));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var fs = new FileStream(path, FileMode.Create);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            var entry = zip.CreateEntry(name);
            if (content == null) continue;
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write(content);
        }
        return path;
    }

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
            {
                try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
            }
            Directory.Delete(Root, true);
        }
        catch { }
    }
}
