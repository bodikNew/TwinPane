using System.Diagnostics;
using System.IO;

namespace TwinPane;

/// <summary>
/// Зовнішній термінал для F2: відкривається в каталозі активної панелі. Налаштування — командний рядок, як у
/// <see cref="ExternalEditor"/>; <c>{dir}</c> замінюється шляхом каталогу в лапках. Робочий каталог задається завжди,
/// тож <c>{dir}</c> потрібен не всім. Порожній рядок — Windows Terminal, а якщо його немає — Windows PowerShell.
/// Приклади: <c>pwsh.exe</c>, <c>cmd.exe</c>, <c>wt -d . -p "Command Prompt"</c>.
/// </summary>
public static class ExternalTerminal
{
    const string Placeholder = "{dir}";

    // Windows Terminal не зважає на робочий каталог процесу, його треба назвати. «.» — щоб не брати шлях у лапки:
    // «;» і кінцевий «\» wt розбирає по-своєму.
    const string WtHere = "-d .";

    /// <summary>Складає команду запуску; програма повертається повним шляхом (див. <see cref="ProgramLocator"/>).</summary>
    /// <param name="find">Пошук програми за назвою; null — <see cref="ProgramLocator.Find(string)"/>.</param>
    public static ExternalEditor.Command Build(string? commandLine, string dir, Func<string, string?>? find = null)
    {
        find ??= ProgramLocator.Find;
        string line = Environment.ExpandEnvironmentVariables((commandLine ?? "").Trim());

        if (line.Length == 0)
        {
            if (find("wt.exe") is { } wt) return new(wt, WtHere);
            return new(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"), "");
        }

        var (program, rest) = ExternalEditor.SplitProgram(line);
        string path = find(program)
            ?? throw new FileNotFoundException(Loc.GetStringForKey("program.notFound", program));

        if (rest.Length == 0 && Path.GetFileNameWithoutExtension(path).Equals("wt", StringComparison.OrdinalIgnoreCase))
            return new(path, WtHere);

        // кінцевий «\» (корінь диска) подвоюємо, інакше він з'їв би закривальну лапку
        string quoted = "\"" + (dir.EndsWith('\\') ? dir + "\\" : dir) + "\"";
        string args = rest.Replace("\"" + Placeholder + "\"", quoted, StringComparison.OrdinalIgnoreCase)
                          .Replace(Placeholder, quoted, StringComparison.OrdinalIgnoreCase);
        return new(path, args);
    }

    /// <summary>Запускає термінал у каталозі dir.</summary>
    public static void Start(ExternalEditor.Command command, string dir) =>
        Process.Start(new ProcessStartInfo(command.FileName, command.Arguments)
        {
            UseShellExecute = true,
            WorkingDirectory = dir
        });
}
