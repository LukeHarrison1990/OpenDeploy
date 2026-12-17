using OpenDeploy.Client;
using OpenDeploy.Core.Common;

namespace OpenDeploy.Presentation;

/// <summary>Adds computers to the inventory: typed or pasted, from a file, or from Active Directory.</summary>
public sealed class AddComputersViewModel : DialogViewModel
{
    private readonly Session _session;
    private string _text = string.Empty;
    private bool _scanNow = true;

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
        _session.StatusText = result.Added.Count == 0
            ? "They're all in the inventory already."
            : $"Added {Format.Count(result.Added.Count, "computer")}" + (_scanNow ? "; scanning them now." : ".");
        Close(true);
    }
}
