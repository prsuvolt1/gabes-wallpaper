using System.Collections.ObjectModel;
using System.Reflection;
using GabesWallpaper.Core;
using GabesWallpaper.Engine;

namespace GabesWallpaper;

public sealed partial class MainViewModel
{
    private string _newLinkName = "";
    private string _newLinkUrl = "";
    private string? _linkError;

    public ObservableCollection<WallpaperLink> Links { get; } = [];
    public string NewLinkName { get => _newLinkName; set => Set(ref _newLinkName, value); }

    public string NewLinkUrl
    {
        get => _newLinkUrl;
        set
        {
            if (Set(ref _newLinkUrl, value))
            {
                LinkError = null;
            }
        }
    }

    public string? LinkError
    {
        get => _linkError;
        private set
        {
            Set(ref _linkError, value);
            Raise(nameof(HasLinkError));
        }
    }

    public bool HasLinkError => _linkError is not null;

    private void ReloadLinks()
    {
        Links.Clear();
        foreach (var link in _linksStore.Load())
        {
            Links.Add(link);
        }
    }

    private void OpenLink(WallpaperLink? link)
    {
        if (link is not null)
        {
            // links.json is editable and ShellExecute would happily run an exe
            Guard(() => Shell(LinksService.NormalizeUrl(link.Url)));
        }
    }

    private void AddLink()
    {
        try
        {
            _linksStore.Add(NewLinkName, NewLinkUrl, "Check this site's licence before you use its files.");
            NewLinkName = NewLinkUrl = "";
            ReloadLinks();
        }
        catch (UserFacingException e)
        {
            LinkError = e.Message;
        }
    }

    private async Task RemoveLinkAsync(WallpaperLink? link)
    {
        if (link is not null && await AskAsync(new DialogViewModel
        {
            Title = $"Remove the link to {link.Name}?", Text = "You can add it again later.", Confirm = "Remove", IsDanger = true,
        }))
        {
            Guard(() => _linksStore.Remove(link));
            ReloadLinks();
        }
    }

    public bool StartWithWindows
    {
        get => Autostart.IsEnabled;
        set
        {
            try
            {
                Autostart.Set(value);
            }
            catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
            {
                Log.Error("Start with Windows couldn't be changed", e);
                Tell("That didn't work", "Windows didn't allow the startup setting to be changed.");
            }

            Raise(nameof(StartWithWindows));
        }
    }

    public bool PauseOnFullscreen { get => _settings.PauseOnFullscreen; set => SaveSetting(s => s with { PauseOnFullscreen = value }); }
    public bool PauseOnMaximized { get => _settings.PauseOnMaximized; set => SaveSetting(s => s with { PauseOnMaximized = value }); }
    public bool PauseOnLock { get => _settings.PauseOnLock; set => SaveSetting(s => s with { PauseOnLock = value }); }
    public bool PauseOnDisplayOff { get => _settings.PauseOnDisplayOff; set => SaveSetting(s => s with { PauseOnDisplayOff = value }); }
    public bool PauseOnBattery { get => _settings.PauseOnBattery; set => SaveSetting(s => s with { PauseOnBattery = value }); }

    public double DefaultVolume
    {
        get => _settings.DefaultVolume;
        set
        {
            var volume = (int)Math.Round(value);
            if (volume != _settings.DefaultVolume)
            {
                SaveSetting(s => s with { DefaultVolume = volume });
            }
        }
    }

    public string DefaultVolumeText => $"{_settings.DefaultVolume}%";

    public bool ShuffleEnabled { get => _settings.ShuffleEnabled; set => SaveSetting(s => s with { ShuffleEnabled = value }); }

    public IReadOnlyList<Choice<string?>> ShuffleFolders => [new(null, "Whole library"), .. FolderChoices.Skip(1)];

    public Choice<string?>? ShuffleFolder
    {
        get => ShuffleFolders.FirstOrDefault(f => f.Value == _settings.ShuffleFolderId) ?? ShuffleFolders[0];
        set
        {
            if (value is not null && value.Value != _settings.ShuffleFolderId)
            {
                SaveSetting(s => s with { ShuffleFolderId = value.Value });
            }
        }
    }

    public IReadOnlyList<Choice<int>> ShuffleTimes =>
    [
        .. new[] { 1, 5, 10, 15, 30, 60, 180, 360, 1440 }.Append(_settings.ShuffleMinutes).Distinct().Order().Select(m => new Choice<int>(m, m switch
        {
            1 => "Every minute",
            60 => "Every hour",
            1440 => "Every day",
            _ when m % 60 == 0 => $"Every {m / 60} hours",
            _ => $"Every {m} minutes",
        })),
    ];

    public int ShuffleMinutes { get => _settings.ShuffleMinutes; set => SaveSetting(s => s with { ShuffleMinutes = value }); }

    public string Version => $"Version {Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)}";
    public string LibraryPath => Library.Paths.Library;

    private void SaveSetting(Func<AppSettings, AppSettings> change)
    {
        Guard(() =>
        {
            _settings = _settingsStore.Update(change);
            _link.Send(ControlVerb.SettingsChanged);
        });
        RaiseSettings();
    }

    private void RaiseSettings() => Raise(
        nameof(StartWithWindows), nameof(PauseOnFullscreen), nameof(PauseOnMaximized), nameof(PauseOnLock), nameof(PauseOnDisplayOff),
        nameof(PauseOnBattery), nameof(DefaultVolume), nameof(DefaultVolumeText), nameof(ShuffleEnabled), nameof(ShuffleFolder), nameof(ShuffleMinutes));
}
