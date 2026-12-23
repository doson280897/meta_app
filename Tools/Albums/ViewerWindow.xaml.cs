using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using static MetaApp.Core.Texts;

namespace MetaApp.Tools.Albums;

/// <summary>Shows images full screen. Drag to move and use the wheel to zoom.</summary>
public partial class ViewerWindow : Window
{
    private readonly IReadOnlyList<WebImage> images;
    private readonly Uri page;
    private readonly Func<Task<bool>> loadMore;
    private readonly DispatcherTimer slideshow = new() { Interval = TimeSpan.FromSeconds(4) };
    private CancellationTokenSource loading = new();
    private int index;
    private Point? dragFrom;

    /// <param name="images">May grow while the viewer is open.</param>
    /// <param name="loadMore">Reads more images. Returns false when there are none.</param>
    public ViewerWindow(IReadOnlyList<WebImage> images, int index, Uri page, Func<Task<bool>> loadMore)
    {
        InitializeComponent();
        (this.images, this.index, this.page, this.loadMore) = (images, index, page, loadMore);
        slideshow.Tick += async (_, _) => await Move(1);
        Loaded += async (_, _) => await ShowImage();
        Closed += (_, _) =>
        {
            slideshow.Stop();
            loading.Cancel();
        };
        PreviewKeyDown += KeyPressed;
        Stage.MouseWheel += (_, e) => ZoomTo(Zoom.ScaleX * (e.Delta > 0 ? 1.25 : 0.8), e.GetPosition(Photo));
        Stage.MouseLeftButtonDown += StartDrag;
        Stage.MouseMove += Drag;
        Stage.MouseLeftButtonUp += (_, _) => EndDrag();
        Stage.LostMouseCapture += (_, _) => EndDrag();
    }

    private async Task ShowImage()
    {
        loading.Cancel();
        loading = new CancellationTokenSource();
        var token = loading.Token;
        var image = images[index];
        slideshow.Stop();
        Problem.Text = "";
        Caption.Text = F($"{index + 1} of {images.Count}   {image.Title}");
        PreviousButton.IsEnabled = index > 0;
        try
        {
            var load = WebGallery.FullImageAsync(image, page, token);
            // Show progress only when it isn't instant.
            if (await Task.WhenAny(load, Task.Delay(150, CancellationToken.None)) != load && !token.IsCancellationRequested)
                Busy.Visibility = Visibility.Visible;
            var bitmap = await load;
            if (token.IsCancellationRequested) return;
            ResetZoom();
            Photo.Source = bitmap;
            Caption.Text = F($"{index + 1} of {images.Count}   {image.Title}   {bitmap.PixelWidth} × {bitmap.PixelHeight}");
            _ = Prepare(index, token);
        }
        catch (OperationCanceledException) { return; }
        catch (GalleryException e)
        {
            if (token.IsCancellationRequested) return;
            Photo.Source = null;
            Problem.Text = e.Message;
        }
        Busy.Visibility = Visibility.Collapsed;
        if (Playing) slideshow.Start();
    }

    /// <summary>Loads the next images early so they appear at once.</summary>
    private async Task Prepare(int from, CancellationToken token)
    {
        try
        {
            for (var i = from + 1; i <= from + 2 && i < images.Count && !token.IsCancellationRequested; i++)
                await WebGallery.FullImageAsync(images[i], page, token);
        }
        catch (Exception e) when (e is GalleryException or OperationCanceledException) { } // Shown if the user gets there.
    }

    private async Task Move(int step)
    {
        var target = index + step;
        if (target < 0) return;
        if (target >= images.Count && !await loadMore())
        {
            Playing = false;
            Caption.Text = F($"{index + 1} of {images.Count}   Last image");
            return;
        }
        index = Math.Min(target, images.Count - 1);
        await ShowImage();
    }

    private bool Playing
    {
        get;
        set
        {
            field = value;
            PlayButton.Content = value ? "\uE769" : "\uE768";
            slideshow.IsEnabled = value;
        }
    }

    private void KeyPressed(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        var center = new Point(Photo.ActualWidth / 2, Photo.ActualHeight / 2);
        switch (e.Key)
        {
            case Key.Right or Key.PageDown: _ = Move(1); break;
            case Key.Left or Key.PageUp: _ = Move(-1); break;
            case Key.Space: Playing = !Playing; break;
            case Key.Escape: Close(); break;
            case Key.Add or Key.OemPlus: ZoomTo(Zoom.ScaleX * 1.25, center); break;
            case Key.Subtract or Key.OemMinus: ZoomTo(Zoom.ScaleX * 0.8, center); break;
            default: e.Handled = false; break;
        }
    }

    private void PreviousClicked(object sender, RoutedEventArgs e) => _ = Move(-1);
    private void NextClicked(object sender, RoutedEventArgs e) => _ = Move(1);
    private void PlayClicked(object sender, RoutedEventArgs e) => Playing = !Playing;
    private void CloseClicked(object sender, RoutedEventArgs e) => Close();

    private void ResetZoom()
    {
        Zoom.ScaleX = Zoom.ScaleY = 1;
        Pan.X = Pan.Y = 0;
    }

    /// <param name="point">The spot on the image that stays in place.</param>
    private void ZoomTo(double scale, Point point)
    {
        scale = Math.Clamp(scale, 1, 12);
        if (scale < 1.01)
        {
            ResetZoom();
            return;
        }
        Pan.X += point.X * (Zoom.ScaleX - scale);
        Pan.Y += point.Y * (Zoom.ScaleY - scale);
        Zoom.ScaleX = Zoom.ScaleY = scale;
    }

    private void StartDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            if (Zoom.ScaleX > 1) ResetZoom();
            else ZoomTo(2.5, e.GetPosition(Photo));
            return;
        }
        if (Zoom.ScaleX <= 1) return;
        dragFrom = e.GetPosition(Stage);
        Stage.CaptureMouse();
        Cursor = Cursors.SizeAll;
    }

    private void Drag(object sender, MouseEventArgs e)
    {
        if (dragFrom is not { } from) return;
        var now = e.GetPosition(Stage);
        Pan.X += now.X - from.X;
        Pan.Y += now.Y - from.Y;
        dragFrom = now;
    }

    private void EndDrag()
    {
        if (dragFrom is null) return;
        dragFrom = null;
        Stage.ReleaseMouseCapture();
        Cursor = null;
    }
}
