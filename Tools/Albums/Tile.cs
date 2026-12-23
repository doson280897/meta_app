using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MetaApp.Core;
using static MetaApp.Core.Texts;

namespace MetaApp.Tools.Albums;

/// <param name="Page">The page the picture was found on.</param>
/// <param name="Badge">Gives the text for the corner, or an empty text. Asked again when a download changes.</param>
public sealed record TileItem(string Title, Uri? Picture, Uri Page, bool ShowTitle, Action Open)
{
    public const string NotDownloaded = "Not downloaded", Downloaded = "Downloaded";
    public Uri? Album { get; init; }
    /// <summary>The image itself, used for a sharper picture when the thumbnail is too small.</summary>
    public WebImage? Image { get; init; }
    public Func<string>? Badge { get; init; }
    /// <summary>Gives the download state shown under the title.</summary>
    public Func<string>? State { get; init; }
    /// <summary>Height of the picture for a width of 1.</summary>
    public double Shape { get; init; } = 0.78;
    /// <summary>A second line under the title.</summary>
    public string Detail { get; init; } = "";
    /// <summary>The title before it was made short, for the tip.</summary>
    public string FullTitle { get => field.Length > 0 ? field : Title; init; } = "";
    public AlbumLayout Layout { get; init; }
    /// <summary>Gives the text before the state in the details layout.</summary>
    public Func<string>? Info { get; init; }
    /// <summary>Called when the user points at the tile, before opening it.</summary>
    public Action? Prepare { get; init; }
    public bool Pinned { get; init; }
    /// <summary>Shows a pin button.</summary>
    public Action? TogglePin { get; init; }
    /// <summary>Shows a button for the status and removal.</summary>
    public Action? Remove { get; init; }
}

/// <summary>One row of the grid. Rows are created only while visible, so long albums stay fast.</summary>
public sealed class TileRow : UniformGrid
{
    public static readonly DependencyProperty ItemsProperty = DependencyProperty.Register(nameof(Items),
        typeof(object), typeof(TileRow), new PropertyMetadata(null, (row, e) => ((TileRow)row).Fill(e.NewValue as TileItem?[])));

    public TileRow() => Rows = 1;

    /// <summary>An array of <see cref="TileItem"/> with one entry per column. Empty places are null.</summary>
    public object? Items { get => GetValue(ItemsProperty); set => SetValue(ItemsProperty, value); }

    private void Fill(TileItem?[]? items)
    {
        Children.Clear();
        foreach (var item in items ?? []) Children.Add(item is null ? new Border() : new Tile(item));
    }
}

/// <summary>A clickable picture that loads when it scrolls into view.</summary>
public sealed class Tile : Button
{
    private readonly TileItem item;
    private readonly Border frame = new() { CornerRadius = new CornerRadius(10) };
    private readonly TextBlock stateText = new() { Margin = new Thickness(4, 3, 4, 0), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock badgeText = new() { FontSize = 11, FontWeight = FontWeights.SemiBold };
    private readonly Border badge = new()
    {
        CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 2, 8, 3), Margin = new Thickness(8),
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
        Visibility = Visibility.Collapsed,
    };
    private CancellationTokenSource? loading;

    public Tile(TileItem item)
    {
        this.item = item;
        SetResourceReference(StyleProperty, item.Layout == AlbumLayout.Details ? "TileLine" : item.Layout == AlbumLayout.Cards && item.ShowTitle ? "TileCard" : "TileButton");
        frame.SetResourceReference(Border.BackgroundProperty, "AccentSoftBrush");
        var content = new StackPanel();
        var picture = new Grid();
        picture.Children.Add(frame);
        badge.Child = badgeText;
        picture.Children.Add(badge);
        content.Children.Add(picture);
        if (item.ShowTitle && item.Layout == AlbumLayout.Cards)
        {
            var title = new TextBlock
            {
                Text = item.Title, FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(4, 9, 4, 0),
                MaxHeight = item.Detail.Length > 0 ? 19 : 36, LineHeight = 17.5,
                TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis,
            };
            content.Children.Add(title);
            if (item.State is not null)
            {
                stateText.SetResourceReference(StyleProperty, "Muted");
                stateText.FontSize = 12;
                stateText.TextWrapping = TextWrapping.NoWrap;
                content.Children.Add(stateText);
            }
        }
        if (item.Layout == AlbumLayout.Grid && item.ShowTitle) picture.Children.Add(Caption());
        Content = content;
        ToolTip = item.FullTitle;
        AutomationProperties.SetName(this, item.Title);
        SizeChanged += (_, e) => { if (e.WidthChanged && item.Layout != AlbumLayout.Details) frame.Height = Math.Round(frame.ActualWidth * item.Shape); };
        Click += (_, _) => item.Open();
        if (item.Detail.Length > 0) ToolTip = item.Detail == item.FullTitle ? item.FullTitle : $"{item.FullTitle}\n{item.Detail}";
        if (item.Detail.Length > 0 && item.Layout == AlbumLayout.Cards)
        {
            var detail = new TextBlock { Text = item.Detail, Margin = new Thickness(4, 1, 4, 0), TextTrimming = TextTrimming.CharacterEllipsis };
            detail.SetResourceReference(StyleProperty, "Muted");
            detail.FontSize = 12;
            detail.TextWrapping = TextWrapping.NoWrap;
            content.Children.Add(detail);
        }
        var tools = new StackPanel
        {
            Orientation = Orientation.Horizontal, Margin = new Thickness(6),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
        };
        if (item.TogglePin is { } pin) tools.Children.Add(SmallButton(item.Pinned ? "\uE77A" : "\uE718", item.Pinned ? T("Unpin") : T("Pin"), pin));
        if (item.Remove is { } remove) tools.Children.Add(SmallButton("\uE712", T("Status and remove"), remove));
        if (item.Layout == AlbumLayout.Details)
        {
            content.Children.Clear();
            picture.Children.Remove(badge);
            Content = Line(picture, tools);
        }
        else picture.Children.Add(tools);
        if (item.Prepare is { } prepare)
        {
            // Wait a moment, so moving across the grid doesn't load every album.
            var pause = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
            pause.Tick += (_, _) =>
            {
                pause.Stop();
                prepare();
            };
            MouseEnter += (_, _) => pause.Start();
            MouseLeave += (_, _) => pause.Stop();
            GotKeyboardFocus += (_, _) => pause.Start();
            LostKeyboardFocus += (_, _) => pause.Stop();
            Unloaded += (_, _) => pause.Stop();
        }
        MouseEnter += (_, _) => Zoom(1.05);
        MouseLeave += (_, _) => Zoom(1);
        Loaded += async (_, _) =>
        {
            AlbumLibrary.AlbumChanged += UpdateBadge;
            AlbumLibrary.SourcesChanged += UpdateSource;
            UpdateBadge(item.Album);
            await LoadPicture();
        };
        Unloaded += (_, _) =>
        {
            AlbumLibrary.AlbumChanged -= UpdateBadge;
            AlbumLibrary.SourcesChanged -= UpdateSource;
            loading?.Cancel();
        };
    }

    /// <summary>The title on the cover, for the grid.</summary>
    private Border Caption() => new()
    {
        VerticalAlignment = VerticalAlignment.Bottom, CornerRadius = new CornerRadius(0, 0, 10, 10), Padding = new Thickness(8, 16, 8, 6),
        Background = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Color.FromArgb(0xC8, 0, 0, 0), 90),
        Child = new TextBlock
        {
            Text = item.Title, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis,
        },
    };

    /// <summary>One line of the details layout: picture, title, label, information, state and tools.</summary>
    private DockPanel Line(Grid picture, StackPanel tools)
    {
        (frame.Width, frame.Height, frame.CornerRadius) = (68, 46, new CornerRadius(6));
        TextBlock Text(string text, double width = double.NaN)
        {
            var block = new TextBlock { Text = text, Width = width, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            block.SetResourceReference(StyleProperty, "Muted");
            block.FontSize = 12.5;
            block.TextWrapping = TextWrapping.NoWrap;
            return block;
        }
        var line = new DockPanel();
        void Right(FrameworkElement part)
        {
            DockPanel.SetDock(part, Dock.Right);
            line.Children.Add(part);
        }
        line.Children.Add(picture);
        tools.VerticalAlignment = VerticalAlignment.Center;
        if (tools.Children.Count > 0) Right(tools);
        if (item.State is not null)
        {
            stateText.SetResourceReference(StyleProperty, "Muted");
            (stateText.FontSize, stateText.Width, stateText.TextWrapping) = (12.5, 118, TextWrapping.NoWrap);
            (stateText.VerticalAlignment, stateText.Margin) = (VerticalAlignment.Center, new Thickness(8, 0, 0, 0));
            Right(stateText);
        }
        if (item.Info is { } info) Right(Text(info(), 84));
        badge.VerticalAlignment = VerticalAlignment.Center;
        Right(badge);
        var words = new StackPanel { Margin = new Thickness(14, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(new TextBlock { Text = item.Title, FontSize = 13.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        if (item.Detail.Length > 0) words.Children.Add(Text(item.Detail));
        line.Children.Add(words);
        return line;
    }

    /// <summary>Moves the cover slightly closer while the user points at it.</summary>
    private void Zoom(double size)
    {
        if (!item.ShowTitle || !SystemParameters.ClientAreaAnimation || frame.Background is not ImageBrush { RelativeTransform: ScaleTransform scale }) return;
        var move = new DoubleAnimation(size, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, move);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, move);
    }

    private Button SmallButton(string symbol, string name, Action action)
    {
        var button = new Button { Content = symbol, ToolTip = name, Margin = new Thickness(4, 0, 0, 0) };
        button.SetResourceReference(StyleProperty, "TileTool");
        AutomationProperties.SetName(button, $"{name} {item.Title}");
        button.Click += (_, e) =>
        {
            e.Handled = true; // Don't open the tile as well.
            action();
        };
        return button;
    }

    private void UpdateSource() => UpdateBadge(null);

    private void UpdateBadge(Uri? album)
    {
        if (album != item.Album) return;
        badgeText.Text = item.Badge?.Invoke() ?? "";
        // The grid has no line for the state, so the label shows it.
        if (item.Layout == AlbumLayout.Grid && item.Album is not null && badgeText.Text.Length == 0 && item.State?.Invoke() is { } now && now != TileItem.NotDownloaded)
            badgeText.Text = now == TileItem.Downloaded ? "✓" : T(now);
        badge.Visibility = badgeText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        badge.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        badgeText.SetResourceReference(TextBlock.ForegroundProperty, "OnAccentBrush");
        var state = item.State?.Invoke() ?? "";
        var saved = state == TileItem.Downloaded;
        stateText.Inlines.Clear();
        if (saved) stateText.Inlines.Add(new Run("\uE73E  ") { FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 10 });
        stateText.Inlines.Add(new Run(T(state)));
        stateText.SetResourceReference(TextBlock.ForegroundProperty, saved ? "AccentBrush" : "MutedBrush");
        AutomationProperties.SetHelpText(this, $"{badgeText.Text} {T(state)}".Trim());
    }

    private async Task LoadPicture()
    {
        if (frame.Background is ImageBrush && !LooksBlurred()) return;
        if (item.Picture is null)
        {
            ShowSymbol(item.Album is null && !item.ShowTitle ? "\uE768" : "\uE8B7"); // Play or folder
            return;
        }
        loading?.Cancel();
        loading = new CancellationTokenSource();
        var token = loading.Token;
        try
        {
            var picture = await WebGallery.ThumbnailAsync(item.Picture, item.Page, token);
            if (token.IsCancellationRequested) return;
            ShowPicture(picture);
            if (SystemParameters.ClientAreaAnimation)
                frame.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
        }
        catch (OperationCanceledException) { return; }
        catch (GalleryException e)
        {
            if (await Sharpen(token) || token.IsCancellationRequested) return;
            ShowSymbol("\uE7BA"); // Warning
            ToolTip = $"{item.FullTitle}\n{e.Message}";
            return;
        }
        if (LooksBlurred()) await Sharpen(token);
    }

    private void ShowPicture(BitmapSource picture)
    {
        var brush = new ImageBrush(picture) { Stretch = Stretch.UniformToFill, RelativeTransform = new ScaleTransform(1, 1, 0.5, 0.5) };
        // Portraits usually matter most near the top.
        if (picture.PixelHeight > picture.PixelWidth) brush.AlignmentY = AlignmentY.Top;
        RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality);
        frame.Background = brush;
    }

    /// <summary>Whether the picture has clearly fewer pixels than the tile shows.</summary>
    private bool LooksBlurred()
    {
        if (frame.Background is not ImageBrush { ImageSource: BitmapSource picture }) return false;
        var scale = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        return Math.Max(frame.ActualWidth * scale / picture.PixelWidth, frame.ActualHeight * scale / picture.PixelHeight) > 1.15;
    }

    /// <summary>Replaces the thumbnail with a picture made from the full image.</summary>
    private async Task<bool> Sharpen(CancellationToken token)
    {
        if (item.Image is not { } image || (image.ViewPage is null && image.Sources[0] == image.Thumbnail)) return false;
        try
        {
            var picture = await WebGallery.SharpPreviewAsync(image, item.Page, token);
            if (token.IsCancellationRequested) return false;
            if (frame.Background is ImageBrush { ImageSource: BitmapSource now } && now.PixelWidth >= picture.PixelWidth) return true;
            ShowPicture(picture);
            return true;
        }
        catch (Exception e) when (e is GalleryException or OperationCanceledException) { return false; } // Keep the thumbnail.
    }

    private void ShowSymbol(string symbol)
    {
        var glyph = new TextBlock { Text = symbol, FontSize = 26 };
        glyph.SetResourceReference(StyleProperty, "Glyph");
        frame.Child = glyph;
    }
}
