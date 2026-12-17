using System.Collections.Concurrent;
using OpenDeploy.Agent;
using OpenDeploy.Engine;

namespace OpenDeploy.Engine.Tests;

public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "od-engine-" + Guid.NewGuid().ToString("N"));

    public TempDir() => Directory.CreateDirectory(Path);

    public string Combine(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

/// <summary>A pretend computer for the agent: settings the tests choose, and a record of restarts.</summary>
public sealed class FakeTargetSystem : ITargetSystem
{
    public string Architecture { get; set; } = "x64";
    public OsInfo Os { get; set; } = new("10.0.22631", "Windows 11 Pro", "Workstation");
    public string WindowsDirectory { get; set; } = "C:\\Windows";
    public bool LoggedOn { get; set; }
    public List<InstalledApp> Apps { get; } = [];
    public Dictionary<string, string> FileVersions { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, RegistryLookup> Registry { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<int> Restarts { get; } = [];
    public Action? OnRestart { get; set; }

    public bool IsUserLoggedOn() => LoggedOn;
    public IReadOnlyList<InstalledApp> GetInstalledApps() => Apps;
    public bool FileExists(string path) => FileVersions.ContainsKey(path) || File.Exists(path);
    public string? GetFileVersion(string path) => FileVersions.TryGetValue(path, out var v) ? v : null;
    public RegistryLookup ReadRegistry(string path, string? valueName) =>
        Registry.TryGetValue(valueName is null ? path : path + "|" + valueName, out var r) ? r : new RegistryLookup(false, false, null);
    public string ExpandEnvironment(string text) => text;

    public void Restart(int delaySeconds, string message)
    {
        Restarts.Add(delaySeconds);
        OnRestart?.Invoke();
    }
}

/// <summary>Pretends to run programs: exit codes by a matching word in the command line.</summary>
public sealed class FakeProcessRunner : IProcessRunner
{
    public ConcurrentQueue<string> Calls { get; } = new();
    public Dictionary<string, long> ExitCodes { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How long each pretend program takes.</summary>
    public TimeSpan Delay { get; set; }

    public async Task<ProcessResult> RunAsync(string fileName, string arguments, string workingDirectory, TimeSpan timeout, CancellationToken ct)
    {
        var line = $"{fileName} {arguments}";
        Calls.Enqueue(line);
        // Command and PowerShell steps write their text to a script file: match on that too.
        foreach (var part in arguments.Split('"'))
        {
            if (part.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || part.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase))
            {
                if (File.Exists(part))
                {
                    line += " " + File.ReadAllText(part);
                }
            }
        }
        var code = ExitCodes.FirstOrDefault(kv => line.Contains(kv.Key, StringComparison.OrdinalIgnoreCase)).Value;
        await Task.Delay(Delay, ct);
        return new ProcessResult(code, $"ran {Path.GetFileName(fileName)}", false);
    }
}

/// <summary>
/// A pretend remote computer. Its ADMIN$ is a local folder, and starting the runner
/// service runs the real agent on the job folder, so the engine and agent are
/// tested together. Restarts take it offline for a few reachability checks.
/// </summary>
public sealed class FakeRemoteHost : IRemoteHost
{
    private readonly Dictionary<string, Task?> _services = [];
    private int _offlineChecks;

    public FakeRemoteHost(string computerName, string root, FakeProcessRunner? processes = null)
    {
        ComputerName = computerName;
        AdminShare = Path.Combine(root, computerName, "Windows");
        Directory.CreateDirectory(AdminShare);
        Processes = processes ?? new FakeProcessRunner();
        System = new FakeTargetSystem { OnRestart = () => _offlineChecks = 3 };
        Inventory = new FakeInventorySource { ComputerName = computerName.ToUpperInvariant() };
    }

    public string ComputerName { get; }
    public string AdminShare { get; }
    public bool Reachable { get; set; } = true;
    public bool Is64Bit { get; set; } = true;
    public FakeTargetSystem System { get; }
    public FakeProcessRunner Processes { get; }
    public List<string> ServicesCreated { get; } = [];
    public int RunnerStarts { get; private set; }
    public string? CopiedRunner { get; private set; }

    public Task<bool> IsReachableAsync(CancellationToken ct)
    {
        if (_offlineChecks > 0)
        {
            _offlineChecks--;
            return Task.FromResult(false);
        }
        return Task.FromResult(Reachable);
    }

    public bool Is64BitWindows() => Is64Bit;

    public void CreateService(string name, string displayName, string imagePath)
    {
        lock (_services)
        {
            if (_services.ContainsKey(name))
            {
                throw new RemoteHostException("The service already exists.");
            }
            _services[name] = null;
            ServicesCreated.Add(imagePath);
        }
    }

    /// <summary>What a scan of this computer finds.</summary>
    public FakeInventorySource Inventory { get; }

    public int Scans { get; private set; }

    public void StartService(string name)
    {
        var jobDir = Directory.GetDirectories(Path.Combine(AdminShare, "OpenDeploy"))
            .Single(d => File.Exists(Path.Combine(d, name.StartsWith("ODScan_", StringComparison.Ordinal) ? "scan.json" : "job.json")));
        CopiedRunner = File.ReadAllText(Path.Combine(jobDir, "ODRunner.exe"));
        RunnerStarts++;
        Task task;
        if (File.Exists(Path.Combine(jobDir, "scan.json")))
        {
            Scans++;
            var collector = new OpenDeploy.Agent.Inventory.InventoryCollector(Inventory);
            task = Task.Run(() => collector.RunAsync(jobDir));
        }
        else
        {
            var agent = new JobAgent(System, Processes);
            task = Task.Run(() => agent.RunAsync(jobDir));
        }
        lock (_services)
        {
            _services[name] = task;
        }
    }

    public RemoteServiceState QueryService(string name)
    {
        lock (_services)
        {
            return !_services.TryGetValue(name, out var t) ? RemoteServiceState.Missing
                : t is null || t.IsCompleted ? RemoteServiceState.Stopped
                : RemoteServiceState.Running;
        }
    }

    public void RemoveService(string name)
    {
        lock (_services)
        {
            _services.Remove(name);
        }
    }

    public int ServiceCount
    {
        get
        {
            lock (_services)
            {
                return _services.Count;
            }
        }
    }
}
