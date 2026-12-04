namespace OpenDeploy.Core.Packages;

/// <summary>A step ready to run on a target, with nested packages flattened.</summary>
/// <param name="Index">Position in the flattened list, from 0.</param>
/// <param name="Step">The step as written in its package.</param>
/// <param name="PackageName">The package the step came from (differs from the top package for nested steps).</param>
/// <param name="FilesIndex">Which entry of <see cref="ExpandedPackage.FileSources"/> holds this step's files.</param>
/// <param name="Conditions">The step's own conditions plus any inherited from Nested steps and nested packages.</param>
public sealed record ExpandedStep(int Index, PackageStep Step, string PackageName, int FilesIndex, IReadOnlyList<Condition> Conditions);

public sealed record ExpandedPackage(StoredPackage Package, IReadOnlyList<ExpandedStep> Steps, IReadOnlyList<string> FileSources);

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
        Expand(package, [package.Name], [], steps, sources);
        return new ExpandedPackage(package, steps, sources);
    }

    private void Expand(StoredPackage package, List<string> chain, IReadOnlyList<Condition> inherited,
        List<ExpandedStep> steps, List<string> sources)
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
                Expand(child, [.. chain, child.Name], childConditions, steps, sources);
                continue;
            }
            steps.Add(new ExpandedStep(steps.Count, step, package.Name, filesIndex, inherited.Concat(step.Conditions).ToList()));
        }
    }
}
