using System.Collections.ObjectModel;
using System.Globalization;
using OpenDeploy.Core.Packages;

namespace OpenDeploy.Presentation;

/// <summary>A value and how it's shown in a drop-down.</summary>
public sealed record Choice(string Value, string Label);

/// <summary>Edits one condition. Which fields show depends on its type.</summary>
public sealed class ConditionEditor : ObservableObject
{
    private readonly Action _changed;

    public static readonly IReadOnlyList<Choice> Types =
    [
        new(ConditionTypes.Application, "Installed application"),
        new(ConditionTypes.OS, "Windows version"),
        new(ConditionTypes.Architecture, "Architecture"),
        new(ConditionTypes.LoggedOnUser, "Logged-on user"),
        new(ConditionTypes.File, "File"),
        new(ConditionTypes.Registry, "Registry"),
        new(ConditionTypes.PowerShell, "PowerShell script"),
    ];

    public static readonly IReadOnlyList<Choice> ApplicationStates =
    [
        new("NotInstalledOrOlder", "is missing or older than"),
        new("NotInstalled", "is not installed"),
        new("Installed", "is installed"),
        new("OlderThan", "is installed but older than"),
        new("AtLeast", "is at least version"),
    ];

    public static readonly IReadOnlyList<Choice> FileStates =
    [
        new("Exists", "exists"),
        new("NotExists", "doesn't exist"),
        new("VersionLessThan", "has a version older than"),
        new("VersionAtLeast", "has at least version"),
    ];

    public static readonly IReadOnlyList<Choice> RegistryStates =
    [
        new("Exists", "exists"),
        new("NotExists", "doesn't exist"),
        new("Equals", "equals"),
        new("NotEquals", "doesn't equal"),
        new("VersionLessThan", "is a version older than"),
        new("VersionAtLeast", "is at least version"),
    ];

    public ConditionEditor(Condition model, Action changed)
    {
        Model = model;
        _changed = changed;
        if (Model.State is null)
        {
            Model.State = Model.Type switch
            {
                ConditionTypes.Application => "NotInstalledOrOlder",
                ConditionTypes.File or ConditionTypes.Registry => "Exists",
                ConditionTypes.LoggedOnUser => "NotLoggedOn",
                _ => null,
            };
        }
    }

    internal Condition Model { get; }

    public string Type => Model.Type;

    public string TypeLabel => Types.FirstOrDefault(t => t.Value == Model.Type)?.Label ?? Model.Type;

    public string Summary => PackageText.Condition(Model);

    /// <summary>Made by the package library: updated (or replaced) when the package is.</summary>
    public bool Managed => Model.Managed;

    public bool IsArchitecture => Type == ConditionTypes.Architecture;
    public bool IsOS => Type == ConditionTypes.OS;
    public bool IsLoggedOnUser => Type == ConditionTypes.LoggedOnUser;
    public bool IsApplication => Type == ConditionTypes.Application;
    public bool IsFile => Type == ConditionTypes.File;
    public bool IsRegistry => Type == ConditionTypes.Registry;
    public bool IsPowerShell => Type == ConditionTypes.PowerShell;

    // Architecture
    public bool X64 { get => Has(Model.Value, "x64"); set => Toggle(Model.Value, "x64", value); }
    public bool X86 { get => Has(Model.Value, "x86"); set => Toggle(Model.Value, "x86", value); }
    public bool Arm64 { get => Has(Model.Value, "arm64"); set => Toggle(Model.Value, "arm64", value); }

    // Windows version
    public bool Workstation { get => Has(Model.ProductType, "Workstation"); set => Toggle(Model.ProductType, "Workstation", value); }
    public bool Server { get => Has(Model.ProductType, "Server"); set => Toggle(Model.ProductType, "Server", value); }
    public bool DomainController { get => Has(Model.ProductType, "DomainController"); set => Toggle(Model.ProductType, "DomainController", value); }
    public string MinVersion { get => Model.MinVersion ?? string.Empty; set => Change(() => Model.MinVersion = Blank(value)); }
    public string MaxVersion { get => Model.MaxVersion ?? string.Empty; set => Change(() => Model.MaxVersion = Blank(value)); }
    public string NameLike { get => Model.NameLike ?? string.Empty; set => Change(() => Model.NameLike = Blank(value)); }

    /// <summary>Ticks for each Windows release (none ticked: any release).</summary>
    public IReadOnlyList<ReleaseChoice> WorkstationReleases => _releases ??= MakeReleases(server: false);

    public IReadOnlyList<ReleaseChoice> ServerReleases => _serverReleases ??= MakeReleases(server: true);

    private IReadOnlyList<ReleaseChoice>? _releases;
    private IReadOnlyList<ReleaseChoice>? _serverReleases;

    private ReleaseChoice[] MakeReleases(bool server) =>
        [.. OpenDeploy.Protocol.WindowsReleases.All.Where(r => r.Server == server)
            .Select(r => new ReleaseChoice(r.Label, () => Has(Model.Release, r.Name), on => Toggle(Model.Release, r.Name, on)))];

    // Logged-on user
    public bool RequireLoggedOn
    {
        get => string.Equals(Model.State, "LoggedOn", StringComparison.OrdinalIgnoreCase);
        set => Change(() => Model.State = value ? "LoggedOn" : "NotLoggedOn");
    }

    public bool RequireNobody
    {
        get => !RequireLoggedOn;
        set => RequireLoggedOn = !value;
    }

    // Application, File, Registry
    public IReadOnlyList<Choice> StateChoices => Type switch
    {
        ConditionTypes.Application => ApplicationStates,
        ConditionTypes.File => FileStates,
        ConditionTypes.Registry => RegistryStates,
        _ => [],
    };

    public string? State
    {
        get => Model.State;
        set => Change(() => Model.State = value);
    }

    /// <summary>Application names as in Programs and Features, one per line; * is a wildcard.</summary>
    public string NamesText
    {
        get => string.Join(Environment.NewLine, Model.Name);
        set => Change(() => Model.Name = Lines(value));
    }

    public string Version { get => Model.Version ?? string.Empty; set => Change(() => Model.Version = Blank(value)); }

    public bool NeedsVersion =>
        (IsApplication && Model.State is "NotInstalledOrOlder" or "OlderThan" or "AtLeast") ||
        (IsFile && Model.State is "VersionLessThan" or "VersionAtLeast");

    public string Path { get => Model.Path ?? string.Empty; set => Change(() => Model.Path = Blank(value)); }

    public string ValueName { get => Model.ValueName ?? string.Empty; set => Change(() => Model.ValueName = Blank(value)); }

    public string CompareValue { get => Model.CompareValue ?? string.Empty; set => Change(() => Model.CompareValue = Blank(value)); }

    public bool NeedsCompareValue => IsRegistry && Model.State is not ("Exists" or "NotExists" or null);

    // PowerShell
    public string Script { get => Model.Script ?? string.Empty; set => Change(() => Model.Script = Blank(value)); }

    /// <summary>What's missing, for the Save check.</summary>
    internal IEnumerable<string> Problems()
    {
        switch (Type)
        {
            case ConditionTypes.Architecture when Model.Value.Count == 0:
                yield return "an Architecture condition needs at least one architecture ticked";
                break;
            case ConditionTypes.Application when Model.Name.Count == 0:
                yield return "an Installed application condition needs an application name";
                break;
            case ConditionTypes.File or ConditionTypes.Registry when Model.Path is null:
                yield return $"a {TypeLabel} condition needs a path";
                break;
            case ConditionTypes.PowerShell when Model.Script is null:
                yield return "a PowerShell condition needs a script";
                break;
        }
        if (NeedsVersion && Model.Version is null)
        {
            yield return $"the {TypeLabel} condition needs a version";
        }
    }

    private void Change(Action set)
    {
        set();
        OnPropertyChanged(null);
        _changed();
    }

    private static bool Has(List<string> list, string value) => list.Contains(value, StringComparer.OrdinalIgnoreCase);

    private void Toggle(List<string> list, string value, bool on) => Change(() =>
    {
        list.RemoveAll(v => v.Equals(value, StringComparison.OrdinalIgnoreCase));
        if (on)
        {
            list.Add(value);
        }
    });

    internal static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    internal static List<string> Lines(string? text) =>
        [.. (text ?? string.Empty).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0)];
}

/// <summary>A list of conditions (a package's, or a step's), with add and remove.</summary>
public sealed class ConditionListEditor : ObservableObject
{
    private readonly List<Condition> _models;
    private readonly Action _changed;
    private ConditionEditor? _selected;
    private string _addType = ConditionTypes.Application;

    public ConditionListEditor(List<Condition> models, Action changed)
    {
        _models = models;
        _changed = changed;
        foreach (var m in models)
        {
            Items.Add(new ConditionEditor(m, OnChanged));
        }
        AddCommand = new Command(() => Add(_addType));
        RemoveCommand = new Command(Remove, () => _selected is not null);
    }

    public ObservableCollection<ConditionEditor> Items { get; } = [];

    public IReadOnlyList<Choice> Types { get; } = ConditionEditor.Types;

    public string AddType
    {
        get => _addType;
        set => Set(ref _addType, value);
    }

    public ConditionEditor? Selected
    {
        get => _selected;
        set => Set(ref _selected, value);
    }

    public Command AddCommand { get; }

    public Command RemoveCommand { get; }

    public string CountText => Items.Count == 0 ? "No conditions: runs on every computer." : Format.Count(Items.Count, "condition") + ", all of which must be true.";

    public ConditionEditor Add(string type, Action<Condition>? setUp = null)
    {
        var model = new Condition { Type = type };
        if (type == ConditionTypes.Architecture)
        {
            model.Value.Add("x64");
        }
        setUp?.Invoke(model);
        _models.Add(model);
        var editor = new ConditionEditor(model, OnChanged);
        Items.Add(editor);
        Selected = editor;
        OnChanged();
        return editor;
    }

    private void Remove()
    {
        if (_selected is null)
        {
            return;
        }
        var i = Items.IndexOf(_selected);
        _models.Remove(_selected.Model);
        Items.Remove(_selected);
        Selected = Items.Count == 0 ? null : Items[Math.Min(i, Items.Count - 1)];
        OnChanged();
    }

    private void OnChanged()
    {
        OnPropertyChanged(nameof(CountText));
        _changed();
    }

    internal IEnumerable<string> Problems() => Items.SelectMany(i => i.Problems());
}

/// <summary>Edits one step. Which fields show depends on its type.</summary>
public sealed class StepEditor : ObservableObject
{
    private readonly Action _changed;
    private readonly Func<IReadOnlyList<string>> _files;
    private int _number;
    private string _timeoutText;
    private string _successCodesText;
    private string _delayText;
    private string _secondsText;

    public static readonly IReadOnlyList<Choice> Types =
    [
        new(StepTypes.Install, "Install"),
        new(StepTypes.Command, "Command"),
        new(StepTypes.PowerShell, "PowerShell"),
        new(StepTypes.FileCopy, "File copy"),
        new(StepTypes.Uninstall, "Uninstall"),
        new(StepTypes.Reboot, "Restart"),
        new(StepTypes.Sleep, "Wait"),
        new(StepTypes.Message, "Message"),
        new(StepTypes.Nested, "Run another package"),
    ];

    public StepEditor(PackageStep model, Action changed, Func<IReadOnlyList<string>> files, IReadOnlyList<string> packages)
    {
        Model = model;
        Model.Type = StepTypes.Normalize(model.Type) ?? model.Type;
        _changed = changed;
        _files = files;
        Packages = packages;
        _timeoutText = AsText(model.TimeoutMinutes);
        _successCodesText = model.SuccessCodes is { Count: > 0 } codes ? string.Join(", ", codes) : string.Empty;
        _delayText = AsText(model.DelaySeconds);
        _secondsText = AsText(model.Seconds);
        Conditions = new ConditionListEditor(model.Conditions, Changed);
    }

    internal PackageStep Model { get; }

    public string Number => _number + ".";

    internal void SetNumber(int n)
    {
        _number = n;
        OnPropertyChanged(nameof(Number));
    }

    public string Type => Model.Type;

    public string TypeLabel => Types.FirstOrDefault(t => t.Value == Model.Type)?.Label ?? Model.Type;

    /// <summary>Segoe MDL2 Assets glyph for the step's type.</summary>
    public string Icon => Model.Type switch
    {
        StepTypes.Install => "",
        StepTypes.Command => "",
        StepTypes.PowerShell => "",
        StepTypes.FileCopy => "",
        StepTypes.Uninstall => "",
        StepTypes.Reboot => "",
        StepTypes.Sleep => "",
        StepTypes.Message => "",
        StepTypes.Nested => "",
        _ => "",
    };

    /// <summary>The step's name, or its type if it has none.</summary>
    public string Title => string.IsNullOrWhiteSpace(Model.Name) ? TypeLabel : Model.Name;

    public string Summary => PackageText.Step(Model);

    public bool Managed => Model.Managed;

    public string ManagedText => Model.Managed
        ? "Made by the package library: updating the package from the library replaces this step. Your other steps are kept."
        : string.Empty;

    public ConditionListEditor Conditions { get; }

    public IReadOnlyList<string> Packages { get; }

    /// <summary>The package's files, for the installer and file-copy boxes.</summary>
    public IReadOnlyList<string> Files => _files();

    public bool IsInstall => Type == StepTypes.Install;
    public bool IsCommand => Type == StepTypes.Command;
    public bool IsPowerShell => Type == StepTypes.PowerShell;
    public bool IsFileCopy => Type == StepTypes.FileCopy;
    public bool IsUninstall => Type == StepTypes.Uninstall;
    public bool IsReboot => Type == StepTypes.Reboot;
    public bool IsSleep => Type == StepTypes.Sleep;
    public bool IsMessage => Type == StepTypes.Message;
    public bool IsNested => Type == StepTypes.Nested;

    /// <summary>Exit codes and timeouts matter for steps that run something.</summary>
    public bool RunsSomething => Type is StepTypes.Install or StepTypes.Command or StepTypes.PowerShell or StepTypes.Uninstall;

    public string Name { get => Model.Name; set => Change(() => Model.Name = value ?? string.Empty); }

    public bool Enabled { get => Model.Enabled; set => Change(() => Model.Enabled = value); }

    /// <summary>If this step fails, carry on with the next step rather than stopping.</summary>
    public bool ContinueOnError
    {
        get => Model.ErrorMode == ErrorMode.Continue;
        set => Change(() => Model.ErrorMode = value ? ErrorMode.Continue : ErrorMode.Stop);
    }

    public string TimeoutText { get => _timeoutText; set => Change(() => _timeoutText = value ?? string.Empty); }

    /// <summary>Comma-separated; blank means the usual 0, 3010 and 1641.</summary>
    public string SuccessCodesText { get => _successCodesText; set => Change(() => _successCodesText = value ?? string.Empty); }

    // Install
    /// <summary>A file in the package, or a full path (e.g. \\server\share\setup.msi) that stays where it is.</summary>
    public string File { get => Model.File ?? string.Empty; set => Change(() => Model.File = ConditionEditor.Blank(value)); }

    /// <summary>For an installer that stays where it is: copy everything in its folder too.</summary>
    public bool IncludeFolder { get => Model.IncludeFolder; set => Change(() => Model.IncludeFolder = value); }

    /// <summary>The step uses a file (or folder) that stays where it is rather than one in the package.</summary>
    public bool UsesOutsideFile =>
        (IsInstall && PackageFilePaths.IsExternal(Model.File)) || (IsFileCopy && PackageFilePaths.IsExternal(Model.Source));

    public bool IsOutsideInstaller => IsInstall && PackageFilePaths.IsExternal(Model.File);

    public string OutsideFileText => UsesOutsideFile
        ? "Used from where it is: the OpenDeploy Server copies it to each computer when it deploys, so its account needs to be able to read it."
        : string.Empty;
    public string Parameters { get => Model.Parameters ?? string.Empty; set => Change(() => Model.Parameters = ConditionEditor.Blank(value)); }

    // Command / PowerShell
    public string Command { get => Model.Command ?? string.Empty; set => Change(() => Model.Command = ConditionEditor.Blank(value)); }
    public string Script { get => Model.Script ?? string.Empty; set => Change(() => Model.Script = ConditionEditor.Blank(value)); }

    // File copy
    public string Source { get => Model.Source ?? string.Empty; set => Change(() => Model.Source = ConditionEditor.Blank(value)); }
    public string Destination { get => Model.Destination ?? string.Empty; set => Change(() => Model.Destination = ConditionEditor.Blank(value)); }

    // Uninstall: application names, one per line
    public string ApplicationsText
    {
        get => string.Join(Environment.NewLine, Model.Application);
        set => Change(() => Model.Application = ConditionEditor.Lines(value));
    }

    // Restart / Wait / Message / Nested
    public string DelayText { get => _delayText; set => Change(() => _delayText = value ?? string.Empty); }
    public string SecondsText { get => _secondsText; set => Change(() => _secondsText = value ?? string.Empty); }
    public string Text { get => Model.Text ?? string.Empty; set => Change(() => Model.Text = ConditionEditor.Blank(value)); }
    public string? Package { get => Model.Package; set => Change(() => Model.Package = ConditionEditor.Blank(value)); }

    /// <summary>
    /// Copies the number boxes into the step. Returns what's wrong (empty if all is well).
    /// </summary>
    internal List<string> Apply()
    {
        var problems = new List<string>();
        Model.TimeoutMinutes = ParseNumber(_timeoutText, "Timeout", 1, 24 * 60, problems);
        Model.DelaySeconds = IsReboot ? ParseNumber(_delayText, "Delay", 0, 3600, problems) : Model.DelaySeconds;
        Model.Seconds = IsSleep ? ParseNumber(_secondsText, "Seconds", 1, 24 * 3600, problems) : Model.Seconds;
        var codes = new List<long>();
        foreach (var part in _successCodesText.Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (long.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var code))
            {
                codes.Add(code);
            }
            else
            {
                problems.Add($"'{part}' isn't an exit code");
            }
        }
        Model.SuccessCodes = codes.Count > 0 ? codes : null;

        switch (Type)
        {
            case StepTypes.Install when Model.File is null:
                problems.Add("choose the installer file");
                break;
            case StepTypes.Command when Model.Command is null:
                problems.Add("type the command to run");
                break;
            case StepTypes.PowerShell when Model.Script is null:
                problems.Add("type the PowerShell script");
                break;
            case StepTypes.FileCopy when Model.Source is null || Model.Destination is null:
                problems.Add("fill in what to copy and where to");
                break;
            case StepTypes.Uninstall when Model.Application.Count == 0:
                problems.Add("name the application to remove");
                break;
            case StepTypes.Nested when Model.Package is null:
                problems.Add("choose the package to run");
                break;
        }
        problems.AddRange(Conditions.Problems());
        return problems;
    }

    internal void RaiseFiles() => OnPropertyChanged(nameof(Files));

    private void Changed()
    {
        OnPropertyChanged(nameof(Summary));
        _changed();
    }

    private void Change(Action set)
    {
        set();
        OnPropertyChanged(null);
        _changed();
    }

    private static string AsText(int? n) => n?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;

    private static int? ParseNumber(string text, string label, int min, int max, List<string> problems)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        if (int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var n) && n >= min && n <= max)
        {
            return n;
        }
        problems.Add(string.Create(CultureInfo.CurrentCulture, $"{label} needs to be a whole number from {min} to {max}"));
        return null;
    }
}

/// <summary>A tick box for one Windows release on an OS condition.</summary>
public sealed class ReleaseChoice(string label, Func<bool> get, Action<bool> set) : ObservableObject
{
    public string Label { get; } = label;

    public bool IsChecked
    {
        get => get();
        set
        {
            set(value);
            OnPropertyChanged();
        }
    }
}
