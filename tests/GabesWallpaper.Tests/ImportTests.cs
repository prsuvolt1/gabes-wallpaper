using GabesWallpaper.Core;

namespace GabesWallpaper.Tests;

public sealed class ImportTests : TestFolder
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private ImportService Importer(IThumbnailer? thumbnailer = null, Func<string, long>? freeSpace = null) =>
        new(Library, thumbnailer ?? new FakeThumbnailer(), freeSpace);

    private async Task<WallpaperItem> Import(string path, string name = "", string? folder = null)
    {
        var importer = Importer();
        return await importer.ImportAsync(importer.Inspect(path), name, folder, new WallpaperSettings(), cancellation: Cancel);
    }

    private void AssertNothingLeftBehind()
    {
        Assert.Empty(Library.Load().Items);
        Assert.True(!Directory.Exists(Paths.Staging) || !Directory.EnumerateFileSystemEntries(Paths.Staging).Any());
        Assert.Empty(Directory.Exists(Paths.Library) ? Directory.GetDirectories(Paths.Library).Where(d => d != Paths.Staging) : []);
    }

    [Fact]
    public async Task Import_copies_the_file_and_survives_losing_the_original()
    {
        var source = Write("city.mp4", Mp4);
        var item = await Import(source, "  Night   City ");
        File.Delete(source);

        var saved = Assert.Single(Library.Load().Items);
        Assert.Equal("Night City", saved.Name);
        Assert.Equal(WallpaperKind.Video, saved.Kind);
        Assert.Equal((1920, 1080, 12.5), (saved.Width, saved.Height, saved.DurationSeconds));
        Assert.Equal(Mp4, await File.ReadAllBytesAsync(Paths.EntryFile(saved), Cancel));
        Assert.True(File.Exists(Paths.Thumbnail(saved)));
        Assert.StartsWith(Paths.Library, Paths.EntryFile(item));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Paths.Staging));
    }

    [Fact]
    public async Task Blank_name_falls_back_to_the_file_name() =>
        Assert.Equal("neon city loop", (await Import(Write("neon_city-loop.png", Png), "   ")).Name);

    [Fact]
    public async Task Duplicate_names_get_a_number_ignoring_case()
    {
        var source = Write("a.png", Png);
        Assert.Equal("Sunset", (await Import(source, "Sunset")).Name);
        Assert.Equal("sunset (2)", (await Import(source, "sunset")).Name);
        Assert.Equal("Sunset (3)", (await Import(source, "Sunset")).Name);
    }

    [Fact]
    public async Task Parallel_imports_with_one_name_all_arrive_with_different_names()
    {
        var source = Write("a.png", Png);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Import(source, "Same")));
        var names = Library.Load().Items.Select(i => i.Name).ToList();
        Assert.Equal(8, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public async Task Import_goes_into_the_chosen_folder_or_nowhere_if_it_is_gone()
    {
        var folder = Library.CreateFolder("Space");
        Assert.Equal(folder.Id, (await Import(Write("a.png", Png), "A", folder.Id)).FolderId);
        Assert.Null((await Import(Write("b.png", Png), "B", "missing")).FolderId);
    }

    [Fact]
    public async Task Progress_reaches_the_end_and_never_goes_back()
    {
        var importer = Importer();
        var seen = new List<ImportProgress>();
        var source = importer.Inspect(Write("big.mp4", [.. Mp4, .. new byte[5_000_000]]));
        await importer.ImportAsync(source, "Big", null, new WallpaperSettings(), new Immediate(seen.Add), Cancel);

        Assert.Equal(ImportStage.Done, seen[^1].Stage);
        Assert.Equal(seen.Select(p => p.Fraction).Order(), seen.Select(p => p.Fraction));
    }

    [Fact]
    public async Task Cancelling_removes_the_partial_copy()
    {
        var importer = Importer();
        using var cancel = new CancellationTokenSource();
        var source = importer.Inspect(Write("big.mp4", [.. Mp4, .. new byte[30_000_000]]));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => importer.ImportAsync(
            source, "Big", null, new WallpaperSettings(), new Immediate(_ => cancel.Cancel()), cancel.Token));
        AssertNothingLeftBehind();
    }

    [Fact]
    public async Task A_file_that_cannot_be_opened_leaves_nothing_behind()
    {
        var importer = Importer(new FakeThumbnailer { Failure = new UserFacingException("Damaged.") });
        var source = importer.Inspect(Write("bad.mp4", Mp4));
        var error = await Assert.ThrowsAsync<UserFacingException>(() => importer.ImportAsync(source, "Bad", null, new WallpaperSettings(), cancellation: Cancel));
        Assert.Equal("Damaged.", error.Message);
        AssertNothingLeftBehind();
    }

    [Fact]
    public async Task Too_little_disk_space_is_reported_before_copying()
    {
        var importer = Importer(freeSpace: _ => 1024);
        var source = importer.Inspect(Write("a.png", Png));
        var error = await Assert.ThrowsAsync<UserFacingException>(() => importer.ImportAsync(source, "A", null, new WallpaperSettings(), cancellation: Cancel));
        Assert.Contains("free space", error.Message);
        AssertNothingLeftBehind();
    }

    [Fact]
    public async Task A_file_locked_by_another_program_gives_a_clear_message()
    {
        var path = Write("locked.png", Png);
        var importer = Importer();
        var source = importer.Inspect(path);
        await using var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        Assert.Contains("another program", Assert.Throws<UserFacingException>(() => importer.Inspect(path)).Message);
        var error = await Assert.ThrowsAsync<UserFacingException>(() => importer.ImportAsync(source, "A", null, new WallpaperSettings(), cancellation: Cancel));
        Assert.Contains("another program", error.Message);
        AssertNothingLeftBehind();
    }

    [Theory]
    [InlineData("setup.exe")]
    [InlineData("saver.scr")]
    [InlineData("run.bat")]
    [InlineData("shortcut.lnk")]
    [InlineData("page.hta")]
    public void Program_types_are_refused(string name) =>
        Assert.Contains("Programs can't be used", Assert.Throws<UserFacingException>(() => Importer().Inspect(Write(name, "x"))).Message);

    [Theory]
    [InlineData("movie.mp4")]
    [InlineData("photo.png")]
    [InlineData("page.html")]
    public void A_program_renamed_to_look_like_media_is_refused(string name) =>
        Assert.Contains("program", Assert.Throws<UserFacingException>(() => Importer().Inspect(Write(name, "MZ\u0090\0\u0003"))).Message);

    [Fact]
    public async Task A_program_swapped_in_after_inspection_is_refused()
    {
        var path = Write("photo.png", Png);
        var importer = Importer();
        var source = importer.Inspect(path);
        await File.WriteAllBytesAsync(path, "MZ program"u8.ToArray(), Cancel);
        await Assert.ThrowsAsync<UserFacingException>(() => importer.ImportAsync(source, "A", null, new WallpaperSettings(), cancellation: Cancel));
        AssertNothingLeftBehind();
    }

    [Fact]
    public void Unsupported_empty_missing_and_fake_files_each_say_what_is_wrong()
    {
        string Message(string path) => Assert.Throws<UserFacingException>(() => Importer().Inspect(path)).Message;

        Assert.Contains("isn't a supported type", Message(Write("notes.txt", "hello")));
        Assert.Contains("is empty", Message(Write("empty.png", [])));
        Assert.Contains("can't be found", Message(Path.Combine(Sources, "gone.png")));
        Assert.Contains("isn't really an image", Message(Write("fake.jpg", "not a picture")));
        Assert.Contains("isn't really a video", Message(Write("fake.mkv", "not a video")));
        Assert.Contains("doesn't look like a web page", Message(Write("fake.html", [1, 0, 2, 0, 3])));
    }

    [Fact]
    public void Content_decides_the_type_when_the_extension_is_wrong() =>
        Assert.Equal(WallpaperKind.Gif, Importer().Inspect(Write("moving.png", "GIF89a......")).Kind);

    [Fact]
    public async Task Html_folder_is_copied_with_its_structure()
    {
        Write("clock/index.html", "<script src=js/app.js></script>");
        Write("clock/js/app.js", "let a = 1;");
        Write("clock/img/deep/bg.png", Png);
        var item = await Import(Path.Combine(Sources, "clock"), "Clock");

        Assert.Equal(WallpaperKind.Html, item.Kind);
        Assert.Equal("index.html", item.Entry);
        Assert.True(File.Exists(Path.Combine(Paths.ContentDirectory(item), "js", "app.js")));
        Assert.True(File.Exists(Path.Combine(Paths.ContentDirectory(item), "img", "deep", "bg.png")));
    }

    [Fact]
    public async Task Programs_inside_a_html_folder_are_never_copied()
    {
        Write("page/index.html", "<p>hi</p>");
        Write("page/tool.exe", "MZ");
        Write("page/run.ps1", "x");
        Write("page/data.bin", "MZ hidden program");
        var source = Importer().Inspect(Path.Combine(Sources, "page"));
        Assert.Equal(["data.bin", "run.ps1", "tool.exe"], source.SkippedFiles.Order());

        var item = await Import(Path.Combine(Sources, "page"), "Page");
        Assert.Equal(["index.html"], Directory.GetFiles(Paths.ContentDirectory(item), "*", SearchOption.AllDirectories).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Links_inside_a_html_folder_are_not_followed()
    {
        var secret = Directory.CreateDirectory(Path.Combine(Root, "secret")).FullName;
        await File.WriteAllTextAsync(Path.Combine(secret, "private.txt"), "private", Cancel);
        Write("page/index.html", "<p>hi</p>");
        var junction = Path.Combine(Sources, "page", "link");
        using (var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junction}\" \"{secret}\"") { CreateNoWindow = true, UseShellExecute = false })!)
        {
            await process.WaitForExitAsync(Cancel);
        }

        Assert.True(File.Exists(Path.Combine(junction, "private.txt")));
        var source = Importer().Inspect(Path.Combine(Sources, "page"));
        Directory.Delete(junction);
        Assert.Equal(["link"], source.SkippedFiles);
        Assert.Equal("index.html", Assert.Single(source.Files).RelativePath);
    }

    [Fact]
    public void Folder_entry_page_prefers_index_then_offers_a_choice()
    {
        Write("a/index.html", "x");
        Write("a/other.html", "x");
        var withIndex = Importer().Inspect(Path.Combine(Sources, "a"));
        Assert.Equal("index.html", withIndex.Entry);
        Assert.Empty(withIndex.EntryChoices);

        Write("b/one.html", "x");
        Write("b/two.htm", "x");
        Write("b/sub/index.html", "x");
        Assert.Equal(["one.html", "two.htm"], Importer().Inspect(Path.Combine(Sources, "b")).EntryChoices);

        Write("c/dist/index.html", "x");
        Assert.Equal("dist/index.html", Importer().Inspect(Path.Combine(Sources, "c")).Entry);
    }

    [Fact]
    public void Folders_without_a_page_and_the_library_itself_are_refused()
    {
        Write("pictures/a.png", Png);
        Assert.Contains("no HTML page", Assert.Throws<UserFacingException>(() => Importer().Inspect(Path.Combine(Sources, "pictures"))).Message);

        Directory.CreateDirectory(Paths.Library);
        Assert.Contains("own library", Assert.Throws<UserFacingException>(() => Importer().Inspect(Paths.Library)).Message);
        Assert.Contains("own library", Assert.Throws<UserFacingException>(() => Importer().Inspect(Root)).Message);
        Assert.Contains("whole drive", Assert.Throws<UserFacingException>(() => Importer().Inspect(@"C:\")).Message);
    }

    [Fact]
    public void A_single_page_that_needs_its_neighbours_is_flagged()
    {
        Write("site/app.js", "1");
        Assert.True(Importer().Inspect(Write("site/page.html", "<script src=\"app.js?v=2\"></script>")).UsesNeighbouringFiles);
        Assert.False(Importer().Inspect(Write("site/alone.html", "<script src=\"https://example.com/app.js\"></script>")).UsesNeighbouringFiles);
    }

    private sealed class Immediate(Action<ImportProgress> onReport) : IProgress<ImportProgress>
    {
        public void Report(ImportProgress value) => onReport(value);
    }
}
