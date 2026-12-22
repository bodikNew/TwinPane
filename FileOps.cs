using System.IO;
using VB = Microsoft.VisualBasic.FileIO;

namespace TwinPane;

/// <summary>Знімок прогресу для діалогу. IsBytes = false — Done/Total рахуються в елементах.</summary>
public readonly record struct OpProgress(string Item, long Done, long Total, bool IsBytes, int ItemIndex, int ItemCount);

/// <summary>Контекст операції: токен скасування, звіт про прогрес, лічильники. Не залежить від UI.</summary>
public sealed class OpContext
{
    public static readonly OpContext None = new();

    public CancellationToken Ct { get; init; }
    public IProgress<OpProgress>? Progress { get; init; }
    public bool IsBytes { get; init; } = true;

    /// <summary>
    /// Збирач помилок окремих файлів усередині каталогів: операція йде далі, а помилки показуються наприкінці.
    /// Якщо null — помилка в каталозі повертається викликачеві винятком (IOException).
    /// </summary>
    public List<string>? Errors { get; init; }

    public long TotalBytes;
    public long DoneBytes;

    /// <summary>
    /// Прогрес рахується за прочитаним обсягом самого архіву (а не за розпакованими байтами). Потрібно для суцільних
    /// архівів 7z/RAR: щоб дістати один файл, їх доводиться розпаковувати від початку блоку, і без цього
    /// смуга прогресу стояла б на нулі до самого кінця.
    /// </summary>
    public bool SourceProgress;
    public int ItemIndex;
    public int ItemCount;
    public string CurrentName = "";

    long _lastTick;

    /// <summary>Звіт не частіше ніж раз на ~50 мс, щоб не засипати UI-потік подіями.</summary>
    public void Report(bool force = false)
    {
        if (Progress is null) return;
        long now = Environment.TickCount64;
        if (!force && now - _lastTick < 50) return;
        _lastTick = now;
        Progress.Report(new OpProgress(CurrentName, DoneBytes, TotalBytes, IsBytes, ItemIndex, ItemCount));
    }
}

/// <summary>Підсумок підрахунку каталогу: розмір, кількість файлів і підкаталогів, пропущені (недоступні) елементи.</summary>
public readonly record struct DirStats(long Bytes, int Files, int Dirs, int Skipped);

public static class FileOps
{
    const int BufSize = 1 << 20;   // 1 МБ

    static string Full(string p) => Path.GetFullPath(p).TrimEnd('\\');

    static bool SamePath(string a, string b) =>
        string.Equals(Full(a), Full(b), StringComparison.OrdinalIgnoreCase);

    public static bool SameRoot(string a, string b) =>
        string.Equals(Path.GetPathRoot(Full(a) + "\\"), Path.GetPathRoot(Full(b) + "\\"), StringComparison.OrdinalIgnoreCase);

    static bool IsInside(string child, string parent) =>
        (Full(child) + "\\").StartsWith(Full(parent) + "\\", StringComparison.OrdinalIgnoreCase);

    internal static bool IsReparse(string p)
    {
        try { return (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0; }
        catch { return false; }
    }

    static void MoveAny(string a, string b, bool isDir)
    {
        if (isDir) Directory.Move(a, b); else File.Move(a, b);
    }

    // ───────────── оцінка обсягу ─────────────

    /// <summary>
    /// Скільки байтів буде реально скопійовано. Переміщення в межах одного тому — це перейменування
    /// і даних не копіює, тому не враховується.
    /// </summary>
    public static long EstimateBytes(IEnumerable<(string From, string To)> jobs, bool move, CancellationToken ct)
    {
        long total = 0;
        foreach (var (from, to) in jobs)
        {
            ct.ThrowIfCancellationRequested();
            if (move && SameRoot(from, to)) continue;
            total += SizeOf(from, ct);
        }
        return total;
    }

    /// <summary>
    /// Рахує розмір каталогу разом із підкаталогами. Посилання й junction не обходяться (інакше можливі
    /// зациклення й подвійний підрахунок); недоступні елементи пропускаються й рахуються окремо.
    /// onProgress викликається після кожного оброблюваного каталогу з проміжними підсумками.
    /// </summary>
    public static DirStats MeasureDirectory(string path, CancellationToken ct, Action<DirStats>? onProgress = null)
    {
        long bytes = 0;
        int files = 0, dirs = 0, skipped = 0;
        var pending = new Stack<string>();
        pending.Push(path);

        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = pending.Pop();
            try
            {
                foreach (var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos())
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        if (entry is DirectoryInfo d)
                        {
                            dirs++;
                            if (!IsReparse(d.FullName)) pending.Push(d.FullName);
                        }
                        else
                        {
                            files++;
                            bytes += ((FileInfo)entry).Length;
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { skipped++; }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { skipped++; }

            onProgress?.Invoke(new DirStats(bytes, files, dirs, skipped));
        }
        return new DirStats(bytes, files, dirs, skipped);
    }

    public static long SizeOf(string path, CancellationToken ct)
    {
        if (File.Exists(path))
        {
            try { return new FileInfo(path).Length; } catch { return 0; }
        }

        long sum = 0;
        try
        {
            foreach (var f in Directory.EnumerateFiles(path))
            {
                ct.ThrowIfCancellationRequested();
                try { sum += new FileInfo(f).Length; } catch { }
            }
            foreach (var d in Directory.EnumerateDirectories(path))
            {
                if (IsReparse(d)) continue;
                sum += SizeOf(d, ct);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { /* недоступний каталог — просто не рахуємо */ }
        return sum;
    }

    // ───────────── копіювання / переміщення ─────────────

    /// <summary>Копіювання / переміщення файлу або каталогу (dst — повний цільовий шлях).</summary>
    public static void Transfer(string src, string dst, bool move, bool overwrite, OpContext? ctx = null)
    {
        ctx ??= OpContext.None;
        ctx.Ct.ThrowIfCancellationRequested();
        bool isDir = Directory.Exists(src);

        if (SamePath(src, dst))
        {
            // зміна лише регістру імені
            if (move && src != dst)
            {
                var tmp = src + ".~" + Guid.NewGuid().ToString("N")[..6];
                MoveAny(src, tmp, isDir);
                MoveAny(tmp, dst, isDir);
            }
            return;
        }

        if (isDir)
        {
            // другий виклик ловить те саме через junction, subst чи мережевий псевдонім
            if (IsInside(dst, src) || FileIdentity.IsSameOrInside(dst, src))
                throw new IOException(Loc.GetStringForKey("fileops.selfCopy"));

            if (move && !Directory.Exists(dst) && !File.Exists(dst))
            {
                try { Directory.Move(src, dst); return; }
                catch (IOException) when (!SameRoot(src, dst)) { /* інший том — копіюємо і видаляємо */ }
            }

            var errs = ctx.Errors ?? new List<string>();
            bool all = CopyDir(src, dst, overwrite, ctx, errs);
            if (move && all) DeleteTree(src, errs, ctx.Ct);

            // без збирача помилок (виклик поза фоновою операцією) повідомляємо про них винятком
            if (ctx.Errors == null && errs.Count > 0)
                throw new IOException(string.Join("\n", errs.Take(10)));
        }
        else
        {
            if (File.Exists(dst) && !overwrite) return;
            ThrowIfSameFile(src, dst);
            Directory.CreateDirectory(Path.GetDirectoryName(Full(dst))!);

            if (move && SameRoot(src, dst))
            {
                File.Move(src, dst, overwrite);
            }
            else
            {
                CopyFile(src, dst, overwrite, ctx);
                if (move)
                {
                    try { File.SetAttributes(src, FileAttributes.Normal); } catch { }
                    File.Delete(src);
                }
            }
        }
    }

    /// <summary>
    /// Копіювання файлу самого на себе під іншим шляхом нічого не дає, а під час переміщення
    /// видалення «джерела» знищило б єдиний примірник.
    /// </summary>
    static void ThrowIfSameFile(string src, string dst)
    {
        if (FileIdentity.Same(src, dst))
            throw new IOException(Loc.GetStringForKey("fileops.sameFile"));
    }

    /// <summary>
    /// Копіює шматками по 1 МБ із перевіркою скасування. Спершу пишемо у тимчасовий файл і лише
    /// після успіху підмінюємо ним ціль: скасування чи збій не зіпсують наявний файл.
    /// </summary>
    static void CopyFile(string src, string dst, bool overwrite, OpContext ctx)
    {
        ctx.Ct.ThrowIfCancellationRequested();
        ctx.CurrentName = Path.GetFileName(src);
        ctx.Report(force: true);
        ThrowIfSameFile(src, dst);   // під час злиття каталогів підкаталог призначення може вести назад у джерело

        var tmp = dst + ".twinpane-tmp";
        try
        {
            using (var input = new FileStream(src, FileMode.Open, FileAccess.Read,
                       FileShare.ReadWrite | FileShare.Delete, BufSize, FileOptions.SequentialScan))
            using (var output = new FileStream(tmp, FileMode.Create, FileAccess.Write,
                       FileShare.None, BufSize, FileOptions.SequentialScan))
            {
                var buf = new byte[BufSize];
                int n;
                while ((n = input.Read(buf, 0, buf.Length)) > 0)
                {
                    ctx.Ct.ThrowIfCancellationRequested();
                    output.Write(buf, 0, n);
                    ctx.DoneBytes += n;
                    ctx.Report();
                }
            }

            // зберігаємо дату зміни та основні атрибути, як це робить File.Copy
            try
            {
                File.SetLastWriteTimeUtc(tmp, File.GetLastWriteTimeUtc(src));
                var attrs = File.GetAttributes(src) &
                            (FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System | FileAttributes.Archive);
                File.SetAttributes(tmp, attrs == 0 ? FileAttributes.Normal : attrs);
            }
            catch { }

            if (overwrite && File.Exists(dst))
            {
                try { File.SetAttributes(dst, FileAttributes.Normal); } catch { }
            }
            File.Move(tmp, dst, overwrite);
        }
        catch
        {
            try
            {
                if (File.Exists(tmp))
                {
                    File.SetAttributes(tmp, FileAttributes.Normal);   // тимчасовий файл міг успадкувати «лише читання»
                    File.Delete(tmp);
                }
            }
            catch { }
            throw;
        }
    }

    /// <summary>
    /// Копіює каталог. Помилка окремого файлу чи підкаталогу не зупиняє решту: вона потрапляє в errs,
    /// а результат false означає «щось не скопійовано» (тоді при переміщенні джерело не видаляється).
    /// Скасування (OperationCanceledException) завжди проходить нагору.
    /// </summary>
    static bool CopyDir(string src, string dst, bool overwrite, OpContext ctx, List<string> errs)
    {
        ctx.Ct.ThrowIfCancellationRequested();
        bool all = true;

        try { Directory.CreateDirectory(dst); }
        catch (Exception ex) { errs.Add($"{dst}: {ex.Message}"); return false; }

        string[] files, dirs;
        try
        {
            files = Directory.GetFiles(src);
            dirs = Directory.GetDirectories(src);
        }
        catch (Exception ex) { errs.Add($"{src}: {ex.Message}"); return false; }

        foreach (var f in files)
        {
            ctx.Ct.ThrowIfCancellationRequested();
            var t = Path.Combine(dst, Path.GetFileName(f));
            try
            {
                if (File.Exists(t) && !overwrite) { all = false; continue; }
                CopyFile(f, t, overwrite, ctx);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                errs.Add($"{f}: {ex.Message}");
                all = false;
            }
        }

        foreach (var d in dirs)
        {
            // символьні посилання та junction не обходимо: інакше можливе зациклення
            if (IsReparse(d)) { all = false; continue; }
            if (!CopyDir(d, Path.Combine(dst, Path.GetFileName(d)), overwrite, ctx, errs)) all = false;
        }
        return all;
    }

    // ───────────── видалення ─────────────

    /// <summary>
    /// Видаляє каталог назавжди, файл за файлом. Помилки окремих елементів збираються в errs, решта
    /// видаляється далі. Посилання (junction / symlink) видаляються як посилання — всередину не заходимо,
    /// щоб не чіпати файли поза каталогом. Повертає true, якщо каталог видалено повністю.
    /// </summary>
    static bool DeleteTree(string path, List<string> errs, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        if (IsReparse(path))
        {
            try { Directory.Delete(path); return true; }   // не рекурсивно: прибирає саме посилання
            catch (Exception ex) { errs.Add($"{path}: {ex.Message}"); return false; }
        }

        string[] files, dirs;
        try
        {
            files = Directory.GetFiles(path);
            dirs = Directory.GetDirectories(path);
        }
        catch (Exception ex) { errs.Add($"{path}: {ex.Message}"); return false; }

        bool ok = true;

        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
                File.Delete(f);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { errs.Add($"{f}: {ex.Message}"); ok = false; }
        }

        foreach (var d in dirs)
            if (!DeleteTree(d, errs, ct)) ok = false;

        if (!ok) return false;   // каталог не порожній — спроба його видалити лише дублювала б помилку

        try
        {
            try { File.SetAttributes(path, FileAttributes.Normal); } catch { }
            Directory.Delete(path);
            return true;
        }
        catch (Exception ex) { errs.Add($"{path}: {ex.Message}"); return false; }
    }

    public static void Delete(string path, bool isDir, bool permanent, OpContext? ctx = null)
    {
        ctx ??= OpContext.None;

        if (permanent)
        {
            if (isDir)
            {
                var errs = ctx.Errors ?? new List<string>();
                DeleteTree(path, errs, ctx.Ct);
                if (ctx.Errors == null && errs.Count > 0)
                    throw new IOException(string.Join("\n", errs.Take(10)));
            }
            else
            {
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
        }
        else if (isDir)
            VB.FileSystem.DeleteDirectory(path, VB.UIOption.OnlyErrorDialogs, VB.RecycleOption.SendToRecycleBin);
        else
            VB.FileSystem.DeleteFile(path, VB.UIOption.OnlyErrorDialogs, VB.RecycleOption.SendToRecycleBin);
    }
}
