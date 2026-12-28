namespace GabesWallpaper.Core;

public sealed class LibraryService
{
    private const string TrashPrefix = ".removed-";
    private readonly JsonStore<LibraryData> _store;

    public LibraryService(AppPaths paths)
    {
        Paths = paths;
        _store = new JsonStore<LibraryData>(paths.LibraryFile, StorageJson.Default.LibraryData, static () => new LibraryData());
    }

    public AppPaths Paths { get; }

    public LibraryData Load() => Sanitize(_store.Load());

    public WallpaperItem? Find(string? id) => id is null ? null : Load().Items.FirstOrDefault(i => i.Id == id);

    public WallpaperItem Add(WallpaperItem item)
    {
        var saved = item;
        Update(data =>
        {
            saved = item with
            {
                Name = NameRules.MakeUnique(item.Name, data.Items.Select(i => i.Name)),
                FolderId = data.Folders.Any(f => f.Id == item.FolderId) ? item.FolderId : null,
                Settings = item.Settings.Normalized(),
            };
            return data with { Items = [.. data.Items, saved] };
        });
        return saved;
    }

    public WallpaperItem Rename(string id, string name)
    {
        var cleaned = NameRules.Clean(name);
        if (cleaned.Length == 0)
        {
            throw new UserFacingException("Type a name first.");
        }

        return Change(id, (item, data) => item with
        {
            Name = NameRules.MakeUnique(cleaned, data.Items.Where(i => i.Id != id).Select(i => i.Name)),
        });
    }

    public WallpaperItem SaveSettings(string id, WallpaperSettings settings) =>
        Change(id, (item, _) => item with { Settings = settings.Normalized() });

    public WallpaperItem MoveToFolder(string id, string? folderId) =>
        Change(id, (item, data) => item with { FolderId = data.Folders.Any(f => f.Id == folderId) ? folderId : null });

    public LibraryFolder CreateFolder(string name)
    {
        var cleaned = NameRules.Clean(name);
        if (cleaned.Length == 0)
        {
            throw new UserFacingException("Type a folder name first.");
        }

        LibraryFolder created = null!;
        Update(data =>
        {
            created = new LibraryFolder { Id = NewId(), Name = NameRules.MakeUnique(cleaned, data.Folders.Select(f => f.Name)) };
            return data with { Folders = [.. data.Folders, created] };
        });
        return created;
    }

    public void RenameFolder(string id, string name)
    {
        var cleaned = NameRules.Clean(name);
        if (cleaned.Length == 0)
        {
            throw new UserFacingException("Type a folder name first.");
        }

        Update(data => data with
        {
            Folders = [.. data.Folders.Select(f => f.Id == id
                ? f with { Name = NameRules.MakeUnique(cleaned, data.Folders.Where(o => o.Id != id).Select(o => o.Name)) }
                : f)],
        });
    }

    public void DeleteFolder(string id) => Update(data => data with
    {
        Folders = [.. data.Folders.Where(f => f.Id != id)],
        Items = [.. data.Items.Select(i => i.FolderId == id ? i with { FolderId = null } : i)],
    });

    public void Remove(string id)
    {
        WallpaperItem? removed = null;
        Update(data =>
        {
            removed = data.Items.FirstOrDefault(i => i.Id == id);
            return data with { Items = [.. data.Items.Where(i => i.Id != id)] };
        });

        if (removed is null || !Paths.IsContained(removed))
        {
            return;
        }

        var directory = Paths.ItemDirectory(removed);
        if (!Directory.Exists(directory))
        {
            return;
        }

        // rename first so an open file can't leave it half deleted, CleanUp gets the rest next start
        var trash = Path.Combine(Paths.Library, TrashPrefix + NewId());
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                Directory.Move(directory, trash);
                directory = trash;
                break;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(100);
            }
        }

        TryDelete(directory);
    }

    // leftovers from interrupted imports, don't call while one is running
    public void CleanUp()
    {
        TryDelete(Paths.Staging);
        if (!Directory.Exists(Paths.Library))
        {
            return;
        }

        foreach (var directory in Directory.EnumerateDirectories(Paths.Library, TrashPrefix + "*"))
        {
            TryDelete(directory);
        }
    }

    internal static string NewId() => Guid.NewGuid().ToString("N")[..12];

    internal static bool TryDelete(string directory)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (!Directory.Exists(directory))
                {
                    return true;
                }

                foreach (var file in new DirectoryInfo(directory).EnumerateFiles("*", SearchOption.AllDirectories))
                {
                    if (file.IsReadOnly)
                    {
                        file.IsReadOnly = false;
                    }
                }

                Directory.Delete(directory, recursive: true);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(100);
            }
        }

        return false;
    }

    private WallpaperItem Change(string id, Func<WallpaperItem, LibraryData, WallpaperItem> change)
    {
        WallpaperItem? changed = null;
        Update(data => data with
        {
            Items = [.. data.Items.Select(i => i.Id == id ? changed = change(i, data) : i)],
        });
        return changed ?? throw new UserFacingException("That wallpaper isn't in the library any more.");
    }

    private void Update(Func<LibraryData, LibraryData> change) => _store.Update(data => change(Sanitize(data)));

    private LibraryData Sanitize(LibraryData data)
    {
        var folders = (data.Folders ?? []).Where(f => f is { Id.Length: > 0, Name.Length: > 0 }).DistinctBy(f => f.Id).ToList();
        var folderIds = folders.Select(f => f.Id).ToHashSet();
        var items = (data.Items ?? [])
            .Where(i => i is { Id.Length: > 0 } && Enum.IsDefined(i.Kind) && Paths.IsContained(i))
            .DistinctBy(i => i.Id)
            .Select(i => i with
            {
                Name = NameRules.Clean(i.Name) is { Length: > 0 } name ? name : "Wallpaper",
                FolderId = i.FolderId is not null && folderIds.Contains(i.FolderId) ? i.FolderId : null,
                Settings = (i.Settings ?? new WallpaperSettings()).Normalized(),
            })
            .ToList();
        return data with { Folders = folders, Items = items };
    }
}
