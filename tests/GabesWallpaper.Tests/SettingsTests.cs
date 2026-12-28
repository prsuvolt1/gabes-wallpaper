using GabesWallpaper.Core;

namespace GabesWallpaper.Tests;

public sealed class SettingsTests : TestFolder
{
    [Fact]
    public void Defaults_pause_for_everything_except_battery()
    {
        var settings = new SettingsService(Paths).Load();
        Assert.True(settings is
        {
            PauseOnFullscreen: true, PauseOnMaximized: true, PauseOnLock: true, PauseOnDisplayOff: true, PauseOnBattery: false,
            ShuffleEnabled: false, ActiveId: null,
        });
    }

    [Fact]
    public void Settings_are_saved_and_forced_into_range()
    {
        new SettingsService(Paths).Update(s => s with { ActiveId = "abc", DefaultVolume = -5, ShuffleMinutes = 0, PauseOnBattery = true });
        var loaded = new SettingsService(Paths).Load();
        Assert.Equal(("abc", 0, 1, true), (loaded.ActiveId, loaded.DefaultVolume, loaded.ShuffleMinutes, loaded.PauseOnBattery));
    }

    [Fact]
    public void Unknown_and_missing_values_do_not_stop_the_file_loading()
    {
        Directory.CreateDirectory(Paths.Root);
        File.WriteAllText(Paths.SettingsFile, """{ "pauseOnLock": false, "fromTheFuture": 1, }""");
        var settings = new SettingsService(Paths).Load();
        Assert.False(settings.PauseOnLock);
        Assert.True(settings.PauseOnFullscreen);
    }

    [Fact]
    public void Damaged_settings_go_back_to_defaults()
    {
        Directory.CreateDirectory(Paths.Root);
        File.WriteAllText(Paths.SettingsFile, "\0\0\0\0");
        Assert.Equal(new AppSettings(), new SettingsService(Paths).Load());
    }

    [Fact]
    public void Links_start_with_the_three_sites_and_can_be_added_and_removed()
    {
        var links = new LinksService(Paths);
        links.EnsureFile();
        Assert.True(File.Exists(Paths.LinksFile));
        Assert.Equal(["Pexels", "Pixabay", "Wikimedia Commons"], links.Load().Select(l => l.Name));
        Assert.All(links.Load(), l => Assert.NotEmpty(l.Note));

        links.Add("", "example.com/walls", " mine ");
        var added = links.Load()[^1];
        Assert.Equal(("example.com", "https://example.com/walls", "mine"), (added.Name, added.Url, added.Note));
        Assert.Throws<UserFacingException>(() => links.Add("Again", "https://example.com/walls", ""));

        links.Remove(added);
        Assert.Equal(3, links.Load().Count);
    }

    [Theory]
    [InlineData("file:///C:/Windows/System32/calc.exe")]
    [InlineData("javascript:alert(1)")]
    [InlineData("ms-settings:about")]
    [InlineData("https://user:pass@example.com")]
    [InlineData(@"C:\tool.exe")]
    [InlineData("nonsense")]
    [InlineData("")]
    public void Only_web_addresses_are_accepted_as_links(string url) =>
        Assert.Throws<UserFacingException>(() => LinksService.NormalizeUrl(url));

    [Fact]
    public void A_bad_hand_edit_hides_one_link_and_keeps_the_rest()
    {
        Directory.CreateDirectory(Paths.Root);
        File.WriteAllText(Paths.LinksFile, """
            { // comments are fine
              "links": [ { "name": "Bad", "url": "file:///C:/x.exe" }, { "name": "Good", "url": "https://example.org/" }, ] }
            """);
        Assert.Equal(["Good"], new LinksService(Paths).Load().Select(l => l.Name));
    }
}
