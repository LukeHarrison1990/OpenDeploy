using System.Globalization;
using OpenDeploy.Core.Common;
using OpenDeploy.Core.Packages;
using OpenDeploy.Engine;
using OpenDeploy.Protocol;

namespace OpenDeploy.Cli;

internal static class DeployCommands
{
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static async Task<int> Deploy(OpenDeployPaths paths, CommandLine cl, CancellationToken ct)
    {
        var repo = new PackageRepository(paths);
        var groupName = cl.Option("folder") ?? cl.Option("group");
        var folders = new GroupRepository(paths.Groups);
        var group = groupName is null ? null : folders.Get(groupName);
        var packages = group is null ? [repo.Get(cl.Required(1, "package name"))] : folders.PackagesIn(group.Name).Select(repo.Get).ToList();
        if (packages.Count == 0)
        {
            throw new UsageException($"The folder '{group!.Name}' has no packages in it.");
        }
        var targets = ResolveTargets(cl, group is null ? 2 : 1);
        if (targets.Count == 0)
        {
            throw new UsageException("Give the computers to deploy to, e.g. opendeploy deploy \"7-Zip\" PC01 PC02, --file computers.txt, or --ad-ou/--ad-group/--ad-filter.");
        }

        var validator = new PackageValidator(repo);
        foreach (var package in packages)
        {
            var issues = validator.Validate(package);
            if (issues.Count > 0)
            {
                Output.Error($"'{package.Name}' can't be deployed until these are fixed:");
                foreach (var issue in issues)
                {
                    Console.Error.WriteLine($"  - {issue}");
                }
                return 1;
            }
        }
        var expanded = new PackageExpander(repo).ExpandMany(packages, group?.Name, group?.ContinueAfterFailure ?? false);

        var runners = RunnerFiles.Find(AppContext.BaseDirectory)
            ?? throw new InvalidOperationException(
                $"The runner (runners\\win-x64\\{JobFiles.Runner}) wasn't found next to opendeploy.exe. Build everything with .\\build.ps1, " +
                "or download opendeploy from the latest build on GitHub (Actions > CI > Artifacts).");

        var options = new DeploymentOptions
        {
            ThrottleLimit = Int(cl, "throttle", 8, 1, 128),
            TimeoutMinutes = Int(cl, "timeout", 0, 0, 24 * 60),
            RebootTimeoutMinutes = Int(cl, "reboot-timeout", 20, 1, 240),
            KeepRemoteFiles = cl.Flag("keep-files"),
        };

        var preview = string.Join(", ", targets.Take(8)) + (targets.Count > 8 ? $" and {targets.Count - 8} more" : string.Empty);
        var what = group is null
            ? $"'{packages[0].Name}' {packages[0].Definition.Version}"
            : $"the folder '{group.Name}' ({string.Join(", ", packages.Select(p => p.Name))})";
        Console.WriteLine($"Deploy {what} to {targets.Count} computer(s): {preview}");
        Console.WriteLine($"Running as {Environment.UserDomainName}\\{Environment.UserName}, {options.ThrottleLimit} at a time.");
        if (!cl.Flag("yes"))
        {
            Console.Write("Continue? [y/N] ");
            var answer = Console.ReadLine();
            if (!string.Equals(answer?.Trim(), "y", StringComparison.OrdinalIgnoreCase) && !string.Equals(answer?.Trim(), "yes", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("Cancelled.");
                return 1;
            }
        }

        var engine = new DeploymentEngine(name => new WindowsRemoteHost(name), runners);
        var progress = new Progress<TargetUpdate>(Print);
        var record = await engine.DeployAsync(expanded, targets, options, progress, ct).ConfigureAwait(false);

        paths.EnsureCreated();
        new HistoryStore(paths).Save(record);
        Console.WriteLine();
        Console.WriteLine($"Finished: {record.Success} succeeded, {record.Warning} with warnings, {record.Skipped} skipped, {record.Failed} failed, {record.Offline} offline.");
        Console.WriteLine($"Details: opendeploy history {record.Id[..8]}");
        return record.Failed + record.Offline == 0 ? 0 : 1;
    }

    /// <summary>Computers from the command line, a file and Active Directory, combined.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static IReadOnlyList<string> ResolveTargets(CommandLine cl, int firstPositional)
    {
        var names = new List<string>(TargetList.Build(cl.PositionalsFrom(firstPositional), cl.Option("file")));
        var query = new DirectoryQuery
        {
            SearchBase = cl.Option("ad-ou"),
            Group = cl.Option("ad-group"),
            Filter = cl.Option("ad-filter"),
            IncludeDisabled = cl.Flag("include-disabled"),
        };
        if (!query.IsEmpty || cl.Flag("ad-all"))
        {
            names.AddRange(new ActiveDirectoryLookup().FindComputers(query));
        }
        return TargetList.Build(names);
    }

    /// <summary>opendeploy targets ...: shows which computers a set of options selects.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static int Targets(CommandLine cl)
    {
        var targets = ResolveTargets(cl, 1);
        foreach (var t in targets)
        {
            Console.WriteLine(t);
        }
        Console.Error.WriteLine($"{targets.Count} computer(s).");
        return 0;
    }

    private static readonly Lock PrintLock = new();

    private static void Print(TargetUpdate u)
    {
        if (u.State == "Queued")
        {
            return;
        }
        var text = $"  [{DateTime.Now:HH:mm:ss}] {u.Computer,-24} {u.State}{(u.Detail is null ? string.Empty : "  " + u.Detail)}";
        lock (PrintLock)
        {
            switch (u.State)
            {
                case RunStatus.Success:
                    Output.Success(text);
                    break;
                case RunStatus.Failed or RunStatus.Offline or RunStatus.Cancelled:
                    Output.Error(text);
                    break;
                case RunStatus.Warning or RunStatus.Skipped:
                    Output.Warning(text);
                    break;
                default:
                    Console.WriteLine(text);
                    break;
            }
        }
    }

    public static int History(OpenDeployPaths paths, CommandLine cl)
    {
        var store = new HistoryStore(paths);
        var id = cl.Positional(1);
        if (id is null)
        {
            var rows = store.List(Int(cl, "last", 20, 1, 1000)).Select(r => new[]
            {
                r.Id[..8], r.Started.LocalDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), r.Package, r.PackageVersion ?? string.Empty,
                Num(r.Targets), Num(r.Success), Num(r.Failed), Num(r.Offline),
            }).ToList();
            if (rows.Count == 0)
            {
                Console.WriteLine("No deployments yet.");
                return 0;
            }
            Output.Table(["ID", "Started", "Package", "Version", "Computers", "OK", "Failed", "Offline"], rows);
            return 0;
        }

        var record = store.Find(id) ?? throw new InvalidOperationException($"No deployment with ID '{id}'.");
        var computer = cl.Positional(2);
        if (computer is null)
        {
            Console.WriteLine($"{record.Package} {record.PackageVersion}, started {record.Started.LocalDateTime:yyyy-MM-dd HH:mm} by {record.RunBy}");
            Output.Table(["Computer", "Status", "Restart?", "Seconds", "Detail"], record.Results.Select(r => new[]
            {
                r.Computer, r.Status, r.RebootRequired ? "Yes" : string.Empty, Num((int)r.DurationSeconds), r.Message ?? string.Empty,
            }));
            Console.WriteLine();
            Console.WriteLine($"Steps on one computer: opendeploy history {record.Id[..8]} <computer>");
            return 0;
        }

        var target = record.Results.FirstOrDefault(r => r.Computer.Equals(computer, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"{computer} wasn't part of deployment {record.Id[..8]}.");
        Console.WriteLine($"{target.Computer}: {target.Status}{(target.Message is null ? string.Empty : " - " + target.Message)}");
        foreach (var s in target.Steps)
        {
            Console.WriteLine();
            Console.WriteLine($"Step {s.Index + 1}: {s.Name} [{s.Type}] {s.Status}{(s.ExitCode is null ? string.Empty : $", exit code {s.ExitCode}")}, {s.DurationSeconds}s");
            if (!string.IsNullOrWhiteSpace(s.Message))
            {
                Console.WriteLine($"  {s.Message}");
            }
            if (!string.IsNullOrWhiteSpace(s.Output))
            {
                foreach (var line in s.Output.Split('\n'))
                {
                    Console.WriteLine($"  | {line.TrimEnd('\r')}");
                }
            }
        }
        return 0;
    }

    private static string Num(int n) => n.ToString(CultureInfo.InvariantCulture);

    private static int Int(CommandLine cl, string name, int fallback, int min, int max)
    {
        var text = cl.Option(name);
        if (text is null)
        {
            return fallback;
        }
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= min && n <= max
            ? n
            : throw new UsageException($"--{name} must be a whole number from {min} to {max}.");
    }
}
