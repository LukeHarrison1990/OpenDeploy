using System.Globalization;
using System.Text.RegularExpressions;
using OpenDeploy.Core.Common;
using OpenDeploy.Protocol;

namespace OpenDeploy.Core.Inventory;

/// <summary>
/// Works out which computers are in each collection, from one snapshot of the inventory.
/// Results are remembered, so a rule like "in collection X" costs X's evaluation once.
/// </summary>
public sealed class CollectionEvaluator
{
    private readonly IReadOnlyList<RuleSubject> _subjects;
    private readonly Dictionary<string, CollectionDefinition> _collections;
    private readonly Dictionary<string, IReadOnlySet<string>> _members = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _evaluating = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Regex> _patterns = new(StringComparer.Ordinal);
    private readonly DateTimeOffset _now;

    /// <param name="packages">Packages that check versions, for the "out of date" field and collections.</param>
    public CollectionEvaluator(IReadOnlyList<RuleSubject> subjects, IEnumerable<CollectionDefinition> collections, DateTimeOffset now,
        IReadOnlyList<VersionCheckedPackage>? packages = null)
    {
        ArgumentNullException.ThrowIfNull(subjects);
        ArgumentNullException.ThrowIfNull(collections);
        _subjects = subjects;
        if (packages is { Count: > 0 })
        {
            foreach (var s in subjects)
            {
                s.OutdatedPackages = [.. OutdatedSoftware.Find(s.Software, packages).Select(o => o.Package)];
            }
        }
        _collections = [];
        foreach (var c in collections)
        {
            _collections[c.Id] = c;
        }
        _now = now;
    }

    public IReadOnlyList<RuleSubject> Subjects => _subjects;

    public IEnumerable<CollectionDefinition> Collections => _collections.Values;

    /// <summary>
    /// A collection by ID, or by name: your own before OpenDeploy's, and collections before folders,
    /// when names are shared.
    /// </summary>
    public CollectionDefinition? Find(string idOrName) =>
        _collections.GetValueOrDefault(idOrName) ??
        _collections.Values
            .Where(c => c.Name.Equals(idOrName, StringComparison.OrdinalIgnoreCase))
            .OrderBy(c => c.Kind == CollectionKinds.Folder ? 1 : 0)
            .ThenBy(c => c.BuiltIn ? 1 : 0)
            .FirstOrDefault();

    /// <summary>The computers in a collection (names). A folder has every computer in the collections inside it.</summary>
    public IReadOnlySet<string> Members(string id)
    {
        if (_members.TryGetValue(id, out var cached))
        {
            return cached;
        }
        var collection = _collections.GetValueOrDefault(id) ?? throw new KeyNotFoundException($"There's no collection with the ID '{id}'.");
        if (!_evaluating.Add(collection.Id))
        {
            throw new InvalidOperationException($"The collection '{collection.Name}' depends on itself through its rules.");
        }
        try
        {
            var members = Evaluate(collection);
            _members[collection.Id] = members;
            return members;
        }
        finally
        {
            _evaluating.Remove(collection.Id);
        }
    }

    /// <summary>The computers a collection that isn't saved yet would hold (for the editor's preview).</summary>
    public IReadOnlySet<string> Preview(CollectionDefinition collection)
    {
        ArgumentNullException.ThrowIfNull(collection);
        return Evaluate(collection);
    }

    private HashSet<string> Evaluate(CollectionDefinition collection)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        switch (collection.Kind)
        {
            case CollectionKinds.Static:
                var known = _subjects.Select(s => s.Computer.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                set.UnionWith(collection.Computers.Where(known.Contains));
                break;
            case CollectionKinds.Folder:
                foreach (var child in _collections.Values.Where(c => string.Equals(c.Parent, collection.Id, StringComparison.OrdinalIgnoreCase)))
                {
                    set.UnionWith(Members(child.Id));
                }
                break;
            default:
                if (collection.Rules.Count == 0)
                {
                    break; // no rules: nothing, rather than everything by accident
                }
                foreach (var s in _subjects)
                {
                    if (MatchesAll(s, collection.Rules, collection.Match))
                    {
                        set.Add(s.Computer.Name);
                    }
                }
                break;
        }
        return set;
    }

    /// <summary>Whether a computer passes a set of rules.</summary>
    public bool MatchesAll(RuleSubject subject, IReadOnlyList<CollectionRule> rules, string? match)
    {
        ArgumentNullException.ThrowIfNull(rules);
        if (rules.Count == 0)
        {
            return true;
        }
        return string.Equals(match, RuleMatch.Any, StringComparison.OrdinalIgnoreCase)
            ? rules.Any(r => Matches(subject, r))
            : rules.All(r => Matches(subject, r));
    }

    public bool Matches(RuleSubject subject, CollectionRule rule)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(rule);
        if (rule.IsGroup)
        {
            return MatchesAll(subject, rule.Rules ?? [], rule.Match);
        }
        var field = InventoryFields.Find(rule.Field) ?? throw new ArgumentException($"'{rule.Field}' isn't a field collections can use.");
        var op = rule.Operator;
        return field.Type switch
        {
            FieldTypes.Application => Application(subject, rule),
            FieldTypes.Hotfix => Hotfix(subject, rule),
            FieldTypes.Collection => InCollection(subject, rule),
            FieldTypes.Text => Text(field.Read(subject) as string, op, rule.Value),
            FieldTypes.List => List(field.Read(subject) as IReadOnlyList<string>, op, rule.Value),
            FieldTypes.Number => Number(ToDouble(field.Read(subject)), op, rule.Value),
            FieldTypes.Version => VersionTest(field.Read(subject) as string, op, rule.Value),
            FieldTypes.Date => Date(field.Read(subject) as DateTimeOffset?, op, rule.Value),
            FieldTypes.Bool => Bool(field.Read(subject) as bool?, op),
            _ => false,
        };
    }

    private bool Application(RuleSubject s, CollectionRule rule)
    {
        if (s.Computer.LastScan is null)
        {
            return false; // never scanned: we don't know either way
        }
        var pattern = Pattern(rule.Value);
        var found = s.Software.Any(p => pattern.IsMatch(p.Name) && (rule.VersionOperator is null || string.IsNullOrWhiteSpace(rule.Version) ||
                                                                    CompareVersion(p.Version, rule.VersionOperator, rule.Version)));
        return Is(rule.Operator, Operators.NotInstalled) ? !found : found;
    }

    private bool Hotfix(RuleSubject s, CollectionRule rule)
    {
        if (s.Computer.LastScan is null)
        {
            return false;
        }
        var value = (rule.Value ?? string.Empty).Trim();
        if (value.Length > 0 && char.IsDigit(value[0]))
        {
            value = "KB" + value;
        }
        var pattern = Pattern(value);
        var found = s.Hotfixes.Any(pattern.IsMatch);
        return Is(rule.Operator, Operators.NotInstalled) ? !found : found;
    }

    private bool InCollection(RuleSubject s, CollectionRule rule)
    {
        var target = Find(rule.Value ?? string.Empty) ?? throw new ArgumentException($"There's no collection called '{rule.Value}'.");
        var inIt = Members(target.Id).Contains(s.Computer.Name);
        return Is(rule.Operator, Operators.NotInCollection) ? !inIt : inIt;
    }

    private bool Text(string? actual, string op, string? expected)
    {
        var a = actual?.Trim() ?? string.Empty;
        var e = expected?.Trim() ?? string.Empty;
        return op switch
        {
            _ when Is(op, Operators.IsEmpty) => a.Length == 0,
            _ when Is(op, Operators.IsNotEmpty) => a.Length > 0,
            _ when a.Length == 0 => Is(op, Operators.NotEquals) || Is(op, Operators.NotContains) || Is(op, Operators.NotLike),
            _ when Is(op, Operators.Is) => a.Equals(e, StringComparison.OrdinalIgnoreCase),
            _ when Is(op, Operators.NotEquals) => !a.Equals(e, StringComparison.OrdinalIgnoreCase),
            _ when Is(op, Operators.Contains) => a.Contains(e, StringComparison.OrdinalIgnoreCase),
            _ when Is(op, Operators.NotContains) => !a.Contains(e, StringComparison.OrdinalIgnoreCase),
            _ when Is(op, Operators.StartsWith) => a.StartsWith(e, StringComparison.OrdinalIgnoreCase),
            _ when Is(op, Operators.EndsWith) => a.EndsWith(e, StringComparison.OrdinalIgnoreCase),
            _ when Is(op, Operators.Like) => Pattern(e).IsMatch(a),
            _ when Is(op, Operators.NotLike) => !Pattern(e).IsMatch(a),
            _ => throw new ArgumentException($"'{op}' can't be used with text."),
        };
    }

    private bool List(IReadOnlyList<string>? values, string op, string? expected)
    {
        var items = values ?? [];
        if (Is(op, Operators.IsEmpty))
        {
            return items.Count == 0;
        }
        if (Is(op, Operators.IsNotEmpty))
        {
            return items.Count > 0;
        }
        // "is not" and the other negatives mean none of the values matches.
        var negative = Is(op, Operators.NotEquals) || Is(op, Operators.NotContains) || Is(op, Operators.NotLike);
        var positive = negative
            ? op switch
            {
                _ when Is(op, Operators.NotEquals) => Operators.Is,
                _ when Is(op, Operators.NotContains) => Operators.Contains,
                _ => Operators.Like,
            }
            : op;
        var any = items.Any(v => Text(v, positive, expected));
        return negative ? !any : any;
    }

    private static bool Number(double? actual, string op, string? expected)
    {
        if (Is(op, Operators.IsEmpty))
        {
            return actual is null;
        }
        if (Is(op, Operators.IsNotEmpty))
        {
            return actual is not null;
        }
        if (actual is not { } a)
        {
            return Is(op, Operators.NotEquals);
        }
        var e = ParseNumber(expected);
        return Compare(a.CompareTo(e), op);
    }

    private static bool VersionTest(string? actual, string op, string? expected)
    {
        if (Is(op, Operators.IsEmpty))
        {
            return string.IsNullOrWhiteSpace(actual);
        }
        if (Is(op, Operators.IsNotEmpty))
        {
            return !string.IsNullOrWhiteSpace(actual);
        }
        if (string.IsNullOrWhiteSpace(actual))
        {
            return Is(op, Operators.NotEquals);
        }
        return CompareVersion(actual, op, expected);
    }

    private static bool CompareVersion(string? actual, string op, string? expected) =>
        Compare(VersionComparer.Instance.Compare(actual, expected), op);

    private static bool Compare(int comparison, string op) => op switch
    {
        _ when Is(op, Operators.Is) => comparison == 0,
        _ when Is(op, Operators.NotEquals) => comparison != 0,
        _ when Is(op, Operators.LessThan) => comparison < 0,
        _ when Is(op, Operators.AtMost) => comparison <= 0,
        _ when Is(op, Operators.GreaterThan) => comparison > 0,
        _ when Is(op, Operators.AtLeast) => comparison >= 0,
        _ => throw new ArgumentException($"'{op}' can't be used with numbers or versions."),
    };

    private bool Date(DateTimeOffset? actual, string op, string? expected)
    {
        if (Is(op, Operators.IsEmpty))
        {
            return actual is null;
        }
        if (Is(op, Operators.IsNotEmpty))
        {
            return actual is not null;
        }
        if (Is(op, Operators.OlderThanDays))
        {
            // Never: as old as it gets.
            return actual is not { } t || t < _now.AddDays(-ParseNumber(expected));
        }
        if (actual is not { } a)
        {
            return false;
        }
        if (Is(op, Operators.WithinDays))
        {
            return a >= _now.AddDays(-ParseNumber(expected));
        }
        var date = ParseDate(expected);
        return op switch
        {
            _ when Is(op, Operators.Before) => a < date,
            _ when Is(op, Operators.After) => a >= date.AddDays(1),
            _ => throw new ArgumentException($"'{op}' can't be used with dates."),
        };
    }

    private static bool Bool(bool? actual, string op) => op switch
    {
        _ when Is(op, Operators.IsTrue) => actual == true,
        _ when Is(op, Operators.IsFalse) => actual == false,
        _ when Is(op, Operators.IsEmpty) => actual is null,
        _ => throw new ArgumentException($"'{op}' can't be used with yes/no fields."),
    };

    private Regex Pattern(string? pattern)
    {
        var p = string.IsNullOrWhiteSpace(pattern) ? "*" : pattern.Trim();
        if (!_patterns.TryGetValue(p, out var regex))
        {
            regex = Wildcard.ToRegex(p);
            _patterns[p] = regex;
        }
        return regex;
    }

    private static double? ToDouble(object? value) => value switch
    {
        null => null,
        int i => i,
        long l => l,
        double d => d,
        _ => null,
    };

    private static double ParseNumber(string? text) =>
        double.TryParse(text?.Trim().TrimEnd('%').Replace("GB", string.Empty, StringComparison.OrdinalIgnoreCase).Trim(),
            NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ||
        double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out v)
            ? v
            : throw new ArgumentException($"'{text}' isn't a number.");

    private static DateTimeOffset ParseDate(string? text) =>
        DateTimeOffset.TryParseExact(text?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var d) ||
        DateTimeOffset.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out d)
            ? d
            : throw new ArgumentException($"'{text}' isn't a date. Write it as 2025-01-31.");

    private static bool Is(string op, string name) => op.Equals(name, StringComparison.OrdinalIgnoreCase);
}
