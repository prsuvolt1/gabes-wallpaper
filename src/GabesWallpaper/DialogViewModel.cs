using GabesWallpaper.Core;

namespace GabesWallpaper;

public sealed class DialogViewModel : ViewModel
{
    private readonly TaskCompletionSource<bool> _answer = new();
    private string _input = "";

    public DialogViewModel()
    {
        ConfirmCommand = new Command(_ => _answer.TrySetResult(true), _ => !HasInput || NameRules.Clean(Input).Length > 0);
        CancelCommand = new Command(() => _answer.TrySetResult(false));
    }

    public required string Title { get; init; }
    public string? Text { get; init; }
    public bool HasInput { get; init; }
    public string InputLabel { get; init; } = "Name";
    public string Input { get => _input; set => Set(ref _input, value); }
    public required string Confirm { get; init; }
    public bool IsDanger { get; init; }
    public Command ConfirmCommand { get; }
    public Command CancelCommand { get; }
    public Task<bool> Answer => _answer.Task;
}
