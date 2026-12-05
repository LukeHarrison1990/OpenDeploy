using OpenDeploy.Client;

namespace OpenDeploy.Presentation;

/// <summary>The dialog for making or changing a package group.</summary>
public sealed class GroupEditorViewModel : DialogViewModel
{
    private readonly Session _session;
    private readonly string? _oldName;
    private string _name;
    private string _description;

    /// <param name="group">The group to edit, or null for a new one.</param>
    /// <param name="packages">For a new group, the packages to start with.</param>
    public GroupEditorViewModel(Session session, IReadOnlyList<string> available, GroupView? group = null, IEnumerable<string>? packages = null, bool continueAfterFailure = true)
    {
        _session = session;
        _oldName = group?.Name;
        _name = group?.Name ?? string.Empty;
        _description = group?.Description ?? string.Empty;
        Selection = new PackageListEditor(available, group?.Packages ?? packages, group?.ContinueAfterFailure ?? continueAfterFailure);
        SaveCommand = new AsyncCommand(SaveAsync, () => _name.Trim().Length > 0 && Selection.Count > 0);
    }

    public override string Title => _oldName is null ? "New package group" : $"Edit the group '{_oldName}'";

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

    /// <summary>The group as saved, once saved.</summary>
    public GroupView? Saved { get; private set; }

    private async Task SaveAsync()
    {
        var save = new GroupSave(_name.Trim(), _description, Selection.Names, Selection.ContinueAfterFailure, _oldName);
        GroupView? saved = null;
        if (await _session.RunAsync("Saving the group", async () => saved = await _session.Server.SaveGroupAsync(save).ConfigureAwait(true)).ConfigureAwait(true))
        {
            Saved = saved;
            Close(true);
        }
    }
}
