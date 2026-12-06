using System.Collections.ObjectModel;
using System.Globalization;
using OpenDeploy.Client;
using OpenDeploy.Core.Packages;

namespace OpenDeploy.Presentation;

/// <summary>
/// The package editor: a new package (optionally started from an installer) or an existing one.
/// Files added here wait on this computer until Save, which saves package.yaml first, then
/// uploads the new files and removes the ones taken out.
/// </summary>
public sealed class PackageEditorViewModel : DialogViewModel
{
    private readonly Session _session;
    private readonly PackageDefinition _definition;
    private readonly List<string> _removedFiles = [];
    private string? _oldName;
    private StepEditor? _selectedStep;
    private PackageFileItem? _selectedFile;
    private string _addStepType = StepTypes.Install;
    private string _timeoutText;
    private string _stepTimeoutText;
    private bool _isDirty;
    private string _problemsText = string.Empty;
    private string _installerNote = string.Empty;
    private bool _copyInstallers;

    /// <param name="packages">Every package's name (for "run another package" steps).</param>
    /// <param name="source">The package to edit, or null for a new one.</param>
    public PackageEditorViewModel(Session session, IReadOnlyList<string> packages, PackageSource? source = null)
    {
        _session = session;
        _oldName = source?.Name;
        _definition = source is null
            ? new PackageDefinition { Version = "1.0", Options = new PackageOptions { TimeoutMinutes = 120, StepTimeoutMinutes = 60 } }
            : PackageYaml.Parse(source.Yaml);
        Packages = [.. packages.Where(p => source is null || !p.Equals(source.Name, StringComparison.OrdinalIgnoreCase))];
        _timeoutText = Text(_definition.Options.TimeoutMinutes);
        _stepTimeoutText = Text(_definition.Options.StepTimeoutMinutes);
        if (source is not null)
        {
            foreach (var f in source.Files)
            {
                Files.Add(new PackageFileItem(f.Path, f.Size, null));
            }
            _problemsText = Problems(source.Problems);
        }

        Conditions = new ConditionListEditor(_definition.Conditions, MarkDirty);
        foreach (var step in _definition.Steps)
        {
            Steps.Add(NewStepEditor(step));
        }
        Renumber();
        SelectedStep = Steps.FirstOrDefault();
        Steps.CollectionChanged += (_, _) => Renumber();

        AddStepCommand = new Command(() => AddStep(_addStepType));
        DuplicateStepCommand = new Command(DuplicateStep, () => _selectedStep is not null);
        RemoveStepCommand = new Command(RemoveStep, () => _selectedStep is not null);
        MoveStepUpCommand = new Command(() => MoveStep(-1), () => _selectedStep is not null && Steps.IndexOf(_selectedStep) > 0);
        MoveStepDownCommand = new Command(() => MoveStep(1), () => _selectedStep is not null && Steps.IndexOf(_selectedStep) < Steps.Count - 1);
        AddFilesCommand = new Command(AddFiles);
        AddInstallerCommand = new Command(AddInstallers);
        BrowseInstallerCommand = new Command(BrowseInstaller, () => _selectedStep is { IsInstall: true });
        CopyIntoPackageCommand = new Command(CopyIntoPackage, () => _selectedStep is { UsesOutsideFile: true });
        RemoveFileCommand = new Command(RemoveFile, () => _selectedFile is not null);
        SaveCommand = new AsyncCommand(SaveAsync, () => _session.IsConnected);
    }

    public override string Title => _oldName is null ? "New package" : $"Edit {_oldName}";

    /// <summary>The package's name once saved (also after a rename).</summary>
    public string? SavedName { get; private set; }

    public bool IsDirty
    {
        get => _isDirty;
        private set => Set(ref _isDirty, value);
    }

    // ---- Package ----

    public string Name { get => _definition.Name; set => Change(() => _definition.Name = value ?? string.Empty); }
    public string Version { get => _definition.Version ?? string.Empty; set => Change(() => _definition.Version = ConditionEditor.Blank(value)); }
    public string Description { get => _definition.Description ?? string.Empty; set => Change(() => _definition.Description = ConditionEditor.Blank(value)); }
    public string Publisher { get => _definition.Publisher ?? string.Empty; set => Change(() => _definition.Publisher = ConditionEditor.Blank(value)); }
    public string TimeoutText { get => _timeoutText; set => Change(() => _timeoutText = value ?? string.Empty); }
    public string StepTimeoutText { get => _stepTimeoutText; set => Change(() => _stepTimeoutText = value ?? string.Empty); }

    public bool IsFromLibrary => _definition.IsFromLibrary;

    public string LibraryText => IsFromLibrary
        ? $"Imported from the package library ({_definition.WinGetId}). Updating it from the library replaces the steps and conditions marked " +
          "'from the library'; anything you add yourself is kept."
        : string.Empty;

    public ConditionListEditor Conditions { get; }

    /// <summary>Why the package can't be deployed yet (as the server saw it when last loaded or saved).</summary>
    public string ProblemsText
    {
        get => _problemsText;
        private set
        {
            if (Set(ref _problemsText, value))
            {
                OnPropertyChanged(nameof(HasProblems));
            }
        }
    }

    public bool HasProblems => _problemsText.Length > 0;

    /// <summary>What the last installer added told us, e.g. that its switches are a best guess.</summary>
    public string InstallerNote
    {
        get => _installerNote;
        private set
        {
            if (Set(ref _installerNote, value))
            {
                OnPropertyChanged(nameof(HasInstallerNote));
            }
        }
    }

    public bool HasInstallerNote => _installerNote.Length > 0;

    // ---- Steps ----

    public ObservableCollection<StepEditor> Steps { get; } = [];

    public StepEditor? SelectedStep
    {
        get => _selectedStep;
        set
        {
            if (Set(ref _selectedStep, value))
            {
                OnPropertyChanged(nameof(HasSelectedStep));
            }
        }
    }

    public bool HasSelectedStep => _selectedStep is not null;

    public IReadOnlyList<Choice> StepTypeChoices { get; } = StepEditor.Types;

    public string AddStepType
    {
        get => _addStepType;
        set => Set(ref _addStepType, value);
    }

    /// <summary>Other packages, for "run another package" steps.</summary>
    public IReadOnlyList<string> Packages { get; }

    public Command AddStepCommand { get; }

    public Command DuplicateStepCommand { get; }

    public Command RemoveStepCommand { get; }

    public Command MoveStepUpCommand { get; }

    public Command MoveStepDownCommand { get; }

    public string StepsText => Steps.Count == 0 ? "No steps yet. Add one, or add an installer on the Files tab." : Format.Count(Steps.Count, "step") + ", run in this order.";

    // ---- Files ----

    public ObservableCollection<PackageFileItem> Files { get; } = [];

    public PackageFileItem? SelectedFile
    {
        get => _selectedFile;
        set => Set(ref _selectedFile, value);
    }

    public Command AddFilesCommand { get; }

    /// <summary>Adds Install steps for installers, used from where they are unless <see cref="CopyInstallers"/> is on.</summary>
    public Command AddInstallerCommand { get; }

    /// <summary>Points the selected Install step at an installer, used from where it is.</summary>
    public Command BrowseInstallerCommand { get; }

    /// <summary>Copies the selected step's outside file (or folder) into the package and points the step at the copy.</summary>
    public Command CopyIntoPackageCommand { get; }

    /// <summary>
    /// Off (the default): new installers are used from where they are, e.g. \\dc1\netlogon\app.msi, and the
    /// server copies them to each computer when it deploys. On: they're copied into the package when you save.
    /// </summary>
    public bool CopyInstallers
    {
        get => _copyInstallers;
        set => Set(ref _copyInstallers, value);
    }

    public Command RemoveFileCommand { get; }

    public string FilesText => Files.Count == 0
        ? "No files. Add the installer and anything else the steps need; they're copied to each computer when it deploys."
        : $"{Format.Count(Files.Count, "file")}, {Format.Size(Files.Sum(f => f.Size))}" +
          (Files.Any(f => f.IsNew) ? ". New files are uploaded when you save." : ".");

    public AsyncCommand SaveCommand { get; }

    public StepEditor AddStep(string type, Action<PackageStep>? setUp = null)
    {
        var model = new PackageStep { Type = type, Name = StepEditor.Types.FirstOrDefault(t => t.Value == type)?.Label ?? type };
        setUp?.Invoke(model);
        return InsertStep(model);
    }

    /// <summary>Puts a step after the selected one (or at the end) and selects it.</summary>
    private StepEditor InsertStep(PackageStep model)
    {
        var editor = NewStepEditor(model);
        var at = _selectedStep is null ? Steps.Count : Steps.IndexOf(_selectedStep) + 1;
        Steps.Insert(at, editor);
        SyncStepOrder();
        SelectedStep = editor;
        MarkDirty();
        return editor;
    }

    /// <summary>
    /// Adds a file. If it's an installer that no step uses yet, adds an Install step for it, and
    /// fills in the package's name, version and publisher if they're still empty. For an MSI,
    /// also adds a condition so computers that already have this version (or newer) are skipped.
    /// </summary>
    /// <param name="copy">
    /// Copy the file into the package. If null, installers follow <see cref="CopyInstallers"/>
    /// (by default they're used from where they are) and other files are copied.
    /// </param>
    public void AddLocalFile(string localPath, bool? copy = null)
    {
        var name = System.IO.Path.GetFileName(localPath);
        var extension = System.IO.Path.GetExtension(name).ToUpperInvariant();
        var isInstaller = extension is ".MSI" or ".EXE" or ".MSP" or ".MSU";
        var intoPackage = copy ?? (!isInstaller || _copyInstallers);
        if (intoPackage)
        {
            AddPackageFile(name, localPath);
        }

        var stepFile = intoPackage ? name : localPath;
        if (!isInstaller || _definition.Steps.Any(s => string.Equals(s.File, stepFile, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        InstallerInfo info;
        try
        {
            info = InstallerInspector.Inspect(localPath, name, _session.InstallerReader);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            info = new InstallerInfo(name, "EXE", string.Empty, null, null, null, null, $"Couldn't read {name} to work out its switches: {ex.Message}");
        }

        if (_definition.Name.Trim().Length == 0)
        {
            Name = info.ProductName ?? System.IO.Path.GetFileNameWithoutExtension(name);
        }
        if (info.Version is not null && (_definition.Version is null or "1.0"))
        {
            Version = info.Version;
        }
        if (info.Publisher is not null && _definition.Publisher is null)
        {
            Publisher = info.Publisher;
        }
        AddStep(StepTypes.Install, s =>
        {
            s.Name = "Install " + (info.ProductName ?? name);
            s.File = stepFile;
            s.Parameters = info.Parameters.Length > 0 ? info.Parameters : null;
        });
        if (info.Kind == "MSI" && info.ProductName is not null && info.Version is not null &&
            !_definition.Conditions.Any(c => c.Type == ConditionTypes.Application))
        {
            Conditions.Add(ConditionTypes.Application, c =>
            {
                c.Name = [info.ProductName];
                c.State = "NotInstalledOrOlder";
                c.Version = info.Version;
            });
        }
        InstallerNote = $"{name}: {info.Kind}" +
            (info.ProductName is null ? string.Empty : $", {info.ProductName} {info.Version}".TrimEnd()) +
            (info.Note is null ? "." : ". " + info.Note);
    }

    /// <summary>Asks before throwing away unsaved changes. True if it's fine to close.</summary>
    public bool ConfirmClose() =>
        !_isDirty || _session.Ui.Confirm("Close without saving your changes to this package?", Title);

    private StepEditor NewStepEditor(PackageStep step) =>
        new(step, MarkDirty, () => [.. Files.Select(f => f.Path)], Packages);

    private void DuplicateStep()
    {
        if (_selectedStep is null)
        {
            return;
        }
        // A deep copy, through the package format (so nothing is shared, and unknown keys come along).
        var copy = PackageYaml.Parse(PackageYaml.Serialize(new PackageDefinition { Name = "copy", Steps = [_selectedStep.Model] })).Steps[0];
        copy.Name += " (copy)";
        copy.Managed = false;
        foreach (var c in copy.Conditions)
        {
            c.Managed = false;
        }
        InsertStep(copy);
    }

    private void RemoveStep()
    {
        if (_selectedStep is null)
        {
            return;
        }
        if (_selectedStep.Managed && !_session.Ui.Confirm(
                "This step comes from the package library, so updating the package from the library will add it back. Remove it anyway?", Title))
        {
            return;
        }
        var i = Steps.IndexOf(_selectedStep);
        Steps.RemoveAt(i);
        SyncStepOrder();
        SelectedStep = Steps.Count == 0 ? null : Steps[Math.Min(i, Steps.Count - 1)];
        MarkDirty();
    }

    private void MoveStep(int by)
    {
        if (_selectedStep is null)
        {
            return;
        }
        var from = Steps.IndexOf(_selectedStep);
        var to = from + by;
        if (to < 0 || to >= Steps.Count)
        {
            return;
        }
        var step = _selectedStep;
        Steps.Move(from, to);
        SyncStepOrder();
        SelectedStep = step;
        MarkDirty();
    }

    /// <summary>The package's step list follows the editor's order.</summary>
    private void SyncStepOrder()
    {
        _definition.Steps.Clear();
        _definition.Steps.AddRange(Steps.Select(s => s.Model));
    }

    private void Renumber()
    {
        for (var i = 0; i < Steps.Count; i++)
        {
            Steps[i].SetNumber(i + 1);
        }
        OnPropertyChanged(nameof(StepsText));
    }

    private const string InstallerFilter = "Installers (*.msi;*.exe;*.msp;*.msu)|*.msi;*.exe;*.msp;*.msu|All files (*.*)|*.*";

    private void AddFiles()
    {
        foreach (var file in _session.Ui.PickFiles("Add files to the package", InstallerFilter))
        {
            AddLocalFile(file, copy: true);
        }
    }

    private void AddInstallers()
    {
        foreach (var file in _session.Ui.PickFiles("Choose installers", InstallerFilter))
        {
            AddLocalFile(file);
        }
    }

    private void BrowseInstaller()
    {
        if (_selectedStep is { IsInstall: true } step && _session.Ui.PickFile("Choose the installer", InstallerFilter) is { } file)
        {
            step.File = file;
        }
    }

    /// <summary>A file to upload into the package (replacing one of the same name).</summary>
    private void AddPackageFile(string path, string localPath)
    {
        var existing = Files.FirstOrDefault(f => f.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            Files.Remove(existing);
        }
        _removedFiles.RemoveAll(r => r.Equals(path, StringComparison.OrdinalIgnoreCase));
        var item = new PackageFileItem(path, new FileInfo(localPath).Length, localPath);
        Files.Add(item);
        SelectedFile = item;
        FilesChanged();
    }

    private void CopyIntoPackage()
    {
        if (_selectedStep is not { UsesOutsideFile: true } step)
        {
            return;
        }
        try
        {
            if (step.IsInstall)
            {
                var file = step.File;
                var name = System.IO.Path.GetFileName(file);
                if (step.IncludeFolder)
                {
                    AddFolder(System.IO.Path.GetDirectoryName(file)!, string.Empty);
                    step.IncludeFolder = false;
                }
                else
                {
                    AddPackageFile(name, file);
                }
                step.File = name;
            }
            else
            {
                var source = step.Source;
                var name = System.IO.Path.GetFileName(source.TrimEnd('\\', '/'));
                if (Directory.Exists(source))
                {
                    AddFolder(source, name + System.IO.Path.DirectorySeparatorChar);
                }
                else
                {
                    AddPackageFile(name, source);
                }
                step.Source = name;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _session.Ui.ShowMessage($"Couldn't read it to copy it into the package: {ex.Message}", Title);
        }
    }

    private void AddFolder(string folder, string prefix)
    {
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            AddPackageFile(prefix + System.IO.Path.GetRelativePath(folder, file), file);
        }
    }

    private void RemoveFile()
    {
        if (_selectedFile is null)
        {
            return;
        }
        var file = _selectedFile;
        var users = Steps.Where(s => string.Equals(s.Model.File, file.Path, StringComparison.OrdinalIgnoreCase)).Select(s => s.Title).ToList();
        if (users.Count > 0 && !_session.Ui.Confirm($"{file.Path} is used by: {string.Join(", ", users)}. Remove it anyway?", Title))
        {
            return;
        }
        if (!file.IsNew)
        {
            _removedFiles.Add(file.Path);
        }
        Files.Remove(file);
        SelectedFile = null;
        FilesChanged();
    }

    private void FilesChanged()
    {
        OnPropertyChanged(nameof(FilesText));
        foreach (var s in Steps)
        {
            s.RaiseFiles();
        }
        MarkDirty();
    }

    private async Task SaveAsync()
    {
        // Check everything first, and say exactly what to fix.
        var problems = new List<string>();
        if (_definition.Name.Trim().Length == 0)
        {
            problems.Add("Give the package a name.");
        }
        var timeout = Parse(_timeoutText, "Timeout per computer", problems);
        var stepTimeout = Parse(_stepTimeoutText, "Timeout per step", problems);
        problems.AddRange(Conditions.Problems().Select(p => $"Package conditions: {p}."));
        foreach (var step in Steps)
        {
            problems.AddRange(step.Apply().Select(p => $"Step {step.Number} {step.Title}: {p}."));
        }
        if (problems.Count > 0)
        {
            _session.Ui.ShowMessage("Before saving:\n\n" + string.Join("\n", problems.Select(p => "• " + p)), Title, MessageKind.Warning);
            return;
        }
        _definition.Options.TimeoutMinutes = timeout;
        _definition.Options.StepTimeoutMinutes = stepTimeout;
        SyncStepOrder();

        var yaml = PackageYaml.Serialize(_definition);
        PackageSaved? saved = null;
        PackageSource? after = null;
        var ok = await _session.RunAsync("Saving the package", async () =>
        {
            saved = await _session.Server.SavePackageAsync(new PackageSaveRequest(yaml, _oldName)).ConfigureAwait(true);
            _oldName = saved.Name; // from here on it exists, even if an upload fails
            foreach (var removed in _removedFiles.ToList())
            {
                await _session.Server.DeletePackageFileAsync(saved.Name, removed).ConfigureAwait(true);
                _removedFiles.Remove(removed);
            }
            foreach (var file in Files.Where(f => f.IsNew).ToList())
            {
                _session.StatusText = $"Uploading {file.Path} ({Format.Size(file.Size)})…";
                await using var stream = System.IO.File.OpenRead(file.LocalPath!);
                await _session.Server.UploadPackageFileAsync(saved.Name, file.Path, stream).ConfigureAwait(true);
                file.Uploaded();
            }
            after = await _session.Server.GetPackageSourceAsync(saved.Name).ConfigureAwait(true);
        }).ConfigureAwait(true);
        _session.StatusText = "Ready";
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(FilesText));
        if (saved is not null)
        {
            SavedName = saved.Name;
        }
        if (!ok || after is null)
        {
            return; // the problem has been shown; the editor stays open
        }

        IsDirty = false;
        ProblemsText = Problems(after.Problems);
        if (after.Problems.Count > 0 &&
            _session.Ui.Confirm($"Saved. It can't be deployed yet:\n\n{string.Join("\n", after.Problems.Select(p => "• " + p))}\n\nKeep editing?", Title))
        {
            return;
        }
        Close(true);
    }

    private void Change(Action set)
    {
        set();
        OnPropertyChanged(null);
        MarkDirty();
    }

    private void MarkDirty() => IsDirty = true;

    private static string Text(int? n) => n?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;

    private static string Problems(IReadOnlyList<string> problems) =>
        problems.Count == 0 ? string.Empty : "Can't be deployed yet: " + string.Join(" ", problems);

    private static int? Parse(string text, string label, List<string> problems)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        if (int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var n) && n is >= 1 and <= 24 * 60)
        {
            return n;
        }
        problems.Add($"{label} needs to be a whole number of minutes.");
        return null;
    }
}

/// <summary>A file in the package; new ones wait on this computer until Save uploads them.</summary>
public sealed class PackageFileItem(string path, long size, string? localPath) : ObservableObject
{
    public string Path { get; } = path;

    public long Size { get; } = size;

    public string SizeText => Format.Size(Size);

    /// <summary>Where the file is on this computer, until it's uploaded.</summary>
    public string? LocalPath { get; private set; } = localPath;

    public bool IsNew => LocalPath is not null;

    public string StatusText => IsNew ? "New: uploaded when you save" : string.Empty;

    internal void Uploaded()
    {
        LocalPath = null;
        OnPropertyChanged(null);
    }
}
