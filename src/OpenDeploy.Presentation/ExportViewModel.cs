using OpenDeploy.Client;

namespace OpenDeploy.Presentation;

/// <summary>A package or group to tick for exporting.</summary>
public sealed class ExportRow(string name, bool isGroup, string detail) : ObservableObject
{
    private bool _isChecked;

    public string Name { get; } = name;

    public bool IsGroup { get; } = isGroup;

    public string Kind => IsGroup ? "Folder" : "Package";

    public string Detail { get; } = detail;

    public bool IsChecked
    {
        get => _isChecked;
        set => Set(ref _isChecked, value);
    }
}

/// <summary>Saving packages and groups to an OpenDeploy export file (.odpack), to import on another server or keep.</summary>
public sealed class ExportViewModel : DialogViewModel
{
    private readonly Session _session;
    private bool _includeFiles = true;

    /// <param name="selected">Packages and groups to tick to start with (those selected on the Packages screen).</param>
    public ExportViewModel(Session session, IEnumerable<PackageSummary> packages, IEnumerable<GroupView> groups, IReadOnlyCollection<string>? selected = null)
    {
        _session = session;
        Rows = [.. groups.Select(g => new ExportRow(g.Name, true, Format.Count(g.Packages.Count, "package"))),
                .. packages.Select(p => new ExportRow(p.Name, false, p.Version ?? string.Empty))];
        foreach (var r in Rows.Where(r => selected?.Contains(r.Name, StringComparer.OrdinalIgnoreCase) == true))
        {
            r.IsChecked = true;
        }
        foreach (var r in Rows)
        {
            r.PropertyChanged += (_, _) => OnPropertyChanged(nameof(SummaryText));
        }
        ExportCommand = new AsyncCommand(ExportAsync, () => Rows.Any(r => r.IsChecked));
        SelectAllCommand = new Command(() => Tick(true));
        SelectNoneCommand = new Command(() => Tick(false));
    }

    public override string Title => "Export packages";

    public IReadOnlyList<ExportRow> Rows { get; }

    /// <summary>Put installers and files in the export (including ones used from where they are), so it works on any server.</summary>
    public bool IncludeFiles
    {
        get => _includeFiles;
        set => Set(ref _includeFiles, value);
    }

    public string SummaryText =>
        $"{Format.Count(Rows.Count(r => r.IsChecked && !r.IsGroup), "package")} and {Format.Count(Rows.Count(r => r.IsChecked && r.IsGroup), "folder")} ticked. " +
        "Folders bring their packages and the folders inside them, and packages bring any packages their steps run.";

    public AsyncCommand ExportCommand { get; }

    public Command SelectAllCommand { get; }

    public Command SelectNoneCommand { get; }

    /// <summary>Where the export was saved, once saved.</summary>
    public string? SavedTo { get; private set; }

    private void Tick(bool on)
    {
        foreach (var r in Rows)
        {
            r.IsChecked = on;
        }
    }

    private async Task ExportAsync()
    {
        var chosen = Rows.Where(r => r.IsChecked).ToList();
        var suggested = (chosen.Count == 1 ? chosen[0].Name : "OpenDeploy packages") + Core.Import.PackageArchive.Extension;
        var path = _session.Ui.SaveFile("Export packages", "OpenDeploy exports (*.odpack)|*.odpack", Clean(suggested));
        if (path is null)
        {
            return;
        }
        var request = new ExportRequest([.. chosen.Where(r => !r.IsGroup).Select(r => r.Name)], [.. chosen.Where(r => r.IsGroup).Select(r => r.Name)], _includeFiles);
        List<string>? notes = null;
        var temp = path + ".part";
        var ok = await _session.RunAsync("Exporting", async () =>
        {
            await using (var file = File.Create(temp))
            {
                notes = await _session.Server.ExportAsync(request, file).ConfigureAwait(true);
            }
            File.Move(temp, path, overwrite: true);
        }).ConfigureAwait(true);
        if (!ok)
        {
            File.Delete(temp);
            return;
        }
        SavedTo = path;
        var size = Format.Size(new FileInfo(path).Length);
        var text = $"Saved {Path.GetFileName(path)} ({size})." +
                   (notes is { Count: > 0 } ? Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, notes) : string.Empty);
        _session.Ui.ShowMessage(text, Title, notes is { Count: > 0 } ? MessageKind.Warning : MessageKind.Information);
        Close(true);
    }

    private static string Clean(string name) =>
        string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c is ':' or '*' or '?' or '"' or '<' or '>' or '|' ? '-' : c));
}
