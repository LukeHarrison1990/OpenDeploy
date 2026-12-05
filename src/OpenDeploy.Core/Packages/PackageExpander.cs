namespace OpenDeploy.Core.Packages;

/// <summary>A step ready to run on a target, with nested packages flattened.</summary>
/// <param name="Index">Position in the flattened list, from 0.</param>
/// <param name="Step">The step as written in its package.</param>
/// <param name="PackageName">The package the step came from (differs from the top package for nested steps).</param>
/// <param name="FilesIndex">Which entry of <see cref="ExpandedPackage.FileSources"/> holds this step's files.</param>
/// <param name="Conditions">The step's own conditions plus any inherited from Nested steps and nested packages.</param>
/// <param name="Unit">For a deployment of several packages, which one the step belongs to (from 0).</param>
public sealed record ExpandedStep(int Index, PackageStep Step, string PackageName, int FilesIndex, IReadOnlyList<Condition> Conditions, int Unit = 0);

/// <param name="Package">The package, or for several packages a stand-in named after them (or their group).</param>
/// <param name="PackageNames">The packages deployed, in order: one name for a single package.</param>
/// <param name="ContinueAfterFailure">For several packages: when one fails, carry on with the next.</param>
public sealed record ExpandedPackage(
    StoredPackage Package,
    IReadOnlyList<ExpandedStep> Steps,
    IReadOnlyList<string> FileSources,
    IReadOnlyList<string> PackageNames,
    bool ContinueAfterFailure = false);

/// <summary>
/// Flattens a package and the packages it nests into one ordered list of
/// steps. A nested package's own conditions, and those on the Nested step,
/// apply to each of its steps. Disabled steps are left out.
/// </summary>
public sealed class PackageExpander(PackageRepository repository)
{
    public ExpandedPackage Expand(StoredPackage package)
    {
        var steps = new List<ExpandedStep>();
        var sources = new List<string>();
        Expand(package, [package.Name], [], steps, sources, 0);
        return new ExpandedPackage(package, steps, sources, [package.Name]);
    }

    /// <summary>
    /// Several packages run one after another on each computer, as one deployment. Each keeps
    /// its own conditions (a package whose conditions aren't met is skipped, and the next runs).
    /// </summary>
    /// <param name="name">What the deployment is called, e.g. a group's name. Default: the package names joined.</param>
    public ExpandedPackage ExpandMany(IReadOnlyList<StoredPackage> packages, string? name = null, bool continueAfterFailure = true)
    {
        ArgumentNullException.ThrowIfNull(packages);
        if (packages.Count == 1 && name is null)
        {
            return Expand(packages[0]);
        }
        if (packages.Count == 0)
        {
            throw new ArgumentException("Choose at least one package.", nameof(packages));
        }
        var steps = new List<ExpandedStep>();
        var sources = new List<string>();
        for (var unit = 0; unit < packages.Count; unit++)
        {
            var p = packages[unit];
            Expand(p, [p.Name], p.Definition.Conditions, steps, sources, unit);
        }
        var stand = new PackageDefinition
        {
            Name = name ?? DisplayName([.. packages.Select(p => p.Name)]),
            Options = new PackageOptions
            {
                // Time for the whole set on one computer, and per step the most generous of them.
                TimeoutMinutes = packages.Sum(p => p.Definition.Options.TimeoutMinutes ?? 120),
                StepTimeoutMinutes = packages.Max(p => p.Definition.Options.StepTimeoutMinutes ?? 60),
            },
        };
        return new ExpandedPackage(new StoredPackage(string.Empty, stand), steps, sources, [.. packages.Select(p => p.Name)], continueAfterFailure);
    }

    /// <summary>"7-Zip", "7-Zip + Google Chrome", "7-Zip + Google Chrome + 2 more".</summary>
    public static string DisplayName(IReadOnlyList<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        return names.Count <= 2
            ? string.Join(" + ", names)
            : $"{names[0]} + {names[1]} + {names.Count - 2} more";
    }

    private void Expand(StoredPackage package, List<string> chain, IReadOnlyList<Condition> inherited,
        List<ExpandedStep> steps, List<string> sources, int unit)
    {
        var filesIndex = sources.Count;
        sources.Add(package.FilesPath);
        foreach (var step in package.Definition.Steps.Where(s => s.Enabled))
        {
            if (step.Type == StepTypes.Nested)
            {
                var child = repository.Get(step.Package ?? string.Empty);
                if (chain.Contains(child.Name, StringComparer.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException($"Nested packages loop back on themselves ({string.Join(" -> ", chain.Append(child.Name))}).");
                }
                var childConditions = inherited.Concat(step.Conditions).Concat(child.Definition.Conditions).ToList();
                Expand(child, [.. chain, child.Name], childConditions, steps, sources, unit);
                continue;
            }
            steps.Add(new ExpandedStep(steps.Count, step, package.Name, filesIndex, inherited.Concat(step.Conditions).ToList(), unit));
        }
    }
}
