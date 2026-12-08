namespace OpenDeploy.Presentation;

/// <summary>Chooses the folder to move packages or folders into, or the top level.</summary>
public sealed class MoveToFolderViewModel : DialogViewModel
{
    /// <summary>What "the top level" is called in the list.</summary>
    public const string TopLevel = "(Top level: not in a folder)";

    private string? _choice;

    /// <param name="what">What's being moved, for the title: a name, or "3 items".</param>
    /// <param name="folders">The folders it can go into, as paths ("Classroom › Science").</param>
    public MoveToFolderViewModel(string what, IReadOnlyList<string> folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        What = what;
        Choices = [TopLevel, .. folders];
        MoveCommand = new Command(() => Close(true), () => _choice is not null);
    }

    public override string Title => $"Move {What}";

    public string What { get; }

    public IReadOnlyList<string> Choices { get; }

    public string? Choice
    {
        get => _choice;
        set
        {
            if (Set(ref _choice, value))
            {
                CommandRequery.Raise();
            }
        }
    }

    /// <summary>The folder chosen, as a path; null for the top level.</summary>
    public string? Chosen => _choice is null || _choice == TopLevel ? null : _choice;

    public Command MoveCommand { get; }
}
