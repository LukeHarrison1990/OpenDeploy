using OpenDeploy.Agent.Inventory;
using OpenDeploy.Protocol;

namespace OpenDeploy.Engine.Tests;

public sealed class InventoryCollectorTests
{
    [Fact]
    public async Task Scan_combines_the_registry_and_powershell_parts()
    {
        var source = new FakeInventorySource();
        source.PowerShell["Get-HotFix"] = FakeInventorySource.WmiOutput;
        source.Software.Add(new SoftwareItem { Name = "Google Chrome", Version = "131.0.6778.86", Architecture = "x64" });
        source.Software.Add(new SoftwareItem { Name = "7-Zip 24.08 (x64)", Version = "24.08", Architecture = "x64" });

        var report = await new InventoryCollector(source).ScanAsync(new ScanRequest());

        Assert.Equal("PC01", report.Computer);
        Assert.Equal(Scanners.All, report.Scanners);
        Assert.Equal("Windows 11 Pro", report.Os.Name);
        Assert.Equal("Latitude 5440", report.System.Model);          // WMI wins over the registry
        Assert.Equal("7XK2LZ3", report.System.SerialNumber);
        Assert.Equal("Laptop", report.System.Chassis);              // one chassis type comes as a number, not a list
        Assert.Equal(17179869184, report.System.MemoryBytes);
        Assert.Equal("13th Gen Intel(R) Core(TM) i5-1345U", report.System.Processor);
        Assert.Equal(@"SCHOOL\jsmith", report.System.LoggedOnUser);
        Assert.True(report.System.PartOfDomain);
        Assert.Equal(["7-Zip 24.08 (x64)", "Google Chrome"], report.Software.Select(s => s.Name));
        Assert.Equal(["KB5044284", "KB5043080"], report.Hotfixes.Select(h => h.Id));
        Assert.Equal("On", report.Disks.Single().BitLocker);
        Assert.Equal("Print Spooler", report.Services.Single().DisplayName);
        Assert.True(report.Security.SecureBoot);
        Assert.Equal("2.0", report.Security.TpmVersion);
        Assert.True(report.Security.AntivirusEnabled);
        Assert.Equal([@"PC01\Administrator", @"SCHOOL\Domain Admins"], report.LocalAdministrators);
        Assert.Equal(["Printers: The RPC server is unavailable."], report.Errors);
    }

    [Fact]
    public async Task A_failing_part_is_noted_and_the_rest_still_counts()
    {
        var source = new FakeInventorySource { SoftwareFails = new UnauthorizedAccessException("Access is denied.") };
        source.PowerShell["Get-HotFix"] = "powershell.exe : The term is not recognised";

        var report = await new InventoryCollector(source).ScanAsync(new ScanRequest());

        Assert.Contains("Software: Access is denied.", report.Errors);
        Assert.Contains(report.Errors, e => e.StartsWith("Windows Management Instrumentation: PowerShell didn't return any results: powershell.exe", StringComparison.Ordinal));
        Assert.Equal("OptiPlex 7010", report.System.Model);
        Assert.Single(report.Disks);
    }

    [Fact]
    public async Task Only_the_chosen_scanners_run()
    {
        var source = new FakeInventorySource();
        source.Software.Add(new SoftwareItem { Name = "Notepad++" });

        var report = await new InventoryCollector(source).ScanAsync(new ScanRequest { Scanners = ["software"] });

        Assert.Equal([Scanners.Software], report.Scanners);
        Assert.Single(report.Software);
        Assert.Empty(report.Disks);
        Assert.Empty(source.Scripts);    // nothing needed WMI
        Assert.Equal("Windows 11 Pro", report.Os.Name); // always read
    }

    [Fact]
    public async Task Custom_scanners_add_rows()
    {
        var source = new FakeInventorySource();
        source.RegistryValues[@"HKLM:\SOFTWARE\Contoso"] = [new("Licence", "ABC-123"), new("Edition", "Pro")];
        source.PowerShell["Get-Printer"] = "[{\"Name\":\"Office\",\"Shared\":\"True\"},{\"Name\":\"Lab\",\"Shared\":null}]";
        var request = new ScanRequest
        {
            Scanners = [Scanners.Software],
            Custom =
            [
                new CustomScanner { Name = "Contoso licence", Type = "Registry", Path = @"HKLM:\SOFTWARE\Contoso", ValueName = "Licence" },
                new CustomScanner { Name = "Printers", Type = "PowerShell", Script = "Get-Printer | Select Name, Shared" },
                new CustomScanner { Name = "Broken", Type = "Registry" },
            ],
        };

        var report = await new InventoryCollector(source).ScanAsync(request);

        var licence = Assert.Single(report.Custom, c => c.Scanner == "Contoso licence");
        Assert.Equal(("Licence", "ABC-123"), (licence.Name, licence.Value));
        var printers = report.Custom.Where(c => c.Scanner == "Printers").ToList();
        Assert.Equal(4, printers.Count);
        Assert.Equal([0, 0, 1, 1], printers.Select(p => p.Row));
        Assert.Equal("Lab", printers[2].Value);
        Assert.Null(printers[3].Value);
        Assert.Contains("Broken: The scanner needs a registry key.", report.Errors);
    }

    [Fact]
    public async Task RunAsync_reads_scan_json_and_writes_inventory_json()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.Combine(ScanFiles.Request), InventoryJson.Serialize(new ScanRequest { RunId = "abc", Scanners = [Scanners.Disks] }));

        await new InventoryCollector(new FakeInventorySource()).RunAsync(dir.Path);

        var report = InventoryJson.ReadReport(File.ReadAllText(dir.Combine(ScanFiles.Report)))!;
        Assert.Equal([Scanners.Disks], report.Scanners);
        Assert.Equal("C:", report.Disks.Single().Drive);
        Assert.True(File.Exists(dir.Combine(ScanFiles.Log)));
    }

    [Theory]
    [InlineData(new[] { 3 }, "Dell Inc.", "OptiPlex", "Desktop")]
    [InlineData(new[] { 9 }, "LENOVO", "20XW", "Laptop")]
    [InlineData(new[] { 23 }, "HPE", "ProLiant", "Server")]
    [InlineData(new[] { 1 }, "Microsoft Corporation", "Virtual Machine", "Virtual machine")]
    [InlineData(new[] { 1 }, "VMware, Inc.", "VMware7,1", "Virtual machine")]
    [InlineData(new int[0], "Contoso", "X", null)]
    public void Chassis_is_worked_out_from_the_type_and_model(int[] types, string manufacturer, string model, string? expected) =>
        Assert.Equal(expected, InventoryCollector.Chassis(types, manufacturer, model));
}
