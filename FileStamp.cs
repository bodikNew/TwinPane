using System.IO;

namespace TwinPane;

/// <summary>
/// Розмір і дата зміни елемента для порівняння в запиті про перезапис. Size — null для каталогів (розміру немає),
/// Modified — null, якщо дату не вдалося дізнатися.
/// </summary>
public readonly record struct FileStamp(long? Size, DateTime? Modified)
{
    /// <summary>Файл або каталог на диску; якщо його немає чи він недоступний — порожній штамп.</summary>
    public static FileStamp FromPath(string path)
    {
        try
        {
            if (Directory.Exists(path)) return new FileStamp(null, Directory.GetLastWriteTime(path));
            if (File.Exists(path))
            {
                var info = new FileInfo(path);
                return new FileStamp(info.Length, info.LastWriteTime);
            }
        }
        catch { }
        return default;
    }

    /// <summary>Елемент панелі (у тому числі файл усередині архіву).</summary>
    public static FileStamp FromItem(FileItem item) =>
        new(item.IsDir ? null : item.Size, item.Modified == default ? null : item.Modified);

    /// <summary>Запис архіву. Каталог, відомий лише з шляху записів, не має дати: вона дорівнює default.</summary>
    public static FileStamp FromEntry(ArchiveFs.EntryInfo entry) =>
        new(entry.IsDir ? null : entry.Size, entry.Time == default ? null : entry.Time);
}
