using System.Text;
using OpenDeploy.Protocol;

namespace OpenDeploy.Agent;

public sealed record ConditionResult(bool Passed, string Detail);

/// <summary>Checks package and step conditions on the target. Same rules as the PowerShell prototype.</summary>
public sealed class ConditionEvaluator(ITargetSystem system, IProcessRunner processes)
{
    public async Task<ConditionResult> EvaluateAllAsync(IEnumerable<JobCondition> conditions, CancellationToken ct)
    {
        foreach (var c in conditions)
        {
            var r = await EvaluateAsync(c, ct).ConfigureAwait(false);
            if (!r.Passed)
            {
                return r;
            }
        }
        return new ConditionResult(true, "All conditions met");
    }

    public async Task<ConditionResult> EvaluateAsync(JobCondition c, CancellationToken ct)
    {
        try
        {
            return c.Type switch
            {
                "Architecture" => Architecture(c),
                "OS" => Os(c),
                "LoggedOnUser" => LoggedOn(c),
                "File" => File(c),
                "Registry" => Registry(c),
                "Application" => Application(c),
                "PowerShell" => await PowerShell(c, ct).ConfigureAwait(false),
                _ => new ConditionResult(false, $"Unknown condition type '{c.Type}'"),
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new ConditionResult(false, $"{c.Type} condition error: {ex.Message}");
        }
    }

    private ConditionResult Architecture(JobCondition c)
    {
        var have = system.Architecture;
        var ok = c.Value.Contains(have, StringComparer.OrdinalIgnoreCase);
        return new(ok, $"Architecture is {have} (wanted {string.Join(" or ", c.Value)})");
    }

    private ConditionResult Os(JobCondition c)
    {
        var os = system.Os;
        var problems = new List<string>();
        if (c.MinVersion is { } min && VersionText.Compare(os.Version, min) < 0) problems.Add($"below {min}");
        if (c.MaxVersion is { } max && VersionText.Compare(os.Version, max) > 0) problems.Add($"above {max}");
        if (c.ProductType.Count > 0 && !c.ProductType.Contains(os.ProductType, StringComparer.OrdinalIgnoreCase)) problems.Add($"{os.ProductType} isn't {string.Join(" or ", c.ProductType)}");
        if (c.NameLike is { } like && !WildcardText.IsMatch(os.Caption, like)) problems.Add($"name doesn't match '{like}'");
        if (c.Release.Count > 0)
        {
            var wanted = c.Release.Select(WindowsReleases.Find).Where(r => r is not null).Select(r => r!).ToList();
            if (!wanted.Any(r => WindowsReleases.Matches(r, os.Version, os.ProductType)))
            {
                problems.Add($"isn't {string.Join(" or ", wanted.Select(r => r.Label))}");
            }
        }
        var detail = $"{os.Caption} {os.Version}" + (problems.Count > 0 ? ": " + string.Join("; ", problems) : string.Empty);
        return new(problems.Count == 0, detail);
    }

    private ConditionResult LoggedOn(JobCondition c)
    {
        var loggedOn = system.IsUserLoggedOn();
        var wantLoggedOn = string.Equals(c.State, "LoggedOn", StringComparison.OrdinalIgnoreCase);
        return new(loggedOn == wantLoggedOn, loggedOn ? "Someone is logged on" : "Nobody is logged on");
    }

    private ConditionResult File(JobCondition c)
    {
        var path = system.ExpandEnvironment(c.Path ?? string.Empty);
        var exists = system.FileExists(path);
        var state = c.State ?? "Exists";
        switch (state.ToUpperInvariant())
        {
            case "EXISTS":
                return new(exists, $"{path} {(exists ? "exists" : "doesn't exist")}");
            case "NOTEXISTS":
                return new(!exists, $"{path} {(exists ? "exists" : "doesn't exist")}");
            case "VERSIONLESSTHAN" or "VERSIONATLEAST":
                if (!exists)
                {
                    // A missing file counts as older, so installs still happen on clean machines.
                    return new(state.Equals("VersionLessThan", StringComparison.OrdinalIgnoreCase), $"{path} doesn't exist");
                }
                var have = system.GetFileVersion(path) ?? "0";
                var cmp = VersionText.Compare(have, c.Version);
                var ok = state.Equals("VersionLessThan", StringComparison.OrdinalIgnoreCase) ? cmp < 0 : cmp >= 0;
                return new(ok, $"{path} is version {have} (wanted {state} {c.Version})");
            default:
                return new(false, $"Unknown File state '{state}'");
        }
    }

    private ConditionResult Registry(JobCondition c)
    {
        var r = system.ReadRegistry(c.Path ?? string.Empty, c.ValueName);
        var exists = c.ValueName is null ? r.KeyExists : r.ValueExists;
        var state = (c.State ?? "Exists").ToUpperInvariant();
        bool? ok = state switch
        {
            "EXISTS" => exists,
            "NOTEXISTS" => !exists,
            "EQUALS" => exists && string.Equals(r.Value, c.CompareValue, StringComparison.OrdinalIgnoreCase),
            "NOTEQUALS" => !(exists && string.Equals(r.Value, c.CompareValue, StringComparison.OrdinalIgnoreCase)),
            "VERSIONLESSTHAN" => !exists || VersionText.Compare(r.Value, c.CompareValue) < 0,
            "VERSIONATLEAST" => exists && VersionText.Compare(r.Value, c.CompareValue) >= 0,
            _ => null,
        };
        var label = c.ValueName is null ? c.Path : $"{c.Path}\\{c.ValueName}";
        return ok is null
            ? new(false, $"Unknown Registry state '{c.State}'")
            : new(ok.Value, $"{label} {(exists ? $"= '{r.Value}'" : "doesn't exist")} (wanted {c.State ?? "Exists"} {c.CompareValue})".TrimEnd());
    }

    private ConditionResult Application(JobCondition c)
    {
        var apps = system.GetInstalledApps().Where(a => c.Name.Any(p => WildcardText.IsMatch(a.DisplayName, p))).ToList();
        var installed = apps.Count > 0;
        var newest = apps.Select(a => a.DisplayVersion).OrderByDescending(v => v, Comparer<string?>.Create(VersionText.Compare)).FirstOrDefault();
        var older = installed && c.Version is not null && VersionText.Compare(newest, c.Version) < 0;
        var state = c.State ?? "Installed";
        bool? ok = state.ToUpperInvariant() switch
        {
            "INSTALLED" => installed,
            "NOTINSTALLED" => !installed,
            "OLDERTHAN" => older,
            "NOTINSTALLEDOROLDER" => !installed || older,
            "ATLEAST" => installed && VersionText.Compare(newest, c.Version) >= 0,
            _ => null,
        };
        var found = installed ? $"'{apps[0].DisplayName}' {newest} is installed" : "not installed";
        return ok is null
            ? new(false, $"Unknown Application state '{c.State}'")
            : new(ok.Value, $"{string.Join(" / ", c.Name)}: {found} (wanted {state} {c.Version})".TrimEnd());
    }

    private async Task<ConditionResult> PowerShell(JobCondition c, CancellationToken ct)
    {
        // Passes if the script's last output is true, as in the prototype.
        var wrapped = "$ErrorActionPreference = 'Stop'\n$r = & {\n" + c.Script + "\n}\nif (@($r)[-1]) { exit 0 } else { exit 1 }";
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(wrapped));
        var ps = Path.Combine(system.WindowsDirectory, "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
        var r = await processes.RunAsync(ps, $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}",
            system.WindowsDirectory, TimeSpan.FromMinutes(5), ct).ConfigureAwait(false);
        return new(r.ExitCode == 0 && !r.TimedOut, r.TimedOut ? "PowerShell condition timed out" : $"PowerShell condition returned {(r.ExitCode == 0 ? "true" : "false")}");
    }
}
