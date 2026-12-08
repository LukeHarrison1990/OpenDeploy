using OpenDeploy.Presentation;

namespace OpenDeploy.Presentation.Tests;

/// <summary>Exporting packages to a file, and importing them on another server.</summary>
public sealed class ExportImportTests : IDisposable
{
    private readonly FakeServer _server = new();
    private readonly FakeUi _ui = new();
    private readonly MainViewModel _main;
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "od-export-" + Guid.NewGuid().ToString("N"));

    public ExportImportTests()
    {
        _main = new MainViewModel(new Session(_server, _ui));
        Directory.CreateDirectory(_temp);
    }

    public void Dispose() => Directory.Delete(_temp, true);

    [Fact]
    public async Task Exports_the_ticked_packages_to_a_file()
    {
        await _main.StartAsync();
        _main.Packages.Selected = _main.Packages.Items.Single(i => i.Name == "7-Zip");
        _ui.SaveTo = Path.Combine(_temp, "7-Zip.odpack");
        _ui.OnDialog = d =>
        {
            var export = Assert.IsType<ExportViewModel>(d);
            Assert.Equal(new[] { "7-Zip" }, export.Rows.Where(r => r.IsChecked).Select(r => r.Name));   // the selected one
            export.Rows.Single(r => r.Name == "Notepad++").IsChecked = true;
            Assert.StartsWith("2 packages and 0 folders ticked", export.SummaryText, StringComparison.Ordinal);
            export.IncludeFiles = false;
            export.ExportCommand.ExecuteAsync().GetAwaiter().GetResult();
            return false;
        };
        _main.Packages.ExportCommand.Execute(null);

        var request = Assert.Single(_server.Exports);
        Assert.Equal(new[] { "7-Zip", "Notepad++" }, request.Packages);
        Assert.False(request.IncludeFiles);
        Assert.Equal("OpenDeploy packages.odpack", _ui.SuggestedNames[^1]);   // more than one
        Assert.Equal("PK fake", File.ReadAllText(_ui.SaveTo));
        Assert.False(File.Exists(_ui.SaveTo + ".part"));
        Assert.Contains("Hello: left out", _ui.Messages[^1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Imports_an_OpenDeploy_export()
    {
        await _main.StartAsync();
        var file = Path.Combine(_temp, "lab.odpack");
        File.WriteAllText(file, "Acme\n7-Zip\n");
        _ui.File = file;
        _ui.OnDialog = d =>
        {
            var import = Assert.IsType<ArchiveImportViewModel>(d);
            Assert.False(import.IsPdq);
            Assert.Equal("lab.odpack", import.SourceText);
            Assert.Contains("includes the packages' installers", import.IntroText, StringComparison.Ordinal);
            Assert.Equal(new[] { "", "Already here" }, import.Items.Select(i => i.ExistsText));
            import.Items[1].IsChecked = false;
            import.MakeGroups = false;
            import.ImportCommand.ExecuteAsync().GetAwaiter().GetResult();
            return false;
        };
        await _main.Packages.ImportCommand.ExecuteAsync();

        var request = Assert.Single(_server.ArchiveImports);
        Assert.Equal("0123456789abcdef0123456789abcdef", request.Id);
        Assert.Equal(new[] { "Acme" }, request.Only);
        Assert.False(request.MakeGroups);
        Assert.StartsWith("Imported 1 package.", _ui.Messages[^1].Text, StringComparison.Ordinal);
        Assert.Equal("Acme", _main.Packages.Selected?.Name);
    }

    [Fact]
    public async Task Sends_PDQ_files_to_the_PDQ_import()
    {
        await _main.StartAsync();
        var file = Path.Combine(_temp, "x.xml");
        File.WriteAllText(file, "<AdminArsenal.Export Code=\"PDQDeploy\" Name=\"PDQ Deploy\"><Package><Name>One</Name></Package></AdminArsenal.Export>");
        _ui.File = file;
        ImportViewModel? shown = null;
        _ui.OnDialog = d =>
        {
            shown = Assert.IsType<PdqImportViewModel>(d);
            return false;
        };
        await _main.Packages.ImportCommand.ExecuteAsync();
        Assert.Equal("One", Assert.Single(shown!.Items).Name);
        Assert.Contains("No steps", shown.Items[0].NotesText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Says_when_a_file_cant_be_imported()
    {
        await _main.StartAsync();
        var file = Path.Combine(_temp, "empty.odpack");
        File.WriteAllText(file, "");
        _ui.File = file;
        var opened = false;
        _ui.OnDialog = _ => opened = true;
        await _main.Packages.ImportCommand.ExecuteAsync();
        Assert.False(opened);
        Assert.Contains("isn't an OpenDeploy export", _ui.Messages[^1].Text, StringComparison.Ordinal);
    }
}
