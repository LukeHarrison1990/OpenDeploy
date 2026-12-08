using OpenDeploy.Client;
using OpenDeploy.Presentation;

namespace OpenDeploy.Presentation.Tests;

/// <summary>Package folders as a tree, moving things between them, and deploying them.</summary>
public sealed class FolderTreeTests
{
    private readonly FakeServer _server = new();
    private readonly FakeUi _ui = new();
    private readonly MainViewModel _main;

    public FolderTreeTests() => _main = new MainViewModel(new Session(_server, _ui));

    private static readonly string[] Targets = ["PC1", "PC2"];

    private PackagesViewModel Packages => _main.Packages;

    private IEnumerable<string> Shown => Packages.Items.Select(r => new string(' ', r.Depth * 2) + r.Name + (r is FolderRow ? "/" : string.Empty));

    private PackageListRow Row(string name) => Packages.Items.Single(r => r.Name == name);

    /// <summary>The fake server's packages: 7-Zip, Notepad++, Printer drivers.</summary>
    private async Task StartWithFoldersAsync()
    {
        _server.GroupList.Add(new GroupView("Utilities", null, ["Notepad++", "7-Zip"], true, []));
        _server.GroupList.Add(new GroupView("Editors", null, [], true, [], "Utilities"));
        await _main.StartAsync();
    }

    [Fact]
    public async Task Shows_folders_closed_then_open_with_their_packages_inside()
    {
        await StartWithFoldersAsync();
        Assert.Equal(new[] { "Utilities/", "Printer drivers" }, Shown);
        var folder = Assert.IsType<FolderRow>(Packages.Items[0]);
        Assert.Equal(("2 packages", false, "\uE76C"), (folder.CountText, folder.IsExpanded, folder.Chevron));
        Assert.Equal("3 packages, 2 folders", Packages.CountText);

        folder.ToggleCommand.Execute(null);
        Assert.Equal(new[] { "Utilities/", "  Editors/", "  Notepad++", "  7-Zip", "Printer drivers" }, Shown);
        Assert.Equal(18, Row("7-Zip").Indent);
        Assert.Equal("Utilities", ((PackageRow)Row("7-Zip")).Folder);

        Packages.SetExpanded("Utilities", false);
        Assert.Equal(new[] { "Utilities/", "Printer drivers" }, Shown);
    }

    [Fact]
    public async Task Stays_open_and_selected_after_a_reload()
    {
        await StartWithFoldersAsync();
        Packages.Select("7-Zip", group: false);   // opens the folder it's in
        Assert.Equal("7-Zip", Packages.Selected?.Name);
        await Packages.LoadAsync();
        Assert.Equal("7-Zip", Packages.Selected?.Name);
        Assert.Contains("  7-Zip", Shown);
    }

    [Fact]
    public async Task Filtering_opens_the_folders_with_matches()
    {
        await StartWithFoldersAsync();
        Packages.Filter = "zip";
        Assert.Equal(new[] { "Utilities/", "  7-Zip" }, Shown);
        Assert.Equal("1 found of 3 packages, 2 folders", Packages.CountText);
        Packages.Filter = "editors";
        Assert.Equal(new[] { "Utilities/", "  Editors/" }, Shown);
        Packages.Filter = string.Empty;
        Assert.Equal(new[] { "Utilities/", "Printer drivers" }, Shown);
    }

    [Fact]
    public async Task Makes_a_folder_inside_the_selected_one_with_the_selected_packages()
    {
        await StartWithFoldersAsync();
        Packages.Select("Notepad++", group: false);
        _ui.OnDialog = d =>
        {
            var editor = Assert.IsType<GroupEditorViewModel>(d);
            Assert.Equal("New folder in 'Utilities'", editor.Title);
            Assert.Equal(new[] { "Notepad++" }, editor.Selection.Names);
            Assert.False(editor.SaveCommand.CanExecute(null));   // needs a name
            editor.Name = " Text ";
            editor.SaveCommand.ExecuteAsync().GetAwaiter().GetResult();
            return true;
        };
        await Packages.NewFolderCommand.ExecuteAsync();

        var saved = _server.GroupList.Single(g => g.Name == "Text");
        Assert.Equal("Utilities", saved.Parent);
        Assert.Equal(new[] { "7-Zip" }, _server.GroupList.Single(g => g.Name == "Utilities").Packages);   // it moved
        Assert.Equal("Text", Packages.Selected?.Name);
        Assert.Equal(new[] { "Utilities/", "  Editors/", "  Text/", "    Notepad++", "  7-Zip", "Printer drivers" }, Shown);
    }

    [Fact]
    public async Task An_empty_folder_can_be_made_at_the_top_level()
    {
        await _main.StartAsync();
        _ui.OnDialog = d =>
        {
            var editor = Assert.IsType<GroupEditorViewModel>(d);
            Assert.Equal("New folder", editor.Title);
            editor.Name = "Science";
            editor.SaveCommand.ExecuteAsync().GetAwaiter().GetResult();
            return true;
        };
        await Packages.NewFolderCommand.ExecuteAsync();
        var science = _server.GroupList.Single();
        Assert.Equal(("Science", null, 0), (science.Name, science.Parent, science.Packages.Count));
    }

    [Fact]
    public async Task Renames_a_folder_and_keeps_it_open()
    {
        await StartWithFoldersAsync();
        Packages.SetExpanded("Utilities", true);
        Packages.Selected = Row("Utilities");
        _ui.OnDialog = d =>
        {
            var editor = Assert.IsType<GroupEditorViewModel>(d);
            Assert.Equal("Folder settings: Utilities", editor.Title);
            editor.Name = "Tools";
            editor.SaveCommand.ExecuteAsync().GetAwaiter().GetResult();
            return true;
        };
        await Packages.EditCommand.ExecuteAsync();
        Assert.Equal("Tools", _server.GroupList.Single(g => g.Name == "Editors").Parent);
        Assert.Equal(new[] { "Tools/", "  Editors/", "  Notepad++", "  7-Zip", "Printer drivers" }, Shown);
    }

    [Fact]
    public async Task Deleting_a_folder_says_where_its_contents_go()
    {
        await StartWithFoldersAsync();
        Packages.Selected = Row("Utilities");
        _ui.Answer = false;
        await Packages.DeleteCommand.ExecuteAsync();
        Assert.Equal("Delete the folder 'Utilities'?\n\nIts 2 packages and 1 folder will move up to the top level. No packages are deleted.", Assert.Single(_ui.Questions));
        Assert.Equal(2, _server.GroupList.Count);

        _ui.Answer = true;
        await Packages.DeleteCommand.ExecuteAsync();
        Assert.Equal(new[] { "Editors/", "7-Zip", "Notepad++", "Printer drivers" }, Shown);
    }

    [Fact]
    public async Task Drags_packages_into_a_folder_or_to_the_top_level()
    {
        await StartWithFoldersAsync();
        Packages.SetExpanded("Utilities", true);
        var printer = Row("Printer drivers");

        // Onto a folder: in, at the end.
        Assert.True(Packages.CanDrop([printer], Row("Editors")));
        await Packages.DropAsync([printer], Row("Editors"));
        var move = _server.Moves[^1];
        Assert.Equal(new[] { "Printer drivers" }, move.Packages);
        Assert.Equal((0, "Editors", (string?)null), (move.Folders.Count, move.Folder, move.Before));
        Assert.Equal(new[] { "Printer drivers" }, _server.GroupList.Single(g => g.Name == "Editors").Packages);
        Assert.Contains("    Printer drivers", Shown);   // the folder opened to show it

        // Onto a package in a folder: into that folder, just above it.
        await Packages.DropAsync([Row("Printer drivers")], Row("Notepad++"));
        Assert.Equal(new[] { "Printer drivers", "Notepad++", "7-Zip" }, _server.GroupList.Single(g => g.Name == "Utilities").Packages);

        // Onto empty space: the top level.
        await Packages.DropAsync([Row("Printer drivers"), Row("7-Zip")], null);
        Assert.Equal(new[] { "Notepad++" }, _server.GroupList.Single(g => g.Name == "Utilities").Packages);
        Assert.Equal(new[] { "Utilities/", "  Editors/", "  Notepad++", "7-Zip", "Printer drivers" }, Shown);
    }

    [Fact]
    public async Task Column_headings_sort_within_each_folder_then_go_back_to_folder_order()
    {
        _server.GroupList.Add(new GroupView("Drivers", null, [], true, []));
        await StartWithFoldersAsync();
        Packages.SetExpanded("Utilities", true);
        Assert.Equal(new[] { "Drivers/", "Utilities/", "  Editors/", "  Notepad++", "  7-Zip", "Printer drivers" }, Shown);

        // Versions compare as versions: 8.7 before 24.09.
        Packages.Sort("Version");
        Assert.Equal(("Version", false), (Packages.SortColumn, Packages.SortDescending));
        Assert.Equal(new[] { "Drivers/", "Utilities/", "  Editors/", "  Notepad++", "  7-Zip", "Printer drivers" }, Shown);
        Assert.EndsWith(", sorted by Version", Packages.CountText, StringComparison.Ordinal);

        Packages.Sort("Version");
        Assert.Equal(new[] { "Drivers/", "Utilities/", "  Editors/", "  7-Zip", "  Notepad++", "Printer drivers" }, Shown);

        // In a sorted list there's no order to move a package within, so Move up and down are off.
        Packages.Select("Notepad++", group: false);
        Assert.False(Packages.MoveUpCommand.CanExecute(null));

        // A drop onto a package puts it at the end of that folder, not above it.
        await Packages.DropAsync([Row("Printer drivers")], Row("7-Zip"));
        Assert.Null(_server.Moves[^1].Before);
        Assert.Equal(new[] { "Notepad++", "7-Zip", "Printer drivers" }, _server.GroupList.Single(g => g.Name == "Utilities").Packages);

        // Third click: back to the folder's own order, the order it deploys in.
        Packages.Sort("Version");
        Assert.Null(Packages.SortColumn);
        Assert.Equal(new[] { "Drivers/", "Utilities/", "  Editors/", "  Notepad++", "  7-Zip", "  Printer drivers" }, Shown);
        Assert.False(Packages.CountText.Contains("sorted", StringComparison.Ordinal));
        Packages.Select("Notepad++", group: false);
        Assert.True(Packages.MoveDownCommand.CanExecute(null));
    }

    [Fact]
    public async Task Sorting_by_name_the_other_way_turns_folders_round_too_and_steps_sort_as_numbers()
    {
        foreach (var name in new[] { "Drivers", "Editors", "Loose" })
        {
            _server.GroupList.Add(new GroupView(name, null, [], true, []));
        }
        await _main.StartAsync();
        Assert.Equal(new[] { "Drivers/", "Editors/", "Loose/", "7-Zip", "Notepad++", "Printer drivers" }, Shown);

        Packages.Sort("Name");
        Packages.Sort("Name");
        Assert.Equal(new[] { "Loose/", "Editors/", "Drivers/", "Printer drivers", "Notepad++", "7-Zip" }, Shown);

        Packages.Sort("Steps");
        Assert.Equal(new[] { "Drivers/", "Editors/", "Loose/", "7-Zip", "Notepad++", "Printer drivers" }, Shown);
        Packages.Sort("Steps");
        Assert.Equal("Printer drivers", Packages.Items[3].Name);

        // Empty values go last either way.
        Packages.Sort("Updated");
        Assert.Equal("7-Zip", Packages.Items[3].Name);
        Packages.Sort("Updated");
        Assert.Equal("7-Zip", Packages.Items[3].Name);
    }

    [Fact]
    public async Task A_folder_cant_be_dropped_inside_itself()
    {
        await StartWithFoldersAsync();
        Packages.SetExpanded("Utilities", true);
        var utilities = Row("Utilities");
        Assert.False(Packages.CanDrop([utilities], utilities));
        Assert.False(Packages.CanDrop([utilities], Row("Editors")));
        Assert.False(Packages.CanDrop([utilities], Row("7-Zip")));   // that's inside it too
        Assert.True(Packages.CanDrop([Row("Editors")], null));

        await Packages.DropAsync([Row("Editors")], null);
        Assert.Null(_server.GroupList.Single(g => g.Name == "Editors").Parent);
        Assert.Equal(new[] { "Editors/", "Utilities/", "  Notepad++", "  7-Zip", "Printer drivers" }, Shown);
    }

    [Fact]
    public async Task Moves_to_a_folder_chosen_from_a_list()
    {
        await StartWithFoldersAsync();
        Packages.Selected = Row("Printer drivers");
        _ui.OnDialog = d =>
        {
            var picker = Assert.IsType<MoveToFolderViewModel>(d);
            Assert.Equal("Move Printer drivers", picker.Title);
            Assert.Equal(new[] { MoveToFolderViewModel.TopLevel, "Utilities", "Utilities › Editors" }, picker.Choices);
            picker.Choice = "Utilities › Editors";
            return true;
        };
        await Packages.MoveToFolderCommand.ExecuteAsync();
        Assert.Equal(new[] { "Printer drivers" }, _server.GroupList.Single(g => g.Name == "Editors").Packages);

        // A folder isn't offered itself, or anything inside it, as a place to go.
        Packages.Selected = Row("Utilities");
        _ui.OnDialog = d =>
        {
            Assert.Equal(new[] { MoveToFolderViewModel.TopLevel }, ((MoveToFolderViewModel)d).Choices);
            return false;
        };
        await Packages.MoveToFolderCommand.ExecuteAsync();
    }

    [Fact]
    public async Task Reorders_a_package_within_its_folder()
    {
        await StartWithFoldersAsync();
        Packages.Select("Notepad++", group: false);
        Assert.False(Packages.MoveUpCommand.CanExecute(null));
        Assert.True(Packages.MoveDownCommand.CanExecute(null));
        await Packages.MoveDownCommand.ExecuteAsync();
        Assert.Equal(new[] { "7-Zip", "Notepad++" }, _server.GroupList.Single(g => g.Name == "Utilities").Packages);
        Assert.Equal("Notepad++", Packages.Selected?.Name);
        await Packages.MoveUpCommand.ExecuteAsync();
        Assert.Equal(new[] { "Notepad++", "7-Zip" }, _server.GroupList.Single(g => g.Name == "Utilities").Packages);

        Packages.Select("Printer drivers", group: false);   // not in a folder: nothing to reorder
        Assert.False(Packages.MoveUpCommand.CanExecute(null));
    }

    [Fact]
    public async Task Previews_a_folder_as_everything_it_deploys()
    {
        _server.GroupList.Add(new GroupView("Utilities", "Everyday tools", ["Notepad++"], false, []));
        _server.GroupList.Add(new GroupView("Archivers", null, ["7-Zip"], true, [], "Utilities"));
        await _main.StartAsync();
        Packages.Selected = Row("Utilities");
        Assert.Equal("Utilities: a folder of 2 packages", Packages.PreviewTitle);
        Assert.Equal(new[] { "7-Zip", "Notepad++" }, Packages.PreviewSteps.Select(s => s.Name));   // folders inside go first
        Assert.Contains("in Archivers", Packages.PreviewSteps[0].Summary, StringComparison.Ordinal);
        Assert.Equal(new[] { "Nothing more runs on that computer.", "Everyday tools" }, Packages.PreviewConditions);
    }

    [Fact]
    public async Task Says_once_which_packages_were_in_more_than_one_group()
    {
        _server.FolderNotes.Add("Google Chrome: kept in Browsers, taken out of New starter PC");
        await _main.StartAsync();
        var message = Assert.Single(_ui.Messages);
        Assert.Contains("  Google Chrome: kept in Browsers, taken out of New starter PC", message.Text, StringComparison.Ordinal);
        Assert.Empty(_server.FolderNotes);
        await Packages.LoadAsync();
        Assert.Single(_ui.Messages);
    }

    [Fact]
    public async Task Says_why_a_folder_cant_be_saved()
    {
        _server.GroupList.Add(new GroupView("Starter", null, ["7-Zip"], false, []));
        await _main.StartAsync();
        var editor = new GroupEditorViewModel(_main.Session, ["7-Zip"], null, ["7-Zip"]) { Name = "starter" };
        await editor.SaveCommand.ExecuteAsync();
        Assert.Null(editor.Saved);
        Assert.Contains("already a folder", Assert.Single(_ui.Messages).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Deploys_a_folder_with_the_folders_inside_it()
    {
        _server.GroupList.Add(new GroupView("Starter", "New PCs", ["Notepad++"], true, []));
        _server.GroupList.Add(new GroupView("Archivers", null, ["7-Zip"], true, [], "Starter"));
        await _main.StartAsync();
        Packages.Selected = Row("Starter");
        _ui.OnDialog = d =>
        {
            var deploy = Assert.IsType<DeployViewModel>(d);
            Assert.Equal("Starter", deploy.Group?.Name);
            Assert.Contains("the folder 'Starter'", deploy.GroupNote, StringComparison.Ordinal);
            Assert.Equal(new[] { "7-Zip", "Notepad++" }, deploy.Selection.Names);
            Assert.Contains("2 packages", deploy.PackageInfo, StringComparison.Ordinal);
            deploy.AddComputers(Targets);
            deploy.DeployCommand.ExecuteAsync().GetAwaiter().GetResult();
            return false;
        };
        await Packages.DeployCommand.ExecuteAsync();

        var request = Assert.Single(_server.Started);
        Assert.Equal(("Starter", (string?)null), (request.Group, request.Package));
        Assert.Equal("Starter", _main.Deployments.Selected?.Package);
        Assert.Equal("7-Zip, Notepad++", _main.Deployments.Selected?.PackagesText);
    }

    [Fact]
    public async Task Changing_a_folders_list_makes_a_one_off()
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
        Assert.True(request.ContinueAfterFailure); // kept from the folder
    }

    [Fact]
    public async Task Picks_several_packages_to_deploy_in_order()
    {
        await _main.StartAsync();
        var dialog = new DeployViewModel(_main.Session, ["7-Zip", "Notepad++", "Printer drivers"], [], null, Targets);
        Assert.False(dialog.DeployCommand.CanExecute(null));
        Assert.Equal("Add the package to deploy, or choose a folder.", dialog.PackageInfo);
        var list = dialog.Selection;
        list.ToAdd = "Notepad++";
        list.AddCommand.Execute(null);
        Assert.False(list.ShowFailureChoice);
        list.ToAdd = "notepad++";
        Assert.False(list.AddCommand.CanExecute(null)); // already there
        list.ToAdd = "7-Zip";
        list.AddCommand.Execute(null);
        Assert.True(list.ShowFailureChoice);
        Assert.True(list.ContinueAfterFailure); // carrying on is the default
        Assert.False(list.StopOnFailure);
        Assert.Equal(new[] { "1.", "2." }, list.Items.Select(i => i.Number));
        list.Items[0].RemoveCommand.Execute(null);
        Assert.Equal(new[] { "1." }, list.Items.Select(i => i.Number));
    }

    [Fact]
    public async Task Redeploying_a_folder_deployment_offers_the_folder()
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
