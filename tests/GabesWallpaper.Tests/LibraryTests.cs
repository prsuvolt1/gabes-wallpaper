using GabesWallpaper.Core;

namespace GabesWallpaper.Tests;

public sealed class LibraryTests : TestFolder
{
    private WallpaperItem Add(string name, string? folder = null)
    {
        var id = Guid.NewGuid().ToString("N")[..12];
        var item = Library.Add(new WallpaperItem
        {
            Id = id, Name = name, Kind = WallpaperKind.Image, Directory = "item-" + id, Entry = "a.png", FolderId = folder, AddedAt = DateTimeOffset.Now,
        });
        Directory.CreateDirectory(Paths.ContentDirectory(item));
        File.WriteAllBytes(Paths.EntryFile(item), Png);
        return item;
    }

    [Fact]
    public void Rename_cleans_the_name_and_avoids_duplicates()
    {
        var a = Add("A");
        var b = Add("B");
        Assert.Equal("A (2)", Library.Rename(b.Id, " a ").Name.Replace("a", "A", StringComparison.Ordinal));
        Assert.Equal("A", Library.Rename(a.Id, "A").Name);
        Assert.Throws<UserFacingException>(() => Library.Rename(a.Id, " \t "));
        Assert.Throws<UserFacingException>(() => Library.Rename("missing", "X"));
    }

    [Fact]
    public void Remove_deletes_only_the_apps_copy()
    {
        var original = Write("original.png", Png);
        var item = Add("A");
        var other = Add("B");
        Library.Remove(item.Id);

        Assert.False(Directory.Exists(Paths.ItemDirectory(item)));
        Assert.True(File.Exists(Paths.EntryFile(other)));
        Assert.True(File.Exists(original));
        Assert.Equal([other.Id], Library.Load().Items.Select(i => i.Id));
    }

    [Fact]
    public void Remove_with_a_file_still_open_is_finished_by_the_next_clean_up()
    {
        var item = Add("A");
        using (new FileStream(Paths.EntryFile(item), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Library.Remove(item.Id);
            Assert.Empty(Library.Load().Items);
        }

        Library.CleanUp();
        Library.Remove(item.Id);
        Assert.DoesNotContain(Directory.GetDirectories(Paths.Library), d => Path.GetFileName(d).StartsWith(".removed", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("..", "a.png")]
    [InlineData(@"..\..\Documents", "a.png")]
    [InlineData("ok", @"..\..\..\a.png")]
    [InlineData("ok", @"C:\Windows\win.ini")]
    [InlineData(@"C:\Windows", "win.ini")]
    [InlineData("", "a.png")]
    public void An_edited_library_file_cannot_point_outside_the_library(string directory, string entry)
    {
        var outside = Write("keep.png", Png);
        Directory.CreateDirectory(Paths.Library);
        File.WriteAllText(Paths.LibraryFile, System.Text.Json.JsonSerializer.Serialize(new
        {
            items = new[] { new { id = "bad", name = "Bad", kind = "Image", directory, entry } },
        }));

        Assert.Empty(Library.Load().Items);
        Library.Remove("bad");
        Assert.True(File.Exists(outside));
    }

    [Fact]
    public void Folders_can_be_made_renamed_and_deleted_without_losing_items()
    {
        var space = Library.CreateFolder("Space");
        Assert.Equal("Space (2)", Library.CreateFolder("Space").Name);
        var item = Add("A", space.Id);
        Library.RenameFolder(space.Id, "Galaxy");
        Assert.Contains(Library.Load().Folders, f => f.Name == "Galaxy");

        Library.DeleteFolder(space.Id);
        Assert.Null(Library.Find(item.Id)!.FolderId);
        Assert.Equal(item.Id, Library.MoveToFolder(item.Id, "missing").Id);
        Assert.Null(Library.Find(item.Id)!.FolderId);
        Assert.Throws<UserFacingException>(() => Library.CreateFolder(" "));
    }

    [Fact]
    public void Settings_are_kept_per_wallpaper_and_forced_into_range()
    {
        var a = Add("A");
        var b = Add("B");
        Library.SaveSettings(a.Id, new WallpaperSettings
        {
            Fit = FitMode.Center, Volume = 400, Muted = false, Speed = double.NaN, FrameRateCap = 1, MouseInput = true, AllowNetwork = true,
        });

        var saved = new LibraryService(Paths).Find(a.Id)!.Settings;
        Assert.Equal(new WallpaperSettings { Fit = FitMode.Center, Volume = 100, Muted = false, Speed = 1, FrameRateCap = 5, MouseInput = true, AllowNetwork = true }, saved);
        Assert.Equal(new WallpaperSettings(), Library.Find(b.Id)!.Settings);
    }

    [Fact]
    public void New_wallpapers_start_muted_offline_and_without_mouse_input()
    {
        var settings = WallpaperSettings.ForNew(WallpaperKind.Html, 70);
        Assert.True(settings is { Muted: true, AllowNetwork: false, MouseInput: false, Volume: 70, FrameRateCap: 60, Fit: FitMode.Fill });
        Assert.Equal(0, WallpaperSettings.ForNew(WallpaperKind.Video, 70).FrameRateCap);
    }

    [Fact]
    public void A_damaged_library_file_falls_back_to_the_previous_version_and_is_kept()
    {
        var first = Add("First");
        Add("Second");
        File.WriteAllText(Paths.LibraryFile, "{ this is not json");

        Assert.Equal([first.Id], Library.Load().Items.Select(i => i.Id));
        Assert.Single(Directory.GetFiles(Paths.Library, "library.json.damaged-*"));

        // the next change has to build on the recovered one
        Add("Third");
        Assert.Equal(["First", "Third"], Library.Load().Items.Select(i => i.Name));
    }

    [Fact]
    public async Task Changes_from_several_services_at_once_are_all_kept()
    {
        await Task.WhenAll(Enumerable.Range(0, 6).Select(n => Task.Run(() =>
        {
            var service = new LibraryService(Paths);
            for (var i = 0; i < 5; i++)
            {
                service.CreateFolder($"Folder {n}-{i}");
            }
        }, TestContext.Current.CancellationToken)));
        Assert.Equal(30, Library.Load().Folders.Count);
    }

    [Fact]
    public void Clean_up_removes_interrupted_imports_only()
    {
        var item = Add("A");
        Directory.CreateDirectory(Path.Combine(Paths.Staging, "half", "content"));
        Library.CleanUp();
        Assert.False(Directory.Exists(Paths.Staging));
        Assert.True(File.Exists(Paths.EntryFile(item)));
    }
}
