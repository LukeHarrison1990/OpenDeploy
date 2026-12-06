namespace OpenDeploy.Core.Packages;

/// <summary>A step ready to run on a target, with nested packages flattened.</summary>
/// <param name="Index">Position in the flattened list, from 0.</param>
/// <param name="Step">The step as written in its package.</param>
/// <param name="PackageName">The package the step came from (differs from the top package for nested steps).</param>
/// <param name="FilesIndex">Which entry of <see cref="ExpandedPackage.FileSources"/> holds this step's files.</param>
/// <param name="Conditions">The step's own conditions plus any inherited from Nested steps and nested packages.</param>
/// <param name="Unit">For a deployment of several packages, which one the step belongs to (from 0).</param>
/// <param name="File">For a step whose installer stays where it is: its name in the step's files folder.</param>
/// <param name="Source">For a file-copy step whose source stays where it is: what to copy from the step's files folder.</param>
public sealed record ExpandedStep(int Index, PackageStep Step, string PackageName, int FilesIndex, IReadOnlyList<Condition> Conditions, int Unit = 0,
    string? File = null, string? Source = null)
{
    /// <summary>The installer as the runner sees it.</summary>
    public string? JobFile => File ?? Step.File;

    public string? JobSource => Source ?? Step.Source;
}

/// <summary>Something copied to each computer as one of its files folders: a package's files, or a single file (or folder) that stays where it is.</summary>
/// <param name="SingleFile">Path is one file, copied on its own; otherwise it's a folder and everything in it is copied.</param>
public sealed record FileSource(string Path, bool SingleFile = false);

/// <param name="Package">The package, or for several packages a stand-in named after them (or their group).</param>
/// <param name="PackageNames">The packages deployed, in order: one name for a single package.</param>
/// <param name="ContinueAfterFailure">For several packages: when one fails, carry on with the next.</param>
public sealed record ExpandedPackage(
    StoredPackage Package,
    IReadOnlyList<ExpandedStep> Steps,
    IReadOnlyList<FileSource> FileSources,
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
        var sources = new List<FileSource>();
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
        var sources = new List<FileSource>();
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
        List<ExpandedStep> steps, List<FileSource> sources, int unit)
    {
        var filesIndex = sources.Count;
        sources.Add(new FileSource(package.FilesPath));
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
            var conditions = inherited.Concat(step.Conditions).ToList();
            if (step.Type == StepTypes.Install && PackageFilePaths.IsExternal(step.File))
            {
                // The installer stays where it is: copy just it (or its folder) to the computer.
                var source = step.IncludeFolder
                    ? new FileSource(System.IO.Path.GetDirectoryName(step.File!)!)
                    : new FileSource(step.File!, SingleFile: true);
                steps.Add(new ExpandedStep(steps.Count, step, package.Name, SourceIndex(sources, source), conditions, unit,
                    File: System.IO.Path.GetFileName(step.File)));
                continue;
            }
            if (step.Type == StepTypes.FileCopy && PackageFilePaths.IsExternal(step.Source))
            {
                // A folder's contents, or one file, from where it is.
                var folder = Directory.Exists(step.Source);
                var source = folder ? new FileSource(step.Source!) : new FileSource(step.Source!, SingleFile: true);
                steps.Add(new ExpandedStep(steps.Count, step, package.Name, SourceIndex(sources, source), conditions, unit,
                    Source: folder ? "*" : System.IO.Path.GetFileName(step.Source)));
                continue;
            }
            steps.Add(new ExpandedStep(steps.Count, step, package.Name, filesIndex, conditions, unit));
        }
    }

    /// <summary>The same outside file used twice is copied once.</summary>
    private static int SourceIndex(List<FileSource> sources, FileSource source)
    {
        var i = sources.FindIndex(s => s.SingleFile == source.SingleFile && s.Path.Equals(source.Path, StringComparison.OrdinalIgnoreCase));
        if (i >= 0)
        {
            return i;
        }
        sources.Add(source);
        return sources.Count - 1;
    }
}
