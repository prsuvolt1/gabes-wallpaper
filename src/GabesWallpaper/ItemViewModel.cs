using System.Windows.Threading;
using GabesWallpaper.Core;

namespace GabesWallpaper;

public sealed record Choice<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

public sealed class ItemViewModel : ViewModel
{
    private readonly MainViewModel _owner;
    private readonly DispatcherTimer _save;
    private WallpaperItem _item;
    private bool _isActive;

    public ItemViewModel(MainViewModel owner, WallpaperItem item)
    {
        _owner = owner;
        _item = item;

        // sliders fire constantly, wait for them to settle
        _save = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(120) };
        _save.Tick += (_, _) => SaveNow();
    }

    public WallpaperItem Item => _item;
    public string Id => _item.Id;
    public string Name => _item.Name;
    public WallpaperKind Kind => _item.Kind;
    public string? FolderId => _item.FolderId;
    public string ThumbnailPath => _owner.Library.Paths.Thumbnail(_item);
    public string EntryPath => _owner.Library.Paths.EntryFile(_item);

    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (Set(ref _isActive, value))
            {
                Raise(nameof(AccessibleName));
            }
        }
    }

    public string KindLabel => Kind switch
    {
        WallpaperKind.Image => "Image",
        WallpaperKind.Gif => "GIF",
        WallpaperKind.Video => "Video",
        _ => "Web page",
    };

    public string KindGlyph => Kind switch
    {
        WallpaperKind.Image => "\uE8B9",
        WallpaperKind.Gif => "\uE8B2",
        WallpaperKind.Video => "\uE714",
        _ => "\uE774",
    };

    public string Meta => _item.DurationSeconds >= 1 ? $"{KindLabel}, {Duration}" : KindLabel;

    public string Details
    {
        get
        {
            var parts = new List<string> { KindLabel };
            if (_item.Width > 0)
            {
                parts.Add($"{_item.Width}x{_item.Height}");
            }

            if (_item.DurationSeconds >= 1)
            {
                parts.Add(Duration);
            }

            parts.Add(ImportService.FormatBytes(_item.SizeBytes));
            return string.Join(", ", parts);
        }
    }

    public string AccessibleName => $"{Name}, {KindLabel}{(IsActive ? ", active wallpaper" : "")}";

    private string Duration => TimeSpan.FromSeconds(Math.Round(_item.DurationSeconds)) is var time && time.TotalHours >= 1
        ? time.ToString(@"h\:mm\:ss", System.Globalization.CultureInfo.InvariantCulture)
        : time.ToString(@"m\:ss", System.Globalization.CultureInfo.InvariantCulture);

    public bool HasSound => Kind is WallpaperKind.Video or WallpaperKind.Html;
    public bool HasSpeed => Kind is WallpaperKind.Video or WallpaperKind.Gif;
    public bool HasFrameRate => Kind != WallpaperKind.Image;
    public bool HasFit => Kind != WallpaperKind.Html;
    public bool IsWeb => Kind == WallpaperKind.Html;

    public static IReadOnlyList<Choice<FitMode>> FitChoices { get; } =
        [new(FitMode.Fill, "Fill"), new(FitMode.Fit, "Fit"), new(FitMode.Stretch, "Stretch"), new(FitMode.Center, "Center")];

    private static readonly int[] StandardCaps = [0, 15, 24, 30, 60, 120];

    public IReadOnlyList<Choice<int>> FrameRateChoices =>
        [.. StandardCaps.Append(FrameRateCap).Distinct().Order().Select(f => new Choice<int>(f, f == 0 ? "No cap" : $"{f} fps"))];

    public FitMode Fit { get => Settings.Fit; set => Change(Settings with { Fit = value }); }

    public double Volume
    {
        get => Settings.Volume;
        set
        {
            var volume = (int)Math.Round(value);
            if (volume != Settings.Volume)
            {
                // turning the volume up means you want to hear it
                Change(Settings with { Volume = volume, Muted = Settings.Muted && volume <= Settings.Volume });
            }
        }
    }

    public bool SoundOn { get => !Settings.Muted; set => Change(Settings with { Muted = !value }); }
    public string VolumeText => Settings.Muted ? "Muted" : $"{Settings.Volume}%";

    public double Speed { get => Settings.Speed; set => Change(Settings with { Speed = Math.Round(value * 20) / 20 }); }
    public string SpeedText => $"{Settings.Speed:0.##}x";

    public int FrameRateCap { get => Settings.FrameRateCap; set => Change(Settings with { FrameRateCap = value }); }
    public bool MouseInput { get => Settings.MouseInput; set => Change(Settings with { MouseInput = value }); }
    public bool AllowNetwork { get => Settings.AllowNetwork; set => Change(Settings with { AllowNetwork = value }); }

    public Choice<string?>? Folder
    {
        get => _owner.FolderChoices.FirstOrDefault(f => f.Value == FolderId);
        set
        {
            if (value is not null && value.Value != FolderId)
            {
                _owner.Move(this, value.Value);
            }
        }
    }

    private WallpaperSettings Settings => _item.Settings;

    public void Replace(WallpaperItem item)
    {
        if (item != _item && !_save.IsEnabled)
        {
            _item = item;
            Raise("");
        }
    }

    public void FoldersChanged() => Raise(nameof(Folder));

    public void SaveNow()
    {
        if (!_save.IsEnabled)
        {
            return;
        }

        _save.Stop();
        _owner.SaveSettings(this, Settings);
    }

    private void Change(WallpaperSettings settings)
    {
        if (settings == Settings)
        {
            return;
        }

        _item = _item with { Settings = settings.Normalized() };
        Raise(nameof(Fit), nameof(Volume), nameof(SoundOn), nameof(VolumeText), nameof(Speed), nameof(SpeedText),
            nameof(FrameRateCap), nameof(MouseInput), nameof(AllowNetwork));
        _save.Stop();
        _save.Start();
    }
}
