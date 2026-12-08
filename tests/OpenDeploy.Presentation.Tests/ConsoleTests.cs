using OpenDeploy.Client;
using OpenDeploy.Presentation;

namespace OpenDeploy.Presentation.Tests;

public sealed class ConsoleTests : IDisposable
{
    private readonly FakeServer _server = new();
    private readonly FakeUi _ui = new();
    private readonly MainViewModel _main;
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "od-console-" + Guid.NewGuid().ToString("N"));

    public ConsoleTests()
    {
        _main = new MainViewModel(new Session(_server, _ui));
        System.IO.Directory.CreateDirectory(_temp);
    }

    public void Dispose() => System.IO.Directory.Delete(_temp, true);

    [Fact]
    public async Task Loads_everything_and_previews_the_selected_package()
    {
        await _main.StartAsync();
        Assert.True(_main.Session.IsConnected);
        Assert.Contains("DEPLOY01", _main.Session.ServerText, StringComparison.Ordinal);
        Assert.Equal(new[] { "7-Zip", "Notepad++", "Printer drivers" }, _main.Packages.Items.Select(p => p.Name));
        Assert.Equal("Library (7zip.7zip)", _main.Packages.Items[0].Source);
        Assert.Equal("Your package", _main.Packages.Items[2].Source);
        Assert.False(_main.Packages.HasPreview);

        _main.Packages.Selected = _main.Packages.Items[0];
        Assert.Equal("7-Zip 24.09: 2 steps, 1 file", _main.Packages.PreviewTitle);
        Assert.Equal(new[] { "Architecture is x64" }, _main.Packages.PreviewConditions);
        Assert.Equal("Turned off. Only when: Nobody is logged on", _main.Packages.PreviewSteps[1].Notes);

        _main.Packages.Selected = _main.Packages.Items[2];
        Assert.Equal(new[] { "None: runs on every computer" }, _main.Packages.PreviewConditions);
        Assert.Equal("Ready", _main.Session.StatusText);
    }

    [Fact]
    public async Task Filters_packages_by_every_word()
    {
        await _main.StartAsync();
        _main.Packages.Filter = "winget";
        Assert.Equal(2, _main.Packages.Items.Count);
        _main.Packages.Filter = "text  notepad";
        Assert.Equal("Notepad++", Assert.Single(_main.Packages.Items).Name);
        Assert.Equal("1 found of 3 packages", _main.Packages.CountText);

        // Reloading keeps the filter and the selection.
        _main.Packages.Selected = _main.Packages.Items[0];
        await _main.RefreshAsync();
        Assert.Equal("Notepad++", _main.Packages.Selected?.Name);
        Assert.NotNull(_main.Packages.Detail);
    }

    [Fact]
    public async Task Shows_a_banner_when_the_server_is_down_and_reconnects_by_itself()
    {
        _server.Down = true;
        await _main.StartAsync();
        Assert.False(_main.Session.IsConnected);
        Assert.Contains("isn't running", _main.Session.ConnectionError, StringComparison.Ordinal);
        Assert.Empty(_ui.Messages); // a banner, not a message box
        Assert.False(_main.DeployCommand.CanExecute(null));

        await _main.TickAsync();
        Assert.False(_main.Session.IsConnected);

        _server.Down = false;
        await _main.TickAsync();
        Assert.True(_main.Session.IsConnected);
        Assert.Null(_main.Session.ConnectionError);
        Assert.Equal(3, _main.Packages.Items.Count);
    }

    [Fact]
    public async Task Deploys_the_selected_package_and_follows_it()
    {
        await _main.StartAsync();
        _main.Packages.Selected = _main.Packages.Items[0];
        _ui.OnDialog = d =>
        {
            var deploy = Assert.IsType<DeployViewModel>(d);
            Assert.Equal("7-Zip", deploy.Package);
            Assert.Contains("CONTOSO\\svc-opendeploy", deploy.RunAsText, StringComparison.Ordinal);
            Assert.False(deploy.DeployCommand.CanExecute(null)); // no computers yet
            deploy.TargetsText = "pc1, PC2\r\npc1; pc3";
            Assert.Equal("3 computers", deploy.CountText);
            deploy.ThrottleText = "4";
            deploy.KeepFiles = true;
            deploy.DeployCommand.ExecuteAsync().GetAwaiter().GetResult();
            return false;
        };

        await _main.Packages.DeployCommand.ExecuteAsync();

        var request = Assert.Single(_server.Started);
        Assert.Equal("7-Zip", request.Package);
        Assert.Equal(new[] { "pc1", "PC2", "pc3" }, request.Targets.Computers);
        Assert.Equal(((int?)4, (int?)null, (int?)20, true), (request.ThrottleLimit, request.TimeoutMinutes, request.RebootTimeoutMinutes, request.KeepRemoteFiles));

        Assert.Equal(Screen.Deployments, _main.Screen);
        Assert.True(_main.ShowDeployments);
        var row = _main.Deployments.Selected;
        Assert.NotNull(row);
        Assert.Equal(("run1", "Running"), (row.Id, row.Status));
        Assert.Equal(3, _main.Deployments.Targets.Count);
        Assert.True(_main.HasRunning);
        Assert.Equal("1 running", _main.RunningText);
    }

    [Fact]
    public async Task Deploy_dialog_checks_its_numbers_and_the_package()
    {
        _server.Problems["Printer drivers"] = ["The file 'hp.inf' is missing."];
        await _main.StartAsync();
        var session = _main.Session;
        var dialog = new DeployViewModel(session, ["7-Zip", "Printer drivers"], null, new DeploySelection(["printer DRIVERS"]), ["PC1"]);
        Assert.Equal("Printer drivers", dialog.Package);
        Assert.True(dialog.HasProblems);
        Assert.Contains("hp.inf", dialog.ProblemsText, StringComparison.Ordinal);
        Assert.False(dialog.DeployCommand.CanExecute(null));

        dialog.Package = "7-Zip";
        Assert.False(dialog.HasProblems);
        Assert.Contains("Only runs where: Architecture is x64", dialog.PackageInfo, StringComparison.Ordinal);
        dialog.RebootTimeoutText = "999";
        await dialog.DeployCommand.ExecuteAsync();
        Assert.Empty(_server.Started);
        Assert.Contains("from 1 to 240", Assert.Single(_ui.Messages).Text, StringComparison.Ordinal);

        dialog.RebootTimeoutText = "";
        dialog.TimeoutText = " 45 ";
        var closed = false;
        dialog.CloseRequested += (_, ok) => closed = ok;
        await dialog.DeployCommand.ExecuteAsync();
        Assert.True(closed);
        Assert.Equal("run1", dialog.StartedId);
        Assert.Equal(((int?)45, (int?)null), (_server.Started[0].TimeoutMinutes, _server.Started[0].RebootTimeoutMinutes));
    }

    [Fact]
    public async Task Adds_computers_from_a_file_and_from_Active_Directory()
    {
        await _main.StartAsync();
        var dialog = new DeployViewModel(_main.Session, ["7-Zip"], null, new DeploySelection(["7-Zip"]), ["PC9"]);

        _ui.File = Path.Combine(_temp, "pcs.csv");
        File.WriteAllLines(_ui.File, ["Name,OS", "\"PC1\",Windows 11", "# a comment", "", "pc9,Windows 10"]);
        dialog.AddFromFileCommand.Execute(null);
        Assert.Equal(new[] { "PC1", "PC9" }, dialog.Computers);

        File.WriteAllText(_ui.File, "Name\n");
        dialog.AddFromFileCommand.Execute(null);
        Assert.Contains("No computer names", _ui.Messages[^1].Text, StringComparison.Ordinal);

        _ui.OnDialog = d =>
        {
            var ad = Assert.IsType<DirectoryPickerViewModel>(d);
            ad.Loaded.GetAwaiter().GetResult();
            ad.Roots[0].Children.Single(c => c.Name == "Lab PCs").IsSelected = true;
            ad.AddCommand.ExecuteAsync().GetAwaiter().GetResult();
            ad.OkCommand.Execute(null);
            return false;
        };
        dialog.AddFromDirectoryCommand.Execute(null);
        Assert.Equal(new[] { "lab-01.contoso.com", "lab-02.contoso.com", "PC1", "PC9" }, dialog.Computers);
    }

    [Fact]
    public async Task Browses_Active_Directory_and_adds_computers_OUs_and_groups()
    {
        await _main.StartAsync();
        var ad = new DirectoryPickerViewModel(_main.Session);
        await ad.Loaded;

        // The domain opens by itself, showing OUs and groups; OUs open when expanded.
        var domain = Assert.Single(ad.Roots);
        Assert.True(domain.IsExpanded);
        Assert.Equal(new[] { "Workstations", "Lab PCs" }, domain.Children.Select(c => c.Name));
        var ou = domain.Children[0];
        Assert.True(Assert.Single(ou.Children).IsPlaceholder);
        ou.IsExpanded = true;
        await ou.Loading;
        Assert.Equal(new[] { "PC-001", "PC-OLD" }, ou.Children.Select(c => c.Name));
        Assert.True(ou.Children[1].Disabled);
        Assert.False(ad.OkCommand.CanExecute(null));

        // A whole OU: enabled computers only, unless asked.
        ou.IsSelected = true;
        Assert.Same(ou, ad.Current);
        await ad.AddCommand.ExecuteAsync();
        Assert.Equal(new[] { "pc-001.contoso.com" }, ad.Results);
        Assert.Equal("Added 1 computer from Workstations.", ad.Message);
        ad.IncludeDisabled = true;
        await ad.AddCommand.ExecuteAsync();
        Assert.Equal(new[] { "pc-001.contoso.com", "pc-old.contoso.com" }, ad.Results);
        Assert.Equal("Added 1 computer from Workstations (1 already in the list).", ad.Message);

        // A single computer that's already there.
        ou.Children[0].IsSelected = true;
        await ad.AddCommand.ExecuteAsync();
        Assert.Equal("PC-001 is already in the list.", ad.Message);

        // Search, then add a group from the results.
        ad.SearchText = "lab";
        await ad.SearchCommand.ExecuteAsync();
        Assert.True(ad.IsSearching);
        var lab = Assert.Single(ad.SearchResults);
        Assert.Equal("Group in Groups", lab.Where);
        Assert.Same(lab, ad.Current);
        await ad.AddCommand.ExecuteAsync();
        Assert.Equal(4, ad.Chosen.Count);
        Assert.Equal("4 computers", ad.CountText);
        ad.SearchText = "";
        Assert.False(ad.IsSearching);
        Assert.Same(ou.Children[0], ad.Current);

        // Remove what's ticked.
        ad.Chosen[0].IsSelected = true;
        ad.Chosen[1].IsSelected = true;
        ad.RemoveCommand.Execute(null);
        Assert.Equal(new[] { "pc-001.contoso.com", "pc-old.contoso.com" }, ad.Results);

        // An LDAP filter, for anything the tree can't express.
        ad.Filter = "(operatingSystem=*Windows 11*)";
        await ad.AddFilterCommand.ExecuteAsync();
        Assert.Equal("(operatingSystem=*Windows 11*)", Assert.Single(_server.Resolved).ActiveDirectory!.Filter);
        Assert.Contains("LAB-01", ad.Results);

        var closed = false;
        ad.CloseRequested += (_, ok) => closed = ok;
        ad.OkCommand.Execute(null);
        Assert.True(closed);
    }

    [Fact]
    public async Task Adding_a_whole_domain_asks_first()
    {
        await _main.StartAsync();
        var ad = new DirectoryPickerViewModel(_main.Session);
        await ad.Loaded;
        ad.Roots[0].IsSelected = true;
        _ui.Answer = false;
        await ad.AddCommand.ExecuteAsync();
        Assert.Empty(_server.Expanded);
        _ui.Answer = true;
        await ad.AddCommand.ExecuteAsync();
        Assert.Single(_server.Expanded);
    }

    [Fact]
    public async Task Follows_a_running_deployment_without_losing_the_selection()
    {
        await _main.StartAsync();
        await _server.StartDeploymentAsync(new DeploymentRequest("7-Zip", new TargetQuery(["PC1", "PC2"])));
        await _main.TickAsync(); // notices the new deployment
        var row = Assert.Single(_main.Deployments.Items);
        _main.Deployments.Selected = row;
        _main.Deployments.SelectedTarget = _main.Deployments.Targets[0];
        Assert.Equal("Steps on PC1", _main.Deployments.StepsTitle);
        Assert.False(_main.Deployments.RedeployCommand.CanExecute(null)); // still running
        Assert.True(_main.Deployments.CancelCommand.CanExecute(null));

        var step = new StepView(0, "Install 7-Zip", "Install", "Failed", 1603, "Exit code 1603", "MSI log...", 12);
        _server.Progress("run1", DeploymentStates.Completed,
            new TargetView("PC1", "Failed", "Install 7-Zip failed", false, 20, [step]),
            new TargetView("PC2", "Offline", "Not reachable", false, null, []));
        await _main.TickAsync();

        Assert.Same(row, _main.Deployments.Selected);
        Assert.Equal("Failed", row.Status);
        Assert.Equal("2/2", row.DoneText);
        Assert.Equal("PC1", _main.Deployments.SelectedTarget?.Computer);
        Assert.Equal("Install 7-Zip failed", _main.Deployments.Output);
        var s = Assert.Single(_main.Deployments.Steps);
        Assert.Equal((1, "1603", "12s"), (s.No, s.ExitCode, s.DurationText));
        _main.Deployments.SelectedStep = s;
        Assert.Equal("Exit code 1603\n\nMSI log...", _main.Deployments.Output);
        Assert.False(_main.Deployments.AnyRunning);
        Assert.False(_main.Deployments.CancelCommand.CanExecute(null));

        // Redeploy offers just the failed and offline computers.
        Assert.Equal("Redeploy to 2 failed / offline computers", _main.Deployments.RedeployText);
        DeployViewModel? offered = null;
        _ui.OnDialog = d => (offered = (DeployViewModel)d) is null;
        await _main.Deployments.RedeployCommand.ExecuteAsync();
        Assert.Equal("7-Zip", offered?.Package);
        Assert.Equal(new[] { "PC1", "PC2" }, offered?.Computers);
    }

    [Fact]
    public async Task Cancels_only_after_asking()
    {
        await _main.StartAsync();
        await _server.StartDeploymentAsync(new DeploymentRequest("7-Zip", new TargetQuery(["PC1"])));
        await _main.Deployments.LoadAsync("run1");
        _ui.Answer = false;
        await _main.Deployments.CancelCommand.ExecuteAsync();
        Assert.Empty(_server.Cancelled);
        _ui.Answer = true;
        await _main.Deployments.CancelCommand.ExecuteAsync();
        Assert.Equal(new[] { "run1" }, _server.Cancelled);
    }

    [Fact]
    public async Task Imports_from_the_library()
    {
        await _main.StartAsync();
        _main.Screen = Screen.Library;
        var lib = _main.Library;
        Assert.Equal(3, lib.Items.Count);
        Assert.Equal("Imported", lib.Items.Single(i => i.Id == "7zip.7zip").ImportedText);
        Assert.False(lib.ImportCommand.CanExecute(null));

        lib.Search = "browsers";
        await lib.SearchTask;
        Assert.Equal(2, lib.Items.Count);
        lib.Items.Single(i => i.Name == "Firefox").IsChecked = true;
        Assert.Equal("1 package ticked.", lib.SelectedText);
        lib.ImportId = " Bad.Id ";
        lib.Architecture = "arm64";
        lib.PreferType = "EXE";
        lib.VersionCheck = false;
        await lib.ImportCommand.ExecuteAsync();

        var request = Assert.Single(_server.Imports);
        Assert.Equal(new[] { "Mozilla.Firefox", "Bad.Id" }, request.Ids);
        Assert.Equal(("arm64", "exe", false), (request.Architecture, request.PreferType, request.VersionCheck));
        var (text, kind) = Assert.Single(_ui.Messages);
        Assert.Equal(MessageKind.Warning, kind);
        Assert.Contains("Firefox 1.0", text, StringComparison.Ordinal);
        Assert.Contains("Bad.Id: Not found", text, StringComparison.Ordinal);

        // The new package is listed, and marked as imported.
        Assert.Contains(_main.Packages.Items, p => p.Name == "Firefox");
        Assert.Equal("Imported", lib.Items.Single(i => i.Name == "Firefox").ImportedText);
        Assert.False(lib.Items.Single(i => i.Name == "Firefox").IsChecked);
        Assert.Equal(string.Empty, lib.ImportId);
    }

    [Fact]
    public async Task Asks_before_reimporting()
    {
        await _main.StartAsync();
        _main.Screen = Screen.Library;
        _main.Library.Items.Single(i => i.Id == "7zip.7zip").IsChecked = true;
        _ui.Answer = false;
        await _main.Library.ImportCommand.ExecuteAsync();
        Assert.Contains("Already in your packages", Assert.Single(_ui.Questions), StringComparison.Ordinal);
        Assert.Empty(_server.Imports);
    }

    [Fact]
    public async Task Checks_for_and_applies_updates()
    {
        _server.UpdateViews.Add(new UpdateView("Notepad++", "Notepad++.Notepad++", "8.7", "8.8", true, false, null));
        _server.UpdateViews.Add(new UpdateView("7-Zip", "7zip.7zip", "24.09", "24.09", false, false, null));
        await _main.StartAsync();
        var lib = _main.Library;
        Assert.False(lib.UpdateAllCommand.CanExecute(null));

        await lib.CheckUpdatesCommand.ExecuteAsync();
        Assert.Equal(new[] { "Update available", "Up to date" }, lib.Updates.Select(u => u.Status));
        Assert.Equal("1 update available.", lib.UpdatesText);
        lib.Updates[1].IsChecked = true; // nothing to update, so it can't be ticked
        Assert.False(lib.Updates[1].IsChecked);
        Assert.False(lib.UpdateSelectedCommand.CanExecute(null));

        await lib.UpdateAllCommand.ExecuteAsync();
        Assert.Equal(new[] { "Up to date", "Updated" }, lib.Updates.Select(u => u.Status).Order(StringComparer.Ordinal));
        Assert.Equal("Everything is up to date.", lib.UpdatesText);
    }

    [Fact]
    public async Task Shows_the_servers_reasons()
    {
        await _main.StartAsync();
        var dialog = new DeployViewModel(_main.Session, ["Ghost"], null, new DeploySelection(["Ghost"]), ["PC1"]);
        await dialog.DeployCommand.ExecuteAsync();
        Assert.Null(dialog.StartedId);
        Assert.True(_main.Session.IsConnected);
        var (text, kind) = Assert.Single(_ui.Messages);
        Assert.Equal(("There's no package called 'Ghost'.", MessageKind.Warning), (text, kind));
    }

    [Fact]
    public async Task Opens_the_data_folder_and_help()
    {
        Assert.False(_main.OpenDataFolderCommand.CanExecute(null));
        await _main.StartAsync();
        _main.OpenDataFolderCommand.Execute(null);
        _main.HelpCommand.Execute(null);
        Assert.Equal(new[] { @"C:\ProgramData\OpenDeploy", MainViewModel.HelpUrl }, _ui.Opened);
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData(4.4, "4s")]
    [InlineData(65.0, "1m 05s")]
    [InlineData(3725.0, "1h 02m")]
    public void Formats_durations(double? seconds, string expected) => Assert.Equal(expected, Format.Duration(seconds));

    [Fact]
    public void Formats_counts() => Assert.Equal(("1 computer", "2 computers"), (Format.Count(1, "computer"), Format.Count(2, "computer")));
}
