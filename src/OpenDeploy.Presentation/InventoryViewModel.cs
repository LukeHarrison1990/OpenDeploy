using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using OpenDeploy.Client;
using OpenDeploy.Protocol;

namespace OpenDeploy.Presentation;

public enum InventoryTab
{
    Computers,
    Updates,
    Software,
    Changes,
}

/// <summary>
/// The Inventory screen: collections on the left, their computers in the middle, and everything
/// about the selected computer below; plus every program across the inventory, and what changed.
/// Refreshes quietly while scans run, keeping the selection.
/// </summary>
public sealed class InventoryViewModel : ObservableObject
{
    private readonly Session _session;
    private readonly Func<DeploySelection?, IReadOnlyList<string>?, Task> _deploy;
    private readonly Dictionary<string, ComputerRow> _rows = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CollectionNode> _nodes = new(StringComparer.OrdinalIgnoreCase);
    private List<CollectionView> _collections = [];
    private CollectionNode? _selectedCollection;
    private ComputerRow? _selected;
    private ComputerDetailView? _detail;
    private string _filter = string.Empty;
    private string _softwareFilter = string.Empty;
    private InventoryStatus? _status;
    private InventoryTab _tab;
    private int _detailVersion;
    private int _listVersion;
    private string? _notes;
    private string _softwareSearch = string.Empty;
    private SoftwareView? _selectedSoftware;
    private int _changeDays = 7;
    private string _changeFilter = string.Empty;
    private List<ChangeRow> _allChanges = [];
    private int _softwareVersion;
    private InventorySettings? _settings;
    private UpdateNeededView? _selectedUpdate;

    public InventoryViewModel(Session session, Func<DeploySelection?, IReadOnlyList<string>?, Task> deploy)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
        _deploy = deploy;
        bool Connected() => _session.IsConnected;
        bool One() => Connected() && SelectedNames.Count == 1;
        bool Any() => Connected() && SelectedNames.Count > 0;

        AddCommand = new AsyncCommand(AddAsync, Connected);
        ScanCommand = new AsyncCommand(() => ScanAsync(SelectedNames), Any);
        ScanAllCommand = new AsyncCommand(() => ScanAsync([.. Computers.Select(c => c.Name)]), () => Connected() && Computers.Count > 0);
        WakeCommand = new AsyncCommand(WakeAsync, Any);
        DeployCommand = new AsyncCommand(() => _deploy(null, SelectedNames), Any);
        RemoveCommand = new AsyncCommand(RemoveAsync, Any);
        RemoteDesktopCommand = new Command(() => _session.Ui.Run("mstsc.exe", "/v:" + SelectedNames[0]), One);
        OpenDriveCommand = new Command(() => _session.Ui.Open($@"\\{SelectedNames[0]}\C$"), One);
        ManageCommand = new Command(() => _session.Ui.Run("compmgmt.msc", $@"/computer:\\{SelectedNames[0]}"), One);
        CopyNamesCommand = new Command(() => _session.Ui.CopyText(string.Join(Environment.NewLine, SelectedNames)), () => SelectedNames.Count > 0);
        ExportCommand = new Command(Export, () => Computers.Count > 0);
        SaveNotesCommand = new AsyncCommand(SaveNotesAsync, () => Connected() && _detail is not null && (_notes ?? string.Empty) != (_detail.Computer.Notes ?? string.Empty));

        NewCollectionCommand = new AsyncCommand(() => EditCollectionAsync(new CollectionDefinition { Kind = CollectionKinds.Dynamic, Parent = UserFolder() }), Connected);
        NewFromSelectionCommand = new AsyncCommand(() => EditCollectionAsync(new CollectionDefinition
        {
            Kind = CollectionKinds.Static,
            Parent = UserFolder(),
            Computers = [.. SelectedNames],
        }), Any);
        NewFolderCommand = new AsyncCommand(() => EditCollectionAsync(new CollectionDefinition { Kind = CollectionKinds.Folder, Parent = UserFolder() }), Connected);
        EditCollectionCommand = new AsyncCommand(() => EditCollectionAsync(Clone(_selectedCollection!.Definition)),
            () => Connected() && _selectedCollection is { IsBuiltIn: false });
        DuplicateCollectionCommand = new AsyncCommand(DuplicateCollectionAsync,
            () => Connected() && _selectedCollection is { IsFolder: false });
        DeleteCollectionCommand = new AsyncCommand(DeleteCollectionAsync, () => Connected() && _selectedCollection is { IsBuiltIn: false });
        DeployToCollectionCommand = new AsyncCommand(DeployToCollectionAsync, () => Connected() && Computers.Count > 0 && _selectedCollection is not null);
        SettingsCommand = new AsyncCommand(() => SettingsAsync(0), Connected);
        SetUpDirectoryCommand = new AsyncCommand(() => SettingsAsync(InventorySettingsViewModel.ActiveDirectoryTab), Connected);
        UpdateComputerCommand = new AsyncCommand(UpdateComputerAsync, () => Connected() && _detail is { Outdated.Count: > 0 });
        UpdatePackageCommand = new AsyncCommand(() => DeployUpdateAsync(_selectedUpdate!), () => Connected() && _selectedUpdate is not null);
        UpdateEverythingCommand = new AsyncCommand(UpdateEverythingAsync, () => Connected() && UpdatesNeeded.Count > 0);
        UpdateListedCommand = new AsyncCommand(UpdateListedAsync, () => Connected() && OutdatedListed > 0);
        UpdateSoftwareCommand = new AsyncCommand(UpdateSoftwareAsync, () => Connected() && _selectedSoftware is { Package: not null, Outdated: > 0 });
        RefreshUpdatesCommand = new AsyncCommand(CheckUpdatesAgainAsync, Connected);

        SearchSoftwareCommand = new AsyncCommand(() => LoadSoftwareAsync(), Connected);
        CollectionFromSoftwareCommand = new AsyncCommand(() => EditCollectionAsync(new CollectionDefinition
        {
            Name = _selectedSoftware!.Name,
            Kind = CollectionKinds.Dynamic,
            Parent = UserFolder(),
            Rules = [new CollectionRule { Field = "Application", Operator = "Installed", Value = Core.Common.Wildcard.Escape(_selectedSoftware.Name) }],
        }), () => Connected() && _selectedSoftware is not null);
        ShowSoftwareComputerCommand = new AsyncCommand(ShowInstallComputerAsync, () => SelectedInstall is not null);
        RefreshChangesCommand = new AsyncCommand(LoadChangesAsync, Connected);
    }

    public Session Session => _session;

    // ---- Commands ----

    public AsyncCommand AddCommand { get; }
    public AsyncCommand ScanCommand { get; }
    public AsyncCommand ScanAllCommand { get; }
    public AsyncCommand WakeCommand { get; }
    public AsyncCommand DeployCommand { get; }
    public AsyncCommand RemoveCommand { get; }
    public Command RemoteDesktopCommand { get; }
    public Command OpenDriveCommand { get; }
    public Command ManageCommand { get; }
    public Command CopyNamesCommand { get; }
    public Command ExportCommand { get; }
    public AsyncCommand SaveNotesCommand { get; }
    public AsyncCommand NewCollectionCommand { get; }
    public AsyncCommand NewFromSelectionCommand { get; }
    public AsyncCommand NewFolderCommand { get; }
    public AsyncCommand EditCollectionCommand { get; }
    public AsyncCommand DuplicateCollectionCommand { get; }
    public AsyncCommand DeleteCollectionCommand { get; }
    public AsyncCommand DeployToCollectionCommand { get; }
    public AsyncCommand SettingsCommand { get; }

    /// <summary>Opens the settings at Active Directory, to add new computers from OUs and groups automatically.</summary>
    public AsyncCommand SetUpDirectoryCommand { get; }

    /// <summary>Deploys the packages that update the selected computer's out-of-date programs to it.</summary>
    public AsyncCommand UpdateComputerCommand { get; }

    /// <summary>Deploys the selected package (Updates tab) to every computer with an older version.</summary>
    public AsyncCommand UpdatePackageCommand { get; }

    /// <summary>Starts a deployment of each package to the computers it would update.</summary>
    public AsyncCommand UpdateEverythingCommand { get; }

    /// <summary>Updates all out-of-date software on the computers listed (or the selected ones), in one go.</summary>
    public AsyncCommand UpdateListedCommand { get; }

    /// <summary>Deploys the selected program's package (Software tab) to the computers with an older version.</summary>
    public AsyncCommand UpdateSoftwareCommand { get; }

    public AsyncCommand RefreshUpdatesCommand { get; }
    public AsyncCommand SearchSoftwareCommand { get; }
    public AsyncCommand CollectionFromSoftwareCommand { get; }
    public AsyncCommand ShowSoftwareComputerCommand { get; }
    public AsyncCommand RefreshChangesCommand { get; }

    // ---- Tabs ----

    public InventoryTab Tab
    {
        get => _tab;
        set
        {
            if (Set(ref _tab, value))
            {
                if (value == InventoryTab.Software && Software.Count == 0)
                {
                    _ = _session.RunAsync("Loading programs", () => LoadSoftwareAsync());
                }
                else if (value == InventoryTab.Updates)
                {
                    _ = _session.RunAsync("Finding out-of-date software", LoadUpdatesAsync);
                }
                else if (value == InventoryTab.Changes)
                {
                    _ = _session.RunAsync("Loading changes", LoadChangesAsync);
                }
            }
        }
    }

    /// <summary>For the view's tab control (0, 1, 2).</summary>
    public int TabIndex
    {
        get => (int)_tab;
        set
        {
            Tab = (InventoryTab)value;
            OnPropertyChanged();
        }
    }

    // ---- Status ----

    public InventoryStatus? Status
    {
        get => _status;
        private set
        {
            if (Set(ref _status, value))
            {
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(IsScanning));
                OnPropertyChanged(nameof(CannotScan));
                OnPropertyChanged(nameof(DirectoryText));
            }
        }
    }

    public bool IsScanning => _status is { Queued: > 0 } or { Scanning: > 0 };

    public bool CannotScan => _status is { CanScan: false };

    /// <summary>"12 computers · 10 online · 2 offline · scanning 3, 5 waiting".</summary>
    public string StatusText
    {
        get
        {
            if (_status is not { } s)
            {
                return string.Empty;
            }
            var parts = new List<string> { Format.Count(s.Computers, "computer") };
            if (s.Computers > 0)
            {
                parts.Add($"{s.Online} online");
                parts.Add($"{s.Offline} offline");
            }
            if (s.Scanning > 0 || s.Queued > 0)
            {
                parts.Add($"scanning {s.Scanning}" + (s.Queued > 0 ? $", {s.Queued} waiting" : string.Empty));
            }
            return string.Join(" · ", parts);
        }
    }

    public bool IsEmpty => _status is { Computers: 0 };

    /// <summary>Whether, and from where, new computers are added from Active Directory by themselves.</summary>
    public string DirectoryText
    {
        get
        {
            if (_settings is null)
            {
                return string.Empty;
            }
            if (_settings.ActiveDirectory.Count == 0)
            {
                return "New computers aren't added from Active Directory automatically.";
            }
            var where = _settings.ActiveDirectory.Count == 1 ? _settings.ActiveDirectory[0].Describe() : $"{_settings.ActiveDirectory.Count} places";
            var when = _settings.SyncEveryHours > 0 ? $" every {Format.Count(_settings.SyncEveryHours, "hour")}" : " when you ask";
            var last = _status?.LastSync is { } t ? $" (last looked {Format.When(t)})" : string.Empty;
            var problem = _status?.SyncProblem is { } p ? $" Problem: {p}" : string.Empty;
            return $"New computers are added from {where} in Active Directory{when}{last}.{problem}";
        }
    }

    public string DirectoryButtonText => _settings is { ActiveDirectory.Count: > 0 } ? "Change..." : "Set up...";

    // ---- Collections ----

    public ObservableCollection<CollectionNode> Collections { get; } = [];

    public CollectionNode? SelectedCollection
    {
        get => _selectedCollection;
        set
        {
            if (Set(ref _selectedCollection, value))
            {
                if (value is not null && !value.IsSelected)
                {
                    value.IsSelected = true;
                }
                OnPropertyChanged(nameof(CollectionTitle));
                OnPropertyChanged(nameof(CollectionDescription));
                OnPropertyChanged(nameof(CanDeployPackage));
                OnPropertyChanged(nameof(DeployCollectionText));
                _ = _session.RunAsync("Loading computers", LoadComputersAsync);
            }
        }
    }

    public string CollectionTitle => _selectedCollection?.Name ?? "All computers";

    public string CollectionDescription => _selectedCollection is { } c
        ? c.View.Problem is { } p ? "This collection has a problem: " + p
        : c.Definition.Description ?? (c.Definition.Kind == CollectionKinds.Static ? "Computers chosen by hand." : RuleSummary(c.Definition))
        : string.Empty;

    /// <summary>An "outdated" collection: deploying its package to it updates them all.</summary>
    public bool CanDeployPackage => _selectedCollection?.Definition.Package is not null;

    public string DeployCollectionText => _selectedCollection?.Definition.Package is { } p ? $"Deploy {p} to these" : "Deploy to these...";

    private static string RuleSummary(CollectionDefinition c) =>
        c.Rules.Count == 0 ? string.Empty : $"Computers matching {(c.Match == RuleMatch.Any ? "any" : "all")} of {Format.Count(c.Rules.Count, "rule")}.";

    // ---- Computers ----

    public ObservableCollection<ComputerRow> Computers { get; } = [];

    public string Filter
    {
        get => _filter;
        set
        {
            if (Set(ref _filter, value ?? string.Empty))
            {
                ApplyFilter();
            }
        }
    }

    public string CountText => _rows.Count == Computers.Count
        ? Format.Count(Computers.Count, "computer")
        : $"{Computers.Count} of {_rows.Count}";

    public ComputerRow? Selected
    {
        get => _selected;
        set
        {
            if (Set(ref _selected, value))
            {
                _ = LoadDetailAsync();
            }
        }
    }

    /// <summary>The selected computers (several with Ctrl+click or Shift+click), or the current one.</summary>
    public IReadOnlyList<string> SelectedNames
    {
        get
        {
            var rows = Computers.Where(c => c.IsSelected).Select(c => c.Name).ToList();
            return rows.Count > 0 ? rows : _selected is null ? [] : [_selected.Name];
        }
    }

    // ---- The selected computer ----

    public ComputerDetailView? Detail
    {
        get => _detail;
        private set
        {
            if (Set(ref _detail, value))
            {
                _notes = value?.Computer.Notes;
                OnPropertyChanged(nameof(Notes));
                OnPropertyChanged(nameof(HasDetail));
                OnPropertyChanged(nameof(DetailTitle));
                OnPropertyChanged(nameof(DetailSubtitle));
                OnPropertyChanged(nameof(Summary));
                OnPropertyChanged(nameof(SoftwareRows));
                OnPropertyChanged(nameof(Hotfixes));
                OnPropertyChanged(nameof(Disks));
                OnPropertyChanged(nameof(Adapters));
                OnPropertyChanged(nameof(Services));
                OnPropertyChanged(nameof(Profiles));
                OnPropertyChanged(nameof(Administrators));
                OnPropertyChanged(nameof(Printers));
                OnPropertyChanged(nameof(Shares));
                OnPropertyChanged(nameof(Custom));
                OnPropertyChanged(nameof(ComputerChanges));
                OnPropertyChanged(nameof(MemberOf));
                OnPropertyChanged(nameof(DetailCounts));
                OnPropertyChanged(nameof(HasUpdates));
                OnPropertyChanged(nameof(UpdatesText));
            }
        }
    }

    public bool HasDetail => _detail is not null;

    public string DetailTitle => _detail?.Computer.Name ?? (_selected is null ? "Select a computer to see everything about it." : "Loading…");

    public string DetailSubtitle
    {
        get
        {
            if (_detail?.Computer is not { } c)
            {
                return string.Empty;
            }
            var f = c.Facts;
            var parts = new List<string>();
            if (f is not null)
            {
                parts.Add($"{f.Manufacturer} {f.Model}".Trim());
                parts.Add($"{f.OsName} {f.OsRelease}".Trim());
            }
            parts.Add(c.LastScan is { } t ? "Scanned " + Format.When(t) : "Not scanned yet");
            return string.Join(" · ", parts.Where(p => p.Length > 0));
        }
    }

    /// <summary>Counts for the detail tabs' headers.</summary>
    public string DetailCounts => _detail?.Report is { } r
        ? $"{Format.Count(r.Software.Count, "program")}, {Format.Count(r.Hotfixes.Count, "update")}"
        : string.Empty;

    public string? Notes
    {
        get => _notes;
        set => Set(ref _notes, value);
    }

    /// <summary>Programs on the selected computer that a package would update.</summary>
    public bool HasUpdates => _detail is { Outdated.Count: > 0 };

    public string UpdatesText => _detail?.Outdated is { Count: > 0 } o
        ? (o.Count == 1 ? "1 program is out of date: " : $"{o.Count} programs are out of date: ") +
          string.Join(", ", o.Select(x => $"{x.Program} {x.Installed} (package has {x.PackageVersion})"))
        : string.Empty;

    public string MemberOf => _detail is { Collections.Count: > 0 } d ? "In: " + string.Join(", ", d.Collections) : string.Empty;

    public IReadOnlyList<DetailSection> Summary => _detail is null ? [] : BuildSummary(_detail);

    /// <summary>Narrows the selected computer's programs.</summary>
    public string SoftwareFilter
    {
        get => _softwareFilter;
        set
        {
            if (Set(ref _softwareFilter, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(SoftwareRows));
            }
        }
    }

    public IReadOnlyList<SoftwareRow> SoftwareRows => _detail?.Report is { } r
        ? [.. r.Software
            .Where(s => _softwareFilter.Length == 0 || s.Name.Contains(_softwareFilter, StringComparison.OrdinalIgnoreCase) ||
                        (s.Publisher ?? string.Empty).Contains(_softwareFilter, StringComparison.OrdinalIgnoreCase))
            .Select(s => new SoftwareRow(s.Name, s.Version ?? string.Empty, s.Publisher ?? string.Empty, s.User ?? "Everyone",
                s.InstallDate ?? string.Empty, s.Architecture ?? string.Empty,
                _detail.Outdated?.FirstOrDefault(o => o.Program == s.Name && o.Installed == s.Version && o.User == s.User) is { } o
                    ? $"Update to {o.PackageVersion} ({o.Package})"
                    : string.Empty))]
        : [];

    public IReadOnlyList<HotfixRow> Hotfixes => _detail?.Report is { } r
        ? [.. r.Hotfixes.Select(h => new HotfixRow(h.Id, h.Description ?? string.Empty, h.InstalledOn is { } t ? t.ToLocalTime().ToString("d", CultureInfo.CurrentCulture) : string.Empty))]
        : [];

    public IReadOnlyList<DiskRow> Disks => _detail?.Report is { } r
        ? [.. r.Disks.Select(d => new DiskRow(d.Drive, d.Label ?? string.Empty, d.FileSystem ?? string.Empty, Inventory.Gb(d.SizeBytes), Inventory.Gb(d.FreeBytes),
            d.SizeBytes > 0 ? string.Create(CultureInfo.CurrentCulture, $"{100.0 * d.FreeBytes / d.SizeBytes:0}%") : string.Empty, d.BitLocker ?? "Unknown"))]
        : [];

    public IReadOnlyList<AdapterRow> Adapters => _detail?.Report is { } r
        ? [.. r.Network.Select(n => new AdapterRow(n.Name, n.Description ?? string.Empty, n.MacAddress ?? string.Empty, string.Join(", ", n.Addresses),
            string.Join(", ", n.Gateways), string.Join(", ", n.DnsServers), Inventory.YesNo(n.Dhcp), n.SpeedMbps is { } s ? $"{s} Mbps" : string.Empty))]
        : [];

    public IReadOnlyList<ServiceItem> Services => _detail?.Report?.Services ?? [];

    public IReadOnlyList<ProfileRow> Profiles => _detail?.Report is { } r
        ? [.. r.Profiles.Select(p => new ProfileRow(p.User, p.LastUsed is { } t ? Format.When(t) : string.Empty, p.Path ?? string.Empty))]
        : [];

    public IReadOnlyList<string> Administrators => _detail?.Report?.LocalAdministrators ?? [];

    public IReadOnlyList<PrinterItem> Printers => _detail?.Report?.Printers ?? [];

    public IReadOnlyList<ShareItem> Shares => _detail?.Report?.Shares ?? [];

    public IReadOnlyList<CustomRow> Custom => _detail?.Report is { } r
        ? [.. r.Custom.GroupBy(c => (c.Scanner, c.Row)).Select(g => new CustomRow(g.Key.Scanner, string.Join("   ", g.Select(v => $"{v.Name}: {v.Value ?? "(empty)"}"))))]
        : [];

    public IReadOnlyList<ChangeRow> ComputerChanges => _detail is null ? [] : [.. _detail.Changes.Select(ChangeRow.From)];

    // ---- Software across the inventory ----

    public ObservableCollection<SoftwareView> Software { get; } = [];

    public string SoftwareSearch
    {
        get => _softwareSearch;
        set
        {
            if (Set(ref _softwareSearch, value ?? string.Empty))
            {
                _ = _session.RunQuietlyAsync(() => LoadSoftwareAsync());
            }
        }
    }

    public SoftwareView? SelectedSoftware
    {
        get => _selectedSoftware;
        set
        {
            if (Set(ref _selectedSoftware, value))
            {
                Installs.Clear();
                OnPropertyChanged(nameof(InstallsTitle));
                OnPropertyChanged(nameof(UpdateSoftwareText));
                if (value is not null)
                {
                    _ = _session.RunQuietlyAsync(async () =>
                    {
                        var installs = await _session.Server.GetSoftwareInstallsAsync(value.Name).ConfigureAwait(true);
                        if (ReferenceEquals(value, _selectedSoftware))
                        {
                            foreach (var i in installs)
                            {
                                Installs.Add(i);
                            }
                        }
                    });
                }
            }
        }
    }

    public ObservableCollection<SoftwareInstallView> Installs { get; } = [];

    public SoftwareInstallView? SelectedInstall { get; set; }

    public string InstallsTitle => _selectedSoftware is { } s ? $"Computers with {s.Name}" : "Select a program to see which computers have it.";

    public string SoftwareCountText { get; private set; } = string.Empty;

    public string UpdateSoftwareText => _selectedSoftware is { Package: { } p, Outdated: > 0 } s
        ? $"Update {Format.Count(s.Outdated, "computer")} with {p}"
        : "Update...";

    // ---- Out-of-date software ----

    public ObservableCollection<UpdateNeededView> UpdatesNeeded { get; } = [];

    public UpdateNeededView? SelectedUpdate
    {
        get => _selectedUpdate;
        set
        {
            if (Set(ref _selectedUpdate, value))
            {
                OnPropertyChanged(nameof(UpdateComputers));
                OnPropertyChanged(nameof(UpdateTitle));
            }
        }
    }

    public IReadOnlyList<OutdatedComputerView> UpdateComputers => _selectedUpdate?.Computers ?? [];

    public string UpdateTitle => _selectedUpdate is { } u
        ? $"{Format.Count(u.Computers.Count, "computer")} with {string.Join(" or ", u.Programs)} older than {u.PackageVersion}"
        : "Select a package to see the computers it would update.";

    public string UpdatesSummary => UpdatesNeeded.Count == 0
        ? "Everything your packages cover is up to date. Programs without a package that checks versions aren't counted."
        : $"{Format.Count(UpdatesNeeded.Count, "package")} would update {Format.Count(UpdatesNeeded.SelectMany(u => u.Computers).Select(c => c.Computer).Distinct(StringComparer.OrdinalIgnoreCase).Count(), "computer")}.";

    // ---- Changes across the inventory ----

    public IReadOnlyList<int> ChangeDayChoices { get; } = [1, 7, 30, 90, 365];

    public int ChangeDays
    {
        get => _changeDays;
        set
        {
            if (Set(ref _changeDays, value))
            {
                _ = _session.RunAsync("Loading changes", LoadChangesAsync);
            }
        }
    }

    public string ChangeFilter
    {
        get => _changeFilter;
        set
        {
            if (Set(ref _changeFilter, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(Changes));
            }
        }
    }

    public IReadOnlyList<ChangeRow> Changes => _changeFilter.Length == 0
        ? _allChanges
        : [.. _allChanges.Where(c => c.Computer.Contains(_changeFilter, StringComparison.OrdinalIgnoreCase) ||
                                     c.Item.Contains(_changeFilter, StringComparison.OrdinalIgnoreCase) ||
                                     c.Kind.Contains(_changeFilter, StringComparison.OrdinalIgnoreCase) ||
                                     c.Detail.Contains(_changeFilter, StringComparison.OrdinalIgnoreCase))];

    // ---- Loading ----

    /// <summary>Loads everything for the screen: the status, collections, the computers in the selected one, and the selected computer.</summary>
    public async Task LoadAsync()
    {
        Status = await _session.Server.GetInventoryStatusAsync().ConfigureAwait(true);
        _settings = await _session.Server.GetInventorySettingsAsync().ConfigureAwait(true);
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(DirectoryText));
        OnPropertyChanged(nameof(DirectoryButtonText));
        await LoadCollectionsAsync().ConfigureAwait(true);
        await LoadComputersAsync().ConfigureAwait(true);
        if (_selected is not null)
        {
            await LoadDetailAsync().ConfigureAwait(true);
        }
        if (_tab == InventoryTab.Software)
        {
            await LoadSoftwareAsync().ConfigureAwait(true);
        }
        else if (_tab == InventoryTab.Updates)
        {
            await LoadUpdatesAsync().ConfigureAwait(true);
        }
        else if (_tab == InventoryTab.Changes)
        {
            await LoadChangesAsync().ConfigureAwait(true);
        }
    }

    /// <summary>Called every few seconds while the screen is open: keeps the list current while scans run.</summary>
    public async Task TickAsync()
    {
        var wasScanning = IsScanning || _rows.Values.Any(r => r.View.Activity is not null);
        Status = await _session.Server.GetInventoryStatusAsync().ConfigureAwait(true);
        OnPropertyChanged(nameof(IsEmpty));
        if (wasScanning || IsScanning)
        {
            var selectedBefore = _selected?.View;
            await LoadComputersAsync().ConfigureAwait(true);
            // A scan of the selected computer just finished: show what it found.
            if (_selected is not null && selectedBefore is not null &&
                (selectedBefore.LastAttempt != _selected.View.LastAttempt || selectedBefore.Activity != _selected.View.Activity))
            {
                await LoadDetailAsync().ConfigureAwait(true);
            }
            if (!IsScanning)
            {
                // Scans finished: what's out of date may have changed, so show it now rather than on the next Refresh.
                await LoadCollectionsAsync().ConfigureAwait(true);
                if (_selected is not null)
                {
                    await LoadDetailAsync().ConfigureAwait(true);
                }
                if (_tab == InventoryTab.Updates)
                {
                    await LoadUpdatesAsync().ConfigureAwait(true);
                }
                else if (_tab == InventoryTab.Software)
                {
                    await LoadSoftwareAsync().ConfigureAwait(true);
                }
            }
        }
    }

    private async Task LoadCollectionsAsync()
    {
        _collections = await _session.Server.GetCollectionsAsync().ConfigureAwait(true);
        var keepSelected = _selectedCollection?.Id ?? BuiltInAll;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CollectionNode Node(CollectionView v)
        {
            seen.Add(v.Definition.Id);
            if (_nodes.TryGetValue(v.Definition.Id, out var n))
            {
                n.Update(v);
                n.Children.Clear();
                return n;
            }
            n = new CollectionNode(v, node => SelectedCollection = node);
            _nodes[v.Definition.Id] = n;
            return n;
        }

        var byParent = _collections.ToLookup(c => c.Definition.Parent ?? string.Empty, StringComparer.OrdinalIgnoreCase);
        void Fill(CollectionNode parent)
        {
            foreach (var child in Order(byParent[parent.Id]))
            {
                // Windows releases nobody runs are left out of the tree.
                if (child.Definition is { BuiltIn: true, Parent: "builtin:windows" } && child.Count == 0)
                {
                    continue;
                }
                var node = Node(child);
                parent.Children.Add(node);
                Fill(node);
            }
        }

        var roots = new List<CollectionNode>();
        foreach (var c in Order(byParent[string.Empty]))
        {
            var node = Node(c);
            Fill(node);
            roots.Add(node);
        }
        foreach (var gone in _nodes.Keys.Where(k => !seen.Contains(k)).ToList())
        {
            _nodes.Remove(gone);
        }
        if (!roots.SequenceEqual(Collections))
        {
            Collections.Clear();
            foreach (var r in roots)
            {
                Collections.Add(r);
            }
        }
        var select = _nodes.GetValueOrDefault(keepSelected) ?? _nodes.GetValueOrDefault(BuiltInAll);
        if (select is not null && !ReferenceEquals(select, _selectedCollection))
        {
            _selectedCollection = select;
            select.IsSelected = true;
            OnPropertyChanged(nameof(SelectedCollection));
        }
        OnPropertyChanged(nameof(CollectionTitle));
        OnPropertyChanged(nameof(CollectionDescription));
        OnPropertyChanged(nameof(CanDeployPackage));
        OnPropertyChanged(nameof(DeployCollectionText));
    }

    private const string BuiltInAll = "builtin:all";

    /// <summary>All computers first; then yours, folders first; then OpenDeploy's folders in their own order.</summary>
    private static IEnumerable<CollectionView> Order(IEnumerable<CollectionView> items) => items
        .OrderBy(c => c.Definition.Id == BuiltInAll ? 0 : c.Definition.BuiltIn ? 2 : 1)
        .ThenBy(c => c.Definition.BuiltIn ? 0 : c.Definition.Kind == CollectionKinds.Folder ? 0 : 1)
        .ThenBy(c => c.Definition.BuiltIn && c.Definition.Parent is null ? BuiltInOrder(c.Definition.Id) : 0)
        .ThenBy(c => c.Definition.BuiltIn && c.Definition.Parent is "builtin:windows" ? 0 : 1)
        .ThenBy(c => c.Definition.BuiltIn && c.Definition.Parent is "builtin:windows" ? string.Empty : c.Definition.Name, StringComparer.OrdinalIgnoreCase);

    private static int BuiltInOrder(string id) => id switch
    {
        "builtin:status" => 0,
        "builtin:outdated" => 1,
        "builtin:windows" => 2,
        "builtin:hardware" => 3,
        "builtin:security" => 4,
        _ => 5,
    };

    private async Task LoadComputersAsync()
    {
        var version = ++_listVersion;
        var collection = _selectedCollection?.Id;
        var list = await _session.Server.GetComputersAsync(collection is null or BuiltInAll ? null : collection).ConfigureAwait(true);
        if (version != _listVersion)
        {
            return; // another collection was chosen meanwhile
        }
        var names = list.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var gone in _rows.Keys.Where(k => !names.Contains(k)).ToList())
        {
            _rows.Remove(gone);
        }
        foreach (var c in list)
        {
            if (_rows.TryGetValue(c.Name, out var row))
            {
                if (row.View != c)
                {
                    row.Update(c);
                }
            }
            else
            {
                _rows[c.Name] = new ComputerRow(c);
            }
        }
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var wanted = _rows.Values.Where(r => r.Matches(_filter.Trim())).OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var keep = wanted.ToHashSet();
        for (var i = Computers.Count - 1; i >= 0; i--)
        {
            if (!keep.Contains(Computers[i]))
            {
                Computers.RemoveAt(i);
            }
        }
        var present = Computers.ToHashSet();
        for (var i = 0; i < wanted.Count; i++)
        {
            if (!present.Contains(wanted[i]))
            {
                Computers.Insert(Math.Min(i, Computers.Count), wanted[i]);
            }
        }
        if (_selected is not null && !present.Contains(_selected) && !keep.Contains(_selected))
        {
            Selected = null;
        }
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(OutdatedListed));
        OnPropertyChanged(nameof(UpdateListedText));
    }

    private async Task LoadDetailAsync()
    {
        var version = ++_detailVersion;
        var row = _selected;
        if (row is null)
        {
            Detail = null;
            return;
        }
        if (_detail is not null && !_detail.Computer.Name.Equals(row.Name, StringComparison.OrdinalIgnoreCase))
        {
            Detail = null;
        }
        OnPropertyChanged(nameof(DetailTitle));
        ComputerDetailView? detail = null;
        await _session.RunQuietlyAsync(async () => detail = await _session.Server.GetComputerAsync(row.Name).ConfigureAwait(true)).ConfigureAwait(true);
        if (version == _detailVersion && detail is not null)
        {
            Detail = detail;
        }
    }

    private async Task LoadSoftwareAsync()
    {
        var version = ++_softwareVersion;
        var search = _softwareSearch.Trim();
        var list = await _session.Server.GetSoftwareAsync(search.Length == 0 ? null : search).ConfigureAwait(true);
        if (version != _softwareVersion)
        {
            return;
        }
        var selected = _selectedSoftware?.Name;
        Software.Clear();
        foreach (var s in list)
        {
            Software.Add(s);
        }
        SoftwareCountText = list.Count == 0 ? (search.Length == 0 ? "No programs yet: scan some computers first." : "Nothing matches.") : Format.Count(list.Count, "program");
        OnPropertyChanged(nameof(SoftwareCountText));
        SelectedSoftware = selected is null ? null : Software.FirstOrDefault(s => s.Name == selected);
    }

    private async Task LoadUpdatesAsync()
    {
        var list = await _session.Server.GetUpdatesNeededAsync().ConfigureAwait(true);
        var selected = _selectedUpdate?.Package;
        UpdatesNeeded.Clear();
        foreach (var u in list)
        {
            UpdatesNeeded.Add(u);
        }
        SelectedUpdate = UpdatesNeeded.FirstOrDefault(u => u.Package == selected) ?? UpdatesNeeded.FirstOrDefault();
        OnPropertyChanged(nameof(UpdatesSummary));
        OnPropertyChanged(nameof(UpdateComputers));
        OnPropertyChanged(nameof(UpdateTitle));
    }

    /// <summary>
    /// Rescans the computers the Updates tab lists, so it shows what's on them now, not at their last
    /// scan. The list reloads by itself as the scans finish.
    /// </summary>
    private async Task CheckUpdatesAgainAsync()
    {
        await LoadUpdatesAsync().ConfigureAwait(true);
        var names = UpdatesNeeded.SelectMany(u => u.Computers).Where(c => c.Online != false).Select(c => c.Computer)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (names.Count == 0)
        {
            _session.StatusText = UpdatesNeeded.Count == 0 ? "Everything is up to date." : "The computers listed are offline, so they can't be checked again yet.";
            return;
        }
        ScanQueued? queued = null;
        await _session.RunAsync("Starting scans", async () => queued = await _session.Server.ScanAsync(names).ConfigureAwait(true)).ConfigureAwait(true);
        if (queued is null)
        {
            return;
        }
        _session.StatusText = $"Checking {Format.Count(names.Count, "computer")} again. The list updates when the scans finish.";
        await _session.RunQuietlyAsync(async () =>
        {
            Status = await _session.Server.GetInventoryStatusAsync().ConfigureAwait(true);
            await LoadComputersAsync().ConfigureAwait(true);
        }).ConfigureAwait(true);
    }

    private Task DeployUpdateAsync(UpdateNeededView update) =>
        _deploy(new DeploySelection([update.Package]), [.. update.Computers.Select(c => c.Computer)]);

    private Task UpdateComputerAsync()
    {
        var packages = _detail!.Outdated!.Select(o => o.Package).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return _deploy(new DeploySelection(packages), [_detail.Computer.Name]);
    }

    private async Task UpdateSoftwareAsync()
    {
        var program = _selectedSoftware!;
        List<SoftwareInstallView>? installs = null;
        if (!await _session.RunAsync("Finding the computers", async () => installs = await _session.Server.GetSoftwareInstallsAsync(program.Name).ConfigureAwait(true)).ConfigureAwait(true))
        {
            return;
        }
        var computers = installs!
            .Where(i => !string.IsNullOrWhiteSpace(i.Version) && Core.Common.VersionComparer.Instance.Compare(i.Version, program.PackageVersion) < 0)
            .Select(i => i.Computer)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (computers.Count > 0)
        {
            await _deploy(new DeploySelection([program.Package!]), computers).ConfigureAwait(true);
        }
    }

    /// <summary>One deployment per package, each to the computers it would update. Asks first.</summary>
    private Task UpdateEverythingAsync() => StartUpdatesAsync([.. UpdatesNeeded], "Update everything");

    /// <summary>
    /// Updates every out-of-date program on some computers: the selected ones, or (with none or one
    /// selected) every computer in the list as it's filtered now.
    /// </summary>
    private async Task UpdateListedAsync()
    {
        var selected = Computers.Where(c => c.IsSelected).Select(c => c.Name).ToList();
        var names = (selected.Count > 1 ? selected : Computers.Select(c => c.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<UpdateNeededView>? all = null;
        if (!await _session.RunAsync("Finding out-of-date software", async () => all = await _session.Server.GetUpdatesNeededAsync().ConfigureAwait(true)).ConfigureAwait(true))
        {
            return;
        }
        var updates = all!
            .Select(u => u with { Computers = [.. u.Computers.Where(c => names.Contains(c.Computer))] })
            .Where(u => u.Computers.Count > 0)
            .ToList();
        if (updates.Count == 0)
        {
            _session.Ui.ShowMessage("Everything your packages cover is up to date on these computers.", "Update");
            return;
        }
        await StartUpdatesAsync(updates, selected.Count > 1 ? "Update the selected computers" : $"Update {CollectionTitle}").ConfigureAwait(true);
    }

    /// <summary>How many of the listed computers have out-of-date software (for the button).</summary>
    public int OutdatedListed => Computers.Count(c => c.View.Outdated > 0);

    public string UpdateListedText => OutdatedListed == 0
        ? "Update all..."
        : $"Update {Format.Count(OutdatedListed, "computer")}...";

    /// <summary>One deployment per package, each to the computers it would update. Asks first.</summary>
    private async Task StartUpdatesAsync(List<UpdateNeededView> updates, string title)
    {
        var computers = updates.SelectMany(u => u.Computers).Select(c => c.Computer).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        if (!_session.Ui.Confirm(
                $"Deploy {Format.Count(updates.Count, "package")} to the {Format.Count(computers, "computer")} with older versions?\n\n" +
                string.Join("\n", updates.Select(u => $"• {u.Package} {u.PackageVersion} to {Format.Count(u.Computers.Count, "computer")}")) +
                "\n\nEach package is a deployment of its own, with the usual settings. Computers that are off show as Offline.",
                title))
        {
            return;
        }
        var started = 0;
        await _session.RunAsync("Starting deployments", async () =>
        {
            foreach (var u in updates)
            {
                await _session.Server.StartDeploymentAsync(new DeploymentRequest(u.Package, new TargetQuery([.. u.Computers.Select(c => c.Computer)]))).ConfigureAwait(true);
                started++;
            }
        }).ConfigureAwait(true);
        if (started > 0)
        {
            _session.StatusText = $"Started {Format.Count(started, "deployment")}. Follow them on the Deployments screen; computers are rescanned when they finish.";
            DeploymentsStarted?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Raised after Update everything starts deployments, so the main window can show them.</summary>
    public event EventHandler? DeploymentsStarted;

    private async Task LoadChangesAsync()
    {
        var list = await _session.Server.GetChangesAsync(null, _changeDays).ConfigureAwait(true);
        _allChanges = [.. list.Select(ChangeRow.From)];
        OnPropertyChanged(nameof(Changes));
    }

    // ---- Actions ----

    private async Task AddAsync()
    {
        var dialog = new AddComputersViewModel(_session);
        if (!_session.Ui.ShowDialog(dialog))
        {
            return;
        }
        // Quietly, so the status bar keeps saying what was added.
        await _session.RunQuietlyAsync(LoadAsync).ConfigureAwait(true);
        if (dialog.Added.Count > 0 && _rows.GetValueOrDefault(dialog.Added[0]) is { } first && Computers.Contains(first))
        {
            Selected = first;
        }
    }

    private async Task ScanAsync(IReadOnlyList<string> names)
    {
        if (names.Count == 0)
        {
            return;
        }
        if (names.Count >= 50 && !_session.Ui.Confirm($"Scan {names.Count} computers now? The server scans a few at a time.", "Scan"))
        {
            return;
        }
        ScanQueued? queued = null;
        await _session.RunAsync("Starting scans", async () => queued = await _session.Server.ScanAsync(names).ConfigureAwait(true)).ConfigureAwait(true);
        if (queued is null)
        {
            return;
        }
        _session.StatusText = queued.Queued == 0
            ? "Already being scanned."
            : $"Scanning {Format.Count(queued.Queued, "computer")}. The list updates as each one finishes.";
        await _session.RunQuietlyAsync(async () =>
        {
            Status = await _session.Server.GetInventoryStatusAsync().ConfigureAwait(true);
            await LoadComputersAsync().ConfigureAwait(true);
        }).ConfigureAwait(true);
    }

    private async Task WakeAsync()
    {
        WakeResult? result = null;
        await _session.RunAsync("Sending Wake-on-LAN", async () => result = await _session.Server.WakeAsync(SelectedNames).ConfigureAwait(true)).ConfigureAwait(true);
        if (result is null)
        {
            return;
        }
        if (result.NoAddress.Count > 0)
        {
            _session.Ui.ShowMessage(
                (result.Sent.Count > 0 ? $"Sent Wake-on-LAN to {Format.Count(result.Sent.Count, "computer")}.\n\n" : string.Empty) +
                $"These haven't been scanned yet, so their network cards aren't known: {string.Join(", ", result.NoAddress)}. Scan them once while they're on.",
                "Wake-on-LAN", MessageKind.Warning);
        }
        else
        {
            _session.StatusText = $"Sent Wake-on-LAN to {Format.Count(result.Sent.Count, "computer")}. They need Wake-on-LAN turned on in their BIOS and network card.";
        }
    }

    private async Task RemoveAsync()
    {
        var names = SelectedNames;
        var what = names.Count == 1 ? names[0] : Format.Count(names.Count, "computer");
        if (!_session.Ui.Confirm($"Remove {what} from the inventory? What's known about {(names.Count == 1 ? "it" : "them")} is deleted; nothing changes on the computer{(names.Count == 1 ? string.Empty : "s")}.", "Remove"))
        {
            return;
        }
        await _session.RunAsync("Removing", async () =>
        {
            await _session.Server.RemoveComputersAsync(names).ConfigureAwait(true);
            Selected = null;
            await LoadAsync().ConfigureAwait(true);
        }).ConfigureAwait(true);
    }

    private async Task SaveNotesAsync()
    {
        var name = _detail!.Computer.Name;
        await _session.RunAsync("Saving notes", async () =>
        {
            await _session.Server.SetComputerNotesAsync(name, _notes).ConfigureAwait(true);
            await LoadComputersAsync().ConfigureAwait(true);
            await LoadDetailAsync().ConfigureAwait(true);
        }).ConfigureAwait(true);
    }

    private void Export()
    {
        var file = _session.Ui.SaveFile("Export computers", "CSV files (*.csv)|*.csv", $"{CollectionTitle} {DateTime.Now:yyyy-MM-dd}.csv");
        if (file is null)
        {
            return;
        }
        var sb = new StringBuilder();
        sb.AppendLine("Name,Status,Windows,Version,Manufacturer,Model,Type,Serial number,Processor,Memory (GB),Windows drive free (GB),BitLocker,IP address,MAC address,Signed-in user,Domain,Last scanned,Notes");
        foreach (var r in Computers)
        {
            var f = r.View.Facts;
            string Gb(long? b) => b is { } v ? (v / (1024.0 * 1024 * 1024)).ToString("0.#", CultureInfo.InvariantCulture) : string.Empty;
            sb.AppendJoin(',', new[]
            {
                r.Name, r.Status, r.Windows, f?.OsVersion, f?.Manufacturer, f?.Model, f?.Chassis, f?.SerialNumber, f?.Processor,
                Gb(f?.MemoryBytes), Gb(f?.SystemDriveFree), f?.SystemDriveBitLocker, string.Join(" ", f?.IpAddresses ?? []),
                string.Join(" ", f?.MacAddresses ?? []), f?.LoggedOnUser, f?.Domain,
                r.View.LastScan?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), r.View.Notes,
            }.Select(Inventory.Csv));
            sb.AppendLine();
        }
        try
        {
            File.WriteAllText(file, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            _session.StatusText = $"Exported {Format.Count(Computers.Count, "computer")} to {Path.GetFileName(file)}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _session.Ui.ShowMessage($"Couldn't save {file}: {ex.Message}", "Export", MessageKind.Error);
        }
    }

    /// <summary>The folder new collections go in: the selected one if it's yours.</summary>
    private string? UserFolder() =>
        _selectedCollection is { IsFolder: true, IsBuiltIn: false } f ? f.Id
        : _selectedCollection is { IsBuiltIn: false } c ? c.Definition.Parent
        : null;

    private static CollectionDefinition Clone(CollectionDefinition c) =>
        System.Text.Json.JsonSerializer.Deserialize<CollectionDefinition>(System.Text.Json.JsonSerializer.Serialize(c))!;

    private async Task EditCollectionAsync(CollectionDefinition collection)
    {
        List<FieldView>? fields = null;
        if (!await _session.RunAsync("Loading", async () => fields = await _session.Server.GetInventoryFieldsAsync().ConfigureAwait(true)).ConfigureAwait(true))
        {
            return;
        }
        var editor = new CollectionEditorViewModel(_session, collection, fields!, _collections);
        if (!_session.Ui.ShowDialog(editor) || editor.Saved is null)
        {
            return;
        }
        await _session.RunAsync("Loading collections", async () =>
        {
            await LoadCollectionsAsync().ConfigureAwait(true);
            if (_nodes.GetValueOrDefault(editor.Saved.Definition.Id) is { } node)
            {
                ExpandTo(node);
                SelectedCollection = node;
            }
        }).ConfigureAwait(true);
    }

    private void ExpandTo(CollectionNode node)
    {
        for (var parent = node.Definition.Parent; parent is not null && _nodes.GetValueOrDefault(parent) is { } p; parent = p.Definition.Parent)
        {
            p.IsExpanded = true;
        }
    }

    private Task DuplicateCollectionAsync()
    {
        var copy = Clone(_selectedCollection!.Definition);
        copy.Id = string.Empty;
        copy.Name = copy.Name + " (copy)";
        copy.BuiltIn = false;
        copy.Package = null;
        if (copy.Parent is { } p && BuiltInParent(p))
        {
            copy.Parent = null;
        }
        return EditCollectionAsync(copy);
    }

    private static bool BuiltInParent(string id) => id.StartsWith("builtin:", StringComparison.OrdinalIgnoreCase);

    private async Task DeleteCollectionAsync()
    {
        var c = _selectedCollection!;
        var text = c.IsFolder
            ? $"Delete the folder '{c.Name}'? The collections in it move up a level."
            : $"Delete the collection '{c.Name}'? Its computers stay in the inventory.";
        if (!_session.Ui.Confirm(text, "Delete"))
        {
            return;
        }
        await _session.RunAsync("Deleting", async () =>
        {
            await _session.Server.DeleteCollectionAsync(c.Id).ConfigureAwait(true);
            _selectedCollection = null;
            await LoadCollectionsAsync().ConfigureAwait(true);
            await LoadComputersAsync().ConfigureAwait(true);
        }).ConfigureAwait(true);
    }

    private Task DeployToCollectionAsync()
    {
        var names = Computers.Select(c => c.Name).ToList();
        return _selectedCollection?.Definition.Package is { } package
            ? _deploy(new DeploySelection([package]), names)
            : _deploy(null, names);
    }

    private async Task SettingsAsync(int tab)
    {
        InventorySettings? settings = null;
        if (!await _session.RunAsync("Loading settings", async () => settings = await _session.Server.GetInventorySettingsAsync().ConfigureAwait(true)).ConfigureAwait(true))
        {
            return;
        }
        var dialog = new InventorySettingsViewModel(_session, settings!) { SelectedTab = tab };
        if (_session.Ui.ShowDialog(dialog))
        {
            await _session.RunAsync("Loading the inventory", LoadAsync).ConfigureAwait(true);
        }
    }

    private async Task ShowInstallComputerAsync()
    {
        var name = SelectedInstall?.Computer;
        if (name is null)
        {
            return;
        }
        Tab = InventoryTab.Computers;
        OnPropertyChanged(nameof(TabIndex));
        if (!_rows.ContainsKey(name))
        {
            SelectedCollection = _nodes.GetValueOrDefault(BuiltInAll);
            await _session.RunQuietlyAsync(LoadComputersAsync).ConfigureAwait(true);
        }
        Filter = string.Empty;
        Selected = _rows.GetValueOrDefault(name);
    }

    // ---- The summary of one computer ----

    private static List<DetailSection> BuildSummary(ComputerDetailView d)
    {
        var c = d.Computer;
        var f = c.Facts;
        var r = d.Report;
        var sections = new List<DetailSection>();

        var computer = new List<DetailItem>
        {
            new("Status", c.Activity ?? c.Online switch
            {
                true => "Online" + (c.LastSeen is { } s ? $" (checked {Format.When(s)})" : string.Empty),
                false => "Offline" + (c.LastSeen is { } s ? $" (last seen {Format.When(s)})" : " (never seen)"),
                _ => "Not checked yet",
            }),
            new("Last scanned", c.LastScan is { } t ? Format.When(t) : "Never"),
        };
        if (c.ScanMessage is { } m && c.ScanStatus != "Success")
        {
            computer.Add(new DetailItem(c.ScanStatus == "Partial" ? "Scan problems" : "Last attempt", m.ReplaceLineEndings(" · "), IsProblem: true));
        }
        computer.Add(new DetailItem("Added", $"{Format.When(c.Added)}{(c.Source is null ? string.Empty : " · " + c.Source)}"));
        Add(computer, "Domain", f?.Domain);
        Add(computer, "Signed-in user", f?.LoggedOnUser);
        Add(computer, "Last started", f?.LastBoot is { } b ? Format.When(b) : null);
        if (f?.RestartPending == true)
        {
            computer.Add(new DetailItem("Restart pending", "Yes: Windows is waiting for a restart", IsProblem: true));
        }
        sections.Add(new DetailSection("Computer", computer));

        if (f is null)
        {
            return sections;
        }

        var windows = new List<DetailItem>();
        Add(windows, "Name", f.OsName);
        Add(windows, "Version", f.OsRelease is null ? f.OsVersion : $"{f.OsRelease} ({f.OsVersion})");
        Add(windows, "Edition", f.Edition);
        Add(windows, "Installed", f.OsInstalled is { } i ? i.ToLocalTime().ToString("d", CultureInfo.CurrentCulture) : null);
        Add(windows, "Architecture", f.Architecture);
        Add(windows, "Last update", f.LastHotfix is { } h ? h.ToLocalTime().ToString("d", CultureInfo.CurrentCulture) : null);
        sections.Add(new DetailSection("Windows", windows));

        var hardware = new List<DetailItem>();
        Add(hardware, "Manufacturer", f.Manufacturer);
        Add(hardware, "Model", f.Model);
        Add(hardware, "Type", f.Chassis);
        Add(hardware, "Serial number", f.SerialNumber);
        Add(hardware, "BIOS", f.BiosVersion);
        Add(hardware, "Processor", f.Processor is null ? null : f.Cores is { } cores ? $"{f.Processor} ({cores} cores)" : f.Processor);
        Add(hardware, "Memory", f.MemoryBytes is { } mem ? Inventory.Gb(mem) : null);
        if (f.SystemDrive is not null && f.SystemDriveSize is { } size and > 0 && f.SystemDriveFree is { } free)
        {
            var percent = 100.0 * free / size;
            hardware.Add(new DetailItem($"Drive {f.SystemDrive}",
                string.Create(CultureInfo.CurrentCulture, $"{Inventory.Gb(free)} free of {Inventory.Gb(size)} ({percent:0}%)"), IsProblem: percent < 10));
        }
        sections.Add(new DetailSection("Hardware", hardware));

        var security = new List<DetailItem>();
        if (f.SystemDriveBitLocker is { } bl)
        {
            security.Add(new DetailItem("BitLocker", bl == "On" ? "On" : "Off", IsProblem: bl != "On"));
        }
        if (f.TpmPresent is { } tpm)
        {
            security.Add(new DetailItem("TPM", tpm ? $"Yes{(f.TpmVersion is { } v ? $", version {v}" : string.Empty)}" : "None", IsProblem: !tpm));
        }
        if (f.SecureBoot is { } sb)
        {
            security.Add(new DetailItem("Secure Boot", sb ? "On" : "Off", IsProblem: !sb));
        }
        if (f.AntivirusOn is { } av)
        {
            var updated = f.AntivirusUpdated is { } u ? $", definitions from {Format.When(u)}" : string.Empty;
            security.Add(new DetailItem("Antivirus", $"{f.Antivirus ?? "Antivirus"}: {(av ? "on" : "off")}{updated}",
                IsProblem: !av || (f.AntivirusUpdated is { } u2 && u2 < DateTimeOffset.Now.AddDays(-7))));
        }
        if (f.FirewallOn is { } fw)
        {
            security.Add(new DetailItem("Firewall", fw ? "On" : "Off for at least one network type", IsProblem: !fw));
        }
        if (f.LocalAdministrators.Count > 0)
        {
            security.Add(new DetailItem("Administrators", string.Join(", ", f.LocalAdministrators)));
        }
        if (security.Count > 0)
        {
            sections.Add(new DetailSection("Security", security));
        }

        if (r is { Network.Count: > 0 })
        {
            sections.Add(new DetailSection("Network", [.. r.Network.Select(n => new DetailItem(n.Name,
                string.Join(" · ", new[] { string.Join(", ", n.Addresses), n.MacAddress }.Where(x => !string.IsNullOrEmpty(x)))))]));
        }
        return sections;
    }

    private static void Add(List<DetailItem> items, string label, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            items.Add(new DetailItem(label, value.Trim()));
        }
    }
}

public sealed record SoftwareRow(string Name, string Version, string Publisher, string For, string Installed, string Architecture, string Update);

public sealed record HotfixRow(string Id, string Description, string Installed);

public sealed record DiskRow(string Drive, string Label, string FileSystem, string Size, string Free, string FreePercent, string BitLocker);

public sealed record AdapterRow(string Name, string Description, string MacAddress, string Addresses, string Gateways, string DnsServers, string Dhcp, string Speed);

public sealed record ProfileRow(string User, string LastUsed, string Path);
