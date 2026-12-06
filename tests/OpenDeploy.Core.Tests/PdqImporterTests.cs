using OpenDeploy.Core.Import;
using OpenDeploy.Core.Packages;

namespace OpenDeploy.Core.Tests;

/// <summary>Reading PDQ Deploy 19 exports (the fixtures are real exports, with addresses changed).</summary>
public sealed class PdqImporterTests
{
    private static PdqExport Sample(string name, string? repository = PdqImporter.DefaultRepository) =>
        PdqImporter.Read(Fixtures.Read("pdq", name), repository);

    [Fact]
    public void Reads_a_single_package()
    {
        var export = Sample("single-deployment.xml");

        var p = Assert.Single(export.Packages);
        Assert.Null(p.Folder);
        Assert.Equal("Desktop Alert", p.Definition.Name);
        Assert.Empty(p.Definition.Conditions);          // "any OS, whoever's logged on, no collection"
        var step = Assert.Single(p.Definition.Steps);
        Assert.Equal((StepTypes.Install, @"\\dc1\netlogon\MSI\DesktopAlertClient.5.2.25.25.msi", "Install Desktop Alert"), (step.Type, step.File, step.Name));
        Assert.StartsWith("URL=https://alerts.example.org/", step.Parameters, StringComparison.Ordinal);
        Assert.Equal(new long[] { 0, 1641, 3010, 2359302 }, step.SuccessCodes);
        Assert.Equal(ErrorMode.Stop, step.ErrorMode);
        Assert.Empty(step.Conditions);
        Assert.Empty(p.Check);
        Assert.Empty(p.Adjusted);
        Assert.Empty(export.Groups());
    }

    [Fact]
    public void Reads_a_folder_as_a_group()
    {
        var export = Sample("GroupDeployment.xml");

        Assert.Equal(14, export.Packages.Count);
        Assert.All(export.Packages, p => Assert.Equal("New PC Deployment", p.Folder));
        var group = Assert.Single(export.Groups());
        Assert.Equal("New PC Deployment", group.Name);
        Assert.Equal(14, group.Packages.Count);
        Assert.True(group.ContinueAfterFailure);
        Assert.Empty(export.Ignored);
    }

    [Fact]
    public void Resolves_the_repository_and_keeps_windows_versions()
    {
        var net = Sample("GroupDeployment.xml", @"\\pdq\Repository\").Packages.Single(p => p.Definition.Name.StartsWith("Microsoft .NET", StringComparison.Ordinal));

        var step = Assert.Single(net.Definition.Steps);
        Assert.Equal(@"\\pdq\Repository\Microsoft\NETFramework\.NET 4.8\4.8.04115\ndp48-x86-x64-allos-enu.exe", step.File);
        Assert.Equal("/q /norestart", step.Parameters);   // an EXE: its switches are its own
        Assert.Equal("Install .NET Framework", step.Name);
        Assert.Null(step.SuccessCodes);                   // PDQ's were the usual ones
        var os = Assert.Single(step.Conditions);
        Assert.Equal(ConditionTypes.OS, os.Type);
        Assert.Equal(["Windows7", "Server2008R2", "Server2012", "Windows81", "Server2012R2", "Windows10", "Server2016", "Server2019"], os.Release);
        Assert.Equal("4.8.04115", net.Definition.Version);
    }

    [Fact]
    public void Takes_quiet_switches_out_of_MSI_parameters()
    {
        var packages = Sample("GroupDeployment.xml").Packages;
        var sevenZip = packages.Single(p => p.Definition.Name == "7Zip");
        Assert.Equal("INSTALLDIR=\"C:\\Program Files\\7-Zip\"", sevenZip.Definition.Steps[0].Parameters);
        Assert.Contains(sevenZip.Adjusted, a => a.Contains("removed /q", StringComparison.Ordinal));

        var action1 = packages.Single(p => p.Definition.Name == "Action1 Agent");
        Assert.Null(action1.Definition.Steps[0].Parameters);

        var paint = packages.Single(p => p.Definition.Name == "Paint.NET");
        Assert.Equal("CHECKFORUPDATES=0", paint.Definition.Steps[0].Parameters);
        Assert.Empty(paint.Adjusted);

        // Quotes and switches inside an EXE's own parameters are left alone.
        var casio = packages.Single(p => p.Definition.Name == "Casio 1");
        Assert.Equal("/l\"1033\" /s /v\"/qn ISX_IP=10.0.0.5\"", casio.Definition.Steps[0].Parameters);
    }

    [Theory]
    [InlineData("/q", null)]
    [InlineData("/qn /norestart ALLUSERS=1", "ALLUSERS=1")]
    [InlineData("-quiet REBOOT=ReallySuppress", "REBOOT=ReallySuppress")]
    [InlineData("/qb! /passive X=1", "/qb! X=1")]
    [InlineData("TARGETDIR=\"C:\\q\" /QN", "TARGETDIR=\"C:\\q\"")]
    public void Cleans_msi_switches(string before, string? after) =>
        Assert.Equal(after, PdqImporter.CleanMsiParameters(before));

    [Fact]
    public void Imported_packages_are_valid_packages()
    {
        foreach (var p in Sample("GroupDeployment.xml").Packages)
        {
            var text = PackageYaml.Serialize(p.Definition);
            Assert.Equal(p.Definition.Steps.Count, PackageYaml.Parse(text).Steps.Count);
        }
    }

    [Fact]
    public void Brings_across_other_step_types_and_flags_what_it_cant()
    {
        const string xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <AdminArsenal.Export Code="PDQDeploy" Name="PDQ Deploy" Version="19.6.29.0" MinimumVersion="15.0">
              <Package>
                <PackageDefinition name="Definition">
                  <Conditions type="list" />
                  <Steps type="list">
                    <CommandStep>
                      <Command>cscript.exe //b "$(Repository)\IBM\install.js" /Q</Command>
                      <Files>$(Repository)\IBM\install.js</Files>
                      <SuccessCodes>0</SuccessCodes>
                      <RunAs>LoggedOnUser</RunAs>
                      <Conditions type="list">
                        <PackageStepCondition>
                          <Directory>C:\Program Files (x86)\Java</Directory>
                          <FileConditionMode>Exists</FileConditionMode>
                          <Filename>java.exe</Filename>
                          <TypeName>File</TypeName>
                        </PackageStepCondition>
                        <PackageStepCondition>
                          <IsUserLoggedOn>OnlyRunIfNoUserIsLoggedOn</IsUserLoggedOn>
                          <TypeName>LoggedOnUser</TypeName>
                        </PackageStepCondition>
                        <PackageStepCondition>
                          <ConditionMode>Include</ConditionMode>
                          <InventoryCollectionName>Laptops</InventoryCollectionName>
                          <TypeName>Collection</TypeName>
                        </PackageStepCondition>
                      </Conditions>
                      <ErrorMode>Continue</ErrorMode>
                      <Title>Install IBM ACS (cmd)</Title>
                      <TypeName>Command</TypeName>
                      <IsEnabled value="true" />
                    </CommandStep>
                    <FileCopyStep>
                      <Source>$(Repository)\IBM\ACS.lnk</Source>
                      <Target>%public%\desktop\</Target>
                      <Title>ACS icon</Title>
                      <TypeName>FileCopy</TypeName>
                      <IsEnabled value="false" />
                    </FileCopyStep>
                    <RebootStep><TypeName>Reboot</TypeName></RebootStep>
                    <ScanStep><TypeName>Scan</TypeName></ScanStep>
                    <WakeStep><TypeName>WakeOnLan</TypeName></WakeStep>
                  </Steps>
                  <Timeout value="90" />
                  <UseCustomTimeout value="true" />
                </PackageDefinition>
                <Name>IBM ACS</Name>
                <Path>Office\IBM ACS</Path>
              </Package>
              <TargetList><Name>Lab</Name></TargetList>
            </AdminArsenal.Export>
            """;
        var export = PdqImporter.Read(xml, @"D:\Repo");
        var p = Assert.Single(export.Packages);
        Assert.Equal("Office", p.Folder);
        Assert.Equal(90, p.Definition.Options.TimeoutMinutes);
        Assert.Equal(new[] { StepTypes.Command, StepTypes.FileCopy, StepTypes.Reboot }, p.Definition.Steps.Select(s => s.Type));

        var cmd = p.Definition.Steps[0];
        Assert.Equal("cscript.exe //b \"D:\\Repo\\IBM\\install.js\" /Q", cmd.Command);
        Assert.Equal(ErrorMode.Continue, cmd.ErrorMode);
        Assert.Equal(new long[] { 0 }, cmd.SuccessCodes);
        Assert.Equal(@"C:\Program Files (x86)\Java\java.exe", cmd.Conditions[0].Path);
        Assert.Equal("NotLoggedOn", cmd.Conditions[1].State);
        Assert.Equal(2, cmd.Conditions.Count);

        var copy = p.Definition.Steps[1];
        Assert.Equal((@"D:\Repo\IBM\ACS.lnk", @"%public%\desktop\", false), (copy.Source, copy.Destination, copy.Enabled));

        Assert.Contains(p.Check, c => c.Contains("LoggedOnUser", StringComparison.Ordinal));
        Assert.Contains(p.Check, c => c.Contains("Laptops", StringComparison.Ordinal));
        Assert.Contains(p.Check, c => c.Contains("WakeOnLan", StringComparison.Ordinal));
        Assert.Contains(p.Check, c => c.Contains("copied these files", StringComparison.Ordinal));
        Assert.Contains(p.Adjusted, a => a.Contains("scan", StringComparison.Ordinal));
        Assert.Single(export.Ignored);
    }

    [Fact]
    public void Says_when_it_isnt_a_PDQ_Deploy_export()
    {
        Assert.Throws<FormatException>(() => PdqImporter.Read("<Something />"));
        Assert.Throws<FormatException>(() => PdqImporter.Read("<AdminArsenal.Export Code=\"PDQInventory\" Name=\"PDQ Inventory\" />"));
        Assert.Throws<System.Xml.XmlException>(() => PdqImporter.Read("<!DOCTYPE x [<!ENTITY e \"boom\">]><AdminArsenal.Export Code=\"PDQDeploy\">&e;</AdminArsenal.Export>"));
    }
}
