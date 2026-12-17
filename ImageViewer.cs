using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiaSharp;

namespace TwinPane;

/// <summary>
/// Перегляд зображень (F3). Декодування виконує SkiaSharp (у фоні), показ — звичайний WPF Image
/// з власним масштабуванням і перетягуванням.
/// </summary>
public static class ImageViewer
{
    static readonly HashSet<string> Exts = new(StringComparer.OrdinalIgnoreCase)
    {
        "png", "jpg", "jpeg", "jpe", "jfif", "gif", "bmp", "webp", "ico", "wbmp"
    };

    public static bool IsImage(string ext) => Exts.Contains(ext.TrimStart('.'));

    internal sealed record Decoded(BitmapSource Bitmap, int Width, int Height, long FileSize);

    // ───────────── декодування (виконується у фоновому потоці) ─────────────

    internal static Decoded Decode(string path)
    {
        byte[] bytes;
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            bytes = new byte[fs.Length];
            fs.ReadExactly(bytes);
        }

        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data)
            ?? throw new InvalidDataException(Loc.GetStringForKey("viewer.unsupported"));
        var origin = codec.EncodedOrigin;
        using var raw = SKBitmap.Decode(codec)
            ?? throw new InvalidDataException(Loc.GetStringForKey("viewer.unsupported"));

        var bmp = Orient(raw, origin);
        try
        {
            return new Decoded(ToBitmapSource(bmp), bmp.Width, bmp.Height, bytes.LongLength);
        }
        finally
        {
            if (!ReferenceEquals(bmp, raw)) bmp.Dispose();
        }
    }

    /// <summary>SKBitmap → заморожений BitmapSource (Pbgra32), придатний для передачі між потоками.</summary>
    static BitmapSource ToBitmapSource(SKBitmap bmp)
    {
        int w = bmp.Width, h = bmp.Height;
        int stride = checked(w * 4);
        var pixels = new byte[checked(stride * h)];

        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            // у SkiaSharp 2.88 SKBitmap не має ReadPixels — читаємо через SKImage,
            // який заодно конвертує формат пікселів у потрібний нам Bgra8888 (premultiplied)
            var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var image = SKImage.FromBitmap(bmp);
            if (!image.ReadPixels(info, handle.AddrOfPinnedObject(), stride, 0, 0))
                throw new InvalidDataException(Loc.GetStringForKey("viewer.unsupported"));
        }
        finally { handle.Free(); }

        var src = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, pixels, stride);
        src.Freeze();
        return src;
    }

    /// <summary>Застосовує EXIF-орієнтацію (фото з телефонів), якої SKBitmap.Decode сам не враховує.</summary>
    static SKBitmap Orient(SKBitmap src, SKEncodedOrigin origin)
    {
        int o = (int)origin;
        if (o <= 1 || o > 8) return src;   // 1 — як є

        bool swap = o >= 5;
        int w = swap ? src.Height : src.Width;
        int h = swap ? src.Width : src.Height;
        var dst = new SKBitmap(new SKImageInfo(w, h, src.ColorType, src.AlphaType));

        using (var c = new SKCanvas(dst))
        {
            switch (o)
            {
                case 2: c.Translate(w, 0); c.Scale(-1, 1); break;             // дзеркало по горизонталі
                case 3: c.Translate(w, h); c.Scale(-1, -1); break;            // поворот на 180°
                case 4: c.Translate(0, h); c.Scale(1, -1); break;             // дзеркало по вертикалі
                case 5: c.SetMatrix(Mx(0, 1, 0, 1, 0, 0)); break;         // транспонування
                case 6: c.SetMatrix(Mx(0, -1, w, 1, 0, 0)); break;        // поворот на 90° за годинниковою
                case 7: c.SetMatrix(Mx(0, -1, w, -1, 0, h)); break;       // транспонування навпаки
                case 8: c.SetMatrix(Mx(0, 1, 0, -1, 0, h)); break;        // поворот на 270°
            }
            c.DrawBitmap(src, 0, 0);
        }
        return dst;
    }

    static SKMatrix Mx(float scaleX, float skewX, float transX, float skewY, float scaleY, float transY) =>
        new SKMatrix
        {
            ScaleX = scaleX, SkewX = skewX, TransX = transX,
            SkewY = skewY, ScaleY = scaleY, TransY = transY,
            Persp0 = 0, Persp1 = 0, Persp2 = 1
        };
}

/// <summary>
/// Переглядач зображень як вміст шару: масштаб, зсув, перемикання сусідніх файлів.
/// ←/→ (PageUp/PageDown) — попереднє/наступне, колесо та +/− — масштаб, 0 — вмістити, 1 — 100 %.
/// </summary>
public sealed class ImageViewContent : IViewerContent, IDisposable
{
    readonly List<string> _files;
    readonly string? _displayTitle;
    int _index;

    readonly Image _img;
    readonly ScaleTransform _scale = new(1, 1);
    readonly TranslateTransform _move = new();
    readonly TextBlock _msg;
    readonly TextBlock _status;
    readonly Grid _stage;
    readonly Grid _root;

    ImageViewer.Decoded? _cur;
    double _s = 1;
    bool _fit = true;
    int _version;
    bool _dragging;
    Point _last;

    /// <param name="siblings">Зображення для перемикання стрілками (порядок як у панелі).</param>
    /// <param name="displayTitle">Назва в заголовку замість шляху файлу (для файлів, розпакованих з архіву).</param>
    public ImageViewContent(string path, IReadOnlyList<string> siblings, string? displayTitle = null)
    {
        _files = siblings.ToList();
        _index = _files.FindIndex(f => string.Equals(f, path, StringComparison.OrdinalIgnoreCase));
        if (_index < 0) { _files.Insert(0, path); _index = 0; }
        _displayTitle = displayTitle;

        // Зображення лежить по центру сцени; масштаб і зсув — через RenderTransform відносно його центру.
        // Воно стоїть у Canvas нульового розміру в центрі сцени: Canvas не обмежує розмір дочірніх елементів,
        // тому WPF не обрізає зображення, більше за сцену, прямокутником сцени.
        _img = new Image
        {
            Stretch = Stretch.Fill,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new TransformGroup { Children = { _scale, _move } }
        };
        var host = new Canvas
        {
            Width = 0,
            Height = 0,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        host.Children.Add(_img);

        _msg = new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(20)
        };
        _msg.SetResourceReference(TextBlock.ForegroundProperty, "ViewFg");

        _stage = new Grid { ClipToBounds = true };
        _stage.SetResourceReference(Panel.BackgroundProperty, "ViewBg");
        _stage.Children.Add(host);
        _stage.Children.Add(_msg);

        _status = new TextBlock { Padding = new Thickness(6, 2, 6, 2), TextTrimming = TextTrimming.CharacterEllipsis };
        _status.SetResourceReference(TextBlock.ForegroundProperty, "BarFg");
        var bar = new Border { Child = _status };
        bar.SetResourceReference(Border.BackgroundProperty, "BarBg");

        _root = new Grid();
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(bar, 1);
        _root.Children.Add(_stage);
        _root.Children.Add(bar);

        _stage.SizeChanged += (_, _) => { if (_fit) Fit(); };
        _stage.MouseWheel += (_, e) => ZoomAt(e.Delta > 0 ? 1.25 : 0.8, e.GetPosition(_stage));
        _stage.MouseLeftButtonDown += OnMouseDown;
        _stage.MouseMove += OnMouseMove;
        _stage.MouseLeftButtonUp += (_, _) => _stage.ReleaseMouseCapture();
        _stage.LostMouseCapture += (_, _) => { _dragging = false; _stage.Cursor = null; };
    }

    public FrameworkElement Element => _root;
    public string InitialTitle => _displayTitle ?? _files[_index];
    public string? LastPath => _files[_index];
    public event Action<string>? TitleChanged;

    public void Start() => Go(_index);

    /// <summary>Після закриття шару запізнілі результати декодування ігноруються.</summary>
    public void Dispose() => _version++;

    public bool HandleKey(Key key, ModifierKeys modifiers)
    {
        var center = new Point(_stage.ActualWidth / 2, _stage.ActualHeight / 2);
        switch (key)
        {
            case Key.Left:
            case Key.PageUp: Go(_index - 1); break;
            case Key.Right:
            case Key.PageDown: Go(_index + 1); break;
            case Key.Home: Go(0); break;
            case Key.End: Go(_files.Count - 1); break;

            case Key.Add:
            case Key.OemPlus: ZoomAt(1.25, center); break;
            case Key.Subtract:
            case Key.OemMinus: ZoomAt(0.8, center); break;

            case Key.D0:
            case Key.NumPad0:
            case Key.Multiply: Fit(); break;
            case Key.D1:
            case Key.NumPad1: Actual(); break;

            default: return false;
        }
        return true;
    }

    // ───────────── масштаб і зсув ─────────────

    void UpdateStatus()
    {
        if (_cur == null) return;
        _status.Text = Loc.GetStringForKey("viewer.status", Path.GetFileName(_files[_index]),
            _cur.Width, _cur.Height, _cur.FileSize, (int)Math.Round(_s * 100), _index + 1, _files.Count);
    }

    void ApplyScale(double value, double tx, double ty)
    {
        _s = Math.Clamp(value, 0.02, 32);
        _scale.ScaleX = _scale.ScaleY = _s;
        _move.X = tx;
        _move.Y = ty;
        // при сильному збільшенні показуємо чіткі пікселі, інакше — якісне згладжування
        RenderOptions.SetBitmapScalingMode(_img, _s >= 2 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
        UpdateStatus();
    }

    void Fit()
    {
        _fit = true;
        if (_cur == null) return;
        double vw = _stage.ActualWidth, vh = _stage.ActualHeight;
        double f = (vw <= 0 || vh <= 0) ? 1 : Math.Min(1.0, Math.Min(vw / _cur.Width, vh / _cur.Height));
        ApplyScale(f, 0, 0);
    }

    void Actual()
    {
        _fit = false;
        ApplyScale(1, 0, 0);
    }

    // Збільшення/зменшення так, щоб точка під курсором лишалася на місці.
    void ZoomAt(double factor, Point p)
    {
        if (_cur == null) return;
        _fit = false;
        double ns = Math.Clamp(_s * factor, 0.02, 32);
        double k = ns / _s;
        double dx = p.X - _stage.ActualWidth / 2, dy = p.Y - _stage.ActualHeight / 2;
        ApplyScale(ns, dx - k * (dx - _move.X), dy - k * (dy - _move.Y));
    }

    void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) { if (_fit) Actual(); else Fit(); return; }
        if (_cur == null) return;
        _dragging = true;
        _last = e.GetPosition(_stage);
        _stage.CaptureMouse();
        _stage.Cursor = Cursors.SizeAll;
    }

    void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        var p = e.GetPosition(_stage);
        _move.X += p.X - _last.X;
        _move.Y += p.Y - _last.Y;
        _last = p;
    }

    // ───────────── завантаження ─────────────

    async void Go(int i)
    {
        if (i < 0 || i >= _files.Count) return;
        int v = ++_version;
        _index = i;
        string p = _files[i];
        TitleChanged?.Invoke(_displayTitle ?? p);
        _status.Text = Loc.GetStringForKey("viewer.loading");
        try
        {
            var d = await Task.Run(() => ImageViewer.Decode(p));
            if (v != _version) return;   // за цей час відкрили інше зображення або закрили шар
            _cur = d;
            _msg.Text = "";
            _img.Source = d.Bitmap;
            _img.Width = d.Width;
            _img.Height = d.Height;
            Canvas.SetLeft(_img, -d.Width / 2.0);   // центр зображення збігається з центром сцени
            Canvas.SetTop(_img, -d.Height / 2.0);
            Fit();
        }
        catch (Exception ex)
        {
            if (v != _version) return;
            _cur = null;
            _img.Source = null;
            _msg.Text = Loc.GetStringForKey("viewer.error", ex.Message);
            _status.Text = p;
        }
    }
}
