using OpenDeploy.Core.Inventory;
using OpenDeploy.Protocol;

namespace OpenDeploy.Engine.Tests;

public sealed class InventoryScannerTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly Dictionary<string, FakeRemoteHost> _hosts = new(StringComparer.OrdinalIgnoreCase);
    private readonly InventoryScanner _scanner;

    public InventoryScannerTests()
    {
        Directory.CreateDirectory(_dir.Combine("runners"));
        File.WriteAllText(_dir.Combine("runners", "x64.exe"), "runner64");
        File.WriteAllText(_dir.Combine("runners", "x86.exe"), "runner32");
        _scanner = new InventoryScanner(Host, new RunnerFiles(_dir.Combine("runners", "x64.exe"), _dir.Combine("runners", "x86.exe")),
            new EngineTimings { PollInterval = TimeSpan.FromMilliseconds(10), StoppedGrace = TimeSpan.FromMilliseconds(500) });
    }

    private FakeRemoteHost Host(string name)
    {
        if (!_hosts.TryGetValue(name, out var h))
        {
            h = new FakeRemoteHost(name, _dir.Combine("targets"));
            _hosts[name] = h;
        }
        return h;
    }

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task A_scan_runs_the_runner_and_returns_its_report_then_tidies_up()
    {
        Host("pc01").Inventory.Software.Add(new SoftwareItem { Name = "Google Chrome", Version = "131.0" });
        Host("pc01").Is64Bit = false;

        var outcome = await _scanner.ScanAsync("pc01", new ScanRequest { Scanners = [Scanners.Software, Scanners.Disks] }, TimeSpan.FromMinutes(1), CancellationToken.None);

        Assert.Equal(ScanStatuses.Success, outcome.Status);
        Assert.Equal("pc01", outcome.Report!.Computer);
        Assert.Equal("Google Chrome", outcome.Report.Software.Single().Name);
        Assert.Equal([Scanners.Software, Scanners.Disks], outcome.Report.Scanners);
        Assert.Equal("runner32", Host("pc01").CopiedRunner);
        Assert.Empty(Directory.GetDirectories(Path.Combine(Host("pc01").AdminShare, "OpenDeploy")));
        Assert.Equal(0, Host("pc01").ServiceCount);
    }

    [Fact]
    public async Task Offline_computers_are_reported_as_such()
    {
        Host("off").Reachable = false;

        var outcome = await _scanner.ScanAsync("off", new ScanRequest(), TimeSpan.FromMinutes(1), CancellationToken.None);

        Assert.Equal(ScanStatuses.Offline, outcome.Status);
        Assert.Null(outcome.Report);
        Assert.False(await _scanner.IsOnlineAsync("off", CancellationToken.None));
        Assert.True(await _scanner.IsOnlineAsync("on", CancellationToken.None));
    }

    [Fact]
    public async Task A_partly_failed_scan_still_returns_what_it_found()
    {
        Host("pc02").Inventory.SoftwareFails = new UnauthorizedAccessException("Access is denied.");

        var outcome = await _scanner.ScanAsync("pc02", new ScanRequest { Scanners = [Scanners.Software, Scanners.Disks] }, TimeSpan.FromMinutes(1), CancellationToken.None);

        Assert.Equal(ScanStatuses.Partial, outcome.Status);
        Assert.Equal("Software: Access is denied.", outcome.Message);
        Assert.Single(outcome.Report!.Disks);
    }
}
