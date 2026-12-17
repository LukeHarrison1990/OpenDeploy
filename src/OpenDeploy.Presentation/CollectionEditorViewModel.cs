using System.Collections.ObjectModel;
using OpenDeploy.Client;
using OpenDeploy.Core.Common;
using OpenDeploy.Protocol;

namespace OpenDeploy.Presentation;

public sealed record OptionChoice(string? Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// Makes or changes a collection: a name, where it lives, and either rules (with a live preview of
/// the computers they match), a hand-picked list of computers, or nothing (a folder).
/// </summary>
public sealed class CollectionEditorViewModel : DialogViewModel
{
    private readonly Session _session;
    private readonly CollectionDefinition _original;
    private string _name;
    private string? _description;
    private OptionChoice _kind;
    private OptionChoice _parent;
    private OptionChoice _match;
    private string _computersText;
    private string _previewText = string.Empty;
    private IReadOnlyList<string> _previewComputers = [];
    private IReadOnlyList<string> _problems = [];

    public CollectionEditorViewModel(Session session, CollectionDefinition collection, IReadOnlyList<FieldView> fields, IReadOnlyList<CollectionView> collections)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(collections);
        _session = session;
        _original = collection;
        Fields = [.. fields.OrderBy(f => CategoryOrder(f.Category))];
        CollectionChoices = [.. collections
            .Where(c => c.Definition.Kind != CollectionKinds.Folder && !c.Definition.Id.Equals(collection.Id, StringComparison.OrdinalIgnoreCase))
            .Select(c => c.Definition.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)];

        var excluded = Descendants(collection.Id, collections);
        FolderChoices = [new OptionChoice(null, "(Top level)"), .. collections
            .Where(c => c.Definition is { Kind: CollectionKinds.Folder, BuiltIn: false } && !excluded.Contains(c.Definition.Id))
            .OrderBy(c => c.Definition.Name, StringComparer.OrdinalIgnoreCase)
            .Select(c => new OptionChoice(c.Definition.Id, c.Definition.Name))];

        _name = collection.Name;
        _description = collection.Description;
        _kind = KindChoices.FirstOrDefault(k => k.Value == collection.Kind) ?? KindChoices[0];
        _parent = FolderChoices.FirstOrDefault(f => f.Value is not null && f.Value.Equals(collection.Parent, StringComparison.OrdinalIgnoreCase)) ?? FolderChoices[0];
        _match = MatchChoices.FirstOrDefault(m => m.Value == collection.Match) ?? MatchChoices[0];
        _computersText = string.Join(Environment.NewLine, collection.Computers);
        foreach (var rule in collection.Rules)
        {
            Rules.Add(new RuleEditor(this, rule));
        }
        if (Rules.Count == 0 && IsDynamic)
        {
            Rules.Add(new RuleEditor(this, new CollectionRule { Field = "Name", Operator = "Like", Value = "*" }));
        }

        AddRuleCommand = new Command(() => Rules.Add(new RuleEditor(this, new CollectionRule { Field = "Name", Operator = "Like" })));
        AddGroupCommand = new Command(() => Rules.Add(new RuleEditor(this, new CollectionRule
        {
            Field = CollectionRule.GroupField,
            Match = RuleMatch.Any,
            Rules = [new CollectionRule { Field = "Name", Operator = "Like" }],
        })));
        PreviewCommand = new AsyncCommand(PreviewAsync, () => _session.IsConnected && !IsFolder);
        SaveCommand = new AsyncCommand(SaveAsync, () => _name.Trim().Length > 0 && _session.IsConnected);
        AddFromDirectoryCommand = new Command(AddFromDirectory);
    }

    public override string Title => string.IsNullOrEmpty(_original.Id)
        ? IsFolder ? "New folder" : "New collection"
        : IsFolder ? "Folder" : "Collection";

    public IReadOnlyList<FieldView> Fields { get; }

    /// <summary>Names of the other collections, for "is in collection" rules.</summary>
    public IReadOnlyList<string> CollectionChoices { get; }

    public IReadOnlyList<OptionChoice> KindChoices { get; } =
    [
        new(CollectionKinds.Dynamic, "Computers that match rules"),
        new(CollectionKinds.Static, "Computers I choose"),
        new(CollectionKinds.Folder, "A folder of collections"),
    ];

    public IReadOnlyList<OptionChoice> MatchChoices { get; } =
    [
        new(RuleMatch.All, "all of these rules"),
        new(RuleMatch.Any, "any of these rules"),
    ];

    public IReadOnlyList<OptionChoice> FolderChoices { get; }

    public string Name
    {
        get => _name;
        set => Set(ref _name, value ?? string.Empty);
    }

    public string? Description
    {
        get => _description;
        set => Set(ref _description, value);
    }

    public OptionChoice Kind
    {
        get => _kind;
        set
        {
            if (Set(ref _kind, value))
            {
                OnPropertyChanged(nameof(IsDynamic));
                OnPropertyChanged(nameof(IsStatic));
                OnPropertyChanged(nameof(IsFolder));
                OnPropertyChanged(nameof(Title));
                if (IsDynamic && Rules.Count == 0)
                {
                    AddRuleCommand.Execute(null);
                }
            }
        }
    }

    /// <summary>The kind can only be chosen for a new collection.</summary>
    public bool CanChangeKind => string.IsNullOrEmpty(_original.Id);

    public bool IsDynamic => _kind.Value == CollectionKinds.Dynamic;

    public bool IsStatic => _kind.Value == CollectionKinds.Static;

    public bool IsFolder => _kind.Value == CollectionKinds.Folder;

    public OptionChoice Parent
    {
        get => _parent;
        set => Set(ref _parent, value);
    }

    public OptionChoice Match
    {
        get => _match;
        set => Set(ref _match, value);
    }

    public ObservableCollection<RuleEditor> Rules { get; } = [];

    public string ComputersText
    {
        get => _computersText;
        set
        {
            if (Set(ref _computersText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(ComputersCount));
            }
        }
    }

    public string ComputersCount => Format.Count(ComputerNames.Parse(_computersText).Count, "computer");

    public Command AddRuleCommand { get; }

    public Command AddGroupCommand { get; }

    public AsyncCommand PreviewCommand { get; }

    public AsyncCommand SaveCommand { get; }

    public Command AddFromDirectoryCommand { get; }

    /// <summary>"12 computers match" and so on.</summary>
    public string PreviewText
    {
        get => _previewText;
        private set => Set(ref _previewText, value);
    }

    public IReadOnlyList<string> PreviewComputers
    {
        get => _previewComputers;
        private set => Set(ref _previewComputers, value);
    }

    public IReadOnlyList<string> Problems
    {
        get => _problems;
        private set
        {
            if (Set(ref _problems, value))
            {
                OnPropertyChanged(nameof(ProblemsText));
                OnPropertyChanged(nameof(HasProblems));
            }
        }
    }

    public string ProblemsText => string.Join(" ", _problems);

    public bool HasProblems => _problems.Count > 0;

    /// <summary>The saved collection (after OK).</summary>
    public CollectionView? Saved { get; private set; }

    internal void Remove(RuleEditor rule)
    {
        if (!Rules.Remove(rule))
        {
            foreach (var group in Rules.Where(r => r.IsGroup))
            {
                if (group.Children.Remove(rule))
                {
                    if (group.Children.Count == 0)
                    {
                        Rules.Remove(group);
                    }
                    return;
                }
            }
        }
    }

    /// <summary>The collection as it stands in the editor.</summary>
    public CollectionDefinition ToDefinition() => new()
    {
        Id = _original.Id,
        Name = _name.Trim(),
        Description = string.IsNullOrWhiteSpace(_description) ? null : _description.Trim(),
        Parent = _parent.Value,
        Kind = _kind.Value!,
        Match = _match.Value!,
        Rules = IsDynamic ? [.. Rules.Select(r => r.ToRule())] : [],
        Computers = IsStatic ? [.. ComputerNames.Parse(_computersText)] : [],
    };

    private async Task PreviewAsync()
    {
        if (IsStatic)
        {
            var names = ComputerNames.Parse(_computersText);
            PreviewComputers = names;
            PreviewText = Format.Count(names.Count, "computer");
            return;
        }
        var definition = ToDefinition();
        if (definition.Name.Length == 0)
        {
            definition.Name = "Preview";
        }
        CollectionPreview? preview = null;
        await _session.RunQuietlyAsync(async () => preview = await _session.Server.PreviewCollectionAsync(definition).ConfigureAwait(true)).ConfigureAwait(true);
        if (preview is null)
        {
            return;
        }
        Problems = preview.Problems;
        PreviewComputers = preview.Computers;
        PreviewText = preview.Problems.Count > 0 ? "Fix the rules to see which computers they match."
            : preview.Computers.Count == 0 ? "No computers match yet."
            : $"{Format.Count(preview.Computers.Count, "computer")} match{(preview.Computers.Count == 1 ? "es" : string.Empty)} now.";
    }

    private async Task SaveAsync()
    {
        var definition = ToDefinition();
        CollectionView? saved = null;
        if (await _session.RunAsync("Saving the collection", async () => saved = await _session.Server.SaveCollectionAsync(definition).ConfigureAwait(true)).ConfigureAwait(true))
        {
            Saved = saved;
            Close(true);
        }
    }

    private void AddFromDirectory()
    {
        var picker = new DirectoryPickerViewModel(_session);
        if (_session.Ui.ShowDialog(picker))
        {
            ComputersText = string.Join(Environment.NewLine, ComputerNames.Parse([_computersText, .. picker.Results]));
        }
    }

    private static int CategoryOrder(string category) => category switch
    {
        "Computer" => 0,
        "Software and updates" => 1,
        "Operating system" => 2,
        "Hardware" => 3,
        "Security" => 4,
        "Network" => 5,
        _ => 6,
    };

    private static HashSet<string> Descendants(string id, IReadOnlyList<CollectionView> collections)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(id))
        {
            return set;
        }
        set.Add(id);
        bool added;
        do
        {
            added = false;
            foreach (var c in collections)
            {
                if (c.Definition.Parent is { } p && set.Contains(p) && set.Add(c.Definition.Id))
                {
                    added = true;
                }
            }
        }
        while (added);
        return set;
    }
}

/// <summary>One rule in the collection editor: a field, an operator and a value; or a group of rules.</summary>
public sealed class RuleEditor : ObservableObject
{
    private readonly CollectionEditorViewModel _owner;
    private FieldView _field;
    private OperatorView? _operator;
    private string? _value;
    private OperatorView? _versionOperator;
    private string? _version;
    private OptionChoice _match;

    public RuleEditor(CollectionEditorViewModel owner, CollectionRule rule)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(rule);
        _owner = owner;
        IsGroup = rule.IsGroup;
        _match = owner.MatchChoices.FirstOrDefault(m => m.Value == rule.Match) ?? owner.MatchChoices[1];
        _field = owner.Fields.FirstOrDefault(f => f.Name.Equals(rule.Field, StringComparison.OrdinalIgnoreCase)) ?? owner.Fields[0];
        _operator = _field.Operators.FirstOrDefault(o => o.Name.Equals(rule.Operator, StringComparison.OrdinalIgnoreCase)) ?? (_field.Operators.Count > 0 ? _field.Operators[0] : null);
        _value = rule.Value;
        _version = rule.Version;
        _versionOperator = VersionOperators.FirstOrDefault(o => o.Name.Equals(rule.VersionOperator, StringComparison.OrdinalIgnoreCase)) ?? VersionOperators[2];
        if (IsGroup)
        {
            foreach (var r in rule.Rules ?? [])
            {
                Children.Add(new RuleEditor(owner, r));
            }
        }
        RemoveCommand = new Command(() => _owner.Remove(this));
        AddChildCommand = new Command(() => Children.Add(new RuleEditor(_owner, new CollectionRule { Field = "Name", Operator = "Like" })), () => IsGroup);
    }

    public bool IsGroup { get; }

    public bool IsRule => !IsGroup;

    public IReadOnlyList<FieldView> Fields => _owner.Fields;

    public FieldView Field
    {
        get => _field;
        set
        {
            if (value is not null && Set(ref _field, value))
            {
                Operator = value.Operators.FirstOrDefault(o => o.Name == _operator?.Name) ?? (value.Operators.Count > 0 ? value.Operators[0] : null);
                if (value.Type is "Collection" && (_value is null || !_owner.CollectionChoices.Contains(_value)))
                {
                    Value = _owner.CollectionChoices.Count > 0 ? _owner.CollectionChoices[0] : null;
                }
                OnPropertyChanged(nameof(Operators));
                OnPropertyChanged(nameof(IsApplication));
                OnPropertyChanged(nameof(IsCollection));
                OnPropertyChanged(nameof(ShowTextValue));
                OnPropertyChanged(nameof(Hint));
            }
        }
    }

    public IReadOnlyList<OperatorView> Operators => _field.Operators;

    public OperatorView? Operator
    {
        get => _operator;
        set
        {
            if (Set(ref _operator, value))
            {
                OnPropertyChanged(nameof(ShowTextValue));
                OnPropertyChanged(nameof(Hint));
            }
        }
    }

    public string? Value
    {
        get => _value;
        set => Set(ref _value, value);
    }

    public bool IsApplication => _field.Type is "Application";

    public bool IsCollection => _field.Type is "Collection";

    public bool ShowTextValue => !IsCollection && (_operator?.TakesValue ?? true);

    /// <summary>What to type: the unit, a date format or a wildcard example.</summary>
    public string Hint => _field.Type switch
    {
        _ when !(_operator?.TakesValue ?? true) => string.Empty,
        "Number" => _field.Unit ?? string.Empty,
        "Date" when _operator?.Name is "OlderThanDays" or "WithinDays" => "days",
        "Date" => "yyyy-mm-dd",
        "Application" => "name, * for any text",
        "Hotfix" => "e.g. KB5044284",
        _ when _operator?.Name is "Like" or "NotLike" => "* for any text",
        _ => string.Empty,
    };

    public IReadOnlyList<OperatorView> VersionOperators { get; } =
    [
        new("Equals", "version is", true),
        new("NotEquals", "version is not", true),
        new("LessThan", "older than", true),
        new("AtMost", "at most", true),
        new("GreaterThan", "newer than", true),
        new("AtLeast", "at least", true),
    ];

    public OperatorView? VersionOperator
    {
        get => _versionOperator;
        set => Set(ref _versionOperator, value);
    }

    /// <summary>Application rules: a version to compare with (empty for any version).</summary>
    public string? Version
    {
        get => _version;
        set => Set(ref _version, value);
    }

    public IReadOnlyList<string> CollectionChoices => _owner.CollectionChoices;

    public IReadOnlyList<OptionChoice> MatchChoices => _owner.MatchChoices;

    /// <summary>A group: whether all or any of its rules must match.</summary>
    public OptionChoice Match
    {
        get => _match;
        set => Set(ref _match, value);
    }

    public ObservableCollection<RuleEditor> Children { get; } = [];

    public Command RemoveCommand { get; }

    public Command AddChildCommand { get; }

    public CollectionRule ToRule() => IsGroup
        ? new CollectionRule { Field = CollectionRule.GroupField, Match = _match.Value, Rules = [.. Children.Select(c => c.ToRule())] }
        : new CollectionRule
        {
            Field = _field.Name,
            Operator = _operator?.Name ?? string.Empty,
            Value = (_operator?.TakesValue ?? true) ? _value?.Trim() : null,
            VersionOperator = IsApplication && !string.IsNullOrWhiteSpace(_version) ? _versionOperator?.Name : null,
            Version = IsApplication && !string.IsNullOrWhiteSpace(_version) ? _version.Trim() : null,
        };
}
