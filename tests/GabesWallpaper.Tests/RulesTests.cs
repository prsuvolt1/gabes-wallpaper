using GabesWallpaper.Core;

namespace GabesWallpaper.Tests;

public sealed class RulesTests
{
    private static readonly PixelRect Monitor = new(0, 0, 1920, 1080);
    private static readonly PixelRect Work = new(0, 0, 1920, 1032);

    [Theory]
    [InlineData("neon_city-loop.mp4", "neon city loop")]
    [InlineData("___.mp4", "Wallpaper")]
    public void Names_are_suggested_from_the_file(string file, string expected) => Assert.Equal(expected, NameRules.Suggest(file));

    [Fact]
    public void Names_are_cleaned_and_kept_short()
    {
        Assert.Equal("a b", NameRules.Clean(" a\r\n\t b\u202E\0 "));
        Assert.Equal("Зима ❄️ 冬", NameRules.Clean("Зима ❄️ 冬"));
        Assert.True(NameRules.Clean(new string('x', 500)).Length <= NameRules.MaxLength);
        Assert.False(char.IsHighSurrogate(NameRules.Clean(new string('x', NameRules.MaxLength - 1) + "😀")[^1]));
        var longName = new string('x', NameRules.MaxLength);
        Assert.Equal(NameRules.MaxLength, NameRules.MakeUnique(longName, [longName]).Length);
        Assert.Equal("wallpaper", NameRules.DirectorySlug("冬"));
        Assert.Equal("cafe-night", NameRules.DirectorySlug("Café: Night!"));
    }

    [Fact]
    public void Every_pause_reason_follows_its_own_switch()
    {
        var everything = new SystemState(true, true, true, true, true, true);
        var allOn = new AppSettings { PauseOnBattery = true };
        Assert.Equal((PauseReasons)63, PauseRules.Evaluate(everything, allOn));

        var allOff = new AppSettings { PauseOnFullscreen = false, PauseOnMaximized = false, PauseOnLock = false, PauseOnDisplayOff = false };
        Assert.Equal(PauseReasons.User, PauseRules.Evaluate(everything, allOff));
        Assert.Equal(PauseReasons.None, PauseRules.Evaluate(new SystemState(false, false, false, false, false, OnBattery: true), new AppSettings()));
    }

    [Fact]
    public void Only_windows_that_hide_this_monitor_count_as_cover()
    {
        (bool, bool) Cover(params WindowInfo[] windows) => PauseRules.FindCover(windows, Monitor, Work);

        Assert.Equal((false, false), Cover());
        Assert.Equal((true, false), Cover(new WindowInfo(Monitor, false, false)));
        Assert.Equal((false, true), Cover(new WindowInfo(Work, true, false)));
        Assert.Equal((false, true), Cover(new WindowInfo(Monitor, true, false)));

        // big but not covering, an overlay, fullscreen on the other monitor
        Assert.Equal((false, false), Cover(new WindowInfo(new PixelRect(0, 0, 1900, 1032), false, false)));
        Assert.Equal((false, false), Cover(new WindowInfo(Monitor, false, IsOverlay: true)));
        Assert.Equal((false, false), Cover(new WindowInfo(new PixelRect(1920, 0, 3840, 1200), true, false)));
    }

    [Fact]
    public void Next_goes_through_the_library_in_order_and_wraps()
    {
        var library = Library(3);
        var order = Rotation.DisplayOrder(library.Items).Select(i => i.Id).ToList();
        var settings = new AppSettings { ActiveId = order[0] };
        Assert.Equal(order[1], Rotation.Next(library, settings, new Random(1))!.Id);
        Assert.Equal(order[0], Rotation.Next(library, settings with { ActiveId = order[2] }, new Random(1))!.Id);
        Assert.Null(Rotation.Next(new LibraryData(), settings, new Random(1)));
    }

    [Fact]
    public void Shuffle_stays_in_its_folder_and_never_repeats_the_current_item()
    {
        var library = Library(6, folderItems: 3);
        var inFolder = library.Items.Where(i => i.FolderId == "f").Select(i => i.Id).ToHashSet();
        var settings = new AppSettings { ShuffleEnabled = true, ShuffleFolderId = "f", ActiveId = inFolder.First() };
        var random = new Random(5);
        for (var i = 0; i < 50; i++)
        {
            var next = Rotation.Next(library, settings, random)!;
            Assert.Contains(next.Id, inFolder);
            Assert.NotEqual(settings.ActiveId, next.Id);
        }

        // deleted folder = whole library
        Assert.Equal(6, Rotation.Scope(library, settings with { ShuffleFolderId = "gone" }).Count);
    }

    [Theory]
    [InlineData("https://example.com/a", true)]
    [InlineData("https://8.8.8.8/", true)]
    [InlineData("http://localhost:3000/", false)]
    [InlineData("http://127.0.0.1/", false)]
    [InlineData("http://2130706433/", false)]
    [InlineData("http://192.168.1.1/", false)]
    [InlineData("http://172.20.0.5/", false)]
    [InlineData("http://10.0.0.1/", false)]
    [InlineData("http://169.254.169.254/", false)]
    [InlineData("http://[::1]/", false)]
    [InlineData("http://[::ffff:192.168.0.1]/", false)]
    [InlineData("http://[fe80::1]/", false)]
    [InlineData("http://router/", false)]
    [InlineData("http://printer.local/", false)]
    public void Pages_allowed_online_still_cannot_reach_the_local_network(string url, bool allowed) =>
        Assert.Equal(allowed, WebAddresses.IsPublic(new Uri(url)));

    [Fact]
    public void Messages_survive_a_round_trip_and_nonsense_is_ignored()
    {
        var message = new PlayerMessage
        {
            Verb = PlayerVerb.Load, Id = "x", Kind = WallpaperKind.Html, Content = @"C:\a b", Entry = "é.html", Settings = new WallpaperSettings { Speed = 1.5 },
        };
        Assert.Equal(message, MessageJson.ReadPlayer(MessageJson.Write(message)));
        Assert.DoesNotContain('\n', MessageJson.Write(message));

        // default values like Muted=false still have to be sent
        var unmute = new PlayerMessage { Verb = PlayerVerb.Settings, Settings = new WallpaperSettings { Muted = false, Volume = 0 } };
        Assert.Equal(unmute, MessageJson.ReadPlayer(MessageJson.Write(unmute)));
        Assert.Null(MessageJson.ReadControl("nonsense"));
    }

    private static LibraryData Library(int count, int folderItems = 0) => new()
    {
        Folders = [new LibraryFolder { Id = "f", Name = "Folder" }],
        Items = [.. Enumerable.Range(0, count).Select(i => new WallpaperItem
        {
            Id = $"i{i}", Name = $"Item {i}", Kind = WallpaperKind.Image, Directory = $"d{i}", Entry = "a.png",
            FolderId = i < folderItems ? "f" : null, AddedAt = DateTimeOffset.UnixEpoch.AddDays(i),
        })],
    };
}

public sealed class DesktopLayoutTests
{
    private const nint Progman = 1, Icons = 2, WorkerA = 3, WorkerB = 4;

    [Fact]
    public void Newer_windows_11_uses_progman_with_the_wallpaper_below_the_icons()
    {
        var windows = new Fake { Direct = true, Visible = [Progman], Children = { [(Progman, DesktopLayout.IconViewClass)] = Icons, [(Progman, DesktopLayout.WorkerClass)] = WorkerA } };
        Assert.Equal(new DesktopLayout(DesktopLayoutKind.Raised, Progman, Icons, Icons), DesktopLayout.Detect(windows));

        // either sign is enough
        Assert.Equal(DesktopLayoutKind.Raised, DesktopLayout.Detect(new Fake { Direct = true, Visible = [Progman], Children = { [(Progman, DesktopLayout.IconViewClass)] = Icons } })!.Kind);
        Assert.Equal(DesktopLayoutKind.Raised, DesktopLayout.Detect(windows with { Direct = false })!.Kind);
    }

    [Fact]
    public void Windows_10_uses_the_empty_worker_behind_the_icons()
    {
        var windows = new Fake { Visible = [WorkerA, WorkerB, Progman], Children = { [(WorkerA, DesktopLayout.IconViewClass)] = Icons } };
        Assert.Equal(new DesktopLayout(DesktopLayoutKind.SplitWorkers, WorkerB, Icons, 0), DesktopLayout.Detect(windows));
    }

    [Fact]
    public void Icons_left_in_progman_use_the_worker_behind_it()
    {
        var windows = new Fake { Visible = [WorkerA, Progman, WorkerB], Children = { [(Progman, DesktopLayout.IconViewClass)] = Icons } };
        Assert.Equal(new DesktopLayout(DesktopLayoutKind.WorkerBehindProgman, WorkerB, Icons, 0), DesktopLayout.Detect(windows));
    }

    [Fact]
    public void Nothing_is_guessed_while_explorer_is_starting()
    {
        Assert.Null(DesktopLayout.Detect(new Fake { ProgmanWindow = 0 }));
        Assert.Null(DesktopLayout.Detect(new Fake { Visible = [Progman] }));
        Assert.Null(DesktopLayout.Detect(new Fake { Visible = [Progman], Children = { [(Progman, DesktopLayout.IconViewClass)] = Icons } }));
    }

    private sealed record Fake : IDesktopWindows
    {
        public nint ProgmanWindow { get; init; } = DesktopLayoutTests.Progman;
        public bool Direct { get; init; }
        public IReadOnlyList<nint> Visible { get; init; } = [];
        public Dictionary<(nint, string), nint> Children { get; init; } = [];

        nint IDesktopWindows.Progman => ProgmanWindow;
        IReadOnlyList<nint> IDesktopWindows.VisibleDesktopWindows => Visible;
        nint IDesktopWindows.FindChild(nint parent, string className) => Children.GetValueOrDefault((parent, className));
        bool IDesktopWindows.IsComposedDirectly(nint window) => Direct;
    }
}
