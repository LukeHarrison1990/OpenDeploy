using OpenDeploy.Client;

namespace OpenDeploy.Presentation;

/// <summary>
/// The dialog for making a folder or changing its settings: its name, description, the order
/// of its packages (the order they deploy in), and what happens when one fails. Adding a
/// package here takes it out of the folder it was in.
/// </summary>
public sealed class GroupEditorViewModel : DialogViewModel
{
    private readonly Session _session;
    private readonly string? _oldName;
    private string _name;
    private string _description;
    private readonly string? _parent;

    /// <param name="group">The folder to edit, or null for a new one.</param>
    /// <param name="packages">For a new folder, the packages to start with.</param>
    /// <param name="parent">For a new folder, the folder to make it in (null: the top level).</param>
    public GroupEditorViewModel(Session session, IReadOnlyList<string> available, GroupView? group = null, IEnumerable<string>? packages = null,
        bool continueAfterFailure = true, string? parent = null)
    {
        _parent = group is null ? parent : group.Parent;
        _session = session;
        _oldName = group?.Name;
        _name = group?.Name ?? string.Empty;
        _description = group?.Description ?? string.Empty;
        Selection = new PackageListEditor(available, group?.Packages ?? packages, group?.ContinueAfterFailure ?? continueAfterFailure);
        SaveCommand = new AsyncCommand(SaveAsync, () => _name.Trim().Length > 0);
    }

    public override string Title => _oldName is null
        ? _parent is null ? "New folder" : $"New folder in '{_parent}'"
        : $"Folder settings: {_oldName}";

    public string Name
    {
        get => _name;
        set => Set(ref _name, value);
    }

    public string Description
    {
        get => _description;
        set => Set(ref _description, value);
    }

    public PackageListEditor Selection { get; }

    public AsyncCommand SaveCommand { get; }

    /// <summary>The folder as saved, once saved.</summary>
    public GroupView? Saved { get; private set; }

    private async Task SaveAsync()
    {
        var save = new GroupSave(_name.Trim(), _description, Selection.Names, Selection.ContinueAfterFailure, _oldName, _parent);
        GroupView? saved = null;
        if (await _session.RunAsync("Saving the folder", async () => saved = await _session.Server.SaveGroupAsync(save).ConfigureAwait(true)).ConfigureAwait(true))
        {
            Saved = saved;
            Close(true);
        }
    }
}
