using System.Collections.ObjectModel;
using System.IO;
using GabesWallpaper.Core;

namespace GabesWallpaper;

public sealed partial class MainViewModel
{
    private readonly SemaphoreSlim _importTurn = new(1, 1);
    private bool _isImportOpen;
    private Choice<string?>? _importFolder;

    public ObservableCollection<ImportDraft> Drafts { get; } = [];
    public ObservableCollection<ImportJob> Jobs { get; } = [];
    public bool HasDrafts => Drafts.Count > 0;
    public bool IsImporting => Jobs.Any(j => j.IsRunning);
    public string ImportLabel => Drafts.Count(d => d.CanImport) is var count && count > 1 ? $"Import {count}" : "Import";

    public bool IsImportOpen
    {
        get => _isImportOpen;
        private set
        {
            Set(ref _isImportOpen, value);
            Raise(nameof(IsOverlayOpen));
        }
    }

    public Choice<string?>? ImportFolder
    {
        get => _importFolder;
        set
        {
            if (value is not null)
            {
                Set(ref _importFolder, value);
            }
        }
    }

    public void OpenImport(IEnumerable<string> paths)
    {
        if (Dialog is not null)
        {
            return;
        }

        if (!IsImportOpen)
        {
            Drafts.Clear();
            _importFolder = FolderChoices.FirstOrDefault(f => f.Value == _folderId) ?? FolderChoices[0];
            Raise(nameof(ImportFolder));
            IsImportOpen = true;
        }

        foreach (var path in paths)
        {
            if (Drafts.All(d => !string.Equals(d.SourcePath, path, StringComparison.OrdinalIgnoreCase)))
            {
                Drafts.Add(new ImportDraft(this, path));
            }
        }

        DraftsChanged();
    }

    public void ReplaceDraft(ImportDraft draft, string path)
    {
        var index = Drafts.IndexOf(draft);
        if (index >= 0)
        {
            Drafts[index] = new ImportDraft(this, path);
        }
    }

    public void DraftsChanged() => Raise(nameof(HasDrafts), nameof(ImportLabel));

    private void CloseImport()
    {
        IsImportOpen = false;
        Drafts.Clear();
        DraftsChanged();
        TryDeletePreviews();
    }

    private void StartImport()
    {
        var drafts = Drafts.Where(d => d.CanImport).ToList();
        var folder = ImportFolder?.Value;
        CloseImport();
        foreach (var draft in drafts)
        {
            var job = new ImportJob(this, draft.Name);
            Jobs.Add(job);
            _ = RunImportAsync(job, draft.Source! with { Entry = draft.Entry ?? draft.Source.Entry }, draft.Name, folder);
        }
    }

    private async Task RunImportAsync(ImportJob job, ImportSource source, string name, string? folder)
    {
        // one at a time, big videos would fight over the disk
        await _importTurn.WaitAsync();
        try
        {
            job.Cancellation.ThrowIfCancellationRequested();
            var settings = WallpaperSettings.ForNew(source.Kind, _settings.DefaultVolume);
            var item = await Importer.ImportAsync(source, name, folder, settings, new Progress<ImportProgress>(job.Report), job.Cancellation);
            job.Succeed(item);
            Reload();
        }
        catch (OperationCanceledException)
        {
            Jobs.Remove(job);
        }
        catch (UserFacingException e)
        {
            job.Fail(e.Message);
        }
        catch (Exception e)
        {
            Log.Error("An import failed", e);
            job.Fail("This couldn't be imported.");
        }
        finally
        {
            _importTurn.Release();
            Raise(nameof(IsImporting));
            if (!IsImporting)
            {
                ImportsFinished?.Invoke();
            }
        }
    }

    public event Action? ImportsFinished;

    public void CancelImports()
    {
        foreach (var job in Jobs)
        {
            job.Cancel();
        }
    }

    private void TryDeletePreviews()
    {
        try
        {
            if (Directory.Exists(PreviewDirectory))
            {
                Directory.Delete(PreviewDirectory, recursive: true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // next start gets them
        }
    }
}
