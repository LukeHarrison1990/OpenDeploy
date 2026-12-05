using System.Globalization;
using OpenDeploy.Client;
using OpenDeploy.Core.Common;

namespace OpenDeploy.Presentation;

/// <summary>The Deploy dialog: a package, the computers to deploy it to, and options.</summary>
public sealed class DeployViewModel : DialogViewModel
{
    private readonly Session _session;
    private string? _package;
    private PackageDetail? _detail;
    private string _targetsText = string.Empty;
    private string _throttleText = "8";
    private string _timeoutText = string.Empty;
    private string _rebootTimeoutText = "20";
    private bool _keepFiles;
    private int _detailVersion;

    public DeployViewModel(Session session, IReadOnlyList<string> packages, string? package = null, IEnumerable<string>? computers = null)
    {
        _session = session;
        Packages = packages;
        if (computers is not null)
        {
            _targetsText = string.Join(Environment.NewLine, computers);
        }
        AddFromFileCommand = new Command(AddFromFile);
        AddFromDirectoryCommand = new Command(AddFromDirectory);
        ClearCommand = new Command(() => TargetsText = string.Empty, () => _targetsText.Length > 0);
        DeployCommand = new AsyncCommand(DeployAsync, () => _package is not null && Computers.Count > 0 && !HasProblems);
        Package = package is not null ? packages.FirstOrDefault(p => p.Equals(package, StringComparison.OrdinalIgnoreCase)) : null;
    }

    public override string Title => "Deploy a package";

    public IReadOnlyList<string> Packages { get; }

    public string? Package
    {
        get => _package;
        set
        {
            if (Set(ref _package, value))
            {
                _ = LoadDetailAsync();
            }
        }
    }

    public string PackageInfo => _package is null
        ? "Choose the package to deploy."
        : _detail is null
            ? string.Empty
            : $"{(string.IsNullOrEmpty(_detail.Version) ? string.Empty : $"Version {_detail.Version}. ")}{Format.Count(_detail.Steps.Count, "step")}" +
              (_detail.Conditions.Count > 0 ? ". Only runs where: " + string.Join("; ", _detail.Conditions) : ".");

    /// <summary>Why the package can't be deployed yet, if anything.</summary>
    public string ProblemsText => _detail is { Problems.Count: > 0 } d ? "This package can't be deployed yet: " + string.Join(" ", d.Problems) : string.Empty;

    public bool HasProblems => ProblemsText.Length > 0;

    /// <summary>Computer names, one per line (commas, semicolons and spaces also separate them).</summary>
    public string TargetsText
    {
        get => _targetsText;
        set
        {
            if (Set(ref _targetsText, value))
            {
                OnPropertyChanged(nameof(Computers));
                OnPropertyChanged(nameof(CountText));
            }
        }
    }

    public IReadOnlyList<string> Computers => ComputerNames.Parse(_targetsText);

    public string CountText => Computers.Count == 0 ? "No computers yet." : Format.Count(Computers.Count, "computer");

    public string ThrottleText
    {
        get => _throttleText;
        set => Set(ref _throttleText, value);
    }

    public string TimeoutText
    {
        get => _timeoutText;
        set => Set(ref _timeoutText, value);
    }

    public string RebootTimeoutText
    {
        get => _rebootTimeoutText;
        set => Set(ref _rebootTimeoutText, value);
    }

    public bool KeepFiles
    {
        get => _keepFiles;
        set => Set(ref _keepFiles, value);
    }

    public string RunAsText => _session.Status is { } s
        ? $"Runs on {s.Computer} as {s.Account}. Closing the console doesn't stop it."
        : string.Empty;

    public Command AddFromFileCommand { get; }

    public Command AddFromDirectoryCommand { get; }

    public Command ClearCommand { get; }

    public AsyncCommand DeployCommand { get; }

    /// <summary>The new deployment's ID, once started.</summary>
    public string? StartedId { get; private set; }

    public void AddComputers(IEnumerable<string> names) =>
        TargetsText = string.Join(Environment.NewLine, ComputerNames.Parse([_targetsText, .. names]));

    private void AddFromFile()
    {
        var file = _session.Ui.PickFile("Choose a list of computers", "Text or CSV files (*.txt;*.csv)|*.txt;*.csv|All files (*.*)|*.*");
        if (file is null)
        {
            return;
        }
        try
        {
            var names = ComputerNames.FromFileLines(File.ReadLines(file)).ToList();
            if (names.Count == 0)
            {
                _session.Ui.ShowMessage($"No computer names found in {Path.GetFileName(file)}. Put one name per line, or a CSV with the names in the first column.",
                    Title, MessageKind.Warning);
                return;
            }
            AddComputers(names);
        }
        catch (IOException ex)
        {
            _session.Ui.ShowMessage(ex.Message, Title, MessageKind.Error);
        }
        catch (UnauthorizedAccessException ex)
        {
            _session.Ui.ShowMessage(ex.Message, Title, MessageKind.Error);
        }
    }

    private void AddFromDirectory()
    {
        var picker = new DirectoryPickerViewModel(_session);
        if (_session.Ui.ShowDialog(picker))
        {
            AddComputers(picker.Results);
        }
    }

    private async Task LoadDetailAsync()
    {
        var version = ++_detailVersion;
        var name = _package;
        PackageDetail? detail = null;
        if (name is not null)
        {
            await _session.RunQuietlyAsync(async () => detail = await _session.Server.GetPackageAsync(name).ConfigureAwait(true)).ConfigureAwait(true);
        }
        if (version == _detailVersion)
        {
            _detail = detail;
            OnPropertyChanged(nameof(PackageInfo));
            OnPropertyChanged(nameof(ProblemsText));
            OnPropertyChanged(nameof(HasProblems));
        }
    }

    private async Task DeployAsync()
    {
        if (_package is null)
        {
            return;
        }
        if (!TryNumber(_throttleText, "Computers at once", 1, 128, out var throttle) ||
            !TryNumber(_timeoutText, "Timeout per computer", 1, 24 * 60, out var timeout) ||
            !TryNumber(_rebootTimeoutText, "Wait for restarts", 1, 240, out var rebootTimeout))
        {
            return;
        }
        var computers = Computers;
        if (computers.Count >= 50 && !_session.Ui.Confirm($"Deploy {_package} to {computers.Count} computers?", Title))
        {
            return;
        }
        var request = new DeploymentRequest(_package, new TargetQuery(computers), throttle, timeout, rebootTimeout, _keepFiles);
        DeploymentStarted? started = null;
        if (await _session.RunAsync($"Starting the deployment of {_package}", async () =>
                started = await _session.Server.StartDeploymentAsync(request).ConfigureAwait(true)).ConfigureAwait(true) && started is not null)
        {
            StartedId = started.Id;
            Close(true);
        }
    }

    /// <summary>Reads an optional whole number; shows a message if it isn't one in range.</summary>
    private bool TryNumber(string text, string label, int min, int max, out int? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }
        if (int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var n) && n >= min && n <= max)
        {
            value = n;
            return true;
        }
        _session.Ui.ShowMessage(string.Create(CultureInfo.CurrentCulture, $"'{label}' needs to be a whole number from {min} to {max}."), Title, MessageKind.Warning);
        return false;
    }
}

/// <summary>Finds computers in Active Directory by OU, group membership or LDAP filter.</summary>
public sealed class DirectoryPickerViewModel : DialogViewModel
{
    private readonly Session _session;
    private string _searchBase = string.Empty;
    private string _group = string.Empty;
    private string _filter = string.Empty;
    private bool _includeDisabled;
    private IReadOnlyList<string> _results = [];
    private string _countText = "Fill in one or more boxes, then click Find computers.";

    public DirectoryPickerViewModel(Session session)
    {
        _session = session;
        FindCommand = new AsyncCommand(FindAsync);
        AddCommand = new Command(() => Close(true), () => _results.Count > 0);
    }

    public override string Title => "Add computers from Active Directory";

    /// <summary>An OU's distinguished name, e.g. OU=Workstations,DC=contoso,DC=com.</summary>
    public string SearchBase
    {
        get => _searchBase;
        set => Set(ref _searchBase, value);
    }

    /// <summary>A group's name or distinguished name; nested groups count.</summary>
    public string Group
    {
        get => _group;
        set => Set(ref _group, value);
    }

    /// <summary>Extra LDAP filter, e.g. (name=LAB-*).</summary>
    public string Filter
    {
        get => _filter;
        set => Set(ref _filter, value);
    }

    public bool IncludeDisabled
    {
        get => _includeDisabled;
        set => Set(ref _includeDisabled, value);
    }

    public IReadOnlyList<string> Results
    {
        get => _results;
        private set => Set(ref _results, value);
    }

    public string CountText
    {
        get => _countText;
        private set => Set(ref _countText, value);
    }

    public AsyncCommand FindCommand { get; }

    public Command AddCommand { get; }

    private async Task FindAsync()
    {
        static string? Blank(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        var all = Blank(_searchBase) is null && Blank(_group) is null && Blank(_filter) is null;
        if (all && !_session.Ui.Confirm("Nothing is filled in, so this lists every enabled computer in the domain. Carry on?", Title))
        {
            return;
        }
        var query = new TargetQuery(null, new DirectoryQueryDto(Blank(_searchBase), Blank(_group), Blank(_filter), _includeDisabled, all));
        List<string> found = [];
        if (await _session.RunAsync("Searching Active Directory", async () =>
                found = await _session.Server.ResolveTargetsAsync(query).ConfigureAwait(true)).ConfigureAwait(true))
        {
            Results = found;
            CountText = found.Count == 0 ? "No computers matched." : $"Found {Format.Count(found.Count, "computer")}.";
        }
    }
}
