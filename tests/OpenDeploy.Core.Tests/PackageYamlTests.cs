using OpenDeploy.Core.Packages;

namespace OpenDeploy.Core.Tests;

public class PackageYamlTests
{
    [Fact]
    public void Reads_the_prototype_example_packages()
    {
        var baseline = PackageYaml.Parse(Fixtures.Read("packages", "workstation-baseline.yaml"));
        Assert.Equal("Workstation Baseline", baseline.Name);
        Assert.Equal("1.0", baseline.Version);
        Assert.Equal(180, baseline.Options.TimeoutMinutes);
        Assert.Equal(8, baseline.Steps.Count);
        Assert.Equal(StepTypes.Nested, baseline.Steps[0].Type);
        Assert.Equal(ErrorMode.Continue, baseline.Steps[3].ErrorMode);
        Assert.Contains("HomepageLocation", baseline.Steps[3].Script, StringComparison.Ordinal);
        Assert.Equal(StepTypes.Reboot, baseline.Steps[6].Type);
        var os = Assert.Single(baseline.Conditions);
        Assert.Equal(new[] { "Workstation" }, os.ProductType);
        Assert.Equal("10.0.19041", os.MinVersion);

        var java = PackageYaml.Parse(Fixtures.Read("packages", "remove-java-8.yaml"));
        Assert.Equal(new[] { "Java 8 Update*" }, java.Steps[0].Application);
        Assert.Equal(new long[] { 0, 1605, 3010 }, java.Steps[0].SuccessCodes);
        Assert.Equal("NotLoggedOn", java.Conditions[1].State);
    }

    [Fact]
    public void Reads_files_written_by_the_prototype_GUI()
    {
        // The PowerShell prototype quotes strings, writes lists in block style and scripts as "|2".
        const string yaml = """
            # OpenDeploy package. Edit here or in the OpenDeploy Console.

            Name: 'Google Chrome'
            Version: '158.0.8127.108'
            WinGetId: 'Google.Chrome'
            VersionCheck: true
            Options:
              TimeoutMinutes: 60
            Conditions:
              - Type: 'Application'
                Name:
                  - 'Google Chrome'
                  - 'Google Chrome *'
                State: 'NotInstalledOrOlder'
                Version: '158.0.8127.108'
                Managed: true
            Steps:
              - Name: 'Install'
                Type: 'Install'
                File: 'googlechromestandaloneenterprise64.msi'
                SuccessCodes:
                  - 0
                  - 3010
                Managed: true
              - Name: 'Configure'
                Type: 'PowerShell'
                Script: |2
                    $indented = 'first line starts with spaces'
                  Write-Output $indented
            """;
        var p = PackageYaml.Parse(yaml);
        Assert.Equal("158.0.8127.108", p.Version);
        Assert.True(p.IsFromLibrary);
        Assert.Equal(new[] { "Google Chrome", "Google Chrome *" }, p.Conditions[0].Name);
        Assert.True(p.Steps[0].Managed);
        Assert.Equal(new long[] { 0, 3010 }, p.Steps[0].SuccessCodes);
        Assert.StartsWith("  $indented", p.Steps[1].Script, StringComparison.Ordinal);
    }

    [Fact]
    public void Unquoted_versions_stay_as_written()
    {
        var p = PackageYaml.Parse("Name: Test\nVersion: 1.10\nSteps: []\n");
        Assert.Equal("1.10", p.Version);
        var again = PackageYaml.Parse(PackageYaml.Serialize(p));
        Assert.Equal("1.10", again.Version);
    }

    [Fact]
    public void Keys_are_case_insensitive_and_single_values_count_as_lists()
    {
        var p = PackageYaml.Parse("name: Test\nsteps:\n  - type: uninstall\n    application: Old App*\n");
        Assert.Equal("Test", p.Name);
        Assert.Equal(StepTypes.Uninstall, p.Steps[0].Type);
        Assert.Equal(new[] { "Old App*" }, p.Steps[0].Application);
    }

    [Fact]
    public void Round_trips_without_changes()
    {
        var original = new PackageDefinition
        {
            Name = "O'Brien's tools",
            Version = "2.10",
            Description = "Has: colons, 'quotes' and # hashes",
            Options = new PackageOptions { TimeoutMinutes = 30 },
            Conditions =
            [
                new Condition { Type = ConditionTypes.Architecture, Value = ["x64", "arm64"] },
                new Condition { Type = ConditionTypes.Registry, Path = @"HKLM:\SOFTWARE\Contoso", ValueName = "Ring", State = "Equals", CompareValue = "1" },
            ],
            Steps =
            [
                new PackageStep { Name = "Install", Type = StepTypes.Install, File = "setup.exe", Parameters = "/S /D=C:\\Tools", SuccessCodes = [0, 1638] },
                new PackageStep
                {
                    Name = "Script", Type = StepTypes.PowerShell, ErrorMode = ErrorMode.Continue, Enabled = false,
                    Script = "  if ($true) {\n    'indented'\n  }\n\nWrite-Output 'done'",
                    Conditions = [new Condition { Type = ConditionTypes.LoggedOnUser, State = "NotLoggedOn" }],
                },
            ],
        };
        var text = PackageYaml.Serialize(original);
        var parsed = PackageYaml.Parse(text);
        Assert.Equal(text, PackageYaml.Serialize(parsed));

        Assert.Equal(original.Name, parsed.Name);
        Assert.Equal(original.Description, parsed.Description);
        Assert.Equal("1", parsed.Conditions[1].CompareValue);
        Assert.Equal(new[] { "x64", "arm64" }, parsed.Conditions[0].Value);
        Assert.Equal("/S /D=C:\\Tools", parsed.Steps[0].Parameters);
        Assert.Equal(original.Steps[1].Script, parsed.Steps[1].Script);
        Assert.False(parsed.Steps[1].Enabled);
        Assert.Equal(ErrorMode.Continue, parsed.Steps[1].ErrorMode);
    }

    [Fact]
    public void Keeps_keys_it_does_not_know()
    {
        var p = PackageYaml.Parse("Name: Test\nFutureSetting: 42\nSteps:\n  - Type: Sleep\n    Seconds: 5\n    Jitter: 2\n");
        var text = PackageYaml.Serialize(p);
        Assert.Contains("FutureSetting: 42", text, StringComparison.Ordinal);
        Assert.Contains("Jitter: 2", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Duplicate_keys_are_an_error()
    {
        var ex = Assert.Throws<FormatException>(() => PackageYaml.Parse("Name: A\nName: B\n"));
        Assert.Contains("appears twice", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Bad_success_codes_are_an_error()
    {
        Assert.Throws<FormatException>(() => PackageYaml.Parse("Name: A\nSteps:\n  - Type: Install\n    SuccessCodes: [0, ok]\n"));
    }
}
