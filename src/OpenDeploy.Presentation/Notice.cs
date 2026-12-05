using OpenDeploy.Client;
using OpenDeploy.Protocol;

namespace OpenDeploy.Presentation;

/// <summary>
/// A message at the top of the main window when a deployment finishes: all well, or which
/// computers had a package fail (and why), with a button to see the details.
/// </summary>
public sealed class Notice : ObservableObject
{
    private const int MaxLines = 4;

    public Notice(string deploymentId, string title, string text, bool isProblem, Func<Notice, Task> show, Action<Notice> dismiss)
    {
        DeploymentId = deploymentId;
        Title = title;
        Text = text;
        IsProblem = isProblem;
        ShowCommand = new AsyncCommand(() => show(this));
        DismissCommand = new Command(() => dismiss(this));
    }

    public string DeploymentId { get; }

    public string Title { get; }

    public string Text { get; }

    /// <summary>Something failed or was offline (shown in amber rather than green).</summary>
    public bool IsProblem { get; }

    public AsyncCommand ShowCommand { get; }

    public Command DismissCommand { get; }

    /// <summary>Describes a finished deployment.</summary>
    public static Notice For(DeploymentView view, Func<Notice, Task> show, Action<Notice> dismiss)
    {
        ArgumentNullException.ThrowIfNull(view);
        var s = view.Summary;
        var ok = s.Success + s.Warning + s.Skipped;
        if (s.Failed == 0 && s.Offline == 0)
        {
            var text = s.Targets == 1 ? $"It worked on {(view.Targets.Count > 0 ? view.Targets[0].Computer : "the computer")}." : $"It worked on all {s.Targets} computers.";
            return new Notice(s.Id, $"{s.Package} finished", text, false, show, dismiss);
        }

        var counts = string.Join(", ", new[]
        {
            ok > 0 ? $"{ok} worked" : null,
            s.Failed > 0 ? $"{s.Failed} had a problem" : null,
            s.Offline > 0 ? $"{s.Offline} offline" : null,
        }.Where(x => x is not null)) + ".";
        var problems = view.Targets
            .Where(t => t.State is RunStatus.Failed or RunStatus.Cancelled or RunStatus.Offline)
            .Select(t => $"{t.Computer}: {(t.State == RunStatus.Offline ? "offline" : string.IsNullOrWhiteSpace(t.Detail) ? t.State.ToLowerInvariant() : t.Detail)}")
            .ToList();
        var lines = problems.Take(MaxLines).ToList();
        if (problems.Count > MaxLines)
        {
            lines.Add($"…and {problems.Count - MaxLines} more.");
        }
        return new Notice(s.Id, $"{s.Package} finished with problems", counts + "\n" + string.Join("\n", lines), true, show, dismiss);
    }
}
