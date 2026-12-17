using System.Globalization;
using OpenDeploy.Client;
using OpenDeploy.Protocol;

namespace OpenDeploy.Cli;

/// <summary>Commands that go through the OpenDeploy Server service instead of deploying directly.</summary>
internal static class ServerCommands
{
    private static ServerClient Connect(CommandLine cl) => new(cl.Option("endpoint") ?? ServerClient.DefaultPipeName);

    public static async Task<int> Status(CommandLine cl, CancellationToken ct)
    {
        using var client = Connect(cl);
        var s = await client.GetStatusAsync(ct).ConfigureAwait(false);
        Output.Success($"OpenDeploy Server {s.Version} is running on {s.Computer}.");
        Console.WriteLine($"  Deploys as:  {s.Account}");
        Console.WriteLine($"  Data folder: {s.DataRoot}");
        Console.WriteLine($"  Running now: {s.RunningDeployments} deployment(s)");
        return 0;
    }

    public static async Task<int> Deploy(CommandLine cl, CancellationToken ct)
    {
        var group = cl.Option("folder") ?? cl.Option("group");
        var package = group is null ? cl.Required(1, "package name") : null;
        var names = new List<string>(OpenDeploy.Engine.TargetList.Build(cl.PositionalsFrom(group is null ? 2 : 1), cl.Option("file")));
        var ad = new DirectoryQueryDto(cl.Option("ad-ou"), cl.Option("ad-group"), cl.Option("ad-filter"), cl.Flag("include-disabled"), cl.Flag("ad-all"));
        var useAd = ad.SearchBase is not null || ad.Group is not null || ad.Filter is not null || ad.All;
        var collections = cl.Option("collection") is { } collection ? new[] { collection } : null;
        var query = new TargetQuery(names, useAd ? ad : null, collections);

        using var client = Connect(cl);
        var targets = await client.ResolveTargetsAsync(query, ct).ConfigureAwait(false);
        if (targets.Count == 0)
        {
            throw new UsageException("No computers selected.");
        }
        var status = await client.GetStatusAsync(ct).ConfigureAwait(false);
        Console.WriteLine($"Deploy {(group is null ? $"'{package}'" : $"the folder '{group}'")} to {targets.Count} computer(s) through the OpenDeploy Server, as {status.Account}.");
        if (!cl.Flag("yes"))
        {
            Console.Write("Continue? [y/N] ");
            if (!string.Equals(Console.ReadLine()?.Trim(), "y", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("Cancelled.");
                return 1;
            }
        }

        var started = await client.StartDeploymentAsync(new DeploymentRequest(package, new TargetQuery(targets),
            ParseInt(cl.Option("throttle")), ParseInt(cl.Option("timeout")), ParseInt(cl.Option("reboot-timeout")), cl.Flag("keep-files"), Group: group), ct).ConfigureAwait(false);
        Console.WriteLine($"Started deployment {started.Id[..8]}. Ctrl+C stops watching; the server carries on.");

        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        while (true)
        {
            DeploymentView view;
            try
            {
                view = await client.GetDeploymentAsync(started.Id, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Console.WriteLine($"Stopped watching. Follow it with: opendeploy history {started.Id[..8]}");
                return 0;
            }
            foreach (var t in view.Targets)
            {
                var line = $"{t.State}{(t.Detail is null ? string.Empty : "  " + t.Detail)}";
                if (t.State != "Queued" && (!seen.TryGetValue(t.Computer, out var last) || last != line))
                {
                    seen[t.Computer] = line;
                    var text = $"  [{DateTime.Now:HH:mm:ss}] {t.Computer,-24} {line}";
                    if (t.State == RunStatus.Success)
                    {
                        Output.Success(text);
                    }
                    else if (t.State is RunStatus.Failed or RunStatus.Offline or RunStatus.Cancelled)
                    {
                        Output.Error(text);
                    }
                    else
                    {
                        Console.WriteLine(text);
                    }
                }
            }
            if (view.Summary.State == DeploymentStates.Completed)
            {
                var s = view.Summary;
                Console.WriteLine();
                Console.WriteLine($"Finished: {s.Success} succeeded, {s.Warning} with warnings, {s.Skipped} skipped, {s.Failed} failed, {s.Offline} offline.");
                return s.Failed + s.Offline == 0 ? 0 : 1;
            }
            try
            {
                await Task.Delay(1000, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Console.WriteLine($"Stopped watching. Follow it with: opendeploy history {started.Id[..8]}");
                return 0;
            }
        }
    }

    private static int? ParseInt(string? text) =>
        text is null ? null : int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : throw new UsageException($"'{text}' isn't a whole number.");
}
