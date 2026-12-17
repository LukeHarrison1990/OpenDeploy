namespace OpenDeploy.Presentation;

public enum MessageKind
{
    Information,
    Warning,
    Error,
}

/// <summary>What the screens need from the windowing system: message boxes, file pickers, dialogs.</summary>
public interface IUserInterface
{
    void ShowMessage(string text, string title = "OpenDeploy", MessageKind kind = MessageKind.Information);

    /// <summary>Asks a yes/no question; true for yes.</summary>
    bool Confirm(string text, string title);

    /// <summary>Lets the person choose a file; null if they cancel. Filter is in the "Text files (*.txt)|*.txt" form.</summary>
    string? PickFile(string title, string filter);

    /// <summary>Asks where to save a file. Null if cancelled.</summary>
    string? SaveFile(string title, string filter, string suggestedName);

    /// <summary>Lets the person choose one or more files; empty if they cancel.</summary>
    IReadOnlyList<string> PickFiles(string title, string filter);

    /// <summary>Shows a dialog for the view model and waits for it to close; true if it closed with OK.</summary>
    bool ShowDialog(DialogViewModel dialog);

    /// <summary>Opens a folder in Explorer or a web page in the browser.</summary>
    void Open(string pathOrUrl);

    /// <summary>Puts text on the clipboard.</summary>
    void CopyText(string text);

    /// <summary>Starts a program on this computer, e.g. Remote Desktop to a computer in the inventory.</summary>
    void Run(string program, string arguments);
}

/// <summary>Base for the view models of dialog windows.</summary>
public abstract class DialogViewModel : ObservableObject
{
    protected DialogViewModel()
    {
        CancelCommand = new Command(() => Close(false));
    }

    public abstract string Title { get; }

    /// <summary>Raised when the dialog should close; true for OK.</summary>
    public event EventHandler<bool>? CloseRequested;

    public Command CancelCommand { get; }

    protected void Close(bool ok) => CloseRequested?.Invoke(this, ok);
}
