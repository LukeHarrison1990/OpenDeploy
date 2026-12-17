using System.Collections.ObjectModel;
using System.Globalization;
using OpenDeploy.Client;
using OpenDeploy.Protocol;

namespace OpenDeploy.Presentation;

/// <summary>How the server keeps the inventory up to date: checks, scans, what to scan, and Active Directory.</summary>
public sealed class InventorySettingsViewModel : DialogViewModel
{
    private readonly Session _session;
    private string _heartbeat;
    private string _scanEvery;
    private bool _scanWhenOnline;
    private string _throttle;
    private string _timeout;
    private string _keepDays;
    private string _syncEvery;
    private string _syncResult = string.Empty;
    private int _selectedTab;

    public InventorySettingsViewModel(Session session, InventorySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _session = session;
        _heartbeat = Text(settings.HeartbeatMinutes);
        _scanEvery = Text(settings.ScanEveryHours);
        _scanWhenOnline = settings.ScanWhenOnline;
        _throttle = Text(settings.ThrottleLimit);
        _timeout = Text(settings.ScanTimeoutMinutes);
        _keepDays = Text(settings.KeepChangesDays);
        _syncEvery = Text(settings.SyncEveryHours);
        foreach (var s in Scanners.All)
        {
            ScannerChoices.Add(new ScannerChoice(s, Describe(s), settings.Scanners.Count == 0 || settings.Scanners.Contains(s, StringComparer.OrdinalIgnoreCase)));
        }
        foreach (var c in settings.CustomScanners)
        {
            Custom.Add(new CustomScannerEditor(this, c));
        }
        foreach (var a in settings.ActiveDirectory)
        {
            Directory.Add(new DirectorySyncEditor(this, a));
        }
        AddCustomCommand = new Command(() => Custom.Add(new CustomScannerEditor(this, new CustomScanner { Name = "New scanner", Type = CustomScannerTypes.Registry })));
        AddDirectoryCommand = new Command(() => Directory.Add(new DirectorySyncEditor(this, new DirectorySync())));
        SaveCommand = new AsyncCommand(() => SaveAsync(close: true), () => _session.IsConnected);
        SyncNowCommand = new AsyncCommand(SyncNowAsync, () => _session.IsConnected && Directory.Count > 0);
    }

    public override string Title => "Inventory settings";

    public const int ActiveDirectoryTab = 2;

    /// <summary>The tab showing (0 checks and scans, 1 custom scanners, 2 Active Directory).</summary>
    public int SelectedTab
    {
        get => _selectedTab;
        set => Set(ref _selectedTab, value);
    }

    private static string Text(int n) => n.ToString(CultureInfo.CurrentCulture);

    private static string Describe(string scanner) => scanner switch
    {
        Scanners.System => "Computer: hardware, BIOS, memory, signed-in user",
        Scanners.Software => "Programs (Programs and Features, for the computer and each user)",
        Scanners.Updates => "Windows updates installed",
        Scanners.Disks => "Drives, free space and BitLocker",
        Scanners.Network => "Network cards, IP and MAC addresses",
        Scanners.Services => "Services",
        Scanners.Security => "TPM, Secure Boot, antivirus and firewall",
        Scanners.Users => "User profiles and local administrators",
        Scanners.Printers => "Printers and shared folders",
        _ => scanner,
    };

    /// <summary>Minutes between checks of which computers are online (0: off).</summary>
    public string Heartbeat
    {
        get => _heartbeat;
        set => Set(ref _heartbeat, value);
    }

    /// <summary>Hours between scans of each computer (0: only when asked).</summary>
    public string ScanEvery
    {
        get => _scanEvery;
        set => Set(ref _scanEvery, value);
    }

    public bool ScanWhenOnline
    {
        get => _scanWhenOnline;
        set => Set(ref _scanWhenOnline, value);
    }

    public string Throttle
    {
        get => _throttle;
        set => Set(ref _throttle, value);
    }

    public string Timeout
    {
        get => _timeout;
        set => Set(ref _timeout, value);
    }

    public string KeepDays
    {
        get => _keepDays;
        set => Set(ref _keepDays, value);
    }

    public string SyncEvery
    {
        get => _syncEvery;
        set => Set(ref _syncEvery, value);
    }

    public ObservableCollection<ScannerChoice> ScannerChoices { get; } = [];

    public ObservableCollection<CustomScannerEditor> Custom { get; } = [];

    public ObservableCollection<DirectorySyncEditor> Directory { get; } = [];

    public IReadOnlyList<string> CustomTypes { get; } = CustomScannerTypes.All;

    public Command AddCustomCommand { get; }

    public Command AddDirectoryCommand { get; }

    public AsyncCommand SaveCommand { get; }

    public AsyncCommand SyncNowCommand { get; }

    public string SyncResult
    {
        get => _syncResult;
        private set => Set(ref _syncResult, value);
    }

    internal void Remove(CustomScannerEditor editor) => Custom.Remove(editor);

    internal void Remove(DirectorySyncEditor editor) => Directory.Remove(editor);

    /// <summary>The settings as they stand, or null (with a message shown) if a number isn't valid.</summary>
    public InventorySettings? ToSettings()
    {
        int? Number(string text, string what, int min, int max)
        {
            if (int.TryParse(text?.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var n) && n >= min && n <= max)
            {
                return n;
            }
            _session.Ui.ShowMessage($"{what} must be a whole number from {min} to {max}.", Title, MessageKind.Warning);
            return null;
        }
        if (Number(_heartbeat, "Check which computers are online every", 0, 1440) is not { } heartbeat ||
            Number(_scanEvery, "Scan each computer every", 0, 24 * 90) is not { } scanEvery ||
            Number(_throttle, "Computers to scan at once", 1, 64) is not { } throttle ||
            Number(_timeout, "Time allowed for a scan", 1, 120) is not { } timeout ||
            Number(_keepDays, "Keep the history of changes for", 7, 3650) is not { } keep ||
            Number(_syncEvery, "Look in Active Directory every", 0, 24 * 30) is not { } syncEvery)
        {
            return null;
        }
        var chosen = ScannerChoices.Where(s => s.IsChecked).Select(s => s.Name).ToList();
        if (chosen.Count == 0)
        {
            _session.Ui.ShowMessage("Choose at least one thing to scan.", Title, MessageKind.Warning);
            return null;
        }
        return new InventorySettings
        {
            HeartbeatMinutes = heartbeat,
            ScanEveryHours = scanEvery,
            ScanWhenOnline = _scanWhenOnline,
            ThrottleLimit = throttle,
            ScanTimeoutMinutes = timeout,
            KeepChangesDays = keep,
            SyncEveryHours = syncEvery,
            Scanners = chosen.Count == Scanners.All.Count ? [] : chosen,
            CustomScanners = [.. Custom.Select(c => c.ToScanner())],
            ActiveDirectory = [.. Directory.Select(d => d.ToSync())],
        };
    }

    private async Task<bool> SaveAsync(bool close)
    {
        var settings = ToSettings();
        if (settings is null)
        {
            return false;
        }
        var ok = await _session.RunAsync("Saving inventory settings", () => _session.Server.SaveInventorySettingsAsync(settings)).ConfigureAwait(true);
        if (ok && close)
        {
            Close(true);
        }
        return ok;
    }

    private async Task SyncNowAsync()
    {
        if (!await SaveAsync(close: false).ConfigureAwait(true))
        {
            return;
        }
        SyncResult? result = null;
        await _session.RunAsync("Looking in Active Directory", async () => result = await _session.Server.SyncActiveDirectoryAsync().ConfigureAwait(true)).ConfigureAwait(true);
        if (result is not null)
        {
            SyncResult = $"Added {Format.Count(result.Added.Count, "computer")}" +
                         (result.Removed.Count > 0 ? $", removed {result.Removed.Count}" : string.Empty) + "." +
                         (result.Problems.Count > 0 ? " " + string.Join(" ", result.Problems) : string.Empty);
        }
    }
}

public sealed class ScannerChoice(string name, string label, bool isChecked) : ObservableObject
{
    private bool _isChecked = isChecked;

    public string Name { get; } = name;

    public string Label { get; } = label;

    public bool IsChecked
    {
        get => _isChecked;
        set => Set(ref _isChecked, value);
    }
}

/// <summary>A custom scanner in the settings: a registry value, a file, or a PowerShell script.</summary>
public sealed class CustomScannerEditor : ObservableObject
{
    private string _name;
    private string _type;
    private string? _path;
    private string? _valueName;
    private string? _script;

    public CustomScannerEditor(InventorySettingsViewModel owner, CustomScanner scanner)
    {
        ArgumentNullException.ThrowIfNull(scanner);
        _name = scanner.Name;
        _type = CustomScannerTypes.All.FirstOrDefault(t => t.Equals(scanner.Type, StringComparison.OrdinalIgnoreCase)) ?? CustomScannerTypes.Registry;
        _path = scanner.Path;
        _valueName = scanner.ValueName;
        _script = scanner.Script;
        RemoveCommand = new Command(() => owner.Remove(this));
    }

    public string Name
    {
        get => _name;
        set => Set(ref _name, value ?? string.Empty);
    }

    public string Type
    {
        get => _type;
        set
        {
            if (Set(ref _type, value ?? CustomScannerTypes.Registry))
            {
                OnPropertyChanged(nameof(IsScript));
                OnPropertyChanged(nameof(IsRegistry));
                OnPropertyChanged(nameof(PathLabel));
            }
        }
    }

    public bool IsScript => _type == CustomScannerTypes.PowerShell;

    public bool IsRegistry => _type == CustomScannerTypes.Registry;

    public bool HasPath => !IsScript;

    public string PathLabel => IsRegistry ? @"Key (HKLM:\...)" : "File";

    public string? Path
    {
        get => _path;
        set => Set(ref _path, value);
    }

    public string? ValueName
    {
        get => _valueName;
        set => Set(ref _valueName, value);
    }

    public string? Script
    {
        get => _script;
        set => Set(ref _script, value);
    }

    public Command RemoveCommand { get; }

    public CustomScanner ToScanner() => new()
    {
        Name = _name.Trim(),
        Type = _type,
        Path = IsScript ? null : _path?.Trim(),
        ValueName = IsRegistry && !string.IsNullOrWhiteSpace(_valueName) ? _valueName.Trim() : null,
        Script = IsScript ? _script : null,
    };
}

/// <summary>A part of Active Directory whose computers are added to the inventory.</summary>
public sealed class DirectorySyncEditor : ObservableObject
{
    private string? _searchBase;
    private string? _group;
    private string? _filter;
    private bool _includeDisabled;
    private bool _removeMissing;

    public DirectorySyncEditor(InventorySettingsViewModel owner, DirectorySync sync)
    {
        ArgumentNullException.ThrowIfNull(sync);
        _searchBase = sync.SearchBase;
        _group = sync.Group;
        _filter = sync.Filter;
        _includeDisabled = sync.IncludeDisabled;
        _removeMissing = sync.RemoveMissing;
        RemoveCommand = new Command(() => owner.Remove(this));
    }

    public string? SearchBase
    {
        get => _searchBase;
        set => Set(ref _searchBase, value);
    }

    public string? Group
    {
        get => _group;
        set => Set(ref _group, value);
    }

    public string? Filter
    {
        get => _filter;
        set => Set(ref _filter, value);
    }

    public bool IncludeDisabled
    {
        get => _includeDisabled;
        set => Set(ref _includeDisabled, value);
    }

    public bool RemoveMissing
    {
        get => _removeMissing;
        set => Set(ref _removeMissing, value);
    }

    public Command RemoveCommand { get; }

    public DirectorySync ToSync() => new()
    {
        SearchBase = string.IsNullOrWhiteSpace(_searchBase) ? null : _searchBase.Trim(),
        Group = string.IsNullOrWhiteSpace(_group) ? null : _group.Trim(),
        Filter = string.IsNullOrWhiteSpace(_filter) ? null : _filter.Trim(),
        IncludeDisabled = _includeDisabled,
        RemoveMissing = _removeMissing,
    };
}
