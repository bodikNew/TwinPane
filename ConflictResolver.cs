namespace TwinPane;

/// <summary>Відповідь на запит про елемент, що вже існує в призначенні.</summary>
public enum OverwriteAnswer { Overwrite, OverwriteAll, Skip, SkipAll, Cancel }

/// <summary>
/// Розв'язання конфліктів імен під час копіювання й переміщення: про кожен елемент, який уже є в призначенні,
/// питається окремо, а «Перезаписати все» знімає запити для решти. Не залежить від UI: сам запит передається делегатом.
/// </summary>
public static class ConflictResolver
{
    /// <summary>
    /// exists[i] — призначення i-го елемента вже існує. ask(index, number, total) показує запит: index — номер елемента,
    /// number — порядковий номер цього конфлікту (з 1), total — скільки конфліктів усього; за number &lt; total є сенс
    /// пропонувати «Перезаписати все». Повертає skip[i] — true, якщо елемент пропустити; null — користувач скасував операцію.
    /// Решту елементів (без конфлікту або з відповіддю «Перезаписати») слід обробляти з перезаписом.
    /// </summary>
    public static bool[]? Resolve(IReadOnlyList<bool> exists, Func<int, int, int, OverwriteAnswer> ask)
    {
        var skip = new bool[exists.Count];
        int total = exists.Count(e => e);
        int number = 0;
        bool overwriteAll = false, skipAll = false;

        for (int i = 0; i < exists.Count; i++)
        {
            if (!exists[i] || overwriteAll) continue;
            if (skipAll)
            {
                skip[i] = true;   // решту дублікатів пропущено без запитів
                continue;
            }

            number++;
            switch (ask(i, number, total))
            {
                case OverwriteAnswer.Cancel: return null;
                case OverwriteAnswer.Skip: skip[i] = true; break;
                case OverwriteAnswer.OverwriteAll: overwriteAll = true; break;
                case OverwriteAnswer.SkipAll: skip[i] = true; skipAll = true; break;
            }
        }
        return skip;
    }
}
