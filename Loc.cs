using System.Globalization;
using System.IO;
using System.Text.Json;

namespace TwinPane;

public record LangInfo(string Id, string Name);

/// <summary>
/// Локалізація. Мовні пакети — прості JSON-словники «ключ → рядок»:
///  • вбудовані (Lang\*.json, вшиті в exe);
///  • зовнішні: %AppData%\TwinPane\Lang\*.json — нова мова або часткове перевизначення вбудованої.
/// Ідентифікатор мови = ім'я файлу без розширення (uk, en, de…). Назва мови береться з ключа "meta.name".
/// Порядок пошуку рядка: поточна мова → англійська → сам ключ.
/// </summary>
public static class Loc
{
    const string FallbackId = "en";
    const string ResPrefix = "TwinPane.Lang.";

    static readonly Dictionary<string, Dictionary<string, string>> Packs = new(StringComparer.OrdinalIgnoreCase);
    static Dictionary<string, string> _currentDictionary = new();

    public static string Current { get; private set; } = FallbackId;
    public static List<LangInfo> Languages { get; private set; } = [];

    /// <summary>Спрацьовує після зміни мови: UI має заново вивести свої тексти.</summary>
    public static event Action? Changed;

    public static string UserDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TwinPane", "Lang");

    static readonly JsonSerializerOptions JsonOpts = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static void Init(string id)
    {
        LoadAll();
        Apply(id);
    }

    public static void SetLanguage(string id)
    {
        Apply(id);
        Changed?.Invoke();
    }

    public static string GetStringForKey(string key)
    {
        if (_currentDictionary.TryGetValue(key, out var v)) return v;
        if (Packs.TryGetValue(FallbackId, out var fb) && fb.TryGetValue(key, out v)) return v;
        return key;
    }

    public static string GetStringForKey(string key, params object[] args)
    {
        var f = GetStringForKey(key);
        try { return string.Format(CultureInfo.CurrentCulture, f, args); }
        catch (FormatException) { return f; }
    }

    // ───────────── завантаження ─────────────

    static void LoadAll()
    {
        Packs.Clear();

        var asm = typeof(Loc).Assembly;
        foreach (var res in asm.GetManifestResourceNames())
        {
            if (!res.StartsWith(ResPrefix, StringComparison.Ordinal) || !res.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                using var s = asm.GetManifestResourceStream(res)!;
                Merge(res[ResPrefix.Length..^5], s);
            }
            catch { /* пошкоджений вбудований пакет — пропускаємо */ }
        }

        try
        {
            if (Directory.Exists(UserDir))
                foreach (var file in Directory.EnumerateFiles(UserDir, "*.json"))
                {
                    try
                    {
                        using var fs = File.OpenRead(file);
                        Merge(Path.GetFileNameWithoutExtension(file), fs);
                    }
                    catch { /* поганий користувацький файл не повинен ламати запуск */ }
                }
        }
        catch { /* не повинен ламати запуск */ }

        Languages = Packs
            .Select(p => new LangInfo(p.Key, p.Value.TryGetValue("meta.name", out var n) && n.Length > 0 ? n : p.Key))
            .OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    static void Merge(string id, Stream json)
    {
        var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(json, JsonOpts);
        if (dict == null) return;
        if (!Packs.TryGetValue(id, out var pack)) Packs[id] = pack = new Dictionary<string, string>();
        foreach (var kv in dict) pack[kv.Key] = kv.Value;   // зовнішній файл перекриває вбудований
    }

    static void Apply(string id)
    {
        if (!Packs.ContainsKey(id))
            id = Packs.ContainsKey(FallbackId) ? FallbackId : (Packs.Keys.FirstOrDefault() ?? FallbackId);
        Current = id;
        _currentDictionary = Packs.TryGetValue(id, out var p) ? p : new Dictionary<string, string>();
    }
}
