using System.IO;
using System.Windows.Threading;
using GabesWallpaper.Core;

namespace GabesWallpaper;

public sealed class ImportDraft : ViewModel
{
    private readonly MainViewModel _owner;
    private string _name = "";
    private string? _error;
    private string? _previewPath;
    private string? _entry;
    private bool _isChecking = true;

    public ImportDraft(MainViewModel owner, string path)
    {
        _owner = owner;
        SourcePath = path;
        RemoveCommand = new Command(() => owner.Drafts.Remove(this));
        UseFolderCommand = new Command(() => owner.ReplaceDraft(this, Path.GetDirectoryName(SourcePath)!));
        _ = CheckAsync();
    }

    public string SourcePath { get; }
    public string FileName => Path.GetFileName(Path.TrimEndingDirectorySeparator(SourcePath));
    public ImportSource? Source { get; private set; }
    public Command RemoveCommand { get; }
    public Command UseFolderCommand { get; }

    public string Name
    {
        get => _name;
        set
        {
            if (Set(ref _name, value))
            {
                Raise(nameof(Note), nameof(HasNote));
            }
        }
    }

    public string? Error
    {
        get => _error;
        private set
        {
            Set(ref _error, value);
            Raise(nameof(HasError), nameof(CanImport), nameof(HasNote));
        }
    }

    public bool HasError => _error is not null;
    public bool CanImport => Source is not null && !HasError;

    public bool IsChecking
    {
        get => _isChecking;
        private set => Set(ref _isChecking, value);
    }

    public string? PreviewPath
    {
        get => _previewPath;
        private set => Set(ref _previewPath, value);
    }

    public string KindGlyph => Source?.Kind switch
    {
        WallpaperKind.Html => "\uE774",
        WallpaperKind.Video => "\uE714",
        WallpaperKind.Gif => "\uE8B2",
        _ => "\uE8B9",
    };

    public IReadOnlyList<string> EntryChoices => Source?.EntryChoices ?? [];
    public bool HasEntryChoices => EntryChoices.Count > 0;

    public string? Entry
    {
        get => _entry;
        set => Set(ref _entry, value);
    }

    public bool UsesNeighbours => Source?.UsesNeighbouringFiles == true;

    public string? Note
    {
        get
        {
            if (Source is null)
            {
                return null;
            }

            var notes = new List<string>();
            var cleaned = NameRules.Clean(Name) is { Length: > 0 } name ? name : Source.SuggestedName;
            var unique = NameRules.MakeUnique(cleaned, _owner.ItemNames);
            if (unique != cleaned)
            {
                notes.Add($"That name is already used, so this will be '{unique}'.");
            }

            if (Source.SkippedFiles.Count > 0)
            {
                notes.Add(Source.SkippedFiles.Count == 1
                    ? $"'{Source.SkippedFiles[0]}' is a program, script or link and won't be copied."
                    : $"{Source.SkippedFiles.Count} programs, scripts or links in the folder won't be copied.");
            }

            return notes.Count > 0 ? string.Join(" ", notes) : null;
        }
    }

    public bool HasNote => Note is not null && !HasError;

    private async Task CheckAsync()
    {
        try
        {
            var source = await Task.Run(() => _owner.Importer.Inspect(SourcePath));
            Source = source;
            _entry = source.Entry;
            Name = source.SuggestedName;
            Raise("");

            // Preview the original now, which also catches broken files early. Not for web pages, those only
            // ever run from the copy.
            if (source.Kind != WallpaperKind.Html)
            {
                var preview = Path.Combine(_owner.PreviewDirectory, Guid.NewGuid().ToString("N") + ".jpg");
                Directory.CreateDirectory(_owner.PreviewDirectory);
                await _owner.Thumbnailer.CreateAsync(
                    source.Kind, Path.GetDirectoryName(source.Path)!, Path.GetFileName(source.Path), preview, CancellationToken.None);
                PreviewPath = preview;
            }
        }
        catch (UserFacingException e)
        {
            Error = e.Message;
        }
        catch (Exception) when (!_owner.Drafts.Contains(this))
        {
            // dialog was closed in the meantime
        }
        catch (Exception e)
        {
            Log.Error("A file couldn't be checked", e);
            Error = "This couldn't be read.";
        }

        IsChecking = false;
        _owner.DraftsChanged();
    }
}

public sealed class ImportJob : ViewModel
{
    private readonly CancellationTokenSource _cancel = new();
    private readonly MainViewModel _owner;
    private string _status = "Waiting";
    private double _progress;
    private bool _isRunning = true;
    private bool _isError;
    private WallpaperItem? _result;

    public ImportJob(MainViewModel owner, string name)
    {
        _owner = owner;
        Name = name;
        DismissCommand = new Command(() =>
        {
            if (IsRunning)
            {
                _cancel.Cancel();
            }
            else
            {
                owner.Jobs.Remove(this);
            }
        });
        ApplyCommand = new Command(() =>
        {
            if (_result is not null)
            {
                owner.Apply(_result.Id);
            }

            owner.Jobs.Remove(this);
        });
    }

    public Command DismissCommand { get; }
    public Command ApplyCommand { get; }
    public CancellationToken Cancellation => _cancel.Token;
    public string Name { get; private set; }

    public string Status { get => _status; private set => Set(ref _status, value); }
    public double Progress { get => _progress; private set => Set(ref _progress, value); }
    public bool IsRunning { get => _isRunning; private set => Set(ref _isRunning, value); }
    public bool IsError { get => _isError; private set => Set(ref _isError, value); }
    public bool CanApply => _result is not null;
    public string DismissLabel => IsRunning ? "Cancel" : "Dismiss";

    public void Cancel() => _cancel.Cancel();

    public void Report(ImportProgress progress)
    {
        if (IsRunning)
        {
            Progress = progress.Fraction * 100;
            Status = progress.Stage switch
            {
                ImportStage.Copying => $"Copying, {progress.Fraction:P0}",
                ImportStage.MakingThumbnail => "Making the thumbnail",
                _ => "Finishing",
            };
        }
    }

    public void Succeed(WallpaperItem item)
    {
        foreach (var done in _owner.Jobs.Where(j => j.CanApply).ToList())
        {
            _owner.Jobs.Remove(done);
        }

        _result = item;
        Name = item.Name;
        IsRunning = false;
        Status = "Added to your library";
        Raise(nameof(Name), nameof(CanApply), nameof(DismissLabel));
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            _owner.Jobs.Remove(this);
        };
        timer.Start();
    }

    public void Fail(string message)
    {
        IsRunning = false;
        IsError = true;
        Status = message;
        Raise(nameof(DismissLabel));
    }
}
