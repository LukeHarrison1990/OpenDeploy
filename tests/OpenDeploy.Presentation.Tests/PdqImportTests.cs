using OpenDeploy.Client;
using OpenDeploy.Presentation;

namespace OpenDeploy.Presentation.Tests;

/// <summary>Bringing packages across from PDQ Deploy in the console.</summary>
public sealed class PdqImportTests
{
    private const string Export = """
        <?xml version="1.0" encoding="utf-8"?>
        <AdminArsenal.Export Code="PDQDeploy" Name="PDQ Deploy" Version="19.6.29.0" MinimumVersion="15.0">
          <Folder>
            <Children type="list">
              <Package>
                <PackageDefinition name="Definition">
                  <Steps type="list">
                    <InstallStep>
                      <FileName>\\dc1\netlogon\MSI\7z2409-x64.msi</FileName>
                      <Parameters>/q INSTALLDIR="C:\Program Files\7-Zip"</Parameters>
                      <TypeName>Install</TypeName>
                    </InstallStep>
                  </Steps>
                </PackageDefinition>
                <Name>7Zip</Name>
                <Path>Lab\7Zip</Path>
              </Package>
              <Package>
                <PackageDefinition name="Definition">
                  <Steps type="list">
                    <InstallStep>
                      <FileName>\\dc1\netlogon\missing.exe</FileName>
                      <TypeName>Install</TypeName>
                    </InstallStep>
                  </Steps>
                </PackageDefinition>
                <Name>Gone</Name>
                <Path>Lab\Gone</Path>
              </Package>
              <Package>
                <PackageDefinition name="Definition">
                  <Steps type="list">
                    <InstallStep>
                      <FileName>$(Repository)\npp.exe</FileName>
                      <Parameters>/S</Parameters>
                      <TypeName>Install</TypeName>
                    </InstallStep>
                  </Steps>
                </PackageDefinition>
                <Name>Notepad++</Name>
                <Path>Lab\Notepad++</Path>
              </Package>
            </Children>
            <Name>Lab</Name>
            <Path>Lab</Path>
          </Folder>
        </AdminArsenal.Export>
        """;

    private readonly FakeServer _server = new();
    private readonly FakeUi _ui = new();
    private readonly FakePdq _pdq = new();
    private readonly MainViewModel _main;

    public PdqImportTests()
    {
        _main = new MainViewModel(new Session(_server, _ui) { PdqDeploy = _pdq });
    }

    private sealed class FakePdq : IPdqDeploy
    {
        public bool IsInstalled { get; set; } = true;

        public string? Repository { get; set; } = @"\\pdq\Repo";

        public Task<PdqLocalExport> ExportAllAsync(CancellationToken ct = default) => Task.FromResult(new PdqLocalExport([Export], Repository));
    }

    [Fact]
    public async Task Previews_and_imports_the_ticked_packages()
    {
        await _main.StartAsync();
        _ui.OnDialog = d =>
        {
            var import = Assert.IsType<PdqImportViewModel>(d);
            Assert.True(import.CanUsePdq);
            Assert.False(import.ImportCommand.CanExecute(null));
            import.FromPdqCommand.ExecuteAsync().GetAwaiter().GetResult();

            Assert.Equal(@"\\pdq\Repo", import.Repository);
            Assert.Equal(new[] { "7Zip", "Gone", "Notepad++" }, import.Items.Select(i => i.Name));
            Assert.Equal(new[] { "Adjusted", "Can't reach installer", "Ready" }, import.Items.Select(i => i.Status));
            Assert.Equal("Already here", import.Items[2].ExistsText);
            Assert.Equal("Gone", import.Selected?.Name);                     // the first that needs a look
            Assert.Contains("can't reach", import.Selected!.NotesText, StringComparison.Ordinal);
            Assert.Contains(@"\\pdq\Repo\npp.exe", import.Items[2].StepsText, StringComparison.Ordinal);
            Assert.Contains("Lab: 3 packages", import.GroupsText, StringComparison.Ordinal);

            import.Items[1].IsChecked = false;
            Assert.StartsWith("2 packages of 3 ticked", import.SummaryText, StringComparison.Ordinal);
            import.CopyFiles = true;
            import.IfExists = "KeepBoth";
            import.ImportCommand.ExecuteAsync().GetAwaiter().GetResult();
            return false;
        };
        await _main.Packages.ImportPdqCommand.ExecuteAsync();

        var request = Assert.Single(_server.PdqImports);
        Assert.Equal(new[] { "7Zip", "Notepad++" }, request.Only);
        Assert.Equal((true, "KeepBoth", true, @"\\pdq\Repo"), (request.CopyFiles, request.IfExists, request.MakeGroups, request.Repository));
        Assert.Contains("Imported 2 packages and 1 folder (Lab)", _ui.Messages[^1].Text, StringComparison.Ordinal);
        Assert.Equal("7Zip", _main.Packages.Selected?.Name);
    }

    [Fact]
    public async Task Reads_exported_files_and_keeps_ticks_when_checking_again()
    {
        await _main.StartAsync();
        _pdq.IsInstalled = false;
        var file = Path.Combine(Path.GetTempPath(), "od-pdq-" + Guid.NewGuid().ToString("N") + ".xml");
        File.WriteAllText(file, Export);
        try
        {
            var import = new PdqImportViewModel(_main.Session);
            Assert.False(import.FromPdqCommand.CanExecute(null));
            Assert.Contains("File > Export", import.IntroText, StringComparison.Ordinal);
            _ui.FilesToPick.Add(file);
            await import.ChooseFilesCommand.ExecuteAsync();
            Assert.Equal(3, import.Items.Count);
            Assert.Equal(Path.GetFileName(file), import.SourceText);

            import.Items[0].IsChecked = false;
            import.Repository = @"D:\Repository";
            await import.RefreshCommand.ExecuteAsync();
            Assert.False(import.Items[0].IsChecked);
            Assert.Contains(@"D:\Repository\npp.exe", import.Items[2].StepsText, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task Says_when_a_file_isnt_a_PDQ_export()
    {
        await _main.StartAsync();
        var file = Path.Combine(Path.GetTempPath(), "od-pdq-" + Guid.NewGuid().ToString("N") + ".xml");
        File.WriteAllText(file, "<notes />");
        try
        {
            var import = new PdqImportViewModel(_main.Session);
            _ui.FilesToPick.Add(file);
            await import.ChooseFilesCommand.ExecuteAsync();
            Assert.Empty(import.Items);
            Assert.Contains("isn't a PDQ Deploy export", _ui.Messages[^1].Text, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(file);
        }
    }
}
