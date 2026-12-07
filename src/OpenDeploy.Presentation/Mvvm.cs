using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace OpenDeploy.Presentation;

/// <summary>Base for anything the views bind to.</summary>
public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    /// <summary>Raises PropertyChanged; with no name, tells the view every property changed.</summary>
    protected void OnPropertyChanged([CallerMemberName] string? name = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name ?? string.Empty));
        CommandRequery.Raise();
    }
}

/// <summary>
/// How buttons find out a command's enabled state may have changed. The WPF app plugs in
/// CommandManager (which batches requests and holds handlers weakly); tests use a plain event.
/// </summary>
public static class CommandRequery
{
    private static event EventHandler? Fallback;

    public static Action<EventHandler> Subscribe { get; set; } = h => Fallback += h;

    public static Action<EventHandler> Unsubscribe { get; set; } = h => Fallback -= h;

    public static Action Raise { get; set; } = () => Fallback?.Invoke(null, EventArgs.Empty);
}

/// <summary>A button's action.</summary>
public sealed class Command(Action execute, Func<bool>? canExecute = null) : ICommand
{
    public event EventHandler? CanExecuteChanged
    {
        add => CommandRequery.Subscribe(value!);
        remove => CommandRequery.Unsubscribe(value!);
    }

    public bool CanExecute(object? parameter) => canExecute?.Invoke() ?? true;

    public void Execute(object? parameter)
    {
        if (CanExecute(parameter))
        {
            execute();
        }
    }
}

/// <summary>A button's action that takes time. Disabled while it runs, so it can't be started twice.</summary>
public sealed class AsyncCommand(Func<Task> execute, Func<bool>? canExecute = null) : ICommand
{
    private bool _running;

    /// <summary>Where errors that escape a command go (the app shows them; tests rethrow them).</summary>
    public static Action<Exception> UnhandledError { get; set; } = ex => throw new InvalidOperationException("A command failed.", ex);

    public event EventHandler? CanExecuteChanged
    {
        add => CommandRequery.Subscribe(value!);
        remove => CommandRequery.Unsubscribe(value!);
    }

    public bool IsRunning => _running;

    public bool CanExecute(object? parameter) => !_running && (canExecute?.Invoke() ?? true);

#pragma warning disable CA1031 // An async void handler must never throw.
    public async void Execute(object? parameter)
    {
        try
        {
            await ExecuteAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            UnhandledError(ex);
        }
    }
#pragma warning restore CA1031

    /// <summary>Runs the command and waits for it (used by tests and by other commands).</summary>
    public async Task ExecuteAsync()
    {
        if (!CanExecute(null))
        {
            return;
        }
        _running = true;
        CommandRequery.Raise();
        try
        {
            await execute().ConfigureAwait(true);
        }
        finally
        {
            _running = false;
            CommandRequery.Raise();
        }
    }
}

/// <summary>
/// An item in a list where several can be selected (Ctrl+click, Shift+click). The window keeps
/// IsSelected up to date as the selection changes.
/// </summary>
public interface ISelectable
{
    bool IsSelected { get; set; }
}
