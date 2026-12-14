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

    sealed record Decoded(BitmapSource Bitmap, int Width, int Height, long FileSize);

    // ───────────── декодування (виконується у фоновому потоці) ─────────────

    static Decoded Decode(string path)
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

    // ───────────── вікно ─────────────

    /// <summary>
    /// Показує зображення; ←/→ перемикають сусідні зображення зі списку siblings.
    /// Повертає шлях останнього переглянутого файлу, щоб панель могла стати на нього.
    /// </summary>
    public static string Show(Window owner, string path, IReadOnlyList<string> siblings)
    {
        var files = siblings.ToList();
        int index = files.FindIndex(f => string.Equals(f, path, StringComparison.OrdinalIgnoreCase));
        if (index < 0) { files.Insert(0, path); index = 0; }

        var win = new Window
        {
            Title = path,
            Owner = owner,
            Width = 1100,
            Height = 760,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            FontFamily = new FontFamily(AppSettings.Current.FontFamily),
            FontSize = AppSettings.Current.FontSize
        };

        // Зображення лежить по центру сцени; масштаб і зсув — через RenderTransform відносно його центру.
        // Воно стоїть у Canvas нульового розміру в центрі сцени: Canvas не обмежує розмір дочірніх елементів,
        // тому WPF не обрізає зображення, більше за сцену, прямокутником сцени (така обрізка потім масштабувалась
        // разом із RenderTransform, і було видно лише частину картинки).
        var img = new Image
        {
            Stretch = Stretch.Fill,
            RenderTransformOrigin = new Point(0.5, 0.5)
        };
        var host = new Canvas
        {
            Width = 0,
            Height = 0,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        host.Children.Add(img);
        var scale = new ScaleTransform(1, 1);
        var move = new TranslateTransform();
        img.RenderTransform = new TransformGroup { Children = { scale, move } };

        var msg = new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(20)
        };
        msg.SetResourceReference(TextBlock.ForegroundProperty, "ViewFg");

        var stage = new Grid { ClipToBounds = true };
        stage.SetResourceReference(Panel.BackgroundProperty, "ViewBg");
        stage.Children.Add(host);
        stage.Children.Add(msg);

        var status = new TextBlock { Padding = new Thickness(6, 2, 6, 2), TextTrimming = TextTrimming.CharacterEllipsis };
        status.SetResourceReference(TextBlock.ForegroundProperty, "BarFg");
        var bar = new Border { Child = status };
        bar.SetResourceReference(Border.BackgroundProperty, "BarBg");

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(bar, 1);
        root.Children.Add(stage);
        root.Children.Add(bar);
        win.Content = root;

        Decoded? cur = null;
        double s = 1;
        bool fit = true;
        int version = 0;

        void UpdateStatus()
        {
            if (cur == null) return;
            status.Text = Loc.GetStringForKey("viewer.status", Path.GetFileName(files[index]),
                cur.Width, cur.Height, cur.FileSize, (int)Math.Round(s * 100), index + 1, files.Count);
        }

        void ApplyScale(double value, double tx, double ty)
        {
            s = Math.Clamp(value, 0.02, 32);
            scale.ScaleX = scale.ScaleY = s;
            move.X = tx;
            move.Y = ty;
            // при сильному збільшенні показуємо чіткі пікселі, інакше — якісне згладжування
            RenderOptions.SetBitmapScalingMode(img, s >= 2 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
            UpdateStatus();
        }

        void Fit()
        {
            fit = true;
            if (cur == null) return;
            double vw = stage.ActualWidth, vh = stage.ActualHeight;
            double f = (vw <= 0 || vh <= 0) ? 1 : Math.Min(1.0, Math.Min(vw / cur.Width, vh / cur.Height));
            ApplyScale(f, 0, 0);
        }

        void Actual()
        {
            fit = false;
            ApplyScale(1, 0, 0);
        }

        // Збільшення/зменшення так, щоб точка під курсором лишалася на місці.
        void ZoomAt(double factor, Point p)
        {
            if (cur == null) return;
            fit = false;
            double ns = Math.Clamp(s * factor, 0.02, 32);
            double k = ns / s;
            double dx = p.X - stage.ActualWidth / 2, dy = p.Y - stage.ActualHeight / 2;
            ApplyScale(ns, dx - k * (dx - move.X), dy - k * (dy - move.Y));
        }

        async void Go(int i)
        {
            if (i < 0 || i >= files.Count) return;
            int v = ++version;
            index = i;
            string p = files[i];
            win.Title = p;
            status.Text = Loc.GetStringForKey("viewer.loading");
            try
            {
                var d = await Task.Run(() => Decode(p));
                if (v != version) return;   // за цей час відкрили інше зображення
                cur = d;
                msg.Text = "";
                img.Source = d.Bitmap;
                img.Width = d.Width;
                img.Height = d.Height;
                Canvas.SetLeft(img, -d.Width / 2.0);   // центр зображення збігається з центром сцени
                Canvas.SetTop(img, -d.Height / 2.0);
                Fit();
            }
            catch (Exception ex)
            {
                if (v != version) return;
                cur = null;
                img.Source = null;
                msg.Text = Loc.GetStringForKey("viewer.error", ex.Message);
                status.Text = p;
            }
        }

        stage.SizeChanged += (_, _) => { if (fit) Fit(); };
        stage.MouseWheel += (_, e) => ZoomAt(e.Delta > 0 ? 1.25 : 0.8, e.GetPosition(stage));

        bool dragging = false;
        Point last = default;
        stage.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2) { if (fit) Actual(); else Fit(); return; }
            if (cur == null) return;
            dragging = true;
            last = e.GetPosition(stage);
            stage.CaptureMouse();
            stage.Cursor = Cursors.SizeAll;
        };
        stage.MouseMove += (_, e) =>
        {
            if (!dragging) return;
            var p = e.GetPosition(stage);
            move.X += p.X - last.X;
            move.Y += p.Y - last.Y;
            last = p;
        };
        stage.MouseLeftButtonUp += (_, _) => stage.ReleaseMouseCapture();
        stage.LostMouseCapture += (_, _) => { dragging = false; stage.Cursor = null; };

        win.PreviewKeyDown += (_, e) =>
        {
            var k = e.Key == Key.System ? e.SystemKey : e.Key;
            var center = new Point(stage.ActualWidth / 2, stage.ActualHeight / 2);
            switch (k)
            {
                case Key.Escape:
                case Key.F3:
                case Key.F10: win.Close(); break;

                case Key.Left:
                case Key.PageUp: Go(index - 1); break;
                case Key.Right:
                case Key.PageDown: Go(index + 1); break;
                case Key.Home: Go(0); break;
                case Key.End: Go(files.Count - 1); break;

                case Key.Add:
                case Key.OemPlus: ZoomAt(1.25, center); break;
                case Key.Subtract:
                case Key.OemMinus: ZoomAt(0.8, center); break;

                case Key.D0:
                case Key.NumPad0:
                case Key.Multiply: Fit(); break;
                case Key.D1:
                case Key.NumPad1: Actual(); break;

                default: return;
            }
            e.Handled = true;
        };

        win.Loaded += (_, _) => Go(index);
        win.ShowDialog();
        return files[index];
    }
}
