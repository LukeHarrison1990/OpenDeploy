using System.Collections.ObjectModel;
using System.Globalization;
using OpenDeploy.Client;
using OpenDeploy.Protocol;

namespace OpenDeploy.Presentation;

/// <summary>A computer in the Inventory screen's list. Updated in place on refresh, so the selection stays put.</summary>
public sealed class ComputerRow(ComputerView view) : ObservableObject, ISelectable
{
    private bool _isSelected;

    public ComputerView View { get; private set; } = view;

    public string Name => View.Name;

    /// <summary>What's happening now: Scanning, Queued, Online, Offline or Not checked.</summary>
    public string Status => View.Activity ?? View.Online switch
    {
        true => "Online",
        false => "Offline",
        _ => "Not checked",
    };

    public string Windows => View.Facts is { } f ? $"{f.OsName} {f.OsRelease}".Trim() : string.Empty;

    public string Model => View.Facts is { } f ? $"{f.Manufacturer} {f.Model}".Trim() : string.Empty;

    public string Chassis => View.Facts?.Chassis ?? string.Empty;

    public string User => View.Facts?.LoggedOnUser ?? string.Empty;

    public string IpAddress => View.Facts?.IpAddresses.FirstOrDefault(a => !a.Contains(':', StringComparison.Ordinal)) ?? View.Facts?.IpAddresses.FirstOrDefault() ?? string.Empty;

    public string SerialNumber => View.Facts?.SerialNumber ?? string.Empty;

    public string Memory => View.Facts?.MemoryBytes is { } m ? Inventory.Gb(m) : string.Empty;

    /// <summary>For sorting by memory.</summary>
    public long MemoryBytes => View.Facts?.MemoryBytes ?? 0;

    public string FreeSpace => View.Facts is { SystemDriveFree: { } free, SystemDriveSize: { } size } && size > 0
        ? string.Create(CultureInfo.CurrentCulture, $"{Inventory.Gb(free)} ({100.0 * free / size:0}%)")
        : string.Empty;

    /// <summary>For sorting by free space.</summary>
    public long FreeBytes => View.Facts?.SystemDriveFree ?? 0;

    /// <summary>"2 out of date" when packages would update some of its programs.</summary>
    public string Updates => View.Outdated > 0 ? $"{View.Outdated} out of date" : string.Empty;

    public string LastScanText => View.LastScan is { } t ? Format.When(t) : "Never";

    /// <summary>For sorting by when it was last scanned.</summary>
    public DateTimeOffset LastScanSort => View.LastScan ?? DateTimeOffset.MinValue;

    /// <summary>Partial or Failed when the last scan had problems; empty otherwise.</summary>
    public string ScanProblem => View.ScanStatus switch
    {
        "Partial" => "Partly scanned",
        "Failed" => "Scan failed",
        _ => string.Empty,
    };

    public string ScanTooltip => View.ScanMessage ?? (View.LastScan is null ? "Not scanned yet." : "Scanned without problems.");

    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, value);
    }

    /// <summary>Whether the filter text matches any of the columns people search by.</summary>
    public bool Matches(string filter) =>
        filter.Length == 0 ||
        new[] { Name, Windows, Model, User, IpAddress, SerialNumber, Chassis, View.Notes ?? string.Empty, string.Join(" ", View.Facts?.MacAddresses ?? []) }
            .Any(t => t.Contains(filter, StringComparison.OrdinalIgnoreCase));

    public void Update(ComputerView view)
    {
        View = view;
        OnPropertyChanged(null);
    }
}

/// <summary>A collection or folder in the Inventory screen's tree.</summary>
public sealed class CollectionNode : ObservableObject
{
    private bool _isExpanded;
    private bool _isSelected;
    private CollectionView _view;

    public CollectionNode(CollectionView view, Action<CollectionNode> selected)
    {
        _view = view;
        Selected = selected;
        _isExpanded = view.Definition.Parent is null && view.Definition.Kind == CollectionKinds.Folder && !view.Definition.BuiltIn;
    }

    private Action<CollectionNode> Selected { get; }

    public CollectionView View => _view;

    public CollectionDefinition Definition => _view.Definition;

    public string Id => Definition.Id;

    public string Name => Definition.Name;

    public bool IsFolder => Definition.Kind == CollectionKinds.Folder;

    public bool IsBuiltIn => Definition.BuiltIn;

    public string CountText => _view.Problem is not null ? "!" : _view.Count.ToString(CultureInfo.CurrentCulture);

    /// <summary>Segoe MDL2 Assets: folder, collection with rules, or hand-picked computers.</summary>
    public string Icon => IsFolder ? "\uE8B7" : Definition.Kind == CollectionKinds.Static ? "\uE7EE" : "\uE71C";

    public string Tooltip => _view.Problem ?? Definition.Description ?? (Definition.Kind == CollectionKinds.Static ? "Computers chosen by hand." : Name);

    /// <summary>Empty built-in collections are dimmed, so the useful ones stand out.</summary>
    public bool IsEmpty => _view.Count == 0;

    public ObservableCollection<CollectionNode> Children { get; } = [];

    public bool IsExpanded
    {
        get => _isExpanded;
        set => Set(ref _isExpanded, value);
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (Set(ref _isSelected, value) && value)
            {
                Selected(this);
            }
        }
    }

    public void Update(CollectionView view)
    {
        _view = view;
        OnPropertyChanged(null);
    }
}

/// <summary>A label and value in a computer's summary.</summary>
public sealed record DetailItem(string Label, string Value, bool IsProblem = false);

/// <summary>A heading and its items in a computer's summary.</summary>
public sealed record DetailSection(string Title, IReadOnlyList<DetailItem> Items);

public sealed record ChangeRow(string When, DateTimeOffset Time, string Computer, string Kind, string Item, string Detail)
{
    public static ChangeRow From(ChangeView c) => new(Format.When(c.Time), c.Time, c.Computer, c.Kind, c.Item, c.Detail ?? string.Empty);
}

/// <summary>A custom scanner's results on one computer, one row per object it found.</summary>
public sealed record CustomRow(string Scanner, string Values);

/// <summary>Helpers for showing inventory values.</summary>
public static class Inventory
{
    public static string Gb(long bytes) =>
        bytes >= 1L << 40
            ? string.Create(CultureInfo.CurrentCulture, $"{bytes / (1024.0 * 1024 * 1024 * 1024):0.#} TB")
            : string.Create(CultureInfo.CurrentCulture, $"{bytes / (1024.0 * 1024 * 1024):0.#} GB");

    public static string YesNo(bool? value, string yes = "Yes", string no = "No") => value switch
    {
        true => yes,
        false => no,
        _ => "Unknown",
    };

    /// <summary>Text for a CSV cell: quoted if it holds a comma, quote or new line.</summary>
    public static string Csv(string? value)
    {
        var v = value ?? string.Empty;
        return v.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + v.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : v;
    }
}
