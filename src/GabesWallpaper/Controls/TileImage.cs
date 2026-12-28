using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GabesWallpaper.Controls;

// Decodes in the background at the size it's shown and drops the bitmap when scrolled away.
public sealed class TileImage : FrameworkElement
{
    public static readonly DependencyProperty PathProperty = DependencyProperty.Register(
        nameof(Path), typeof(string), typeof(TileImage), new PropertyMetadata(null, (d, _) => ((TileImage)d).Reload()));

    public static readonly DependencyProperty RadiusProperty = DependencyProperty.Register(
        nameof(Radius), typeof(double), typeof(TileImage), new FrameworkPropertyMetadata(10.0, FrameworkPropertyMetadataOptions.AffectsRender));

    // preview frames, shown instead of the file
    public static readonly DependencyProperty LiveProperty = DependencyProperty.Register(
        nameof(Live), typeof(ImageSource), typeof(TileImage), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Brush Empty = MakeEmptyBrush();
    private BitmapSource? _picture;
    private int _loadedWidth;
    private int _request;

    public TileImage()
    {
        Loaded += (_, _) => Reload();
        Unloaded += (_, _) =>
        {
            _request++;
            _picture = null;
            _loadedWidth = 0;
        };
        SizeChanged += (_, _) =>
        {
            if (PixelWidth > _loadedWidth * 1.15)
            {
                Reload();
            }
        };
    }

    public string? Path
    {
        get => (string?)GetValue(PathProperty);
        set => SetValue(PathProperty, value);
    }

    public double Radius
    {
        get => (double)GetValue(RadiusProperty);
        set => SetValue(RadiusProperty, value);
    }

    public ImageSource? Live
    {
        get => (ImageSource?)GetValue(LiveProperty);
        set => SetValue(LiveProperty, value);
    }

    public int PixelWidth => (int)Math.Ceiling(ActualWidth * VisualTreeHelper.GetDpi(this).DpiScaleX);
    public int PixelHeight => (int)Math.Ceiling(ActualHeight * VisualTreeHelper.GetDpi(this).DpiScaleY);

    protected override void OnRender(DrawingContext context)
    {
        var area = new Rect(RenderSize);
        context.DrawRoundedRectangle(Empty, null, area, Radius, Radius);
        if ((Live ?? _picture) is { } picture)
        {
            var brush = new ImageBrush(picture) { Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(brush, Live is null ? BitmapScalingMode.HighQuality : BitmapScalingMode.Linear);
            context.DrawRoundedRectangle(brush, null, area, Radius, Radius);
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);

    private async void Reload()
    {
        var request = ++_request;
        var path = Path;
        var width = PixelWidth;
        if (path is null || width == 0 || !IsLoaded)
        {
            if (path is null)
            {
                _picture = null;
                InvalidateVisual();
            }

            return;
        }

        var picture = await Task.Run(() => Decode(path, width));
        if (request == _request)
        {
            _picture = picture;
            _loadedWidth = width;
            InvalidateVisual();
        }
    }

    private static BitmapImage? Decode(string path, int width)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var memory = new MemoryStream();
            file.CopyTo(memory);
            memory.Position = 0;

            var picture = new BitmapImage();
            picture.BeginInit();
            picture.CacheOption = BitmapCacheOption.OnLoad;
            picture.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            picture.DecodePixelWidth = Math.Min(width, 960);
            picture.StreamSource = memory;
            picture.EndInit();
            picture.Freeze();
            return picture;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException)
        {
            return null;
        }
    }

    private static SolidColorBrush MakeEmptyBrush()
    {
        var brush = new SolidColorBrush(Color.FromRgb(0x1D, 0x22, 0x26));
        brush.Freeze();
        return brush;
    }
}

public static class Drop
{
    public static readonly DependencyProperty IsOverProperty = DependencyProperty.RegisterAttached("IsOver", typeof(bool), typeof(Drop), new PropertyMetadata(false));

    public static bool GetIsOver(DependencyObject target) => (bool)target.GetValue(IsOverProperty);

    public static void SetIsOver(DependencyObject target, bool value) => target.SetValue(IsOverProperty, value);
}
