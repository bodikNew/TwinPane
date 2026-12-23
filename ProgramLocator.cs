using System.IO;
using Microsoft.Win32;

namespace TwinPane;

/// <summary>
/// Пошук зовнішньої програми (редактор F4, термінал F2) за назвою. Windows шукала б назву без шляху спершу в
/// робочому каталозі процесу, а це каталог файлу чи панелі: запустився б сторонній файл, що лежить там.
/// Тому шукаємо самі й лише там, куди вміст відкритого каталогу не впливає.
/// </summary>
public static class ProgramLocator
{
    static readonly string[] Extensions = [".com", ".exe", ".bat", ".cmd"];

    /// <summary>Повний шлях програми: системні каталоги, PATH, потім зареєстровані «App Paths». null — не знайдено.</summary>
    public static string? Find(string name) => Find(name, SearchFolders(), FromAppPaths);

    /// <summary>
    /// Повний шлях лишається як є, назва шукається у folders, а далі через registered. Відносні шляхи
    /// й відносні елементи folders відкидаються.
    /// </summary>
    public static string? Find(string name, IEnumerable<string> folders, Func<string, string?>? registered = null)
    {
        if (Path.IsPathFullyQualified(name)) return name;
        if (name.Length == 0 || name.IndexOfAny(['\\', '/', ':']) >= 0) return null;

        // «python3.12» — теж назва без розширення програми: пробуємо дописати його
        string[] names = Extensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase)
            ? [name]
            : Extensions.Select(e => name + e).ToArray();

        return folders.Where(Path.IsPathFullyQualified)
                      .SelectMany(folder => names.Select(n => Path.Combine(folder, n)))
                      .FirstOrDefault(File.Exists)
               ?? registered?.Invoke(name);
    }

    static IEnumerable<string> SearchFolders() =>
        new[] { Environment.SystemDirectory, Environment.GetFolderPath(Environment.SpecialFolder.Windows) }
            .Concat((Environment.GetEnvironmentVariable("PATH") ?? "")
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(p => p.Trim('"')));

    /// <summary>Програми, яких немає в PATH, але які зареєстрував інсталятор (наприклад, notepad++).</summary>
    static string? FromAppPaths(string name)
    {
        string exe = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name : name + ".exe";
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var key = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exe);
            string path = (key?.GetValue("") as string ?? "").Trim('"');
            if (Path.IsPathFullyQualified(path) && File.Exists(path)) return path;
        }
        return null;
    }
}
