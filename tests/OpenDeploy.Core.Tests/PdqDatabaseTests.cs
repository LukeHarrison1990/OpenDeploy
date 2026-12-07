using OpenDeploy.Core.Import;
using OpenDeploy.Core.Packages;

namespace OpenDeploy.Core.Tests;

/// <summary>Reading packages straight from PDQ Deploy's database (tables as PDQ Deploy 19 has them).</summary>
public sealed class PdqDatabaseTests
{
    private static Dictionary<string, object?> Row(params (string Name, object? Value)[] columns) =>
        columns.ToDictionary(c => c.Name, c => c.Value, StringComparer.OrdinalIgnoreCase);

    /// <summary>A database with two packages in a folder, one at the top, and PDQ's switched-off conditions.</summary>
    private static readonly Dictionary<string, List<Dictionary<string, object?>>> Tables = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Packages"] =
        [
            Row(("PackageId", 6L), ("FolderId", 2L), ("Name", "VC Redist"), ("Path", @"New PC Deployment\VC Redist"), ("Description", ""), ("Version", ""), ("PackageDefinitionId", 7L)),
            Row(("PackageId", 7L), ("FolderId", 2L), ("Name", "7Zip"), ("Path", @"New PC Deployment\7Zip"), ("Description", "Archiver"), ("Version", "24.09"), ("PackageDefinitionId", 8L)),
            Row(("PackageId", 9L), ("FolderId", null), ("Name", ".NET 4.8"), ("Path", ".NET 4.8"), ("Version", "4.8.04115"), ("PackageDefinitionId", 10L)),
        ],
        ["PackageDefinitions"] =
        [
            Row(("PackageDefinitionId", 7L), ("CopyMode", "Default"), ("Timeout", 60L), ("UseCustomTimeout", 0L), ("RunAs", null)),
            Row(("PackageDefinitionId", 8L), ("CopyMode", "Default"), ("Timeout", 90L), ("UseCustomTimeout", 1L), ("RunAs", null)),
            Row(("PackageDefinitionId", 10L), ("CopyMode", "Default"), ("Timeout", 60L), ("UseCustomTimeout", 0L), ("RunAs", null)),
            Row(("PackageDefinitionId", 99L), ("CopyMode", "Default")), // a library package's: not one of yours
        ],
        ["PackageSteps"] =
        [
            Row(("PackageStepId", 7L), ("PackageDefinitionId", 7L), ("Sequence", 1L), ("StepType", "Install"), ("ErrorMode", "StopDeploymentFail"), ("Title", ""), ("IsEnabled", 1L), ("IsPreStep", 0L), ("IsPostStep", 0L)),
            Row(("PackageStepId", 9L), ("PackageDefinitionId", 8L), ("Sequence", 2L), ("StepType", "Command"), ("ErrorMode", "Continue"), ("Title", "Tidy up"), ("IsEnabled", 0L), ("IsPreStep", 0L), ("IsPostStep", 0L)),
            Row(("PackageStepId", 8L), ("PackageDefinitionId", 8L), ("Sequence", 1L), ("StepType", "Install"), ("ErrorMode", "StopDeploymentFail"), ("Title", ""), ("IsEnabled", 1L), ("IsPreStep", 0L), ("IsPostStep", 0L)),
            Row(("PackageStepId", 10L), ("PackageDefinitionId", 10L), ("Sequence", 1L), ("StepType", "Install"), ("ErrorMode", "StopDeploymentFail"), ("Title", "Install .NET"), ("IsEnabled", 1L), ("IsPreStep", 0L), ("IsPostStep", 0L)),
        ],
        ["InstallSteps"] =
        [
            Row(("PackageStepId", 7L), ("FileName", @"\\dc1\netlogon\MSI\vcredist_x64.exe"), ("IncludeDirectory", 0L), ("MsiOperation", "Install"), ("Parameters", "/install /quiet /norestart"), ("SuccessCodes", "0,1641,3010,2359302"), ("CustomCommandLine", ""), ("Files", "")),
            Row(("PackageStepId", 8L), ("FileName", @"\\dc1\netlogon\MSI\7z2409-x64.msi"), ("IncludeDirectory", 1L), ("MsiOperation", "Install"), ("Parameters", "/q INSTALLDIR=\"C:\\Program Files\\7-Zip\""), ("SuccessCodes", "0,1641,3010"), ("CustomCommandLine", ""), ("Files", "")),
            Row(("PackageStepId", 10L), ("FileName", @"$(Repository)\NETFramework\ndp48.exe"), ("IncludeDirectory", 0L), ("MsiOperation", "Install"), ("Parameters", "/q /norestart"), ("SuccessCodes", "0,1641,3010")),
        ],
        ["CommandSteps"] = [Row(("PackageStepId", 9L), ("Command", "del C:\\temp\\7z.log"), ("SuccessCodes", "0"), ("Files", ""), ("RunAs", null))],
        ["PackageStepConditions"] =
        [
            // Every step has one of each kind; only the OS one on .NET is switched on.
            .. new long[] { 7, 8, 10 }.SelectMany(step => new[] { "OperatingSystem", "LoggedOnUser", "Collection", "PowerShellVersion", "File", "Registry" }
                .Select((type, i) => Row(("PackageStepConditionId", (step * 10) + i), ("PackageStepId", step), ("PackageDefinitionId", null), ("TypeName", type)))),
            Row(("PackageStepConditionId", 500L), ("PackageStepId", null), ("PackageDefinitionId", 8L), ("TypeName", "LoggedOnUser")),
        ],
        ["PackageStepConditionOperatingSystem"] =
        [
            Row(("PackageStepConditionId", 70L), ("Architecture", "Both"), ("Version", "All")),
            Row(("PackageStepConditionId", 80L), ("Architecture", "Bits64"), ("Version", "All")),
            Row(("PackageStepConditionId", 100L), ("Architecture", "Both"), ("Version", "Windows10, Server2022, Windows11")),
        ],
        ["PackageStepConditionLoggedOnUser"] =
        [
            .. new long[] { 71, 81, 101 }.Select(id => Row(("PackageStepConditionId", id), ("IsUserLoggedOn", "AlwaysRun"))),
            Row(("PackageStepConditionId", 500L), ("IsUserLoggedOn", "OnlyRunIfNoUserIsLoggedOn")),
        ],
        ["PackageStepConditionCollection"] = [.. new long[] { 72, 82, 102 }.Select(id => Row(("PackageStepConditionId", id), ("ConditionMode", "None")))],
        ["PackageStepConditionPowerShellVersion"] = [.. new long[] { 73, 83, 103 }.Select(id => Row(("PackageStepConditionId", id), ("Version", "All")))],
        ["PackageStepConditionFile"] = [.. new long[] { 74, 84, 104 }.Select(id => Row(("PackageStepConditionId", id), ("FileConditionMode", "None"), ("Directory", ""), ("Filename", "")))],
        ["PackageStepConditionRegistry"] = [.. new long[] { 75, 85, 105 }.Select(id => Row(("PackageStepConditionId", id), ("ConditionMode", "None"), ("Hive", "HKEY_LOCAL_MACHINE")))],
        ["PackageDisplaySettings"] = [Row(("PackageId", 7L), ("SortOrder", 0L)), Row(("PackageId", 6L), ("SortOrder", 1L))],
        ["SystemVariables"] = [Row(("Name", "Repository"), ("Value", @"\\pdq\Repository"))],
    };

    private static IReadOnlyList<IReadOnlyDictionary<string, object?>> Read(string table) =>
        Tables.TryGetValue(table, out var rows) ? rows : [];

    [Fact]
    public void Reads_packages_folders_and_the_repository()
    {
        var (xml, repository) = PdqDatabase.Read(Read);
        Assert.Equal(@"\\pdq\Repository", repository);
        var export = PdqImporter.Read(xml, repository);

        Assert.Equal(new[] { ".NET 4.8", "7Zip", "VC Redist" }, export.Packages.Select(p => p.Definition.Name));
        var group = Assert.Single(export.Groups());
        Assert.Equal("New PC Deployment", group.Name);
        Assert.Equal(new[] { "7Zip", "VC Redist" }, group.Packages);    // PDQ's order in the folder
    }

    [Fact]
    public void Brings_steps_across_in_order_without_PDQs_switched_off_conditions()
    {
        var (xml, repository) = PdqDatabase.Read(Read);
        var packages = PdqImporter.Read(xml, repository).Packages.ToDictionary(p => p.Definition.Name);

        var vc = packages["VC Redist"];
        Assert.Empty(vc.Check);
        Assert.Empty(vc.Definition.Conditions);
        var install = Assert.Single(vc.Definition.Steps);
        Assert.Equal((@"\\dc1\netlogon\MSI\vcredist_x64.exe", "/install /quiet /norestart", true), (install.File, install.Parameters, install.Enabled));
        Assert.Empty(install.Conditions);

        var zip = packages["7Zip"];
        Assert.Equal(("24.09", "Archiver", 90), (zip.Definition.Version, zip.Definition.Description, zip.Definition.Options.TimeoutMinutes));
        Assert.Equal(new[] { StepTypes.Install, StepTypes.Command }, zip.Definition.Steps.Select(s => s.Type));
        Assert.True(zip.Definition.Steps[0].IncludeFolder);
        Assert.Equal("INSTALLDIR=\"C:\\Program Files\\7-Zip\"", zip.Definition.Steps[0].Parameters);
        Assert.Equal(ConditionTypes.Architecture, Assert.Single(zip.Definition.Steps[0].Conditions).Type);
        var tidy = zip.Definition.Steps[1];
        Assert.Equal(("Tidy up", false, ErrorMode.Continue), (tidy.Name, tidy.Enabled, tidy.ErrorMode));
        Assert.Equal("NotLoggedOn", Assert.Single(zip.Definition.Conditions).State);   // a package condition

        var net = packages[".NET 4.8"];
        Assert.Equal(@"\\pdq\Repository\NETFramework\ndp48.exe", net.Definition.Steps[0].File);
        Assert.Equal(["Windows10", "Server2022", "Windows11"], Assert.Single(net.Definition.Steps[0].Conditions).Release);
    }

    [Fact]
    public void Copes_with_an_empty_or_older_database()
    {
        var (xml, repository) = PdqDatabase.Read(_ => []);
        Assert.Null(repository);
        Assert.Empty(PdqImporter.Read(xml).Packages);
    }
}
