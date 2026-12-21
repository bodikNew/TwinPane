using System.Globalization;

namespace TwinPane;

/// <summary>Короткий запис розмірів для вузьких місць (колонка «Розмір», меню дисків).</summary>
public static class SizeFormat
{
    const string Units = "KMGT";

    /// <summary>
    /// Розмір із суфіксом K, M, G або T (степені 1024): «999», «1.5K», «15K», «1.0M», «15T». Не довше чотирьох знаків
    /// (до 1024T), тож колонка може бути не ширшою за заголовок. Менше 1000 байтів — просто число; значення до 10
    /// мають один знак після коми, більші — ціле. Одиниця змінюється, щойно число досягло б 1000: «999K», далі «1.0M».
    /// Роздільник дробової частини — за поточною культурою, якщо не вказано іншу.
    /// </summary>
    public static string Short(long bytes, IFormatProvider? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        if (bytes < 1000) return Math.Max(bytes, 0).ToString(culture);

        double value = bytes;
        int unit = -1;
        do
        {
            value /= 1024;
            unit++;
        }
        while (value >= 999.5 && unit < Units.Length - 1);

        string number = value < 9.95
            ? value.ToString("0.0", culture)
            : Math.Round(value, MidpointRounding.AwayFromZero).ToString("0", culture);
        return number + Units[unit];
    }
}
