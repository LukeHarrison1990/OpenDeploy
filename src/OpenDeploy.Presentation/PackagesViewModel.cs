using System.Collections.ObjectModel;
using OpenDeploy.Client;

namespace OpenDeploy.Presentation;

/// <summary>The Packages screen: your packages, a filter, and a preview of the selected one.</summary>
public sealed class PackagesViewModel : ObservableObject
{
    private readonly Session _session;
    private readonly Func<string?, IReadOnlyList<string>?, Task> _deploy;
    private List<PackageRow> _all = [];
    private string _filter = string.Empty;
    private PackageRow? _selected;
    private PackageDetail? _detail;
    private int _previewVersion;

    public PackagesViewModel(Session session, Func<string?, IReadOnlyList<string>?, Task> deploy)
    {
        _session = session;
        _deploy = deploy;
        DeployCommand = new AsyncCommand(() => _deploy(_selected?.Name, null), () => _selected is not null && _session.IsConnected);
    }

    public ObservableCollection<PackageRow> Items { get; } = [];

    /// <summary>Every package's summary, for the other screens.</summary>
    public IReadOnlyList<PackageSummary> All => [.. _all.Select(r => r.Summary)];

    public string Filter
    {
        get => _filter;
        set
        {
            if (Set(ref _filter, value))
            {
                ApplyFilter();
            }
        }
    }

    public PackageRow? Selected
    {
        get => _selected;
        set
        {
            if (Set(ref _selected, value))
            {
                _ = LoadPreviewAsync();
            }
        }
    }

    public AsyncCommand DeployCommand { get; }

    public string CountText => _all.Count == Items.Count
        ? Format.Count(_all.Count, "package")
        : $"{Items.Count} of {Format.Count(_all.Count, "package")}";

    public PackageDetail? Detail
    {
        get => _detail;
        private set
        {
            if (Set(ref _detail, value))
            {
                OnPropertyChanged(nameof(PreviewTitle));
                OnPropertyChanged(nameof(ProblemsText));
                OnPropertyChanged(nameof(HasProblems));
                OnPropertyChanged(nameof(HasPreview));
            }
        }
    }

    public bool HasPreview => _detail is not null;

    public string PreviewTitle => _detail is null
        ? "Select a package to see its steps"
        : $"{_detail.Name}{(string.IsNullOrEmpty(_detail.Version) ? string.Empty : " " + _detail.Version)}: {Format.Count(_detail.Steps.Count, "step")}" +
          (_detail.Files.Count > 0 ? $", {Format.Count(_detail.Files.Count, "file")}" : string.Empty);

    public ObservableCollection<StepPreview> PreviewSteps { get; } = [];

    public ObservableCollection<string> PreviewConditions { get; } = [];

    public bool HasProblems => _detail is { Problems.Count: > 0 };

    public string ProblemsText => _detail is { Problems.Count: > 0 } d
        ? "Can't be deployed yet: " + string.Join(" ", d.Problems)
        : string.Empty;

    /// <summary>Reloads the list, keeping the selection.</summary>
    public async Task LoadAsync()
    {
        var keep = _selected?.Name;
        var packages = await _session.Server.GetPackagesAsync().ConfigureAwait(true);
        _all = [.. packages.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Select(p => new PackageRow(p))];
        ApplyFilter();
        var again = keep is null ? null : Items.FirstOrDefault(r => r.Name.Equals(keep, StringComparison.OrdinalIgnoreCase));
        if (again is not null)
        {
            _selected = again;
            OnPropertyChanged(nameof(Selected));
            await LoadPreviewAsync().ConfigureAwait(true);
        }
        else
        {
            Selected = null;
        }
        OnPropertyChanged(nameof(All));
    }

    private void ApplyFilter()
    {
        var words = _filter.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Items.Clear();
        foreach (var row in _all.Where(r => words.All(r.Matches)))
        {
            Items.Add(row);
        }
        OnPropertyChanged(nameof(CountText));
    }

    private async Task LoadPreviewAsync()
    {
        var version = ++_previewVersion;
        var name = _selected?.Name;
        if (name is null)
        {
            ShowPreview(null);
            return;
        }
        PackageDetail? detail = null;
        await _session.RunQuietlyAsync(async () => detail = await _session.Server.GetPackageAsync(name).ConfigureAwait(true)).ConfigureAwait(true);
        if (version == _previewVersion)
        {
            ShowPreview(detail);
        }
    }

    private void ShowPreview(PackageDetail? detail)
    {
        Detail = detail;
        PreviewSteps.Clear();
        PreviewConditions.Clear();
        if (detail is null)
        {
            return;
        }
        foreach (var s in detail.Steps)
        {
            PreviewSteps.Add(new StepPreview(s));
        }
        foreach (var c in detail.Conditions)
        {
            PreviewConditions.Add(c);
        }
        if (PreviewConditions.Count == 0)
        {
            PreviewConditions.Add("None: runs on every computer");
        }
    }
}

public sealed class PackageRow(PackageSummary summary)
{
    public PackageSummary Summary { get; } = summary;

    public string Name => Summary.Name;

    public string Version => Summary.Version ?? string.Empty;

    public int Steps => Summary.Steps;

    public string Source => string.IsNullOrEmpty(Summary.WinGetId) ? "Your package" : $"Library ({Summary.WinGetId})";

    public string Updated => Summary.Updated ?? string.Empty;

    public string Description => Summary.Description ?? string.Empty;

    internal bool Matches(string word) =>
        Name.Contains(word, StringComparison.OrdinalIgnoreCase) ||
        Source.Contains(word, StringComparison.OrdinalIgnoreCase) ||
        (Summary.Source?.Contains(word, StringComparison.OrdinalIgnoreCase) ?? false) ||
        Description.Contains(word, StringComparison.OrdinalIgnoreCase);
}

/// <summary>A step in the package preview.</summary>
public sealed class StepPreview(StepDetail step)
{
    public string Number => step.Number + ".";

    public string Name => string.IsNullOrEmpty(step.Name) ? step.Type : step.Name;

    public string Type => step.Type;

    public string Summary => step.Summary;

    public bool Enabled => step.Enabled;

    public string Notes =>
        (step.Enabled ? string.Empty : "Turned off. ") +
        (step.Conditions.Count > 0 ? "Only when: " + string.Join("; ", step.Conditions) : string.Empty);

    public bool HasNotes => Notes.Length > 0;
}
