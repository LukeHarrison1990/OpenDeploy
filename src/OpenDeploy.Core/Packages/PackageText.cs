using System.Globalization;

namespace OpenDeploy.Core.Packages;

/// <summary>One-line, plain-English descriptions of steps and conditions, for lists and previews.</summary>
public static class PackageText
{
    /// <summary>What a step does, e.g. "setup.msi /qn" or "Remove Java 8 Update*".</summary>
    public static string Step(PackageStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        return (StepTypes.Normalize(step.Type) ?? step.Type) switch
        {
            StepTypes.Install => $"{Or(step.File, "(no file chosen)")} {step.Parameters}".Trim(),
            StepTypes.Command => FirstLine(step.Command),
            StepTypes.PowerShell => FirstLine(step.Script),
            StepTypes.FileCopy => $"{Or(step.Source, "?")} → {Or(step.Destination, "?")}",
            StepTypes.Uninstall => "Remove " + (step.Application.Count > 0 ? string.Join(", ", step.Application) : "?"),
            StepTypes.Reboot => "Restart, then carry on",
            StepTypes.Sleep => string.Create(CultureInfo.InvariantCulture, $"Wait {step.Seconds ?? 10} seconds"),
            StepTypes.Message => FirstLine(step.Text),
            StepTypes.Nested => $"Run the package '{Or(step.Package, "?")}'",
            _ => string.Empty,
        };
    }

    /// <summary>When a condition lets things run, e.g. "'7-Zip*' is missing or older than 24.09".</summary>
    public static string Condition(Condition condition)
    {
        ArgumentNullException.ThrowIfNull(condition);
        var c = condition;
        var v = c.Version ?? string.Empty;
        var text = (ConditionTypes.Normalize(c.Type) ?? c.Type) switch
        {
            ConditionTypes.Architecture => "Architecture is " + (c.Value.Count > 0 ? string.Join(" or ", c.Value) : "?"),
            ConditionTypes.OS => "Windows: " + string.Join(", ", OsParts(c)),
            ConditionTypes.LoggedOnUser => string.Equals(c.State, "LoggedOn", StringComparison.OrdinalIgnoreCase)
                ? "Someone is logged on"
                : "Nobody is logged on",
            ConditionTypes.Application => $"'{(c.Name.Count > 0 ? c.Name[0] : "?")}'{(c.Name.Count > 1 ? $" (+{c.Name.Count - 1})" : string.Empty)} " +
                (c.State?.ToUpperInvariant() switch
                {
                    "NOTINSTALLED" => "is not installed",
                    "OLDERTHAN" => $"is older than {v}",
                    "NOTINSTALLEDOROLDER" => $"is missing or older than {v}",
                    "ATLEAST" => $"is at least {v}",
                    _ => "is installed",
                }),
            ConditionTypes.File => $"File {Or(c.Path, "?")} {Words(c.State ?? "Exists")} {v}".Trim(),
            ConditionTypes.Registry => $"Registry {Or(c.Path, "?")}{(string.IsNullOrEmpty(c.ValueName) ? string.Empty : "\\" + c.ValueName)} " +
                $"{Words(c.State ?? "Exists")} {c.CompareValue}".Trim(),
            ConditionTypes.PowerShell => "PowerShell: " + FirstLine(c.Script),
            _ => c.Type,
        };
        return c.Managed ? text + "   (from the library)" : text;
    }

    private static IEnumerable<string> OsParts(Condition c)
    {
        var any = false;
        if (c.Release.Count > 0)
        {
            any = true;
            yield return string.Join(" or ", c.Release.Select(r => OpenDeploy.Protocol.WindowsReleases.Find(r)?.Label ?? r));
        }
        if (c.ProductType.Count > 0)
        {
            any = true;
            yield return string.Join(" or ", c.ProductType);
        }
        if (!string.IsNullOrEmpty(c.MinVersion))
        {
            any = true;
            yield return $"version {c.MinVersion} or later";
        }
        if (!string.IsNullOrEmpty(c.MaxVersion))
        {
            any = true;
            yield return $"version {c.MaxVersion} or earlier";
        }
        if (!string.IsNullOrEmpty(c.NameLike))
        {
            any = true;
            yield return $"name like {c.NameLike}";
        }
        if (!any)
        {
            yield return "any";
        }
    }

    /// <summary>"VersionLessThan" → "version less than".</summary>
    private static string Words(string pascal)
    {
        var chars = new List<char>(pascal.Length + 8);
        for (var i = 0; i < pascal.Length; i++)
        {
            if (i > 0 && char.IsUpper(pascal[i]))
            {
                chars.Add(' ');
            }
            chars.Add(char.ToLowerInvariant(pascal[i]));
        }
        return new string([.. chars]);
    }

    private static string Or(string? value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value;

    private static string FirstLine(string? text)
    {
        var lines = (text ?? string.Empty).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        return lines.Count switch
        {
            0 => string.Empty,
            1 => lines[0],
            _ => $"{lines[0]}  (+{lines.Count - 1} more line{(lines.Count > 2 ? "s" : string.Empty)})",
        };
    }
}
