using OpenDeploy.Client;
using OpenDeploy.Core.Common;

namespace OpenDeploy.Presentation;

/// <summary>Adds computers to the inventory: typed or pasted, from a file, or from Active Directory.</summary>
public sealed class AddComputersViewModel : DialogViewModel
{
    private readonly Session _session;
    private string _text = string.Empty;
    private bool _scanNow = true;
    private bool _keepAdding = true;
    private readonly List<OpenDeploy.Protocol.DirectorySync> _sources = [];

    public AddComputersViewModel(Session session)
    {
        _session = session;
        AddFromFileCommand = new Command(AddFromFile);
        AddFromDirectoryCommand = new Command(AddFromDirectory);
        AddCommand = new AsyncCommand(AddAsync, () => Computers.Count > 0);
    }

    public override string Title => "Add computers";

    /// <summary>Computer names, one per line (commas, semicolons and spaces also separate them).</summary>
    public string Text
    {
        get => _text;
        set
        {
            if (Set(ref _text, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(Computers));
                OnPropertyChanged(nameof(CountText));
            }
        }
    }

    public IReadOnlyList<string> Computers => ComputerNames.Parse(_text);

    public string CountText => Computers.Count == 0 ? "No computers yet." : Format.Count(Computers.Count, "computer");

    /// <summary>Scan the new computers straight away.</summary>
    public bool ScanNow
    {
        get => _scanNow;
        set => Set(ref _scanNow, value);
    }

    /// <summary>Whether computers came from OUs, groups or filters that the inventory could keep watching.</summary>
    public bool CanKeepAdding => _sources.Count > 0;

    /// <summary>Also add new computers from the same OUs and groups from now on.</summary>
    public bool KeepAdding
    {
        get => _keepAdding;
        set => Set(ref _keepAdding, value);
    }

    public string KeepAddingText => _sources.Count == 0
        ? string.Empty
        : $"Keep adding new computers from {(_sources.Count == 1 ? Describe(_sources[0]) : $"these {_sources.Count} places in Active Directory")} automatically";

    private static string Describe(OpenDeploy.Protocol.DirectorySync s)
    {
        var dn = s.Group ?? s.SearchBase;
        // "OU=Labs,DC=school,DC=local" reads as "Labs".
        var first = dn?.Split(',')[0];
        var name = first is not null && first.Contains('=', StringComparison.Ordinal) ? first[(first.IndexOf('=', StringComparison.Ordinal) + 1)..] : s.Describe();
        return s.Group is not null ? $"the group {name}" : s.SearchBase is not null ? name : s.Describe();
    }

    public Command AddFromFileCommand { get; }

    public Command AddFromDirectoryCommand { get; }

    public AsyncCommand AddCommand { get; }

    /// <summary>The computers that were added (after OK).</summary>
    public IReadOnlyList<string> Added { get; private set; } = [];

    private void Append(IEnumerable<string> names) =>
        Text = string.Join(Environment.NewLine, ComputerNames.Parse([_text, .. names]));

    private void AddFromFile()
    {
        var file = _session.Ui.PickFile("Add computers from a file", "Text and CSV files (*.txt;*.csv)|*.txt;*.csv|All files (*.*)|*.*");
        if (file is null)
        {
            return;
        }
        try
        {
            Append(ComputerNames.FromFileLines(File.ReadAllLines(file)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _session.Ui.ShowMessage($"Couldn't read {file}: {ex.Message}", Title, MessageKind.Error);
        }
    }

    private void AddFromDirectory()
    {
        var picker = new DirectoryPickerViewModel(_session);
        if (_session.Ui.ShowDialog(picker))
        {
            Append(picker.Results);
            foreach (var source in picker.Sources.Where(s => !_sources.Any(x => x.Describe().Equals(s.Describe(), StringComparison.OrdinalIgnoreCase))))
            {
                _sources.Add(source);
            }
            OnPropertyChanged(nameof(CanKeepAdding));
            OnPropertyChanged(nameof(KeepAddingText));
        }
    }

    private async Task AddAsync()
    {
        AddComputersResult? result = null;
        var names = Computers;
        if (!await _session.RunAsync("Adding computers", async () =>
                result = await _session.Server.AddComputersAsync(new AddComputersRequest(names, _scanNow)).ConfigureAwait(true)).ConfigureAwait(true))
        {
            return;
        }
        Added = result!.Added;
        var watching = 0;
        if (_keepAdding && _sources.Count > 0)
        {
            await _session.RunAsync("Saving the inventory settings", async () =>
            {
                var settings = await _session.Server.GetInventorySettingsAsync().ConfigureAwait(true);
                foreach (var source in _sources)
                {
                    if (!settings.ActiveDirectory.Any(x => x.Describe().Equals(source.Describe(), StringComparison.OrdinalIgnoreCase)))
                    {
                        settings.ActiveDirectory.Add(source);
                        watching++;
                    }
                }
                if (watching > 0)
                {
                    if (settings.SyncEveryHours == 0)
                    {
                        settings.SyncEveryHours = 4;
                    }
                    await _session.Server.SaveInventorySettingsAsync(settings).ConfigureAwait(true);
                }
            }).ConfigureAwait(true);
        }
        _session.StatusText = (result.Added.Count == 0
            ? "They're all in the inventory already."
            : $"Added {Format.Count(result.Added.Count, "computer")}" + (_scanNow ? "; scanning them now." : ".")) +
            (watching > 0 ? " New computers in Active Directory there will be added by themselves." : string.Empty);
        Close(true);
    }
}
