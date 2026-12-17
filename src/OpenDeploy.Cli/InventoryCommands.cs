using System.Globalization;
using OpenDeploy.Client;
using OpenDeploy.Core.Common;
using OpenDeploy.Protocol;

namespace OpenDeploy.Cli;

/// <summary>The inventory, through the OpenDeploy Server (which keeps it and does the scanning).</summary>
internal static class InventoryCommands
{
    private static ServerClient Connect(CommandLine cl) => new(cl.Option("endpoint") ?? ServerClient.DefaultPipeName);

    public static async Task<int> Run(string? verb, CommandLine cl, CancellationToken ct)
    {
        using var client = Connect(cl);
        switch (verb)
        {
            case null or "list" or "computers":
                return await List(client, cl.Option("collection"), ct).ConfigureAwait(false);
            case "show":
                return await Show(client, cl.Required(2, "computer name"), ct).ConfigureAwait(false);
            case "add":
                return await Add(client, cl, ct).ConfigureAwait(false);
            case "remove":
                return await Remove(client, cl, ct).ConfigureAwait(false);
            case "scan":
                return await Scan(client, cl, ct).ConfigureAwait(false);
            case "wake":
                return await Wake(client, cl, ct).ConfigureAwait(false);
            case "collections":
                return await Collections(client, ct).ConfigureAwait(false);
            case "software":
                return await Software(client, string.Join(' ', cl.PositionalsFrom(2)), ct).ConfigureAwait(false);
            case "updates":
                return await Updates(client, ct).ConfigureAwait(false);
            case "changes":
                return await Changes(client, cl.Positional(2), cl.Option("days"), ct).ConfigureAwait(false);
            case "sync":
                return await Sync(client, ct).ConfigureAwait(false);
            case "status":
                return await Status(client, ct).ConfigureAwait(false);
            default:
                throw new UsageException($"Unknown command 'inventory {verb}'.");
        }
    }

    private static async Task<int> List(ServerClient client, string? collection, CancellationToken ct)
    {
        var computers = await client.GetComputersAsync(collection, ct).ConfigureAwait(false);
        if (computers.Count == 0)
        {
            Console.WriteLine(collection is null
                ? "The inventory is empty. Add computers with: opendeploy inventory add <computer>... (or --file, --ad-ou, --ad-group)"
                : $"No computers in '{collection}'.");
            return 0;
        }
        Output.Table(["Computer", "Online", "Windows", "Model", "User", "Last scan"],
            computers.Select(c => new[]
            {
                c.Name,
                c.Online switch { true => "yes", false => "no", _ => "?" },
                Windows(c.Facts),
                c.Facts?.Model ?? string.Empty,
                c.Facts?.LoggedOnUser ?? string.Empty,
                Scan(c),
            }));
        Console.WriteLine($"{computers.Count} computer(s).");
        return 0;
    }

    private static string Windows(ComputerFacts? f) =>
        f is null ? string.Empty : $"{f.OsName} {f.OsRelease}".Trim();

    private static string Scan(ComputerView c) => c.Activity switch
    {
        { } a => a,
        _ when c.LastScan is { } t => When(t) + (c.ScanStatus is "Partial" ? " (partly)" : c.ScanStatus is "Failed" or "Offline" ? $" (last try: {c.ScanStatus.ToLowerInvariant()})" : string.Empty),
        _ when c.ScanStatus is { } s => $"never ({s.ToLowerInvariant()})",
        _ => "never",
    };

    private static string When(DateTimeOffset t) => t.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture);

    private static string Gb(long? bytes) => bytes is { } b ? string.Create(CultureInfo.CurrentCulture, $"{b / (1024.0 * 1024 * 1024):0.#} GB") : "?";

    private static async Task<int> Show(ServerClient client, string name, CancellationToken ct)
    {
        var d = await client.GetComputerAsync(name, ct).ConfigureAwait(false);
        var c = d.Computer;
        var f = c.Facts;
        Console.WriteLine(c.Name);
        void Line(string label, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                Console.WriteLine($"  {label,-16}{value}");
            }
        }
        Line("Online", c.Online switch { true => "yes", false => "no", _ => "not checked yet" });
        Line("Last scan", Scan(c));
        Line("Scan problems", c.ScanMessage?.ReplaceLineEndings("; "));
        Line("Windows", f is null ? null : $"{f.OsName} {f.OsRelease} ({f.OsVersion})");
        Line("Hardware", f is null ? null : $"{f.Manufacturer} {f.Model} ({f.Chassis})".Replace(" ()", string.Empty, StringComparison.Ordinal));
        Line("Serial number", f?.SerialNumber);
        Line("Processor", f?.Processor);
        Line("Memory", f?.MemoryBytes is null ? null : Gb(f.MemoryBytes));
        Line("Windows drive", f?.SystemDrive is null ? null : $"{f.SystemDrive} {Gb(f.SystemDriveFree)} free of {Gb(f.SystemDriveSize)}, BitLocker {f.SystemDriveBitLocker ?? "unknown"}");
        Line("IP address", f is null ? null : string.Join(", ", f.IpAddresses));
        Line("MAC address", f is null ? null : string.Join(", ", f.MacAddresses));
        Line("Domain", f?.Domain);
        Line("Signed in", f?.LoggedOnUser);
        Line("Last started", f?.LastBoot is { } b ? When(b) : null);
        Line("Notes", c.Notes);
        if (d.Report is { } r)
        {
            Console.WriteLine();
            Console.WriteLine($"  {r.Software.Count} program(s), {r.Hotfixes.Count} Windows update(s), {r.Services.Count} service(s).");
        }
        if (d.Collections.Count > 0)
        {
            Console.WriteLine($"  In: {string.Join(", ", d.Collections)}");
        }
        if (d.Changes.Count > 0)
        {
            Console.WriteLine();
            Console.WriteLine("  Recent changes:");
            foreach (var ch in d.Changes.Take(15))
            {
                Console.WriteLine($"    {When(ch.Time)}  {ch.Kind}: {ch.Item}{(ch.Detail is null ? string.Empty : $" ({ch.Detail})")}");
            }
        }
        return 0;
    }

    private static async Task<int> Add(ServerClient client, CommandLine cl, CancellationToken ct)
    {
        var names = new List<string>(OpenDeploy.Engine.TargetList.Build(cl.PositionalsFrom(2), cl.Option("file")));
        var ad = new DirectoryQueryDto(cl.Option("ad-ou"), cl.Option("ad-group"), cl.Option("ad-filter"), cl.Flag("include-disabled"), cl.Flag("ad-all"));
        if (ad.SearchBase is not null || ad.Group is not null || ad.Filter is not null || ad.All)
        {
            names.AddRange(await client.ResolveTargetsAsync(new TargetQuery(ActiveDirectory: ad), ct).ConfigureAwait(false));
        }
        if (names.Count == 0)
        {
            throw new UsageException("Name the computers to add, or use --file or an --ad-* option.");
        }
        var result = await client.AddComputersAsync(new AddComputersRequest(names, !cl.Flag("no-scan")), ct).ConfigureAwait(false);
        Output.Success($"Added {result.Added.Count} computer(s){(cl.Flag("no-scan") || result.Added.Count == 0 ? "." : "; they're being scanned now.")}");
        if (result.AlreadyThere.Count > 0)
        {
            Console.WriteLine($"Already in the inventory: {string.Join(", ", result.AlreadyThere)}");
        }
        return 0;
    }

    private static async Task<int> Remove(ServerClient client, CommandLine cl, CancellationToken ct)
    {
        var names = cl.PositionalsFrom(2);
        if (names.Count == 0)
        {
            throw new UsageException("Name the computers to remove.");
        }
        if (!cl.Flag("yes"))
        {
            Console.Write($"Remove {names.Count} computer(s) and what's known about them from the inventory? [y/N] ");
            if (!string.Equals(Console.ReadLine()?.Trim(), "y", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("Cancelled.");
                return 1;
            }
        }
        await client.RemoveComputersAsync(names, ct).ConfigureAwait(false);
        Output.Success("Removed.");
        return 0;
    }

    private static async Task<IReadOnlyList<string>> Targets(ServerClient client, CommandLine cl, CancellationToken ct)
    {
        if (cl.Flag("all"))
        {
            return [.. (await client.GetComputersAsync(null, ct).ConfigureAwait(false)).Select(c => c.Name)];
        }
        if (cl.Option("collection") is { } collection)
        {
            return await client.GetCollectionMembersAsync(collection, ct).ConfigureAwait(false);
        }
        var names = cl.PositionalsFrom(2);
        return names.Count > 0 ? names : throw new UsageException("Name the computers, or use --collection <name> or --all.");
    }

    private static async Task<int> Scan(ServerClient client, CommandLine cl, CancellationToken ct)
    {
        var targets = await Targets(client, cl, ct).ConfigureAwait(false);
        var queued = await client.ScanAsync(targets, ct).ConfigureAwait(false);
        Output.Success($"Queued {queued.Queued} scan(s). The server scans a few at a time; 'opendeploy inventory list' shows progress.");
        if (queued.Unknown.Count > 0)
        {
            Output.Warning($"Not in the inventory (add them first): {string.Join(", ", queued.Unknown)}");
        }
        return 0;
    }

    private static async Task<int> Wake(ServerClient client, CommandLine cl, CancellationToken ct)
    {
        var targets = await Targets(client, cl, ct).ConfigureAwait(false);
        var result = await client.WakeAsync(targets, ct).ConfigureAwait(false);
        Output.Success($"Sent Wake-on-LAN to {result.Sent.Count} computer(s).");
        if (result.NoAddress.Count > 0)
        {
            Output.Warning($"No network card known yet (scan them once while they're on): {string.Join(", ", result.NoAddress)}");
        }
        return 0;
    }

    private static async Task<int> Collections(ServerClient client, CancellationToken ct)
    {
        var all = await client.GetCollectionsAsync(ct).ConfigureAwait(false);
        var byParent = all.ToLookup(c => c.Definition.Parent ?? string.Empty, StringComparer.OrdinalIgnoreCase);
        void Print(string parent, int depth)
        {
            foreach (var c in byParent[parent].OrderBy(c => c.Definition.Kind == CollectionKinds.Folder ? 1 : 0).ThenBy(c => c.Definition.Name, StringComparer.OrdinalIgnoreCase))
            {
                var count = c.Problem is { } p ? $"problem: {p}" : c.Definition.Kind == CollectionKinds.Folder ? $"{c.Count} in all" : c.Count.ToString(CultureInfo.CurrentCulture);
                Console.WriteLine($"{new string(' ', depth * 2)}{c.Definition.Name}  ({count})");
                Print(c.Definition.Id, depth + 1);
            }
        }
        Print(string.Empty, 0);
        return 0;
    }

    private static async Task<int> Software(ServerClient client, string search, CancellationToken ct)
    {
        var list = await client.GetSoftwareAsync(search, ct).ConfigureAwait(false);
        if (list.Count == 0)
        {
            Console.WriteLine("Nothing found.");
            return 0;
        }
        Output.Table(["Program", "Publisher", "Computers", "Versions"],
            list.Take(200).Select(s => new[]
            {
                s.Name, s.Publisher ?? string.Empty, s.Computers.ToString(CultureInfo.CurrentCulture),
                string.Join(", ", s.Versions.Take(4)) + (s.Versions.Count > 4 ? $" (+{s.Versions.Count - 4})" : string.Empty),
            }));
        return 0;
    }

    private static async Task<int> Updates(ServerClient client, CancellationToken ct)
    {
        var list = await client.GetUpdatesNeededAsync(ct).ConfigureAwait(false);
        if (list.Count == 0)
        {
            Console.WriteLine("Everything your packages cover is up to date.");
            return 0;
        }
        Output.Table(["Package", "To version", "Computers", "Updates"],
            list.Select(u => new[] { u.Package, u.PackageVersion, u.Computers.Count.ToString(CultureInfo.CurrentCulture), string.Join(", ", u.Programs) }));
        Console.WriteLine();
        Console.WriteLine("To update one: opendeploy deploy \"<package>\" --collection \"<package>\" --server");
        return 0;
    }

    private static async Task<int> Changes(ServerClient client, string? computer, string? days, CancellationToken ct)
    {
        var d = days is null ? 7 : int.TryParse(days, out var n) && n > 0 ? n : throw new UsageException("--days must be a number.");
        var list = await client.GetChangesAsync(computer, d, ct).ConfigureAwait(false);
        if (list.Count == 0)
        {
            Console.WriteLine($"No changes in the last {d} day(s).");
            return 0;
        }
        Output.Table(["When", "Computer", "Change", "What", "Detail"],
            list.Select(c => new[] { When(c.Time), c.Computer, c.Kind, c.Item, c.Detail ?? string.Empty }));
        return 0;
    }

    private static async Task<int> Sync(ServerClient client, CancellationToken ct)
    {
        var r = await client.SyncActiveDirectoryAsync(ct).ConfigureAwait(false);
        Output.Success($"Active Directory: {r.Added.Count} added, {r.Removed.Count} removed.");
        foreach (var p in r.Problems)
        {
            Output.Warning(p);
        }
        return r.Problems.Count == 0 ? 0 : 1;
    }

    private static async Task<int> Status(ServerClient client, CancellationToken ct)
    {
        var s = await client.GetInventoryStatusAsync(ct).ConfigureAwait(false);
        Console.WriteLine($"{s.Computers} computer(s): {s.Online} online, {s.Offline} offline.");
        Console.WriteLine($"Scans: {s.Queued} waiting, {s.Scanning} running.");
        if (s.LastCheck is { } c)
        {
            Console.WriteLine($"Last online check: {When(c)}");
        }
        if (s.LastSync is { } y)
        {
            Console.WriteLine($"Last Active Directory sync: {When(y)}");
        }
        if (s.SyncProblem is { } p)
        {
            Output.Warning(p);
        }
        if (!s.CanScan)
        {
            Output.Warning("The server can't scan: the runners aren't installed next to it.");
        }
        return 0;
    }
}
