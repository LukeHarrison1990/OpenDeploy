namespace OpenDeploy.Core.Packages;

/// <summary>
/// Finds mistakes that would stop a package deploying. An empty result means
/// the package is valid. Nested packages are checked too, and loops are caught.
/// </summary>
public sealed class PackageValidator(PackageRepository repository)
{
    public IReadOnlyList<string> Validate(StoredPackage package) => Validate(package, []);

    private List<string> Validate(StoredPackage package, IReadOnlyList<string> chain)
    {
        var issues = new List<string>();
        var p = package.Definition;
        var label = $"[{package.Name}]";

        if (p.Steps.Count == 0)
        {
            issues.Add($"{label} has no steps.");
        }
        CheckConditions(p.Conditions, $"{label} package conditions", issues);

        for (var i = 0; i < p.Steps.Count; i++)
        {
            var s = p.Steps[i];
            var where = $"{label} step {i + 1} ({(string.IsNullOrEmpty(s.Name) ? s.Type : s.Name)})";
            if (StepTypes.Normalize(s.Type) is null)
            {
                issues.Add($"{where}: unknown step type '{s.Type}'. Valid types: {string.Join(", ", StepTypes.All)}.");
                continue;
            }
            switch (s.Type)
            {
                case StepTypes.Install:
                    if (string.IsNullOrWhiteSpace(s.File))
                    {
                        issues.Add($"{where}: an Install step needs a File.");
                    }
                    else if (PackageFilePaths.IsExternal(s.File))
                    {
                        if (!File.Exists(s.File))
                        {
                            issues.Add($"{where}: can't find {s.File}. Check it exists and that the OpenDeploy Server's account can read it.");
                        }
                    }
                    else if (!File.Exists(Path.Combine(package.FilesPath, s.File.Replace('\\', Path.DirectorySeparatorChar))))
                    {
                        issues.Add($"{where}: the file '{s.File}' isn't in the package's files folder.");
                    }
                    break;
                case StepTypes.FileCopy when PackageFilePaths.IsExternal(s.Source) && !File.Exists(s.Source) && !Directory.Exists(s.Source):
                    issues.Add($"{where}: can't find {s.Source}. Check it exists and that the OpenDeploy Server's account can read it.");
                    break;
                case StepTypes.Command when string.IsNullOrWhiteSpace(s.Command):
                    issues.Add($"{where}: a Command step needs a Command.");
                    break;
                case StepTypes.PowerShell when string.IsNullOrWhiteSpace(s.Script):
                    issues.Add($"{where}: a PowerShell step needs a Script.");
                    break;
                case StepTypes.FileCopy when string.IsNullOrWhiteSpace(s.Source) || string.IsNullOrWhiteSpace(s.Destination):
                    issues.Add($"{where}: a FileCopy step needs a Source and a Destination.");
                    break;
                case StepTypes.Uninstall when s.Application.Count == 0:
                    issues.Add($"{where}: an Uninstall step needs an Application (the name in Programs and Features; wildcards allowed).");
                    break;
                case StepTypes.Message when string.IsNullOrWhiteSpace(s.Text):
                    issues.Add($"{where}: a Message step needs Text.");
                    break;
                case StepTypes.Nested:
                    CheckNested(s, where, package, chain, issues);
                    break;
            }
            CheckConditions(s.Conditions, where, issues);
        }
        return issues;
    }

    private void CheckNested(PackageStep s, string where, StoredPackage parent, IReadOnlyList<string> chain, List<string> issues)
    {
        if (string.IsNullOrWhiteSpace(s.Package))
        {
            issues.Add($"{where}: a Nested step needs a Package.");
            return;
        }
        var child = repository.Find(s.Package);
        if (child is null)
        {
            issues.Add($"{where}: the package '{s.Package}' doesn't exist.");
            return;
        }
        var newChain = chain.Append(parent.Name).ToList();
        if (newChain.Contains(child.Name, StringComparer.OrdinalIgnoreCase))
        {
            issues.Add($"{where}: nested packages loop back on themselves ({string.Join(" -> ", newChain.Append(child.Name))}).");
            return;
        }
        issues.AddRange(Validate(child, newChain));
    }

    private static readonly string[] VersionStates = ["OlderThan", "NotInstalledOrOlder", "AtLeast", "VersionLessThan", "VersionAtLeast"];

    private static void CheckConditions(IEnumerable<Condition> conditions, string where, List<string> issues)
    {
        foreach (var c in conditions)
        {
            if (ConditionTypes.Normalize(c.Type) is null)
            {
                issues.Add($"{where}: unknown condition type '{c.Type}'. Valid types: {string.Join(", ", ConditionTypes.All)}.");
                continue;
            }
            var missing = c.Type switch
            {
                ConditionTypes.Architecture when c.Value.Count == 0 => "Value",
                ConditionTypes.File when string.IsNullOrWhiteSpace(c.Path) => "Path",
                ConditionTypes.Registry when string.IsNullOrWhiteSpace(c.Path) => "Path",
                ConditionTypes.Application when c.Name.Count == 0 => "Name",
                ConditionTypes.PowerShell when string.IsNullOrWhiteSpace(c.Script) => "Script",
                _ => null,
            };
            if (missing is not null)
            {
                issues.Add($"{where}: the {c.Type} condition needs '{missing}'.");
            }
            foreach (var r in c.Release.Where(r => OpenDeploy.Protocol.WindowsReleases.Find(r) is null))
            {
                issues.Add($"{where}: unknown Windows release '{r}'. Valid releases: {string.Join(", ", OpenDeploy.Protocol.WindowsReleases.All.Select(x => x.Name))}.");
            }
            if (c.Type is ConditionTypes.Application or ConditionTypes.File &&
                VersionStates.Contains(c.State, StringComparer.OrdinalIgnoreCase) &&
                string.IsNullOrWhiteSpace(c.Version))
            {
                issues.Add($"{where}: the {c.Type} condition with State {c.State} needs a 'Version'.");
            }
        }
    }
}
