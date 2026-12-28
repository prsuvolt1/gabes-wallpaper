using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using GabesWallpaper.Core;
using GabesWallpaper.Engine;

namespace GabesWallpaper;

public enum Page { Library, Links, Settings }

public sealed record NavEntry(Page Page, string Glyph, string Label);

public sealed record FolderEntry(string Id, string Name, int Count);

public sealed partial class MainViewModel : ViewModel
{
    private readonly SettingsService _settingsStore;
    private readonly LinksService _linksStore;
    private readonly ControllerLink _link = new();
    private readonly Dictionary<string, ItemViewModel> _all = [];
    private AppSettings _settings;
    private ControllerState _state = new();
    private Page _page;
    private string? _folderId;
    private string _search = "";
    private WallpaperKind? _kind;
    private ItemViewModel? _selected;
    private DialogViewModel? _dialog;

    public MainViewModel()
    {
        var paths = AppPaths.Default;
        Library = new LibraryService(paths);
        _settingsStore = new SettingsService(paths);
        _linksStore = new LinksService(paths);
        Thumbnailer = new Thumbnailer(paths);
        Importer = new ImportService(Library, Thumbnailer);
        PreviewDirectory = Path.Combine(paths.Cache, "Previews");
        _settings = _settingsStore.Load();

        OpenImportCommand = new Command(() => OpenImport([]));
        CloseImportCommand = new Command(CloseImport);
        ImportCommand = new Command(_ => StartImport(), _ => Drafts.Any(d => d.CanImport));
        ApplyCommand = new Command(p => Apply(((p as ItemViewModel) ?? Selected)?.Id));
        TurnOffCommand = new Command(() => _link.Send(ControlVerb.TurnOff));
        PauseCommand = new Command(() => _link.Send(ControlVerb.SetPaused, flag: !PausedByUser));
        NextCommand = new Command(() => _link.Send(ControlVerb.Next));
        RenameCommand = new Command(p => _ = RenameAsync((p as ItemViewModel) ?? Selected));
        RemoveCommand = new Command(p => _ = RemoveAsync((p as ItemViewModel) ?? Selected));
        ShowFileCommand = new Command(p => ShowFile((p as ItemViewModel) ?? Selected));
        ClosePanelCommand = new Command(() => Selected = null);
        ShowActiveCommand = new Command(ShowActive);
        NewFolderCommand = new Command(p => _ = NewFolderAsync(p as ItemViewModel));
        RenameFolderCommand = new Command(p => _ = RenameFolderAsync(p as FolderEntry));
        DeleteFolderCommand = new Command(p => _ = DeleteFolderAsync(p as FolderEntry));
        ClearSearchCommand = new Command(() =>
        {
            Search = "";
            KindFilter = null;
        });
        GoToLinksCommand = new Command(() => Go(Page.Links));
        OpenLibraryCommand = new Command(OpenLibraryFolder);
        OpenLinkCommand = new Command(p => OpenLink(p as WallpaperLink));
        AddLinkCommand = new Command(AddLink);
        RemoveLinkCommand = new Command(p => _ = RemoveLinkAsync(p as WallpaperLink));
        EditLinksCommand = new Command(() =>
        {
            _linksStore.EnsureFile();
            Shell(_linksStore.FilePath);
        });
        LicencesCommand = new Command(() => Shell(Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.txt")));

        _link.StateChanged += OnState;
        _link.ItemChanged += id => Reload();
        _link.Activated += () => ActivateRequested?.Invoke();
        _link.CloseRequested += () =>
        {
            CancelImports();
            CloseRequested?.Invoke();
        };
    }

    public LibraryService Library { get; }
    public ImportService Importer { get; }
    public IThumbnailer Thumbnailer { get; }
    public string PreviewDirectory { get; }

    public event Action? ActivateRequested;
    public event Action? CloseRequested;

    public Command OpenImportCommand { get; }
    public Command CloseImportCommand { get; }
    public Command ImportCommand { get; }
    public Command ApplyCommand { get; }
    public Command TurnOffCommand { get; }
    public Command PauseCommand { get; }
    public Command NextCommand { get; }
    public Command RenameCommand { get; }
    public Command RemoveCommand { get; }
    public Command ShowFileCommand { get; }
    public Command ClosePanelCommand { get; }
    public Command ShowActiveCommand { get; }
    public Command NewFolderCommand { get; }
    public Command RenameFolderCommand { get; }
    public Command DeleteFolderCommand { get; }
    public Command ClearSearchCommand { get; }
    public Command GoToLinksCommand { get; }
    public Command OpenLibraryCommand { get; }
    public Command OpenLinkCommand { get; }
    public Command AddLinkCommand { get; }
    public Command RemoveLinkCommand { get; }
    public Command EditLinksCommand { get; }
    public Command LicencesCommand { get; }

    public void Start()
    {
        Library.CleanUp();
        TryDeletePreviews();
        Reload();
        _linksStore.EnsureFile();
        ReloadLinks();
        _link.Start();
    }

    public IReadOnlyList<NavEntry> Navigation { get; } =
    [
        new(Page.Library, "\uE8F1", "Library"),
        new(Page.Links, "\uE896", "Get Wallpapers"),
        new(Page.Settings, "\uE713", "Settings"),
    ];

    public NavEntry? SelectedNavigation
    {
        get => _folderId is null ? Navigation.First(n => n.Page == _page) : null;
        set
        {
            if (value is not null)
            {
                Go(value.Page);
            }
        }
    }

    public ObservableCollection<FolderEntry> Folders { get; } = [];
    public bool HasFolders => Folders.Count > 0;

    public FolderEntry? SelectedFolder
    {
        get => _page == Page.Library ? Folders.FirstOrDefault(f => f.Id == _folderId) : null;
        set
        {
            if (value is not null)
            {
                Go(Page.Library, value.Id);
            }
        }
    }

    public bool IsLibrary => _page == Page.Library;
    public bool IsLinks => _page == Page.Links;
    public bool IsSettings => _page == Page.Settings;
    public string Title => SelectedFolder?.Name ?? "Library";

    public void Go(Page page, string? folderId = null)
    {
        if (page == _page && folderId == _folderId)
        {
            return;
        }

        _page = page;
        _folderId = folderId;
        Selected = null;
        Raise(nameof(IsLibrary), nameof(IsLinks), nameof(IsSettings), nameof(Title), nameof(SelectedNavigation), nameof(SelectedFolder));
        if (page == Page.Library)
        {
            Filter();
        }
        else if (page == Page.Links)
        {
            ReloadLinks();
        }
        else
        {
            RaiseSettings();
        }
    }

    public IReadOnlyList<ItemViewModel> Items { get; private set; } = [];
    public IEnumerable<string> ItemNames => _all.Values.Select(i => i.Name);
    public bool IsLibraryEmpty => _all.Count == 0;
    public bool IsFolderEmpty => !IsLibraryEmpty && Items.Count == 0 && _folderId is not null && _search.Length == 0 && _kind is null;
    public bool IsNothingFound => !IsLibraryEmpty && Items.Count == 0 && !IsFolderEmpty;
    public string CountText => Items.Count == 1 ? "1 wallpaper" : $"{Items.Count} wallpapers";

    public IReadOnlyList<Choice<string?>> FolderChoices { get; private set; } = [];

    public static IReadOnlyList<Choice<WallpaperKind?>> KindChoices { get; } =
    [
        new(null, "All"), new(WallpaperKind.Image, "Images"), new(WallpaperKind.Gif, "GIFs"),
        new(WallpaperKind.Video, "Videos"), new(WallpaperKind.Html, "Web"),
    ];

    public Choice<WallpaperKind?>? SelectedKind
    {
        get => KindChoices.First(c => c.Value == _kind);
        set
        {
            if (value is not null)
            {
                KindFilter = value.Value;
            }
        }
    }

    public WallpaperKind? KindFilter
    {
        get => _kind;
        set
        {
            if (Set(ref _kind, value))
            {
                Raise(nameof(SelectedKind));
                Filter();
            }
        }
    }

    public string Search
    {
        get => _search;
        set
        {
            if (Set(ref _search, value))
            {
                Filter();
            }
        }
    }

    public ItemViewModel? Selected
    {
        get => _selected;
        set
        {
            _selected?.SaveNow();
            if (Set(ref _selected, value))
            {
                Raise(nameof(IsPanelOpen));
            }
        }
    }

    public bool IsPanelOpen => _selected is not null;

    public void Reload()
    {
        var data = Library.Load();
        var ids = data.Items.Select(i => i.Id).ToHashSet();
        foreach (var gone in _all.Keys.Where(id => !ids.Contains(id)).ToList())
        {
            _all.Remove(gone);
        }

        foreach (var item in data.Items)
        {
            if (_all.TryGetValue(item.Id, out var existing))
            {
                existing.Replace(item);
            }
            else
            {
                _all[item.Id] = new ItemViewModel(this, item) { IsActive = item.Id == _state.ActiveId };
            }
        }

        var folders = data.Folders
            .OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(f => new FolderEntry(f.Id, f.Name, data.Items.Count(i => i.FolderId == f.Id)))
            .ToList();
        if (!folders.SequenceEqual(Folders))
        {
            Folders.Clear();
            folders.ForEach(Folders.Add);
        }

        FolderChoices = [new(null, "No folder"), .. folders.Select(f => new Choice<string?>(f.Id, f.Name))];
        if (_folderId is not null && folders.All(f => f.Id != _folderId))
        {
            _folderId = null;
            Raise(nameof(SelectedNavigation));
        }

        Raise(nameof(HasFolders), nameof(FolderChoices), nameof(SelectedFolder), nameof(Title), nameof(ActiveItem), nameof(ShuffleFolders), nameof(ShuffleFolder));
        Selected?.FoldersChanged();
        Filter();
    }

    private void Filter()
    {
        var words = _search.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var shown = Rotation.DisplayOrder(_all.Values.Select(v => v.Item))
            .Where(i => _folderId is null || i.FolderId == _folderId)
            .Where(i => _kind is null || i.Kind == _kind)
            .Where(i => words.All(w => i.Name.Contains(w, StringComparison.CurrentCultureIgnoreCase)))
            .Select(i => _all[i.Id])
            .ToList();
        if (!shown.SequenceEqual(Items))
        {
            var selected = Selected;
            Items = shown;
            Raise(nameof(Items));
            Selected = selected is not null && shown.Contains(selected) ? selected : null;
        }

        Raise(nameof(IsLibraryEmpty), nameof(IsFolderEmpty), nameof(IsNothingFound), nameof(CountText));
    }

    public void SaveSettings(ItemViewModel item, WallpaperSettings settings)
    {
        Guard(() =>
        {
            Library.SaveSettings(item.Id, settings);
            _link.Send(ControlVerb.ItemChanged, item.Id);
        });
    }

    public void Apply(string? id)
    {
        if (id is not null)
        {
            _all.GetValueOrDefault(id)?.SaveNow();
            _link.Send(ControlVerb.Apply, id);
        }
    }

    public void Move(ItemViewModel item, string? folderId) => Guard(() =>
    {
        Library.MoveToFolder(item.Id, folderId);
        Reload();
    });

    private void ShowFile(ItemViewModel? item)
    {
        if (item is not null)
        {
            Process.Start("explorer.exe", $"/select,\"{item.EntryPath}\"");
        }
    }

    private void OpenLibraryFolder()
    {
        Directory.CreateDirectory(Library.Paths.Library);
        Shell(Library.Paths.Library);
    }

    private async Task RenameAsync(ItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        var dialog = new DialogViewModel { Title = "Rename wallpaper", HasInput = true, Confirm = "Rename", Input = item.Name };
        if (await AskAsync(dialog))
        {
            Guard(() =>
            {
                Library.Rename(item.Id, dialog.Input);
                _link.Send(ControlVerb.ItemChanged, item.Id);
                Reload();
            });
        }
    }

    private async Task RemoveAsync(ItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        var sure = await AskAsync(new DialogViewModel
        {
            Title = $"Remove '{item.Name}'?",
            Text = "This deletes the copy in your library. The original file you imported isn't touched.",
            Confirm = "Remove",
            IsDanger = true,
        });
        if (!sure)
        {
            return;
        }

        PreviewStopRequested?.Invoke();
        await _link.ReleaseAsync(item.Id);
        await Task.Run(() => Guard(() => Library.Remove(item.Id)));
        Reload();
    }

    // the hover preview may have the file open
    public event Action? PreviewStopRequested;

    private async Task NewFolderAsync(ItemViewModel? item)
    {
        var dialog = new DialogViewModel { Title = "New folder", HasInput = true, Confirm = "Create" };
        if (await AskAsync(dialog))
        {
            Guard(() =>
            {
                var folder = Library.CreateFolder(dialog.Input);
                if (item is not null)
                {
                    Library.MoveToFolder(item.Id, folder.Id);
                }

                Reload();
            });
        }
    }

    private async Task RenameFolderAsync(FolderEntry? folder)
    {
        if (folder is null)
        {
            return;
        }

        var dialog = new DialogViewModel { Title = "Rename folder", HasInput = true, Confirm = "Rename", Input = folder.Name };
        if (await AskAsync(dialog))
        {
            Guard(() =>
            {
                Library.RenameFolder(folder.Id, dialog.Input);
                Reload();
            });
        }
    }

    private async Task DeleteFolderAsync(FolderEntry? folder)
    {
        if (folder is not null && await AskAsync(new DialogViewModel
        {
            Title = $"Delete the folder '{folder.Name}'?",
            Text = "The wallpapers in it stay in your library.",
            Confirm = "Delete folder",
            IsDanger = true,
        }))
        {
            Guard(() =>
            {
                Library.DeleteFolder(folder.Id);
                if (_settings.ShuffleFolderId == folder.Id)
                {
                    SaveSetting(s => s with { ShuffleFolderId = null });
                }

                Reload();
            });
        }
    }

    public ItemViewModel? ActiveItem => _state.ActiveId is { } id ? _all.GetValueOrDefault(id) : null;
    public bool HasActive => ActiveItem is not null;
    public bool PausedByUser => _state.Paused.HasFlag(PauseReasons.User);
    public string StatusText => PauseRules.Describe(_state.Paused);
    public string PauseGlyph => PausedByUser ? "\uE768" : "\uE769";
    public string PauseLabel => PausedByUser ? "Resume" : "Pause";
    public string? Error => _state.Error;
    public bool HasProblem => Error is not null;

    private void OnState(ControllerState state)
    {
        _state = state;
        if (state.ActiveId is not null && !_all.ContainsKey(state.ActiveId))
        {
            Reload();
        }

        foreach (var item in _all.Values)
        {
            item.IsActive = item.Id == state.ActiveId;
        }

        Raise(nameof(ActiveItem), nameof(HasActive), nameof(PausedByUser), nameof(StatusText), nameof(PauseGlyph), nameof(PauseLabel),
            nameof(Error), nameof(HasProblem));
    }

    private void ShowActive()
    {
        if (ActiveItem is { } active)
        {
            Go(Page.Library);
            Search = "";
            KindFilter = null;
            Selected = active;
        }
    }

    public DialogViewModel? Dialog
    {
        get => _dialog;
        private set
        {
            Set(ref _dialog, value);
            Raise(nameof(IsDialogOpen), nameof(IsOverlayOpen));
        }
    }

    public bool IsDialogOpen => _dialog is not null;
    public bool IsOverlayOpen => IsDialogOpen || IsImportOpen;

    private async Task<bool> AskAsync(DialogViewModel dialog)
    {
        if (Dialog is not null)
        {
            return false;
        }

        Dialog = dialog;
        var answer = await dialog.Answer;
        Dialog = null;
        return answer;
    }

    private void Tell(string title, string text) => _ = AskAsync(new DialogViewModel { Title = title, Text = text, Confirm = "OK" });

    private void Guard(Action action)
    {
        try
        {
            action();
        }
        catch (UserFacingException e)
        {
            Tell("That didn't work", e.Message);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error("A change couldn't be saved", e);
            Tell("That didn't work", "The change couldn't be saved. Check that the disk isn't full, then try again.");
        }
    }

    private void Shell(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or FileNotFoundException)
        {
            Tell("That didn't open", $"Windows couldn't open {path}");
        }
    }
}
