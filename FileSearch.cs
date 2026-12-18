using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace TwinPane;

/// <summary>
/// Група масок імен у стилі Far / Norton Commander. Підстановки: «*» — будь-яка кількість символів, «?» — один.
/// Кілька масок розділяються комою або крапкою з комою; усе після «|» — винятки.
/// Приклад: «*.cs,*.xaml|*.g.cs». Порожня маска означає «усі імена», «*.*» теж (як у Far, навіть для імен без крапки).
/// Регістр не враховується. Маска перевіряється лише для імені, без шляху.
/// </summary>
public sealed class FileMask
{
    readonly Regex[] _include;
    readonly Regex[] _exclude;

    /// <summary>Маска в тому вигляді, в якому її ввів користувач.</summary>
    public string Text { get; }

    FileMask(string text, Regex[] include, Regex[] exclude)
    {
        Text = text;
        _include = include;
        _exclude = exclude;
    }

    public static FileMask Parse(string? text)
    {
        text = (text ?? "").Trim();
        string include = text, exclude = "";
        int bar = text.IndexOf('|');
        if (bar >= 0)
        {
            include = text[..bar];
            exclude = text[(bar + 1)..];
        }
        return new FileMask(text, Compile(include), Compile(exclude));
    }

    static Regex[] Compile(string list) =>
        list.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(ToRegex)
            .ToArray();

    static Regex ToRegex(string mask)
    {
        if (mask == "*.*") mask = "*";   // у Far «*.*» — це «усі імена», а не «обов'язково з крапкою»

        var sb = new StringBuilder("^");
        foreach (char ch in mask)
        {
            switch (ch)
            {
                case '*': sb.Append(".*"); break;
                case '?': sb.Append('.'); break;
                default: sb.Append(Regex.Escape(ch.ToString())); break;
            }
        }
        sb.Append('$');
        return new Regex(sb.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);
    }

    public bool IsMatch(string name)
    {
        foreach (var r in _exclude)
            if (r.IsMatch(name)) return false;
        if (_include.Length == 0) return true;
        foreach (var r in _include)
            if (r.IsMatch(name)) return true;
        return false;
    }
}

/// <summary>
/// Параметри пошуку. Text — шукати файли, що містять цей текст (каталоги тоді не повертаються).
/// InArchives — заглядати всередину архівів (лише за іменами записів, тому разом із Text не діє).
/// IncludeHidden — шукати серед прихованих і системних елементів.
/// </summary>
public sealed record SearchOptions(
    FileMask Mask,
    string? Text = null,
    bool MatchCase = false,
    bool InArchives = false,
    bool IncludeHidden = false);

/// <summary>Знайдений елемент. ParentPath — каталог (звичайний або всередині архіву), у який треба перейти.</summary>
public sealed record SearchHit(string FullPath, string Name, string ParentPath, bool IsDir, long Size, DateTime Modified)
{
    public string SizeText => (IsDir ? Loc.GetStringForKey("list.dir") : Size.ToString("N0")).PadLeft(14);
    public string DateText => Modified.ToString("dd.MM.yy HH:mm");

    string Ext => Path.GetExtension(Name).TrimStart('.');

    /// <summary>Файл .exe, .bat або .cmd (колір ExecFg, як у панелях).</summary>
    public bool IsExecutable => !IsDir && FileItem.IsExecutableExt(Ext);

    /// <summary>Файл-архів (колір ArchiveFg, як у панелях).</summary>
    public bool IsArchive => !IsDir && FileItem.IsArchiveExt(Ext);
}

/// <summary>Підсумок пошуку: переглянуто каталогів і файлів, знайдено елементів, пропущено недоступних.</summary>
public readonly record struct SearchStats(int Folders, int Files, int Found, int Skipped);

/// <summary>Пошук файлів і каталогів за маскою та вмістом. Не залежить від UI; скасовується через CancellationToken.</summary>
public static class FileSearch
{
    /// <summary>
    /// Шукає в root: звичайному каталозі, каталозі всередині архіву («C:\a.zip\папка») або, якщо root порожній,
    /// на всіх фіксованих дисках. onHit викликається з того потоку, в якому йде пошук; onFolder повідомляє,
    /// який каталог переглядається зараз. Недоступні каталоги й файли пропускаються й лише рахуються.
    /// </summary>
    public static SearchStats Run(string root, SearchOptions options, Action<SearchHit> onHit,
                                  Action<string>? onFolder, CancellationToken ct)
    {
        var walker = new Walker(options, onHit, onFolder, ct);
        walker.Run(root);
        return new SearchStats(walker.Folders, walker.Files, walker.Found, walker.Skipped);
    }

    /// <summary>
    /// Чи містить файл текст. Кодування визначається так: BOM UTF-16 — UTF-16; нульові байти в перших 8 КБ — двійковий
    /// файл (пропускається); інакше UTF-8, а для тексту з не-ASCII літерами додатково windows-1251.
    /// </summary>
    public static bool ContainsText(string path, string text, bool matchCase, CancellationToken ct)
    {
        if (text.Length == 0) return true;

        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                                      FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        var head = new byte[8192];
        int n = fs.Read(head, 0, head.Length);
        if (n == 0) return false;
        fs.Position = 0;

        var cmp = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

        if (n >= 2 && head[0] == 0xFF && head[1] == 0xFE) return Scan(fs, Encoding.Unicode, text, cmp, ct);
        if (n >= 2 && head[0] == 0xFE && head[1] == 0xFF) return Scan(fs, Encoding.BigEndianUnicode, text, cmp, ct);
        if (Array.IndexOf(head, (byte)0, 0, n) >= 0) return false;   // двійковий файл

        if (Scan(fs, new UTF8Encoding(false), text, cmp, ct)) return true;

        // ASCII однаково читається в UTF-8 і в windows-1251, тож другий прохід потрібен лише для інших літер
        if (text.All(c => c < 128)) return false;
        Encoding cp1251;
        try { cp1251 = Encoding.GetEncoding(1251); }
        catch (ArgumentException) { return false; }   // кодові сторінки не зареєстровано
        fs.Position = 0;
        return Scan(fs, cp1251, text, cmp, ct);
    }

    static bool Scan(Stream stream, Encoding encoding, string text, StringComparison cmp, CancellationToken ct)
    {
        using var reader = new StreamReader(stream, encoding, detectEncodingFromByteOrderMarks: true,
                                            bufferSize: 1 << 16, leaveOpen: true);
        var buf = new char[1 << 16];
        string tail = "";
        int keep = text.Length - 1;   // стільки символів переносимо на стик блоків, щоб не пропустити збіг на межі

        for (;;)
        {
            ct.ThrowIfCancellationRequested();
            int read = reader.Read(buf, 0, buf.Length);
            if (read <= 0) return false;

            string chunk = tail + new string(buf, 0, read);
            if (chunk.Contains(text, cmp)) return true;
            tail = keep <= 0 ? "" : chunk.Length > keep ? chunk[^keep..] : chunk;
        }
    }

    sealed class Walker
    {
        readonly SearchOptions _opt;
        readonly Action<SearchHit> _onHit;
        readonly Action<string>? _onFolder;
        readonly CancellationToken _ct;
        readonly bool _hasText;

        public int Folders, Files, Found, Skipped;

        public Walker(SearchOptions opt, Action<SearchHit> onHit, Action<string>? onFolder, CancellationToken ct)
        {
            _opt = opt;
            _onHit = onHit;
            _onFolder = onFolder;
            _ct = ct;
            _hasText = !string.IsNullOrEmpty(opt.Text);
        }

        void Emit(SearchHit hit)
        {
            Found++;
            _onHit(hit);
        }

        public void Run(string root)
        {
            if (root.Length == 0)
            {
                // порожній шлях — усі фіксовані диски
                foreach (var d in DriveInfo.GetDrives())
                {
                    _ct.ThrowIfCancellationRequested();
                    try { if (d.DriveType != DriveType.Fixed || !d.IsReady) continue; }
                    catch { Skipped++; continue; }
                    WalkTree(d.RootDirectory.FullName);
                }
            }
            else if (ArchiveFs.TrySplit(root, out var archive, out var inner)) WalkArchive(archive, inner);
            else WalkTree(root);
        }

        // ───────────── звичайні каталоги ─────────────

        void WalkTree(string root)
        {
            var pending = new Stack<string>();
            pending.Push(root);

            while (pending.Count > 0)
            {
                _ct.ThrowIfCancellationRequested();
                string dir = pending.Pop();
                _onFolder?.Invoke(dir);

                List<FileSystemInfo> entries;
                try { entries = new DirectoryInfo(dir).EnumerateFileSystemInfos().ToList(); }
                catch (OperationCanceledException) { throw; }
                catch { Skipped++; continue; }
                Folders++;

                var subdirs = new List<string>();
                foreach (var e in entries)
                {
                    _ct.ThrowIfCancellationRequested();
                    try
                    {
                        bool hidden = (e.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0;
                        if (hidden && !_opt.IncludeHidden) continue;

                        bool isDir = e is DirectoryInfo;
                        if (isDir)
                        {
                            // посилання й junction не обходимо: можливі зациклення й подвійний підрахунок
                            if ((e.Attributes & FileAttributes.ReparsePoint) == 0) subdirs.Add(e.FullName);
                        }
                        else Files++;

                        if (_opt.Mask.IsMatch(e.Name))
                        {
                            if (isDir)
                            {
                                if (!_hasText) Emit(FsHit(e, true));
                            }
                            else if (!_hasText || ContainsText(e.FullName, _opt.Text!, _opt.MatchCase, _ct))
                            {
                                Emit(FsHit(e, false));
                            }
                        }

                        if (!isDir && !_hasText && _opt.InArchives && ArchiveFs.IsArchiveName(e.Name))
                            WalkArchive(e.FullName, "");
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { Skipped++; }
                }

                // у стек кладемо у зворотному порядку, щоб каталоги обходилися за алфавітом
                foreach (var s in subdirs.OrderByDescending(x => x, StringComparer.OrdinalIgnoreCase))
                    pending.Push(s);
            }
        }

        static SearchHit FsHit(FileSystemInfo e, bool isDir) =>
            new(e.FullName, e.Name, Path.GetDirectoryName(e.FullName) ?? "", isDir,
                isDir ? 0 : ((FileInfo)e).Length, e.LastWriteTime);

        // ───────────── архіви ─────────────

        void WalkArchive(string archive, string inner)
        {
            List<ArchiveFs.EntryInfo> entries;
            try { entries = ArchiveFs.Enumerate(archive); }
            catch (OperationCanceledException) when (!_ct.IsCancellationRequested) { Skipped++; return; }   // пароль не дано
            catch (OperationCanceledException) { throw; }
            catch { Skipped++; return; }

            _onFolder?.Invoke(ArchiveFs.Combine(archive, inner));

            string prefix = inner.Length == 0 ? "" : inner + "/";
            var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var e in entries)
            {
                _ct.ThrowIfCancellationRequested();
                if (e.Name.Length == 0 || !e.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                string rest = e.Name[prefix.Length..];
                if (rest.Length == 0) continue;

                // каталоги, які згадані лише в шляху запису (у ZIP вони можуть не мати власного запису)
                int slash = -1;
                while ((slash = rest.IndexOf('/', slash + 1)) >= 0)
                    ArchiveDir(archive, prefix + rest[..slash], e.Time, seenDirs);

                if (e.IsDir) ArchiveDir(archive, e.Name, e.Time, seenDirs);
                else
                {
                    Files++;
                    string name = ArchiveFs.LastSegment(e.Name);
                    if (_opt.Mask.IsMatch(name)) Emit(ArchiveHit(archive, e.Name, false, e.Size, e.Time));
                }
            }
        }

        void ArchiveDir(string archive, string entry, DateTime time, HashSet<string> seen)
        {
            if (!seen.Add(entry)) return;
            Folders++;
            if (_opt.Mask.IsMatch(ArchiveFs.LastSegment(entry))) Emit(ArchiveHit(archive, entry, true, 0, time));
        }

        static SearchHit ArchiveHit(string archive, string entry, bool isDir, long size, DateTime time)
        {
            int slash = entry.LastIndexOf('/');
            string parentInner = slash < 0 ? "" : entry[..slash];
            return new SearchHit(ArchiveFs.Combine(archive, entry), ArchiveFs.LastSegment(entry),
                                 ArchiveFs.Combine(archive, parentInner), isDir, size, time);
        }
    }
}
