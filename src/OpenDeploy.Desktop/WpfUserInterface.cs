using System.Diagnostics;
using System.Windows;
using Microsoft.Win32;
using OpenDeploy.Presentation;

namespace OpenDeploy.Desktop;

/// <summary>Message boxes, file pickers and dialog windows for the view models.</summary>
internal sealed class WpfUserInterface : IUserInterface
{
    private static Window? Owner =>
        Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current?.MainWindow;

    public void ShowMessage(string text, string title = "OpenDeploy", MessageKind kind = MessageKind.Information)
    {
        var icon = kind switch
        {
            MessageKind.Warning => MessageBoxImage.Warning,
            MessageKind.Error => MessageBoxImage.Error,
            _ => MessageBoxImage.Information,
        };
        if (Owner is { } owner)
        {
            MessageBox.Show(owner, text, title, MessageBoxButton.OK, icon);
        }
        else
        {
            MessageBox.Show(text, title, MessageBoxButton.OK, icon);
        }
    }

    public bool Confirm(string text, string title) =>
        (Owner is { } owner
            ? MessageBox.Show(owner, text, title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
            : MessageBox.Show(text, title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)) == MessageBoxResult.Yes;

    public string? PickFile(string title, string filter)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true };
        var picked = Owner is { } owner ? dialog.ShowDialog(owner) : dialog.ShowDialog();
        return picked == true ? dialog.FileName : null;
    }

    public string? SaveFile(string title, string filter, string suggestedName)
    {
        var dialog = new SaveFileDialog { Title = title, Filter = filter, FileName = suggestedName, OverwritePrompt = true, AddExtension = true };
        var picked = Owner is { } owner ? dialog.ShowDialog(owner) : dialog.ShowDialog();
        return picked == true ? dialog.FileName : null;
    }

    public IReadOnlyList<string> PickFiles(string title, string filter)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true, Multiselect = true };
        var picked = Owner is { } owner ? dialog.ShowDialog(owner) : dialog.ShowDialog();
        return picked == true ? dialog.FileNames : [];
    }

    public bool ShowDialog(DialogViewModel dialog)
    {
        Window window = dialog switch
        {
            DeployViewModel => new DeployWindow(),
            DirectoryPickerViewModel => new DirectoryWindow(),
            GroupEditorViewModel => new GroupEditorWindow(),
            MoveToFolderViewModel => new MoveToFolderWindow(),
            PackageEditorViewModel => new PackageEditorWindow(),
            ImportViewModel => new ImportWindow(),
            ConnectViewModel => new ConnectWindow(),
            ExportViewModel => new ExportWindow(),
            AddComputersViewModel => new AddComputersWindow(),
            CollectionEditorViewModel => new CollectionEditorWindow(),
            InventorySettingsViewModel => new InventorySettingsWindow(),
            CollectionPickerViewModel => new CollectionPickerWindow(),
            _ => throw new NotSupportedException($"No window for {dialog.GetType().Name}."),
        };
        window.DataContext = dialog;
        window.Title = dialog.Title;
        if (Owner is { } owner)
        {
            window.Owner = owner;
        }
        void OnClose(object? sender, bool ok)
        {
            if (window.IsVisible)
            {
                window.DialogResult = ok;
            }
        }
        dialog.CloseRequested += OnClose;
        try
        {
            return window.ShowDialog() == true;
        }
        finally
        {
            dialog.CloseRequested -= OnClose;
        }
    }

    public void CopyText(string text) => Clipboard.SetText(text);

    public void Run(string program, string arguments)
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(program, arguments) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            ShowMessage($"Couldn't start {program}: {ex.Message}", "OpenDeploy", MessageKind.Warning);
        }
    }

    public void Open(string pathOrUrl)
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(pathOrUrl) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            ShowMessage($"Couldn't open {pathOrUrl}: {ex.Message}", "OpenDeploy", MessageKind.Warning);
        }
    }
}
