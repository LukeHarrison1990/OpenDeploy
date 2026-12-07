using System.Collections.ObjectModel;
using OpenDeploy.Client;
using OpenDeploy.Core.Import;

namespace OpenDeploy.Presentation;

/// <summary>PDQ Deploy on this computer, if it's installed.</summary>
public interface IPdqDeploy
{
    /// <summary>PDQ Deploy's console is installed here.</summary>
    bool IsInstalled { get; }

    /// <summary>Exports every package with PDQ Deploy's own command line (PDQDeploy ExportPackages).</summary>
    Task<PdqLocalExport> ExportAllAsync(CancellationToken ct = default);
}

/// <param name="Exports">The XML of each exported file.</param>
/// <param name="Repository">PDQ's repository folder, if it could be found out.</param>
public sealed record PdqLocalExport(IReadOnlyList<string> Exports, string? Repository);

/// <summary>A package in an import, to tick (or not).</summary>
public sealed class ImportRow(ImportPreviewPackage package) : ObservableObject
{
    private bool _isChecked = true;

    public ImportPreviewPackage Package { get; } = package;

    public string Name => Package.Name;

    public string Folder => Package.Folder ?? string.Empty;

    public bool IsChecked
    {
        get => _isChecked;
        set => Set(ref _isChecked, value);
    }

    /// <summary>The most serious of: Can't reach installer, Needs a look, Adjusted, Ready.</summary>
    public string Status => Package.MissingFiles.Count > 0 ? "Can't reach installer"
        : Package.Check.Count > 0 ? "Needs a look"
        : Package.Adjusted.Count > 0 ? "Adjusted"
        : "Ready";

    public bool NeedsAttention => Package.MissingFiles.Count > 0 || Package.Check.Count > 0;

    public string ExistsText => Package.Exists ? "Already here" : string.Empty;

    public string StepsText => string.Join(Environment.NewLine, Package.Steps.Select((s, i) => $"{i + 1}. {s}"));

    public string NotesText
    {
        get
        {
            var notes = Package.MissingFiles.Select(f => $"• The server can't reach {f}. Check the path, and that the OpenDeploy Server's account can read it.")
                .Concat(Package.Check.Select(c => "• " + c))
                .Concat(Package.Adjusted.Select(a => "• " + a))
                .ToList();
            return notes.Count == 0 ? "Nothing to change: it imports as it is." : string.Join(Environment.NewLine, notes);
        }
    }
}

/// <summary>The import dialog: a preview of the packages, ticks, and how to import them.</summary>
public abstract class ImportViewModel : DialogViewModel
{
    private bool _copyFiles;
    private bool _makeGroups = true;
    private string _ifExists = "Skip";
    private ImportRow? _selected;
    private string _sourceText = string.Empty;
    private string _groupsText = string.Empty;

    protected ImportViewModel(Session session)
    {
        Session = session;
        ImportCommand = new AsyncCommand(ImportAsync, () => Items.Any(i => i.IsChecked));
        SelectAllCommand = new Command(() => Tick(true), () => Items.Count > 0);
        SelectNoneCommand = new Command(() => Tick(false), () => Items.Count > 0);
    }

    public IReadOnlyList<Choice> IfExistsChoices { get; } =
    [
        new("Skip", "Skip it (keep the one here)"),
        new("Replace", "Replace the one here"),
        new("KeepBoth", "Keep both (import as \"Name (2)\")"),
    ];

    protected Session Session { get; }

    /// <summary>Shows PDQ's choices (read from PDQ, its repository folder).</summary>
    public virtual bool IsPdq => false;

    public abstract string IntroText { get; }

    public AsyncCommand ImportCommand { get; }

    public Command SelectAllCommand { get; }

    public Command SelectNoneCommand { get; }

    /// <summary>Off (the default): installers stay where they are, as in PDQ. On: the server copies them into the packages.</summary>
    public bool CopyFiles
    {
        get => _copyFiles;
        set => Set(ref _copyFiles, value);
    }

    public bool MakeGroups
    {
        get => _makeGroups;
        set => Set(ref _makeGroups, value);
    }

    public string IfExists
    {
        get => _ifExists;
        set => Set(ref _ifExists, value ?? "Skip");
    }

    public ObservableCollection<ImportRow> Items { get; } = [];

    public ImportRow? Selected
    {
        get => _selected;
        set => Set(ref _selected, value);
    }

    public bool HasItems => Items.Count > 0;

    public string SourceText
    {
        get => _sourceText;
        protected set => Set(ref _sourceText, value);
    }

    public string GroupsText
    {
        get => _groupsText;
        private set => Set(ref _groupsText, value);
    }

    public abstract string GroupsLabel { get; }

    public string SummaryText => Items.Count == 0
        ? string.Empty
        : $"{Format.Count(Items.Count(i => i.IsChecked), "package")} of {Items.Count} ticked. " +
          $"{Items.Count(i => i.Status == "Ready")} ready, {Items.Count(i => i.Status == "Adjusted")} adjusted, {Items.Count(i => i.NeedsAttention)} need a look.";

    /// <summary>What was imported, once done.</summary>
    public ImportSummary? Result { get; private set; }

    /// <summary>Shows a preview, keeping any ticks the user took off.</summary>
    protected void Show(ImportPreview preview)
    {
        ArgumentNullException.ThrowIfNull(preview);
        var unticked = Items.Where(i => !i.IsChecked).Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var item in Items)
        {
            item.PropertyChanged -= ItemChanged;
        }
        Items.Clear();
        foreach (var p in preview.Packages)
        {
            var item = new ImportRow(p) { IsChecked = !unticked.Contains(p.Name) };
            item.PropertyChanged += ItemChanged;
            Items.Add(item);
        }
        Selected = Items.FirstOrDefault(i => i.NeedsAttention) ?? Items.FirstOrDefault();
        GroupsText = preview.Groups.Count == 0
            ? "None in this import."
            : string.Join(Environment.NewLine, preview.Groups.Select(g => $"{g.Name}: {Format.Count(g.Packages.Count, "package")}" + (g.Exists ? " (already a group here)" : string.Empty)));
        if (preview.Ignored.Count > 0)
        {
            GroupsText += Environment.NewLine + "Not imported: " + string.Join(", ", preview.Ignored) + ".";
        }
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(SummaryText));
    }

    protected abstract Task<ImportSummary> ImportCoreAsync(IReadOnlyList<string> chosen);

    private void ItemChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => OnPropertyChanged(nameof(SummaryText));

    private void Tick(bool on)
    {
        foreach (var i in Items)
        {
            i.IsChecked = on;
        }
    }

    private async Task ImportAsync()
    {
        var chosen = Items.Where(i => i.IsChecked).Select(i => i.Name).ToList();
        ImportSummary? summary = null;
        if (!await Session.RunAsync("Importing", async () => summary = await ImportCoreAsync(chosen).ConfigureAwait(true)).ConfigureAwait(true) ||
            summary is null)
        {
            return;
        }
        Result = summary;
        var n = Environment.NewLine;
        var text = $"Imported {Format.Count(summary.Imported.Count, "package")}" +
                   (summary.Groups.Count > 0 ? $" and {Format.Count(summary.Groups.Count, "group")} ({string.Join(", ", summary.Groups)})" : string.Empty) + "." +
                   (summary.Skipped.Count > 0 ? $"{n}Skipped (already here): {string.Join(", ", summary.Skipped)}." : string.Empty) +
                   (summary.Problems.Count > 0 ? $"{n}{n}{string.Join(n, summary.Problems)}" : string.Empty) +
                   (Items.Any(i => i.IsChecked && i.NeedsAttention) ? $"{n}{n}Some packages need a look: their problems show on the Packages screen." : string.Empty);
        Session.Ui.ShowMessage(text, Title, summary.Problems.Count > 0 ? MessageKind.Warning : MessageKind.Information);
        Close(true);
    }
}

/// <summary>Bringing packages across from PDQ Deploy.</summary>
public sealed class PdqImportViewModel : ImportViewModel
{
    private IReadOnlyList<string> _exports = [];
    private string _repository = PdqImporter.DefaultRepository;

    public PdqImportViewModel(Session session) : base(session)
    {
        FromPdqCommand = new AsyncCommand(FromPdqAsync, () => CanUsePdq);
        ChooseFilesCommand = new AsyncCommand(ChooseFilesAsync);
        RefreshCommand = new AsyncCommand(PreviewAsync, () => _exports.Count > 0);
    }

    public override string Title => "Import from PDQ Deploy";

    public override bool IsPdq => true;

    /// <summary>PDQ Deploy is installed on this computer, so its packages can be read straight from it.</summary>
    public bool CanUsePdq => Session.PdqDeploy?.IsInstalled == true;

    public override string IntroText => CanUsePdq
        ? "PDQ Deploy is installed on this computer, so OpenDeploy can read all its packages straight from it (any edition). Or choose files exported from PDQ Deploy (File > Export)."
        : "Choose packages or folders exported from PDQ Deploy: in PDQ Deploy, select them and use File > Export. Folders become package groups.";

    public override string GroupsLabel => "Make a package group from each PDQ folder";

    public AsyncCommand FromPdqCommand { get; }

    public AsyncCommand ChooseFilesCommand { get; }

    public AsyncCommand RefreshCommand { get; }

    /// <summary>PDQ's repository folder, for packages whose installers are in $(Repository).</summary>
    public string Repository
    {
        get => _repository;
        set => Set(ref _repository, value ?? string.Empty);
    }

    /// <summary>Loads exports (from files, PDQ Deploy itself, or tests).</summary>
    public Task LoadAsync(IReadOnlyList<string> exports, string source)
    {
        _exports = exports;
        SourceText = source;
        return PreviewAsync();
    }

    /// <summary>Loads exported files: false (with the reason shown) if one isn't a PDQ Deploy export.</summary>
    public async Task<bool> LoadFilesAsync(IReadOnlyList<string> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var texts = new List<string>();
        foreach (var f in files)
        {
            var text = await File.ReadAllTextAsync(f).ConfigureAwait(true);
            if (!PdqImporter.IsPdqExport(text))
            {
                Session.Ui.ShowMessage($"{Path.GetFileName(f)} isn't a PDQ Deploy export.", Title, MessageKind.Warning);
                return false;
            }
            texts.Add(text);
        }
        await LoadAsync(texts, files.Count == 1 ? Path.GetFileName(files[0]) : Format.Count(files.Count, "file")).ConfigureAwait(true);
        return true;
    }

    protected override Task<ImportSummary> ImportCoreAsync(IReadOnlyList<string> chosen) =>
        Session.Server.ImportPdqAsync(new PdqImportRequest(_exports, _repository, chosen, CopyFiles, IfExists, MakeGroups));

    private async Task FromPdqAsync()
    {
        PdqLocalExport? export = null;
        if (!await Session.RunAsync("Asking PDQ Deploy for its packages", async () => export = await Session.PdqDeploy!.ExportAllAsync().ConfigureAwait(true)).ConfigureAwait(true) ||
            export is null)
        {
            return;
        }
        if (export.Exports.Count == 0)
        {
            Session.Ui.ShowMessage("PDQ Deploy didn't export any packages.", Title);
            return;
        }
        if (!string.IsNullOrWhiteSpace(export.Repository))
        {
            Repository = export.Repository;
        }
        await LoadAsync(export.Exports, "From PDQ Deploy on this computer").ConfigureAwait(true);
    }

    private async Task ChooseFilesAsync()
    {
        var files = Session.Ui.PickFiles("Choose PDQ Deploy exports", "PDQ Deploy exports (*.xml)|*.xml|All files (*.*)|*.*");
        if (files.Count > 0)
        {
            await LoadFilesAsync(files).ConfigureAwait(true);
        }
    }

    private async Task PreviewAsync()
    {
        ImportPreview? preview = null;
        var request = new PdqImportRequest(_exports, _repository);
        if (await Session.RunAsync("Reading the PDQ Deploy packages", async () => preview = await Session.Server.PreviewPdqImportAsync(request).ConfigureAwait(true)).ConfigureAwait(true) &&
            preview is not null)
        {
            Show(preview);
        }
    }
}

/// <summary>Importing an OpenDeploy export (.odpack).</summary>
public sealed class ArchiveImportViewModel(Session session) : ImportViewModel(session)
{
    private string? _id;
    private bool _includesFiles;

    public override string Title => "Import packages";

    public override string IntroText => _id is null
        ? "Choose an OpenDeploy export (.odpack)."
        : _includesFiles
            ? "This export includes the packages' installers and files: they're copied into the packages."
            : "This export doesn't include installers: packages that kept theirs in the package will need them added.";

    public override string GroupsLabel => "Import the package groups too";

    /// <summary>Sends the export to the server and shows what's in it. False if that failed (the reason has been shown).</summary>
    public async Task<bool> LoadFileAsync(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArchiveUploaded? uploaded = null;
        var ok = await Session.RunAsync($"Reading {Path.GetFileName(path)}", async () =>
        {
            await using var file = File.OpenRead(path);
            uploaded = await Session.Server.UploadImportAsync(file).ConfigureAwait(true);
        }).ConfigureAwait(true);
        if (!ok || uploaded is null)
        {
            return false;
        }
        _id = uploaded.Id;
        _includesFiles = uploaded.IncludesFiles;
        SourceText = Path.GetFileName(path);
        OnPropertyChanged(nameof(IntroText));
        Show(uploaded.Preview);
        return true;
    }

    protected override Task<ImportSummary> ImportCoreAsync(IReadOnlyList<string> chosen) =>
        Session.Server.ImportArchiveAsync(new ArchiveImportRequest(_id!, chosen, IfExists, MakeGroups, CopyFiles));
}
