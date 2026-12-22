using System.IO;
using System.IO.Compression;
using System.Text;

namespace TwinPane;

/// <summary>
/// ZIP як віртуальний каталог. Шлях виглядає як звичайний: C:\тека\a.zip\внутрішній\шлях.
/// Усередині архіву імена записів мають вигляд «dir/file.txt» (слеш, без початкового слеша).
/// Клас не залежить від UI: довгі операції приймають OpContext (скасування, прогрес, збір помилок).
/// Зміни (додавання, видалення, перейменування) виконуються над копією архіву, яка потім підміняє
/// оригінал, тож збій чи скасування не псують наявний архів.
/// </summary>
public static class ArchiveFs
{
    const int BufSize = 256 * 1024;
    static readonly StringComparison OIC = StringComparison.OrdinalIgnoreCase;

    /// <summary>Підтримувані архіви: ZIP (читання й запис) та 7z, RAR (лише читання, SharpCompress).</summary>
    public static bool IsArchiveName(string name) =>
        name.EndsWith(".zip", OIC) || name.EndsWith(".7z", OIC) || name.EndsWith(".rar", OIC);

    public static bool IsZip(string path) => path.EndsWith(".zip", OIC);

    /// <summary>
    /// Чому архів не можна змінювати (додавати, видаляти, перейменувати); null — можна.
    /// Змінювати можна лише ZIP без шифрування: .NET не вміє переписувати зашифровані записи.
    /// </summary>
    public static string? ReadOnlyReason(string archive)
    {
        if (!IsZip(archive)) return Loc.GetStringForKey("archive.readOnly");
        if (ZipHasEncryption(archive)) return Loc.GetStringForKey("archive.encryptedReadOnly");
        return null;
    }

    public static bool CanWrite(string archive) => ReadOnlyReason(archive) == null;

    // ───────────── шляхи ─────────────

    /// <summary>
    /// Розбирає шлях на файл архіву та шлях усередині нього. Повертає false, якщо шлях не веде в ZIP.
    /// Файлову систему перевіряємо лише для складових, що закінчуються на «.zip».
    /// </summary>
    public static bool TrySplit(string path, out string archive, out string inner)
    {
        archive = inner = "";
        if (string.IsNullOrEmpty(path)) return false;

        string p = path.Replace('/', '\\');
        int pos = 0;
        while (true)
        {
            int sep = p.IndexOf('\\', pos);
            string prefix = sep < 0 ? p : p[..sep];
            if (IsArchiveName(prefix) && File.Exists(prefix))
            {
                archive = prefix;
                inner = sep < 0 ? "" : p[(sep + 1)..].Replace('\\', '/').Trim('/');
                return true;
            }
            if (sep < 0) return false;
            pos = sep + 1;
        }
    }

    /// <summary>Шлях для показу й навігації: «архів\внутрішній\шлях».</summary>
    public static string Combine(string archive, string inner) =>
        inner.Length == 0 ? archive : archive + "\\" + inner.Replace('/', '\\');

    public static string JoinInner(string inner, string name) => inner.Length == 0 ? name : inner + "/" + name;

    public static string LastSegment(string entry) => entry[(entry.LastIndexOf('/') + 1)..];

    /// <summary>Чи існує шлях: звичайний каталог або каталог усередині архіву.</summary>
    public static bool PathExists(string path)
    {
        try
        {
            if (TrySplit(path, out var archive, out var inner)) return DirExists(archive, inner);
            return Directory.Exists(path);
        }
        catch (OperationCanceledException) { return true; }   // архів є, просто не введено пароль
        catch { return false; }
    }

    // ───────────── читання ─────────────

    static Encoding? NameEncoding()
    {
        int cp = AppSettings.Current.ArchiveCodePage;
        if (cp <= 0) return null;
        try { return Encoding.GetEncoding(cp); }
        catch { return null; }
    }

    static string Norm(string fullName) => fullName.Replace('\\', '/').Trim('/');

    static bool IsDirEntry(ZipArchiveEntry e) => e.FullName.EndsWith('/') || e.FullName.EndsWith('\\');

    static bool Eq(string a, string b) => string.Equals(a, b, OIC);

    /// <summary>
    /// Єдиний вигляд записів для читання: ZIP відкривається System.IO.Compression, 7z і RAR — SharpCompress.
    /// Name — нормалізований (через '/', без крайніх слешів).
    /// </summary>
    sealed class ArchiveReader : IDisposable
    {
        public sealed record Item(string Name, bool IsDir, long Size, DateTime Time, bool Encrypted, Func<Stream> Open);

        readonly string _path;
        readonly OpContext? _ctx;
        Stream? _stream;
        ZipArchive? _zip;
        SharpCompress.Archives.IArchive? _other;
        List<SharpCompress.Archives.IArchiveEntry> _entries = new();
        string? _openedWithPassword;
        public List<Item> Items { get; } = new();

        /// <summary>Прогрес рахується за прочитаним обсягом архіву (див. OpContext.SourceProgress).</summary>
        public bool SourceProgress => _ctx != null && _zip == null;

        /// <summary>З ctx читання архіву (7z, RAR, зашифрований ZIP) звітує про прогрес і скасовується.</summary>
        public ArchiveReader(string path, OpContext? ctx = null)
        {
            _path = path;
            _ctx = ctx;

            // звичайний ZIP читаємо вбудованими засобами .NET; усе інше (7z, RAR, зашифрований ZIP) — SharpCompress
            if (IsZip(path) && !ZipHasEncryption(path))
            {
                _zip = ZipFile.Open(path, ZipArchiveMode.Read, NameEncoding());
                foreach (var e in _zip.Entries)
                    Items.Add(new Item(Norm(e.FullName), IsDirEntry(e), e.Length, e.LastWriteTime.DateTime, false, e.Open));
                return;
            }

            // Зашифровані імена (заголовки) 7z/RAR: без пароля архів не відкрити зовсім, тож питаємо одразу.
            // Якщо зашифровано лише вміст, список видно без пароля, і пароль питається пізніше, при читанні запису.
            string? password = ArchivePasswords.Get(path);
            for (;;)
            {
                try
                {
                    OpenOther(password);
                    break;
                }
                catch (Exception ex) when (IsPasswordFailure(ex, password != null) && ArchivePasswords.Provider != null)
                {
                    _other?.Dispose();
                    _other = null;
                    password = ArchivePasswords.Ask(path, wrong: password != null);
                }
            }

            for (int i = 0; i < _entries.Count; i++)
            {
                int index = i;
                var e = _entries[i];
                Items.Add(new Item(Norm(e.Key ?? ""), e.IsDirectory, e.Size,
                                   e.LastModifiedTime ?? new DateTime(1980, 1, 1), e.IsEncrypted,
                                   () => OpenEntry(index)));
            }
        }

        void OpenOther(string? password)
        {
            var options = new SharpCompress.Readers.ReaderOptions();
            var enc = NameEncoding();
            if (enc != null) options.ArchiveEncoding = new SharpCompress.Common.ArchiveEncoding { Default = enc };
            if (password != null) options.Password = password;

            _stream?.Dispose();
            _stream = null;
            try
            {
                if (_ctx != null)
                {
                    // читання йде через обгортку: вона звітує про прогрес і дозволяє скасувати довге розпаковування
                    _stream = new ProgressFileStream(_path, _ctx);
                    options.LeaveStreamOpen = true;   // потік закриваємо самі
                    _other = SharpCompress.Archives.ArchiveFactory.Open(_stream, options);
                }
                else
                {
                    _other = SharpCompress.Archives.ArchiveFactory.Open(_path, options);
                }
                _entries = _other.Entries.ToList();
            }
            catch
            {
                _stream?.Dispose();
                _stream = null;
                throw;
            }
            _openedWithPassword = password;
        }

        /// <summary>
        /// Відкриває потік запису. Для зашифрованого запису без пароля (або з паролем, що не підійшов)
        /// просить пароль у ArchivePasswords.Provider й пробує знову, не перериваючи операцію.
        /// </summary>
        Stream OpenEntry(int index)
        {
            if (!_entries[index].IsEncrypted) return _entries[index].OpenEntryStream();

            string? password = ArchivePasswords.Get(_path);
            bool wrong = false;
            for (;;)
            {
                password ??= ArchivePasswords.Ask(_path, wrong);

                // пароль задається під час відкриття архіву, тож новий пароль вимагає перевідкриття
                if (password != _openedWithPassword)
                {
                    _other?.Dispose();
                    OpenOther(password);
                }

                try
                {
                    return new DecryptionGuardStream(_entries[index].OpenEntryStream(), _path);
                }
                catch (Exception ex) when (ex is not OperationCanceledException && ArchivePasswords.Provider != null)
                {
                    // не вдалося розшифрувати початок запису: найімовірніше, неправильний пароль
                    ArchivePasswords.Remove(_path);
                    password = null;
                    wrong = true;
                }
            }
        }

        public void Dispose()
        {
            _zip?.Dispose();
            _other?.Dispose();
            _stream?.Dispose();
        }
    }

    /// <summary>
    /// Чи схожа помилка відкриття на «потрібен пароль / пароль неправильний». Типи винятків SharpCompress
    /// порівнюємо за назвою, щоб не залежати від їхнього точного складу у версії пакета.
    /// </summary>
    static bool IsPasswordFailure(Exception ex, bool hadPassword)
    {
        string type = ex.GetType().Name;
        if (type.Contains("Cryptographic", OIC)) return true;
        if (ex.Message.Contains("password", OIC)) return true;
        return hadPassword && (type.Contains("InvalidFormat", OIC) || ex is InvalidDataException);
    }

    static readonly Dictionary<string, (long Length, long Ticks, bool Encrypted)> ZipEncryptionCache =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Чи є в ZIP зашифровані записи (результат кешується до зміни файлу).</summary>
    static bool ZipHasEncryption(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            lock (ZipEncryptionCache)
            {
                if (ZipEncryptionCache.TryGetValue(path, out var c) &&
                    c.Length == fi.Length && c.Ticks == fi.LastWriteTimeUtc.Ticks)
                    return c.Encrypted;
            }

            bool encrypted;
            try
            {
                using var archive = SharpCompress.Archives.ArchiveFactory.Open(path);
                encrypted = archive.Entries.Any(e => e.IsEncrypted);
            }
            catch { encrypted = false; }

            lock (ZipEncryptionCache) ZipEncryptionCache[path] = (fi.Length, fi.LastWriteTimeUtc.Ticks, encrypted);
            return encrypted;
        }
        catch { return false; }
    }

    /// <summary>Елементи каталогу inner усередині архіву (без запису «..», без сортування).</summary>
    public static List<FileItem> List(string archive, string inner)
    {
        string prefix = inner.Length == 0 ? "" : inner + "/";
        var dirs = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        var files = new List<FileItem>();

        using var reader = new ArchiveReader(archive);
        foreach (var e in reader.Items)
        {
            string name = e.Name;
            if (name.Length == 0 || !name.StartsWith(prefix, OIC)) continue;

            string rest = name[prefix.Length..];
            if (rest.Length == 0) continue;

            int slash = rest.IndexOf('/');
            if (slash >= 0 || e.IsDir)
            {
                string dir = slash >= 0 ? rest[..slash] : rest;
                if (!dirs.TryGetValue(dir, out var old) || e.Time > old) dirs[dir] = e.Time;
            }
            else
            {
                files.Add(new FileItem
                {
                    Name = rest,
                    Ext = Path.GetExtension(rest).TrimStart('.'),
                    FullPath = Combine(archive, JoinInner(inner, rest)),
                    EntryName = JoinInner(inner, rest),
                    Size = e.Size,
                    Modified = e.Time
                });
            }
        }

        var result = new List<FileItem>();
        foreach (var (dir, time) in dirs)
        {
            result.Add(new FileItem
            {
                Name = dir,
                FullPath = Combine(archive, JoinInner(inner, dir)),
                EntryName = JoinInner(inner, dir),
                IsDir = true,
                Modified = time
            });
        }
        result.AddRange(files);
        return result;
    }

    /// <summary>Чи є в архіві каталог inner (порожній рядок — корінь, існує завжди).</summary>
    public static bool DirExists(string archive, string inner)
    {
        if (inner.Length == 0) return true;
        using var reader = new ArchiveReader(archive);
        return reader.Items.Any(e => e.Name.StartsWith(inner + "/", OIC) || (e.IsDir && Eq(e.Name, inner)));
    }

    /// <summary>Чи є в архіві елемент (файл або каталог) з таким іменем.</summary>
    public static bool EntryExists(string archive, string entry)
    {
        using var reader = new ArchiveReader(archive);
        return reader.Items.Any(e => Eq(e.Name, entry) || e.Name.StartsWith(entry + "/", OIC));
    }

    /// <summary>
    /// Які з entries уже є в архіві (як файл, каталог або як частина шляху якогось запису) і що про них відомо
    /// (розмір, дата). Архів відкривається один раз, тож це дешевше, ніж викликати EntryExists для кожного елемента.
    /// Каталог, відомий лише з шляхів записів, має Time = default.
    /// </summary>
    public static Dictionary<string, EntryInfo> FindExisting(string archive, IEnumerable<string> entries)
    {
        var known = new Dictionary<string, EntryInfo>(StringComparer.OrdinalIgnoreCase);
        using (var reader = new ArchiveReader(archive))
        {
            foreach (var e in reader.Items)
            {
                if (e.Name.Length == 0) continue;
                known[e.Name] = new EntryInfo(e.Name, e.IsDir, e.Size, e.Time);   // власний запис важливіший за «неявний»
                int slash = -1;
                while ((slash = e.Name.IndexOf('/', slash + 1)) >= 0)
                {
                    string parent = e.Name[..slash];   // проміжні каталоги
                    known.TryAdd(parent, new EntryInfo(parent, true, 0, default));
                }
            }
        }

        var result = new Dictionary<string, EntryInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
            if (known.TryGetValue(entry, out var info)) result[entry] = info;
        return result;
    }

    /// <summary>Запис архіву для пошуку: Name — повний шлях запису через «/», без крайніх слешів.</summary>
    public readonly record struct EntryInfo(string Name, bool IsDir, long Size, DateTime Time);

    /// <summary>
    /// Усі записи архіву (без сортування й без доданих каталогів, які згадані лише в шляхах записів).
    /// Призначено для фонового пошуку, тому запит пароля тут не показується: архів, якому потрібен невідомий пароль,
    /// завершує читання як скасоване (OperationCanceledException), а викликач його пропускає.
    /// </summary>
    public static List<EntryInfo> Enumerate(string archive)
    {
        bool previous = ArchivePasswords.NoPrompt;
        ArchivePasswords.NoPrompt = true;
        try
        {
            using var reader = new ArchiveReader(archive);
            return reader.Items.Select(i => new EntryInfo(i.Name, i.IsDir, i.Size, i.Time)).ToList();
        }
        finally { ArchivePasswords.NoPrompt = previous; }
    }

    /// <summary>Розмір каталогу всередині архіву (розпакований) і кількість файлів та підкаталогів у ньому.</summary>
    public static DirStats MeasureDirectory(string archive, string entry, CancellationToken ct)
    {
        string pre = entry + "/";
        long bytes = 0;
        int files = 0;
        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        using var reader = new ArchiveReader(archive);
        foreach (var e in reader.Items)
        {
            ct.ThrowIfCancellationRequested();
            if (!e.Name.StartsWith(pre, OIC)) continue;
            string rest = e.Name[pre.Length..];
            if (rest.Length == 0) continue;

            // усі проміжні каталоги шляху (у ZIP вони можуть не мати власних записів)
            int slash = -1;
            while ((slash = rest.IndexOf('/', slash + 1)) >= 0) dirs.Add(rest[..slash]);

            if (e.IsDir) dirs.Add(rest);
            else
            {
                files++;
                bytes += e.Size;
            }
        }
        return new DirStats(bytes, files, dirs.Count, 0);
    }

    /// <summary>Сумарний розмір (розпакований) вибраних елементів — для смуги прогресу.</summary>
    public static long SizeOf(string archive, IList<(string Entry, bool IsDir)> items, CancellationToken ct)
    {
        long total = 0;
        using var reader = new ArchiveReader(archive);
        foreach (var e in reader.Items)
        {
            ct.ThrowIfCancellationRequested();
            if (e.IsDir) continue;
            foreach (var (entry, isDir) in items)
            {
                if (Eq(e.Name, entry) || (isDir && e.Name.StartsWith(entry + "/", OIC))) { total += e.Size; break; }
            }
        }
        return total;
    }

    // ───────────── розпаковування ─────────────

    static string SafeJoin(string root, string rel)
    {
        string rootFull = Path.GetFullPath(root).TrimEnd('\\') + "\\";
        string full = Path.GetFullPath(Path.Combine(rootFull, rel.Replace('/', '\\')));
        if (!full.StartsWith(rootFull, OIC))
            throw new IOException(Loc.GetStringForKey("archive.unsafePath", rel));   // захист від «..\» в іменах
        return full;
    }

    /// <summary>
    /// Відхиляє імена, які вивели б за межі призначення: «.», «..» (також із крапками чи пробілами в кінці,
    /// які Windows відкидає) і двокрапку (диск «C:» або потік NTFS).
    /// </summary>
    static void EnsureSafeName(string name)
    {
        if (name.Split('/').Any(s => s.Contains(':') || (s.Length > 0 && s.TrimEnd(' ', '.').Length == 0)))
            throw new IOException(Loc.GetStringForKey("archive.unsafePath", name));
    }

    static void CopyStream(Stream from, Stream to, OpContext ctx)
    {
        var buf = new byte[BufSize];
        int n;
        while ((n = from.Read(buf, 0, buf.Length)) > 0)
        {
            ctx.Ct.ThrowIfCancellationRequested();
            to.Write(buf, 0, n);
            if (!ctx.SourceProgress) ctx.DoneBytes += n;   // інакше прогрес веде ProgressFileStream
            ctx.Report();
        }
    }

    /// <summary>Розпаковує один файл через тимчасовий файл. false — пропущено (вже існує, а перезапис не дозволено).</summary>
    static bool ExtractFile(ArchiveReader.Item e, string dest, bool overwrite, OpContext ctx)
    {
        if (File.Exists(dest) && !overwrite) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        ctx.CurrentName = LastSegment(e.Name);

        string tmp = dest + ".twinpane-tmp";
        try
        {
            using (var from = e.Open())
            using (var to = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                CopyStream(from, to, ctx);

            try { File.SetLastWriteTime(tmp, e.Time); } catch { }
            if (File.Exists(dest)) File.SetAttributes(dest, FileAttributes.Normal);
            File.Move(tmp, dest, overwrite);
            return true;
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            throw;
        }
    }

    /// <summary>
    /// Розпаковує елементи (файли й каталоги) за вказаними шляхами призначення. Помилки окремих файлів
    /// збираються в errs і не зупиняють решту. Результат: для кожного завдання true, якщо його оброблено
    /// повністю (без помилок і без пропусків) — лише такі можна безпечно видаляти при «переміщенні».
    /// </summary>
    public static bool[] Extract(string archive, IList<(string Entry, bool IsDir, string Dest)> jobs,
                                 bool overwrite, OpContext ctx, List<string> errs)
    {
        var done = new bool[jobs.Count];
        using var reader = new ArchiveReader(archive, ctx);
        var all = reader.Items;

        long savedTotal = ctx.TotalBytes;
        if (reader.SourceProgress)
        {
            ctx.SourceProgress = true;
            ctx.TotalBytes = new FileInfo(archive).Length;
            ctx.DoneBytes = 0;
        }

        try
        {
            for (int i = 0; i < jobs.Count; i++)
            {
                ctx.Ct.ThrowIfCancellationRequested();
                var (entry, isDir, dest) = jobs[i];
                ctx.ItemIndex = i + 1;
                ctx.CurrentName = LastSegment(entry);
                ctx.Report(force: true);

                int errorsBefore = errs.Count;
                bool skipped = false;
                try
                {
                    EnsureSafeName(entry);
                    if (!isDir)
                    {
                        var hit = all.FirstOrDefault(x => !x.IsDir && Eq(x.Name, entry));
                        if (hit == null) throw new FileNotFoundException(entry);
                        if (!ExtractFile(hit, dest, overwrite, ctx)) skipped = true;
                    }
                    else
                    {
                        Directory.CreateDirectory(dest);
                        string pre = entry + "/";
                        foreach (var x in all.Where(x => x.Name.StartsWith(pre, OIC)))
                        {
                            ctx.Ct.ThrowIfCancellationRequested();
                            try
                            {
                                EnsureSafeName(x.Name);
                                string target = SafeJoin(dest, x.Name[pre.Length..]);
                                if (x.IsDir) Directory.CreateDirectory(target);
                                else if (!ExtractFile(x, target, overwrite, ctx)) skipped = true;
                            }
                            catch (OperationCanceledException) { throw; }
                            catch (Exception ex) { errs.Add($"{x.Name}: {ex.Message}"); }
                        }
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { errs.Add($"{entry}: {ex.Message}"); }

                done[i] = errs.Count == errorsBefore && !skipped;
            }
        }
        finally
        {
            if (ctx.SourceProgress)
            {
                // далі (наприклад, додавання в інший архів) прогрес знову рахується за байтами даних
                ctx.SourceProgress = false;
                ctx.TotalBytes = savedTotal;
                ctx.DoneBytes = 0;
            }
        }
        return done;
    }

    // ───────────── тимчасові файли ─────────────

    static string TempRoot => Path.Combine(Path.GetTempPath(), "TwinPane");

    /// <summary>Розпаковує один файл у тимчасову теку (для перегляду / відкриття) і повертає шлях до нього.</summary>
    public static string ExtractToTemp(string archive, string entry, OpContext ctx)
    {
        string root = NewStageDir();
        string dest = Path.Combine(root, LastSegment(entry));
        var errs = new List<string>();
        Extract(archive, new[] { (entry, false, dest) }, true, ctx, errs);
        if (errs.Count > 0) throw new IOException(string.Join("\n", errs.Take(5)));
        return dest;
    }

    public static string NewStageDir()
    {
        string dir = Path.Combine(TempRoot, Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static void DeleteStage(string dir)
    {
        try { Directory.Delete(dir, true); } catch { }
    }

    /// <summary>Прибирає тимчасові файли (при запуску й виході). Зайняті іншими програмами файли лишаються.</summary>
    public static void CleanTemp()
    {
        try { if (Directory.Exists(TempRoot)) Directory.Delete(TempRoot, true); } catch { }
    }

    // ───────────── зміна архіву ─────────────

    /// <summary>Виконує зміни над копією архіву й лише після успіху підміняє нею оригінал.</summary>
    static void Modify(string archive, OpContext ctx, Action<ZipArchive> body)
    {
        string tmp = archive + ".twinpane-tmp";
        try
        {
            ctx.CurrentName = Path.GetFileName(archive);
            ctx.Ct.ThrowIfCancellationRequested();

            File.Copy(archive, tmp, true);
            File.SetAttributes(tmp, FileAttributes.Normal);
            using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Update, NameEncoding()))
                body(zip);

            ctx.Ct.ThrowIfCancellationRequested();
            File.Move(tmp, archive, true);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    static string ItemName(string entry) => LastSegment(entry);

    /// <summary>
    /// Додає файли й каталоги з диска в архів. Src — шлях на диску, Entry — повне ім'я запису в архіві.
    /// Результат: для кожного завдання true, якщо додано повністю (без помилок і пропусків).
    /// Увага: .NET тримає вміст доданого файлу в пам'яті до завершення запису, тому дуже великі файли
    /// (понад 2 ГБ) додати не вдасться.
    /// </summary>
    public static bool[] AddFiles(string archive, IList<(string Src, string Entry)> jobs, bool overwrite,
                                  OpContext ctx, List<string> errs)
    {
        var done = new bool[jobs.Count];
        Modify(archive, ctx, zip =>
        {
            var index = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in zip.Entries) index[Norm(e.FullName)] = e;

            for (int i = 0; i < jobs.Count; i++)
            {
                ctx.Ct.ThrowIfCancellationRequested();
                ctx.ItemIndex = i + 1;
                ctx.CurrentName = Path.GetFileName(jobs[i].Src);
                ctx.Report(force: true);

                // архів (або каталог, у якому він лежить) не додається сам у себе: інакше «переміщення» видалило б його
                if (FileIdentity.IsSameOrInside(archive, jobs[i].Src))
                {
                    errs.Add($"{jobs[i].Src}: {Loc.GetStringForKey("archive.selfAdd")}");
                    continue;
                }
                done[i] = AddPath(zip, index, jobs[i].Src, jobs[i].Entry, overwrite, ctx, errs);
            }
        });
        return done;
    }

    static bool AddPath(ZipArchive zip, Dictionary<string, ZipArchiveEntry> index, string src, string entry,
                        bool overwrite, OpContext ctx, List<string> errs)
    {
        ctx.Ct.ThrowIfCancellationRequested();
        bool ok = true;
        try
        {
            if (Directory.Exists(src))
            {
                if (index.TryGetValue(entry, out var existing) && !IsDirEntry(existing))
                    throw new IOException(Loc.GetStringForKey("archive.fileExists", entry));

                bool dirKnown = index.ContainsKey(entry) || index.Keys.Any(k => k.StartsWith(entry + "/", OIC));
                if (!dirKnown) index[entry] = zip.CreateEntry(entry + "/");

                foreach (var child in Directory.GetFileSystemEntries(src))
                {
                    if (FileOps.IsReparse(child)) { ok = false; continue; }   // посилання й junction пропускаємо
                    if (!AddPath(zip, index, child, entry + "/" + Path.GetFileName(child), overwrite, ctx, errs))
                        ok = false;
                }
            }
            else
            {
                if (index.TryGetValue(entry, out var old))
                {
                    if (IsDirEntry(old)) throw new IOException(Loc.GetStringForKey("archive.fileExists", entry));
                    if (!overwrite) return false;
                    old.Delete();
                    index.Remove(entry);
                }

                ZipArchiveEntry? created = null;
                try
                {
                    created = zip.CreateEntry(entry, CompressionLevel.Optimal);
                    var t = File.GetLastWriteTime(src);
                    if (t.Year < 1980) t = new DateTime(1980, 1, 1);
                    if (t.Year > 2107) t = new DateTime(2107, 12, 31);
                    created.LastWriteTime = t;

                    ctx.CurrentName = Path.GetFileName(src);
                    using (var from = new FileStream(src, FileMode.Open, FileAccess.Read,
                                                     FileShare.ReadWrite | FileShare.Delete, 1 << 16))
                    using (var to = created.Open())
                        CopyStream(from, to, ctx);
                    index[entry] = created;
                }
                catch
                {
                    try { created?.Delete(); } catch { }
                    throw;
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            errs.Add($"{src}: {ex.Message}");
            ok = false;
        }
        return ok;
    }

    /// <summary>Видаляє елементи з архіву (каталоги — разом із вмістом).</summary>
    public static void DeleteEntries(string archive, IList<(string Entry, bool IsDir)> items, OpContext ctx)
    {
        Modify(archive, ctx, zip =>
        {
            for (int i = 0; i < items.Count; i++)
            {
                ctx.Ct.ThrowIfCancellationRequested();
                var (entry, isDir) = items[i];
                ctx.ItemIndex = i + 1;
                ctx.DoneBytes = i;
                ctx.CurrentName = ItemName(entry);
                ctx.Report(force: true);

                var victims = zip.Entries.Where(e =>
                {
                    string n = Norm(e.FullName);
                    return Eq(n, entry) || (isDir && n.StartsWith(entry + "/", OIC));
                }).ToList();
                foreach (var e in victims) e.Delete();
            }
        });
    }

    /// <summary>Перейменовує файл або каталог усередині архіву (для каталогу — усі його записи).</summary>
    public static void Rename(string archive, string entry, bool isDir, string newEntry, OpContext ctx)
    {
        Modify(archive, ctx, zip =>
        {
            var all = zip.Entries.ToList();
            if (!Eq(entry, newEntry) && all.Any(e =>
                {
                    string n = Norm(e.FullName);
                    return Eq(n, newEntry) || n.StartsWith(newEntry + "/", OIC);
                }))
                throw new IOException(Loc.GetStringForKey("cmd.rename.exists", LastSegment(newEntry)));

            var moving = all.Where(e =>
            {
                string n = Norm(e.FullName);
                return Eq(n, entry) || (isDir && n.StartsWith(entry + "/", OIC));
            }).ToList();

            foreach (var e in moving)
            {
                ctx.Ct.ThrowIfCancellationRequested();
                string n = Norm(e.FullName);
                string target = newEntry + n[entry.Length..];   // зберігає «/решту» для вмісту каталогу
                bool dir = IsDirEntry(e);

                var ne = zip.CreateEntry(dir ? target + "/" : target, CompressionLevel.Optimal);
                ne.LastWriteTime = e.LastWriteTime;
                if (!dir)
                {
                    using var from = e.Open();
                    using var to = ne.Open();
                    CopyStream(from, to, ctx);
                }
                e.Delete();
            }
        });
    }

    public static void MakeDir(string archive, string entry, OpContext ctx)
    {
        Modify(archive, ctx, zip =>
        {
            if (zip.Entries.Any(e =>
                {
                    string n = Norm(e.FullName);
                    return Eq(n, entry) || n.StartsWith(entry + "/", OIC);
                }))
                throw new IOException(Loc.GetStringForKey("cmd.rename.exists", LastSegment(entry)));
            zip.CreateEntry(entry + "/");
        });
    }

    public static void NewFile(string archive, string entry, OpContext ctx)
    {
        Modify(archive, ctx, zip =>
        {
            if (zip.Entries.Any(e => Eq(Norm(e.FullName), entry)))
                throw new IOException(Loc.GetStringForKey("cmd.rename.exists", LastSegment(entry)));
            zip.CreateEntry(entry, CompressionLevel.Optimal);
        });
    }
}

/// <summary>
/// Паролі архівів. Введені в цьому сеансі зберігаються лише в пам'яті (на диск не записуються).
/// Коли пароль потрібен, ArchiveFs питає його тут через Provider просто на місці, без винятків і без
/// перезапуску операції.
/// </summary>
public static class ArchivePasswords
{
    static readonly Dictionary<string, string> Map = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Запит пароля в користувача: (архів, чи не підійшов попередній пароль) → пароль або null, якщо
    /// користувач відмовився. Реєструється інтерфейсом; може викликатися з будь-якого потоку.
    /// </summary>
    public static Func<string, bool, string?>? Provider { get; set; }

    /// <summary>
    /// Потокове (для кожного потоку окреме) значення: true забороняє показувати запит пароля, і Ask відразу
    /// завершується як скасування. Потрібне для фонового пошуку, який не має відкривати діалоги.
    /// </summary>
    [ThreadStatic]
    public static bool NoPrompt;

    public static string? Get(string archive)
    {
        lock (Map) return Map.TryGetValue(archive, out var p) ? p : null;
    }

    public static void Set(string archive, string password)
    {
        lock (Map) Map[archive] = password;
    }

    public static void Remove(string archive)
    {
        lock (Map) Map.Remove(archive);
    }

    /// <summary>
    /// Просить пароль через Provider, запам'ятовує й повертає його. Відмова користувача — OperationCanceledException
    /// (це звичайний спосіб скасувати операцію). Без Provider кидає IOException.
    /// </summary>
    public static string Ask(string archive, bool wrong)
    {
        if (NoPrompt) throw new OperationCanceledException();
        var provider = Provider;
        if (provider == null)
            throw new IOException(Loc.GetStringForKey(wrong ? "archive.passwordWrong" : "archive.passwordRequired",
                                                       Path.GetFileName(archive)));

        var password = provider(archive, wrong);
        if (password == null) throw new OperationCanceledException();

        Set(archive, password);
        return password;
    }
}

/// <summary>
/// Потік зашифрованого запису. При створенні читає початок: на ньому зазвичай виявляється неправильний пароль
/// (виняток іде до того, хто створює потік, і той питає пароль знову). Якщо помилка трапиться пізніше,
/// пароль забувається, а користувач отримує звичайну помилку читання з підказкою про можливий неправильний пароль.
/// </summary>
internal sealed class DecryptionGuardStream : Stream
{
    const int HeadSize = 16 * 1024;

    readonly Stream _inner;
    readonly string _archive;
    readonly byte[] _head = new byte[HeadSize];
    readonly int _headLength;
    int _headPosition;

    public DecryptionGuardStream(Stream inner, string archive)
    {
        _inner = inner;
        _archive = archive;
        try
        {
            int total = 0, n;
            while (total < HeadSize && (n = inner.Read(_head, total, HeadSize - total)) > 0) total += n;
            _headLength = total;
        }
        catch
        {
            inner.Dispose();
            throw;
        }
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Flush() { }

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (_headPosition < _headLength)
        {
            int n = Math.Min(count, _headLength - _headPosition);
            Buffer.BlockCopy(_head, _headPosition, buffer, offset, n);
            _headPosition += n;
            return n;
        }

        try { return _inner.Read(buffer, offset, count); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ArchivePasswords.Remove(_archive);   // наступного разу пароль буде запитано знову
            throw new IOException(Loc.GetStringForKey("archive.passwordWrong", Path.GetFileName(_archive)), ex);
        }
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) _inner.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>
/// Файловий потік для читання архіву: перед кожним читанням перевіряє скасування (тож довге розпаковування
/// суцільного архіву можна перервати) і, якщо ввімкнено OpContext.SourceProgress, веде прогрес за позицією в архіві.
/// </summary>
public sealed class ProgressFileStream : Stream
{
    readonly FileStream _file;
    readonly OpContext _ctx;

    public ProgressFileStream(string path, OpContext ctx)
    {
        _file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        _ctx = ctx;
    }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => _file.Length;
    public override long Position
    {
        get => _file.Position;
        set => _file.Position = value;
    }

    public override void Flush() { }

    public override int Read(byte[] buffer, int offset, int count)
    {
        _ctx.Ct.ThrowIfCancellationRequested();
        int n = _file.Read(buffer, offset, count);
        if (_ctx.SourceProgress)
        {
            _ctx.DoneBytes = _file.Position;
            _ctx.Report();
        }
        return n;
    }

    public override long Seek(long offset, SeekOrigin origin) => _file.Seek(offset, origin);
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) _file.Dispose();
        base.Dispose(disposing);
    }
}
