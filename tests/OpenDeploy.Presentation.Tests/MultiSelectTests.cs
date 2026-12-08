using OpenDeploy.Client;
using OpenDeploy.Presentation;

namespace OpenDeploy.Presentation.Tests;

/// <summary>Selecting several packages, computers or directory items at once (Ctrl+click, Shift+click).</summary>
public sealed class MultiSelectTests
{
    private readonly FakeServer _server = new();
    private readonly FakeUi _ui = new();
    private readonly MainViewModel _main;

    public MultiSelectTests()
    {
        _main = new MainViewModel(new Session(_server, _ui));
    }

    private void SelectPackages(params string[] names)
    {
        foreach (var row in _main.Packages.Items)
        {
            row.IsSelected = names.Contains(row.Name);
        }
        _main.Packages.Selected = _main.Packages.Items.First(r => r.Name == names[^1]);
    }

    [Fact]
    public async Task Deploys_several_packages_together_in_the_lists_order()
    {
        _server.GroupList.Add(new GroupView("Lab", null, ["Notepad++", "7-Zip"], true, []));
        await _main.StartAsync();
        _main.Packages.SetExpanded("Lab", true);
        SelectPackages("Printer drivers", "Lab", "Notepad++");   // a folder's packages come in, once each

        DeployViewModel? dialog = null;
        _ui.OnDialog = d => (dialog = (DeployViewModel)d) is null;
        await _main.Packages.DeployCommand.ExecuteAsync();

        Assert.Equal(new[] { "Notepad++", "7-Zip", "Printer drivers" }, dialog!.Selection.Names);
        Assert.Null(dialog.Group);
    }

    [Fact]
    public async Task One_selected_deploys_as_before()
    {
        await _main.StartAsync();
        SelectPackages("7-Zip");
        DeployViewModel? dialog = null;
        _ui.OnDialog = d => (dialog = (DeployViewModel)d) is null;
        await _main.Packages.DeployCommand.ExecuteAsync();
        Assert.Equal("7-Zip", dialog!.Package);
    }

    [Fact]
    public async Task Deletes_several_after_one_question()
    {
        _server.GroupList.Add(new GroupView("Lab", null, ["Notepad++"], true, []));
        await _main.StartAsync();
        SelectPackages("Lab", "Printer drivers", "7-Zip");

        _ui.Answer = false;
        await _main.Packages.DeleteCommand.ExecuteAsync();
        Assert.Equal(3, _main.Packages.Items.Count);

        _ui.Answer = true;
        await _main.Packages.DeleteCommand.ExecuteAsync();
        var question = _ui.Questions[^1];
        Assert.Contains("Delete 2 packages (and their files) and 1 folder?", question, StringComparison.Ordinal);
        Assert.Contains("Printer drivers", question, StringComparison.Ordinal);
        Assert.Equal(new[] { "Notepad++" }, _main.Packages.Items.Select(r => r.Name));
    }

    [Fact]
    public async Task Exports_and_groups_start_with_the_selection()
    {
        await _main.StartAsync();
        SelectPackages("7-Zip", "Printer drivers");

        _ui.OnDialog = d =>
        {
            var export = Assert.IsType<ExportViewModel>(d);
            Assert.Equal(new[] { "7-Zip", "Printer drivers" }, export.Rows.Where(r => r.IsChecked).Select(r => r.Name));
            return false;
        };
        _main.Packages.ExportCommand.Execute(null);

        _ui.OnDialog = d =>
        {
            var group = Assert.IsType<GroupEditorViewModel>(d);
            Assert.Equal(new[] { "7-Zip", "Printer drivers" }, group.Selection.Names);
            return false;
        };
        await _main.Packages.NewFolderCommand.ExecuteAsync();
    }

    [Fact]
    public async Task Redeploys_to_or_copies_the_selected_computers()
    {
        await _main.StartAsync();
        await _server.StartDeploymentAsync(new DeploymentRequest("7-Zip", new TargetQuery(["PC1", "PC2", "PC3"])));
        _server.Progress("run1", DeploymentStates.Completed,
            new TargetView("PC1", "Success", null, false, 20, []),
            new TargetView("PC2", "Success", null, false, 20, []),
            new TargetView("PC3", "Failed", "1603", false, 20, []));
        await _main.Deployments.LoadAsync("run1");
        var targets = _main.Deployments.Targets;
        Assert.False(_main.Deployments.CopyNamesCommand.CanExecute(null));
        targets[0].IsSelected = true;
        targets[1].IsSelected = true;
        _main.Deployments.SelectedTarget = targets[1];

        _main.Deployments.CopyNamesCommand.Execute(null);
        Assert.Equal($"PC1{Environment.NewLine}PC2", _ui.Copied);

        DeployViewModel? dialog = null;
        _ui.OnDialog = d => (dialog = (DeployViewModel)d) is null;
        await _main.Deployments.RedeploySelectedCommand.ExecuteAsync();
        Assert.Equal("7-Zip", dialog!.Package);
        Assert.Equal(new[] { "PC1", "PC2" }, dialog.Computers);
    }

    [Fact]
    public async Task Results_tell_a_sorted_list_which_columns_changed()
    {
        await _main.StartAsync();
        await _server.StartDeploymentAsync(new DeploymentRequest("7-Zip", new TargetQuery(["PC1"])));
        await _main.Deployments.LoadAsync("run1");
        var row = Assert.Single(_main.Deployments.Targets);
        var changed = new List<string?>();
        row.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        _server.Progress("run1", DeploymentStates.Completed, new TargetView("PC1", "Success", null, false, 31, []));
        await _main.Deployments.LoadAsync();

        Assert.Equal("Success", row.Status);
        Assert.Contains(nameof(TargetRow.Status), changed);
        Assert.DoesNotContain(null, changed);   // a nameless change wouldn't re-sort the list
    }

    [Fact]
    public async Task Adds_several_directory_items_at_once()
    {
        await _main.StartAsync();
        var ad = new DirectoryPickerViewModel(_main.Session);
        await ad.Loaded;
        var domain = ad.Roots[0];
        var ou = domain.Children[0];
        var lab = domain.Children[1];
        ou.IsExpanded = true;
        await ou.Loading;
        var pc = ou.Children[0];

        // A plain click, then Ctrl+click: two items.
        ad.Click(pc, control: false, shift: false);
        ad.Click(lab, control: true, shift: false);
        Assert.Equal(new[] { pc, lab }, ad.ToAdd);

        await ad.AddCommand.ExecuteAsync();
        Assert.Equal(new[] { "lab-01.contoso.com", "lab-02.contoso.com", "pc-001.contoso.com" }, ad.Results);
        Assert.Equal(2, _server.Expanded[^1].Items.Count);   // one request
        Assert.Equal("Added 3 computers from 2 items.", ad.Message);

        // Shift+click selects everything shown between the two.
        ad.Click(ou, control: false, shift: false);
        ad.Click(lab, control: false, shift: true);
        Assert.Equal(new[] { "Workstations", "PC-001", "PC-OLD", "Lab PCs" }, ad.ToAdd.Select(n => n.Name));

        // Ctrl+click takes one off; a plain click starts again.
        ad.Click(pc, control: true, shift: false);
        Assert.DoesNotContain(pc, ad.ToAdd);
        ad.Click(lab, control: false, shift: false);
        Assert.Equal(new[] { lab }, ad.ToAdd);

        // Moving with the keyboard (the tree's own selection) selects just that item.
        pc.IsSelected = true;
        Assert.Equal(new[] { pc }, ad.ToAdd);
    }
}
