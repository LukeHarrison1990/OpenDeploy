using OpenDeploy.Agent;
using OpenDeploy.Agent.Inventory;
using OpenDeploy.Protocol;
using Xunit.Abstractions;

namespace OpenDeploy.Engine.Tests;

/// <summary>
/// Scans the computer the tests run on, for real (Windows only: on the build's Windows machine
/// this checks the PowerShell script and the registry readers against an actual Windows).
/// </summary>
public sealed class WindowsScanTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Scans_this_computer()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // nothing to scan here
        }

        var report = await new InventoryCollector(new WindowsInventorySource(new ProcessRunner())).ScanAsync(new ScanRequest
        {
            Custom =
            [
                new CustomScanner { Name = "Windows key", Type = CustomScannerTypes.Registry, Path = @"HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion", ValueName = "ProductName" },
                new CustomScanner { Name = "Notepad", Type = CustomScannerTypes.File, Path = @"%SystemRoot%\System32\notepad.exe" },
                new CustomScanner { Name = "Script", Type = CustomScannerTypes.PowerShell, Script = "[pscustomobject]@{ Answer = 42; Text = 'café' }" },
            ],
        });

        output.WriteLine($"Scanned {report.Computer} in {report.DurationSeconds}s: {report.Os.Name} {report.Os.Version}, {report.System.Manufacturer} {report.System.Model}");
        output.WriteLine($"{report.Software.Count} programs, {report.Hotfixes.Count} updates, {report.Services.Count} services, {report.Disks.Count} drives, {report.Network.Count} adapters");
        foreach (var e in report.Errors)
        {
            output.WriteLine("Problem: " + e);
        }

        Assert.DoesNotContain(report.Errors, e => e.StartsWith("Windows Management Instrumentation", StringComparison.Ordinal));
        Assert.StartsWith("Windows", report.Os.Name, StringComparison.Ordinal);
        Assert.NotNull(report.Os.Build);
        Assert.NotEmpty(report.Software);
        Assert.NotEmpty(report.Disks);
        Assert.NotEmpty(report.Network);
        Assert.NotEmpty(report.Services);
        Assert.True(report.System.MemoryBytes > 0);
        Assert.False(string.IsNullOrEmpty(report.System.Processor));
        Assert.NotNull(report.System.LastBoot);
        Assert.Contains(report.Custom, c => c is { Scanner: "Windows key", Name: "ProductName" } && c.Value!.StartsWith("Windows", StringComparison.Ordinal));
        Assert.Contains(report.Custom, c => c is { Scanner: "Notepad", Name: "Exists", Value: "True" });
        Assert.Contains(report.Custom, c => c is { Scanner: "Script", Name: "Answer", Value: "42" });
        Assert.Contains(report.Custom, c => c is { Scanner: "Script", Name: "Text", Value: "café" });
    }
}
