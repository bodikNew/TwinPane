using System.Diagnostics;
using System.IO;

namespace TwinPane;

/// <summary>
/// Зовнішній редактор для F4 і Shift+F4. Налаштування — командний рядок: програма й, за потреби, аргументи.
/// Шлях до файлу підставляється замість <c>{file}</c> (шлях береться в лапки сам); якщо <c>{file}</c> немає,
/// шлях дописується в кінець. Порожній рядок — Блокнот. Шляхи з пробілами беруться в лапки;
/// змінні середовища (<c>%ProgramFiles%</c>) розкриваються.
/// Приклади: <c>notepad++.exe</c>, <c>"C:\Tools\Edit.exe" /line 1 {file}</c>, <c>code -g {file}</c>.
/// </summary>
public static class ExternalEditor
{
    public const string Default = "notepad.exe";
    const string Placeholder = "{file}";

    /// <summary>Що саме запускати: програма й рядок аргументів.</summary>
    public readonly record struct Command(string FileName, string Arguments);

    /// <summary>Складає команду запуску для файлу з налаштування (null або порожнє — Блокнот).</summary>
    public static Command Build(string? commandLine, string file)
    {
        string quoted = "\"" + file + "\"";
        string line = Environment.ExpandEnvironmentVariables((commandLine ?? "").Trim());
        if (line.Length == 0) return new Command(Default, quoted);

        var (program, rest) = SplitProgram(line);

        string args = rest.Contains(Placeholder, StringComparison.OrdinalIgnoreCase)
            ? rest.Replace("\"" + Placeholder + "\"", quoted, StringComparison.OrdinalIgnoreCase)   // уже в лапках — не подвоюємо
                  .Replace(Placeholder, quoted, StringComparison.OrdinalIgnoreCase)
            : (rest + " " + quoted).Trim();
        return new Command(program, args);
    }

    /// <summary>Відокремлює програму від аргументів: «у лапках», існуючий файл (навіть із пробілами в шляху) або перше слово.</summary>
    internal static (string Program, string Args) SplitProgram(string line)
    {
        if (line[0] == '"')
        {
            int end = line.IndexOf('"', 1);
            return end < 0 ? (line[1..], "") : (line[1..end], line[(end + 1)..].Trim());
        }

        // шлях без лапок, але з пробілами: беремо найкоротший початок рядка, що є існуючим файлом
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] is not (' ' or '\t')) continue;
            if (File.Exists(line[..i])) return (line[..i], line[(i + 1)..].Trim());
        }
        if (File.Exists(line)) return (line, "");

        int space = line.IndexOfAny(new[] { ' ', '\t' });
        return space < 0 ? (line, "") : (line[..space], line[(space + 1)..].Trim());
    }

    /// <summary>
    /// Запускає редактор. Через оболонку, тож працюють і .bat/.cmd. Назву без шляху (code, notepad++) спершу
    /// перетворює на повний шлях <see cref="ProgramLocator"/>: робочий каталог — це каталог файлу.
    /// </summary>
    public static void Start(Command command, string file)
    {
        string program = ProgramLocator.Find(command.FileName)
            ?? throw new FileNotFoundException(Loc.GetStringForKey("program.notFound", command.FileName));
        var info = new ProcessStartInfo(program, command.Arguments) { UseShellExecute = true };
        var dir = Path.GetDirectoryName(file);
        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) info.WorkingDirectory = dir;
        Process.Start(info);
    }
}
