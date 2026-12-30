using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Tooliko.Core;
using Path = System.IO.Path;

namespace Tooliko;

/// <summary>The picture behind the sidebar: the one of the theme or one that the user chose. It fades into the app's colors and moves closer and back very slowly.</summary>
public sealed class SidePicture : Grid
{
    private const double Zoom = 0.07, Seconds = 16;
    /// <summary>The point that stays visible and doesn't move: in portraits, about where the face is.</summary>
    private static readonly Point Center = new(0.5, 0.32);

    private static string FilePath => Path.Combine(AppInfo.DataFolder, "sidebar.jpg");
    /// <summary>The user chose a picture. It stays with every theme.</summary>
    public static bool IsOwn => File.Exists(FilePath);
    public static bool IsDefault => !IsOwn && Exists;
    public static bool Exists => IsOwn || !AppSettings.Current.HideSidePicture;
    /// <summary>Raised when a picture was chosen or removed.</summary>
    public static event Action? Changed;

    private readonly Canvas canvas = new() { ClipToBounds = true };
    private readonly Image image = new() { Stretch = Stretch.Fill };
    private readonly ScaleTransform scale = new();
    private readonly DispatcherTimer settle = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private int loads, frames;
    private ColorTheme? theme;

    public SidePicture()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        Visibility = Exists ? Visibility.Visible : Visibility.Collapsed;
        image.RenderTransform = scale;
        canvas.Children.Add(image);
        Children.Add(canvas);
        // Calms the picture, so the app's own texts stay in front.
        var dim = new Rectangle { OpacityMask = Fade(0, 0, 0.3, 1) };
        dim.SetResourceReference(Shape.FillProperty, "SolidBackgroundFillColorBaseBrush");
        dim.SetResourceReference(OpacityProperty, "PictureDim");
        Children.Add(dim);
        var tint = new Rectangle { Opacity = 0.14, OpacityMask = Fade(0, 0, 0.3, 1) };
        tint.SetResourceReference(Shape.FillProperty, "AccentBrush");
        Children.Add(tint);
        // Settings and Help are in front of this part.
        var ground = new Rectangle { Height = 210, VerticalAlignment = VerticalAlignment.Bottom, OpacityMask = Fade(0, 0, 0.55, 0.92) };
        ground.SetResourceReference(Shape.FillProperty, "SolidBackgroundFillColorBaseBrush");
        Children.Add(ground);

        SizeChanged += (_, _) =>
        {
            Place();
            settle.Stop();
            settle.Start();
        };
        settle.Tick += (_, _) =>
        {
            settle.Stop();
            _ = Load();
        };
        Changed += () =>
        {
            Visibility = Exists ? Visibility.Visible : Visibility.Collapsed;
            if (Exists) _ = Load();
            else image.Source = null;
        };
        AppSettings.Replaced += () => Changed?.Invoke();
        Appearance.Changed += () =>
        {
            if (Exists && !IsOwn && theme != Appearance.Current) _ = Load();
        };
        Effects.Frame += Move;
    }

    private static LinearGradientBrush Fade(double from, double fromAlpha, double to, double toAlpha)
    {
        static Color Black(double alpha) => Color.FromArgb((byte)(alpha * 255), 0, 0, 0);
        var brush = new LinearGradientBrush(Black(fromAlpha), Black(toAlpha), 90);
        (brush.GradientStops[0].Offset, brush.GradientStops[1].Offset) = (from, to);
        brush.Freeze();
        return brush;
    }

    // ---- The file

    /// <summary>Keeps a smaller copy in the data folder. The chosen file isn't changed.</summary>
    /// <exception cref="IOException">The copy can't be written.</exception>
    /// <exception cref="NotSupportedException">The file isn't a picture that Windows can read.</exception>
    public static async Task ChooseAsync(string file)
    {
        await Task.Run(() =>
        {
            using var stream = File.OpenRead(file);
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0];
            var small = Math.Min(1, 1600.0 / Math.Max(frame.PixelWidth, frame.PixelHeight));
            var turn = Turn(frame.Metadata as BitmapMetadata);
            var picture = new TransformedBitmap(frame, new TransformGroup { Children = { new ScaleTransform(small, small), new RotateTransform(turn) } });
            // A new frame leaves out what the camera wrote, such as the place.
            var encoder = new JpegBitmapEncoder { QualityLevel = 90, Frames = { BitmapFrame.Create(picture, null, null, null) } };
            var temp = FilePath + ".tmp";
            using (var output = File.Create(temp)) encoder.Save(output);
            File.Move(temp, FilePath, overwrite: true);
        });
        Hide(false);
    }

    /// <summary>Goes back to the picture of the theme.</summary>
    public static void UseDefault()
    {
        File.Delete(FilePath);
        Hide(false);
    }

    /// <summary>Shows no picture at all.</summary>
    public static void Remove()
    {
        File.Delete(FilePath);
        Hide(true);
    }

    private static void Hide(bool hide)
    {
        AppSettings.Current.HideSidePicture = hide;
        AppSettings.Current.SaveSoon();
        Changed?.Invoke();
    }

    private static byte[] Read(ColorTheme theme)
    {
        if (IsOwn) return File.ReadAllBytes(FilePath);
        using var stream = Open(theme);
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    private static Stream Open(ColorTheme theme) =>
        Application.GetResourceStream(new Uri($"pack://application:,,,/themes/{theme.Name.ToLowerInvariant()}.jpg")).Stream;

    /// <summary>A small version of a theme's picture, for choosing it.</summary>
    public static Task<BitmapImage> PreviewAsync(ColorTheme theme, int width) => Task.Run(() =>
    {
        using var stream = Open(theme);
        var picture = new BitmapImage();
        picture.BeginInit();
        picture.StreamSource = stream;
        picture.CacheOption = BitmapCacheOption.OnLoad;
        picture.DecodePixelWidth = width;
        picture.EndInit();
        picture.Freeze();
        return picture;
    });

    /// <summary>Cameras often save a picture lying on its side, with a note how to turn it.</summary>
    private static double Turn(BitmapMetadata? data)
    {
        try { return data?.GetQuery("System.Photo.Orientation") is ushort value ? value switch { 3 => 180, 6 => 90, 8 => 270, _ => 0 } : 0; }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException or ArgumentException) { return 0; }
    }

    // ---- Showing it

    /// <summary>Loads the picture in the size it is shown, which is sharper and smoother than shrinking it all the time.</summary>
    private async Task Load()
    {
        if (!Exists || ActualHeight < 1) return;
        var load = ++loads;
        var (now, isNew) = (Appearance.Current, theme != Appearance.Current && image.Source is not null);
        theme = now;
        var (width, height, dpi) = (ActualWidth, ActualHeight, VisualTreeHelper.GetDpi(this).DpiScaleY);
        try
        {
            var loaded = await Task.Run(() =>
            {
                var bytes = Read(now);
                var size = BitmapFrame.Create(new MemoryStream(bytes), BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                var shown = Math.Max(height, width * size.PixelHeight / size.PixelWidth) * dpi * (1 + Zoom);
                var picture = new BitmapImage();
                picture.BeginInit();
                picture.StreamSource = new MemoryStream(bytes);
                picture.CacheOption = BitmapCacheOption.OnLoad;
                picture.DecodePixelHeight = (int)Math.Min(size.PixelHeight, Math.Ceiling(shown));
                picture.EndInit();
                picture.Freeze();
                return picture;
            });
            if (load != loads) return;
            image.Source = loaded;
            Place();
            if (isNew && SystemParameters.ClientAreaAnimation) canvas.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(350)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException) { image.Source = null; }
    }

    /// <summary>Fills the space and keeps the focus about a third from the top.</summary>
    private void Place()
    {
        if (image.Source is not BitmapSource { PixelWidth: var pw, PixelHeight: var ph } || ActualHeight < 1) return;
        var fit = Math.Max(ActualWidth / pw, ActualHeight / ph);
        (image.Width, image.Height) = (pw * fit, ph * fit);
        // One side fits exactly, but rounding can leave a hair more than 0.
        Canvas.SetLeft(image, Math.Clamp(ActualWidth / 2 - image.Width * Center.X, Math.Min(0, ActualWidth - image.Width), 0));
        Canvas.SetTop(image, Math.Clamp(ActualHeight * 0.4 - image.Height * Center.Y, Math.Min(0, ActualHeight - image.Height), 0));
        // In fixed units, because the picture reaches beyond the visible part and would stretch the fade.
        canvas.OpacityMask = new LinearGradientBrush(Colors.Transparent, Colors.Black, new Point(0, 0), new Point(0, ActualHeight * 0.3)) { MappingMode = BrushMappingMode.Absolute };
        (scale.CenterX, scale.CenterY) = (image.Width * Center.X, image.Height * Center.Y);
    }

    /// <summary>So slow that a few steps a second look smooth.</summary>
    private void Move()
    {
        if (image.Source is null || ++frames % 4 != 0) return;
        scale.ScaleX = scale.ScaleY = 1 + Zoom * (1 - Math.Cos(Math.PI * Effects.Time / Seconds)) / 2;
    }
}
