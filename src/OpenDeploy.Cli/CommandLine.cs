namespace OpenDeploy.Cli;

/// <summary>
/// A small parser for "opendeploy area verb args --option value --flag".
/// Kept dependency-free on purpose; the GUI is the main way in.
/// </summary>
internal sealed class CommandLine
{
    private static readonly HashSet<string> FlagNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "force", "all", "no-version-check", "keep-files", "yes", "include-disabled", "ad-all", "server", "no-scan",
    };

    private readonly List<string> _positionals = [];
    private readonly Dictionary<string, string> _options = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _flags = new(StringComparer.OrdinalIgnoreCase);

    public CommandLine(IReadOnlyList<string> args)
    {
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            if (a.StartsWith("--", StringComparison.Ordinal) && a.Length > 2)
            {
                var name = a[2..];
                var eq = name.IndexOf('=', StringComparison.Ordinal);
                if (eq > 0)
                {
                    _options[name[..eq]] = name[(eq + 1)..];
                }
                else if (FlagNames.Contains(name))
                {
                    _flags.Add(name);
                }
                else if (i + 1 < args.Count)
                {
                    _options[name] = args[++i];
                }
                else
                {
                    throw new UsageException($"--{name} needs a value.");
                }
            }
            else
            {
                _positionals.Add(a);
            }
        }
    }

    public string? Positional(int index) => index < _positionals.Count ? _positionals[index] : null;

    public List<string> PositionalsFrom(int index) => _positionals.Skip(index).ToList();

    public string Required(int index, string what) =>
        Positional(index) ?? throw new UsageException($"Missing {what}.");

    public string? Option(string name) => _options.TryGetValue(name, out var v) ? v : null;

    public bool Flag(string name) => _flags.Contains(name);

    public string Choice(string name, string[] allowed, string fallback)
    {
        var value = Option(name);
        if (value is null)
        {
            return fallback;
        }
        return allowed.FirstOrDefault(a => a.Equals(value, StringComparison.OrdinalIgnoreCase))
            ?? throw new UsageException($"--{name} must be one of: {string.Join(", ", allowed)}.");
    }
}

internal sealed class UsageException(string message) : Exception(message);
