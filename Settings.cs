using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace TwinPane;

/// <summary>Налаштування, що зберігаються у %AppData%\TwinPane\settings.json</summary>
public class AppSettings
{
    public string Language { get; set; } = "uk";
    public string Theme { get; set; } = "Dark";
    public string FontFamily { get; set; } = "Consolas";
    public double FontSize { get; set; } = 16;
    public bool MonoOnly { get; set; } = true;
    /// <summary>Показувати приховані та системні файли (за замовчуванням ні).</summary>
    public bool ShowHidden { get; set; }

    /// <summary>Показувати значки файлів у колонці «Ім'я».</summary>
    public bool ShowIcons { get; set; } = true;

    /// <summary>Кодова сторінка імен у ZIP без прапорця UTF-8 (старі архіви): 0 — авто, 866, 1251.</summary>
    public int ArchiveCodePage { get; set; }

    /// <summary>
    /// Зовнішній редактор для F4 і Shift+F4: командний рядок («програма [аргументи]», {file} — місце для шляху).
    /// Порожній — Блокнот. Докладніше див. <see cref="ExternalEditor"/>.
    /// </summary>
    public string ExternalEditor { get; set; } = "";

    /// <summary>
    /// Термінал для F2: командний рядок («програма [аргументи]», {dir} — місце для каталогу).
    /// Порожній — Windows Terminal або PowerShell. Докладніше див. <see cref="TwinPane.ExternalTerminal"/>.
    /// </summary>
    public string ExternalTerminal { get; set; } = "";

    // Останні значення діалогу пошуку (Alt+F7); текст «Містить» не зберігається.
    public string SearchMask { get; set; } = "*";
    public bool SearchMatchCase { get; set; }
    public bool SearchInArchives { get; set; }

    // Стан вікна (у device-independent одиницях WPF). null — ще ні разу не зберігалось.
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }

    // Шляхи панелей на момент виходу. null — не зберігалось (стартуємо з домашнього каталогу),
    // порожній рядок — панель показувала список дисків.
    public string? LeftPath { get; set; }
    public string? RightPath { get; set; }

    public static AppSettings Current { get; private set; } = new();

    static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TwinPane", "settings.json");

    public static void Load()
    {
        try
        {
            if (File.Exists(FilePath))
                Current = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch { Current = new AppSettings(); }

        if (string.IsNullOrWhiteSpace(Current.Language)) Current.Language = "uk";
        Current.FontSize = Math.Clamp(Current.FontSize, 8, 40);
        if (string.IsNullOrWhiteSpace(Current.FontFamily)) Current.FontFamily = "Consolas";
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(Current, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* не критично */ }
    }
}

public record ThemeInfo(string Id, string TitleKey, string[] Colors)
{
    /// <summary>Назва схеми поточною мовою (береться з Loc щоразу при зверненні).</summary>
    public string Title => Loc.GetStringForKey(TitleKey);
}

public static class ThemeManager
{
    // Порядок кольорів у масивах нижче:
    static readonly string[] Keys =
    [
        "Bg",        // фон вікна та панелей
        "BarBg",     // смуги шляху / підсумку, заголовки колонок
        "BarFg",     // текст шляху
        "ColHeadFg", // текст заголовків колонок
        "InfoFg",    // текст нижньої смуги панелі
        "ItemFg",    // звичайні файли
        "DirFg",     // каталоги
        "ExecFg",    // програми й скрипти: .exe, .bat, .cmd
        "ArchiveFg", // архіви
        "HiddenFg",  // приховані / системні
        "MarkFg",    // позначені
        "CurBg",     // курсор: фон
        "CurFg",     // курсор: текст
        "CurMarkFg", // курсор на позначеному
        "BorderOn",  // рамка активної панелі
        "BorderOff", // рамка неактивної панелі
        "FKeyBarBg", "FKeyNumFg", "FKeyLblBg", "FKeyLblFg",
        "ViewBg", "ViewFg",
        "ScrollTrack", "ScrollThumb"
    ];

    static readonly ThemeInfo Classic = new("Classic", "theme.classic", [
        "#000080", "#000060", "#FFFFFF", "#FFFF00", "#00FFFF",
        "#55FFFF", "#FFFFFF", "#55FF55", "#FF5555", "#5588AA", "#FFFF00",
        "#00AAAA", "#000000", "#800000",
        "#FFFFFF", "#4682B4",
        "#000000", "#D3D3D3", "#00FFFF", "#000000",
        "#000080", "#D3D3D3",
        "#000060", "#5588AA"
    ]);

    static readonly ThemeInfo Light = new("Light", "theme.light", [
        "#F1F1F1", "#E6E9EE", "#1A1A1A", "#444444", "#333333",
        "#1A1A1A", "#0B3D91", "#0A7A1F", "#C62828", "#8A8A8A", "#8E24AA",
        "#CCE4FF", "#000000", "#8E24AA",
        "#0078D4", "#C8CCD2",
        "#F3F3F3", "#555555", "#DDE3EA", "#111111",
        "#FFFFFF", "#111111",
        "#F0F0F0", "#B0B5BC"
    ]);

    static readonly ThemeInfo Dark = new("Dark", "theme.dark", [
        "#1E1E1E", "#2D2D30", "#E0E0E0", "#9CDCFE", "#BBBBBB",
        "#D4D4D4", "#7CC7FF", "#4EE06E", "#FF6B6B", "#7A7A7A", "#FFD166",
        "#094771", "#FFFFFF", "#FFD166",
        "#3794FF", "#3C3C3C",
        "#252526", "#AAAAAA", "#3C3C3C", "#E0E0E0",
        "#1E1E1E", "#D4D4D4",
        "#1E1E1E", "#4A4A4A"
    ]);

    static readonly ThemeInfo SystemTheme = new("System", "theme.system", Array.Empty<string>());

    public static List<ThemeInfo> All { get; } = [Classic, Light, Dark, SystemTheme];

    /// <summary>Спрацьовує після зміни шрифта (панелі перераховують ширину колонок).</summary>
    public static event Action? FontApplied;

    static bool WindowsUsesLightTheme()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return !(k?.GetValue("AppsUseLightTheme") is int v && v == 0);
        }
        catch { return true; }
    }

    static ThemeInfo Resolve(string id)
    {
        if (id == "System") return WindowsUsesLightTheme() ? Light : Dark;
        return All.FirstOrDefault(t => t.Id == id && t.Colors.Length == Keys.Length) ?? Classic;
    }

    public static void ApplyTheme(string id)
    {
        var t = Resolve(id);
        var res = Application.Current.Resources;
        for (int i = 0; i < Keys.Length; i++)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(t.Colors[i]));
            brush.Freeze();
            res[Keys[i]] = brush;
        }
    }

    public static void ApplyFont(Window w)
    {
        var s = AppSettings.Current;
        w.FontFamily = new FontFamily(s.FontFamily);
        w.FontSize = s.FontSize;
        FontApplied?.Invoke();
    }

    public static string NextThemeId(string current)
    {
        int i = All.FindIndex(t => t.Id == current);
        return All[(i + 1) % All.Count].Id;
    }

    // ───────────── шрифти ─────────────

    static readonly Dictionary<string, bool> MonoCache = new();

    static bool IsMono(string name)
    {
        if (MonoCache.TryGetValue(name, out var cached)) return cached;
        bool result = false;
        try
        {
            var tf = new Typeface(new FontFamily(name), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            if (tf.TryGetGlyphTypeface(out var g) &&
                g.CharacterToGlyphMap.TryGetValue('i', out var gi) &&
                g.CharacterToGlyphMap.TryGetValue('W', out var gw))
                result = Math.Abs(g.AdvanceWidths[gi] - g.AdvanceWidths[gw]) < 0.0001;
        }
        catch { }
        MonoCache[name] = result;
        return result;
    }

    public static List<string> FontNames(bool monoOnly, string include)
    {
        var names = Fonts.SystemFontFamilies.Select(f => f.Source).Distinct()
            .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (monoOnly) names = names.Where(n => n == include || IsMono(n)).ToList();
        if (!names.Contains(include)) names.Insert(0, include);
        return names;
    }
}

/// <summary>Варіант кодування імен у ZIP для списку в діалозі опцій.</summary>
public record ArchiveEncodingInfo(int Id)
{
    public static List<ArchiveEncodingInfo> All { get; } = [new(0), new(866), new(1251)];

    public string Title => Id switch
    {
        0 => Loc.GetStringForKey("options.encAuto"),
        866 => "866 (DOS)",
        1251 => "1251 (Windows)",
        _ => Id.ToString()
    };
}
