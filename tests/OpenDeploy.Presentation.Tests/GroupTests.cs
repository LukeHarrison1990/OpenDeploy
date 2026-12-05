using OpenDeploy.Client;
using OpenDeploy.Presentation;

namespace OpenDeploy.Presentation.Tests;

/// <summary>Package groups, and deploying several packages at once.</summary>
public sealed class GroupTests
{
    private readonly FakeServer _server = new();
    private readonly FakeUi _ui = new();
    private readonly MainViewModel _main;

    public GroupTests() => _main = new MainViewModel(new Session(_server, _ui));

    private static readonly string[] Targets = ["PC1", "PC2"];

    [Fact]
    public async Task Makes_edits_and_deletes_groups()
    {
        await _main.StartAsync();
        _main.Packages.Selected = _main.Packages.Items.Single(i => i.Name == "7-Zip");
        _ui.OnDialog = d =>
        {
            var editor = Assert.IsType<GroupEditorViewModel>(d);
            Assert.Equal("New package group", editor.Title);
            Assert.Equal(new[] { "7-Zip" }, editor.Selection.Names); // starts with the selected package
            Assert.False(editor.SaveCommand.CanExecute(null)); // needs a name
            editor.Name = " Starter ";
            editor.Selection.ToAdd = "notepad++";
            editor.Selection.AddCommand.Execute(null);
            editor.Selection.ContinueAfterFailure = true;
            editor.SaveCommand.ExecuteAsync().GetAwaiter().GetResult();
            return false;
        };
        await _main.Packages.NewGroupCommand.ExecuteAsync();

        var row = Assert.IsType<GroupRow>(_main.Packages.Selected);
        Assert.Same(row, _main.Packages.Items[0]); // groups are listed first
        Assert.Equal(("Starter", "2 packages", "Group", ""), (row.Name, row.StepsText, row.Source, row.Icon));
        Assert.Equal("Starter: a group of 2 packages", _main.Packages.PreviewTitle);
        Assert.Equal(new[] { "7-Zip", "Notepad++" }, _main.Packages.PreviewSteps.Select(p => p.Name));
        Assert.Equal("If a package fails on a computer", _main.Packages.SideTitle);
        Assert.Contains("next package still runs", _main.Packages.PreviewConditions[0], StringComparison.Ordinal);
        Assert.Equal("3 packages, 1 group", _main.Packages.CountText);

        _ui.OnDialog = d =>
        {
            var editor = Assert.IsType<GroupEditorViewModel>(d);
            Assert.Equal("Starter", editor.Name);
            Assert.True(editor.Selection.ContinueAfterFailure);
            editor.Name = "New PCs";
            var npp = editor.Selection.Items[1];
            Assert.False(npp.DownCommand.CanExecute(null));
            npp.UpCommand.Execute(null);
            editor.SaveCommand.ExecuteAsync().GetAwaiter().GetResult();
            return false;
        };
        await _main.Packages.EditGroupCommand.ExecuteAsync();
        var saved = Assert.Single(_server.GroupList);
        Assert.Equal(("New PCs", true), (saved.Name, saved.ContinueAfterFailure));
        Assert.Equal(new[] { "Notepad++", "7-Zip" }, saved.Packages);
        Assert.Equal("New PCs", _main.Packages.Selected?.Name);

        _ui.Answer = false;
        await _main.Packages.DeleteGroupCommand.ExecuteAsync();
        Assert.Single(_server.GroupList);
        _ui.Answer = true;
        await _main.Packages.DeleteGroupCommand.ExecuteAsync();
        Assert.Empty(_server.GroupList);
        Assert.DoesNotContain(_main.Packages.Items, i => i.IsGroup);
    }

    [Fact]
    public async Task Says_why_a_group_cant_be_saved()
    {
        _server.GroupList.Add(new GroupView("Starter", null, ["7-Zip"], false, []));
        await _main.StartAsync();
        var editor = new GroupEditorViewModel(_main.Session, ["7-Zip"], null, ["7-Zip"]) { Name = "starter" };
        await editor.SaveCommand.ExecuteAsync();
        Assert.Null(editor.Saved);
        Assert.Contains("already a group", Assert.Single(_ui.Messages).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Deploys_a_group()
    {
        _server.GroupList.Add(new GroupView("Starter", "New PCs", ["7-Zip", "Notepad++"], true, []));
        await _main.StartAsync();
        _main.Packages.Selected = _main.Packages.Items[0];
        _ui.OnDialog = d =>
        {
            var deploy = Assert.IsType<DeployViewModel>(d);
            Assert.Equal("Starter", deploy.Group?.Name);
            Assert.Contains("the group 'Starter'", deploy.GroupNote, StringComparison.Ordinal);
            Assert.Equal(new[] { "7-Zip", "Notepad++" }, deploy.Selection.Names);
            Assert.Contains("2 packages", deploy.PackageInfo, StringComparison.Ordinal);
            Assert.False(deploy.SaveAsGroupCommand.CanExecute(null)); // it already is one
            deploy.AddComputers(Targets);
            deploy.DeployCommand.ExecuteAsync().GetAwaiter().GetResult();
            return false;
        };
        await _main.Packages.DeployCommand.ExecuteAsync();

        var request = Assert.Single(_server.Started);
        Assert.Equal(("Starter", (string?)null), (request.Group, request.Package));
        Assert.Equal("Starter", _main.Deployments.Selected?.Package);
        Assert.Equal("7-Zip, Notepad++", _main.Deployments.Selected?.PackagesText);
    }

    [Fact]
    public async Task Changing_a_groups_list_makes_a_one_off()
    {
        _server.GroupList.Add(new GroupView("Starter", null, ["7-Zip", "Notepad++"], true, []));
        await _main.StartAsync();
        var dialog = new DeployViewModel(_main.Session, ["7-Zip", "Notepad++", "Printer drivers"], _server.GroupList, new DeploySelection(["7-Zip", "Notepad++"], "Starter"), Targets);
        Assert.NotNull(dialog.Group);

        dialog.Selection.ToAdd = "Printer drivers";
        dialog.Selection.AddCommand.Execute(null);
        Assert.Null(dialog.Group);
        Assert.Equal(string.Empty, dialog.GroupNote);
        dialog.Selection.Items[2].UpCommand.Execute(null);
        await dialog.DeployCommand.ExecuteAsync();

        var request = Assert.Single(_server.Started);
        Assert.Null(request.Group);
        Assert.Equal(new[] { "7-Zip", "Printer drivers", "Notepad++" }, request.Packages);
        Assert.True(request.ContinueAfterFailure); // kept from the group
    }

    [Fact]
    public async Task Picks_several_packages_and_saves_them_as_a_group()
    {
        await _main.StartAsync();
        var dialog = new DeployViewModel(_main.Session, ["7-Zip", "Notepad++", "Printer drivers"], [], null, Targets);
        Assert.False(dialog.DeployCommand.CanExecute(null));
        Assert.Equal("Add the package to deploy, or choose a group.", dialog.PackageInfo);
        var list = dialog.Selection;
        list.ToAdd = "Notepad++";
        list.AddCommand.Execute(null);
        Assert.False(list.ShowFailureChoice);
        Assert.False(dialog.SaveAsGroupCommand.CanExecute(null)); // one package isn't a group
        list.ToAdd = "notepad++";
        Assert.False(list.AddCommand.CanExecute(null)); // already there
        list.ToAdd = "7-Zip";
        list.AddCommand.Execute(null);
        Assert.True(list.ShowFailureChoice);
        Assert.True(list.ContinueAfterFailure); // carrying on is the default
        Assert.False(list.StopOnFailure);
        Assert.Equal(new[] { "1.", "2." }, list.Items.Select(i => i.Number));

        _ui.OnDialog = d =>
        {
            var editor = Assert.IsType<GroupEditorViewModel>(d);
            Assert.Equal(new[] { "Notepad++", "7-Zip" }, editor.Selection.Names);
            editor.Name = "Editors";
            editor.SaveCommand.ExecuteAsync().GetAwaiter().GetResult();
            return false;
        };
        await dialog.SaveAsGroupCommand.ExecuteAsync();
        Assert.Equal("Editors", dialog.Group?.Name);
        Assert.True(dialog.GroupsChanged);
        Assert.Single(dialog.Groups);

        list.Items[0].RemoveCommand.Execute(null);
        Assert.Null(dialog.Group);
        Assert.Equal(new[] { "1." }, list.Items.Select(i => i.Number));
    }

    [Fact]
    public async Task Redeploying_a_group_deployment_offers_the_group()
    {
        _server.GroupList.Add(new GroupView("Starter", null, ["7-Zip", "Notepad++"], false, []));
        await _main.StartAsync();
        await _server.StartDeploymentAsync(new DeploymentRequest(null, new TargetQuery(["PC1"]), Group: "Starter"));
        _server.Progress("run1", DeploymentStates.Completed, new TargetView("PC1", "Failed", "x", false, 5, []));
        await _main.Deployments.LoadAsync("run1");

        DeployViewModel? offered = null;
        _ui.OnDialog = d => (offered = (DeployViewModel)d) is null;
        await _main.Deployments.RedeployCommand.ExecuteAsync();
        Assert.Equal("Starter", offered?.Group?.Name);
        Assert.Equal(new[] { "PC1" }, offered?.Computers);
    }
}

/// <summary>Being told when a deployment finishes.</summary>
public sealed class NoticeTests
{
    private readonly FakeServer _server = new();
    private readonly FakeUi _ui = new();
    private readonly MainViewModel _main;

    public NoticeTests() => _main = new MainViewModel(new Session(_server, _ui));

    private async Task<string> StartAsync(params string[] computers)
    {
        await _main.StartAsync();
        var started = await _server.StartDeploymentAsync(new DeploymentRequest(null, new TargetQuery(computers), Packages: ["7-Zip", "Notepad++"]));
        await _main.TickAsync(); // the console sees it running
        Assert.Empty(_main.Notices);
        return started.Id;
    }

    [Fact]
    public async Task Says_which_computers_had_a_package_fail()
    {
        var id = await StartAsync("PC1", "PC2", "PC3");
        var raised = 0;
        _main.NoticeAdded += (_, _) => raised++;
        _server.Progress(id, DeploymentStates.Completed,
            new TargetView("PC1", "Success", null, false, 30, []),
            new TargetView("PC2", "Failed", "Step 1 'Install Notepad++' of Notepad++ failed: Exit code 1603", false, 40, []),
            new TargetView("PC3", "Offline", "Not reachable", false, null, []));
        await _main.TickAsync();

        var notice = Assert.Single(_main.Notices);
        Assert.Equal(1, raised);
        Assert.True(notice.IsProblem);
        Assert.Equal("7-Zip + Notepad++ finished with problems", notice.Title);
        Assert.Equal("1 worked, 1 had a problem, 1 offline.\nPC2: Step 1 'Install Notepad++' of Notepad++ failed: Exit code 1603\nPC3: offline", notice.Text);

        // Only once, however many times the console refreshes.
        await _main.TickAsync();
        await _main.RefreshAsync();
        Assert.Single(_main.Notices);

        // "Show details" opens the deployment at the first computer with a problem.
        await notice.ShowCommand.ExecuteAsync();
        Assert.Empty(_main.Notices);
        Assert.Equal(Screen.Deployments, _main.Screen);
        Assert.Equal(id, _main.Deployments.Selected?.Id);
        Assert.Equal("PC2", _main.Deployments.SelectedTarget?.Computer);
    }

    [Fact]
    public async Task Says_when_everything_worked_and_can_be_dismissed()
    {
        var id = await StartAsync("PC1", "PC2");
        _server.Progress(id, DeploymentStates.Completed,
            new TargetView("PC1", "Success", null, false, 30, []),
            new TargetView("PC2", "Success", null, false, 31, []));
        await _main.TickAsync();

        var notice = Assert.Single(_main.Notices);
        Assert.False(notice.IsProblem);
        Assert.Equal(("7-Zip + Notepad++ finished", "It worked on all 2 computers."), (notice.Title, notice.Text));
        notice.DismissCommand.Execute(null);
        Assert.Empty(_main.Notices);
    }

    [Fact]
    public void Lists_a_few_problems_then_counts_the_rest()
    {
        var targets = Enumerable.Range(1, 6).Select(i => new TargetView($"PC{i}", "Failed", "boom", false, 1, [])).ToList();
        var summary = new DeploymentSummary("x", "7-Zip", null, DateTimeOffset.Now, DateTimeOffset.Now, DeploymentStates.Completed, null, 6, 6, 0, 0, 0, 6, 0);
        var notice = Notice.For(new DeploymentView(summary, targets), _ => Task.CompletedTask, _ => { });
        var lines = notice.Text.Split('\n');
        Assert.Equal("6 had a problem.", lines[0]);
        Assert.Equal("…and 2 more.", lines[^1]);
        Assert.Equal(6, lines.Length);
    }
}
