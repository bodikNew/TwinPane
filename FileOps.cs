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

    public long TotalBytes;
    public long DoneBytes;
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

    static bool IsReparse(string p)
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

    static long SizeOf(string path, CancellationToken ct)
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
            if (IsInside(dst, src))
                throw new IOException(Loc.GetStringForKey("fileops.selfCopy"));

            if (move && !Directory.Exists(dst) && !File.Exists(dst))
            {
                try { Directory.Move(src, dst); return; }
                catch (IOException) when (!SameRoot(src, dst)) { /* інший том — копіюємо і видаляємо */ }
            }

            bool all = CopyDir(src, dst, overwrite, ctx);
            if (move && all) DeleteDirForce(src);
        }
        else
        {
            if (File.Exists(dst) && !overwrite) return;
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
    /// Копіює шматками по 1 МБ із перевіркою скасування. Спершу пишемо у тимчасовий файл і лише
    /// після успіху підмінюємо ним ціль: скасування чи збій не зіпсують наявний файл.
    /// </summary>
    static void CopyFile(string src, string dst, bool overwrite, OpContext ctx)
    {
        ctx.Ct.ThrowIfCancellationRequested();
        ctx.CurrentName = Path.GetFileName(src);
        ctx.Report(force: true);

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
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            throw;
        }
    }

    static bool CopyDir(string src, string dst, bool overwrite, OpContext ctx)
    {
        ctx.Ct.ThrowIfCancellationRequested();
        bool all = true;
        Directory.CreateDirectory(dst);

        foreach (var f in Directory.EnumerateFiles(src))
        {
            ctx.Ct.ThrowIfCancellationRequested();
            var t = Path.Combine(dst, Path.GetFileName(f));
            if (File.Exists(t) && !overwrite) { all = false; continue; }
            CopyFile(f, t, overwrite, ctx);
        }

        foreach (var d in Directory.EnumerateDirectories(src))
        {
            // символьні посилання та junction не обходимо: інакше можливе зациклення
            if (IsReparse(d)) { all = false; continue; }
            if (!CopyDir(d, Path.Combine(dst, Path.GetFileName(d)), overwrite, ctx)) all = false;
        }
        return all;
    }

    // ───────────── видалення ─────────────

    static void DeleteDirForce(string path)
    {
        foreach (var f in Directory.EnumerateFiles(path, "*", System.IO.SearchOption.AllDirectories))
        {
            try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
        }
        Directory.Delete(path, true);
    }

    public static void Delete(string path, bool isDir, bool permanent)
    {
        if (permanent)
        {
            if (isDir) DeleteDirForce(path);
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
