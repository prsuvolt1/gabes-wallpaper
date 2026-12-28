using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace GabesWallpaper;

public abstract class ViewModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        Raise(name);
        CommandManager.InvalidateRequerySuggested();
        return true;
    }

    protected void Raise(params ReadOnlySpan<string> names)
    {
        foreach (var name in names)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }
}

public sealed class Command(Action<object?> execute, Func<object?, bool>? canExecute = null) : ICommand
{
    public Command(Action execute) : this(_ => execute())
    {
    }

    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => canExecute?.Invoke(parameter) ?? true;

    public void Execute(object? parameter) => execute(parameter);
}
