using OpenDeploy.Client;
using OpenDeploy.Protocol;

namespace OpenDeploy.Presentation.Tests;

public sealed class InventoryScreenTests
{
    private readonly FakeServer _server = new();
    private readonly FakeUi _ui = new();
    private readonly MainViewModel _main;

    public InventoryScreenTests()
    {
        _main = new MainViewModel(new Session(_server, _ui));
        _server.AddComputer("LAB-01", f => f.Chassis = "Desktop");
        _server.AddComputer("LAB-02", f => { f.Chassis = "Laptop"; f.LoggedOnUser = @"SCHOOL\jsmith"; }, software: [new SoftwareItem { Name = "Google Chrome", Version = "130.0" }]);
        _server.AddComputer("OFFICE-PC", f => { f.OsName = "Windows 10 Pro"; f.OsVersion = "10.0.19045.5131"; }, online: false);
    }

    private InventoryViewModel Inventory => _main.Inventory;

    private async Task OpenAsync()
    {
        await _main.StartAsync();
        _main.Screen = Screen.Inventory;
        await Inventory.LoadAsync();
    }

    [Fact]
    public async Task Lists_computers_with_their_status_and_a_tree_of_collections()
    {
        await OpenAsync();

        Assert.Equal(["LAB-01", "LAB-02", "OFFICE-PC"], Inventory.Computers.Select(c => c.Name));
        Assert.Equal("Online", Inventory.Computers[0].Status);
        Assert.Equal("Offline", Inventory.Computers[2].Status);
        Assert.Equal("Dell Inc. OptiPlex 7010", Inventory.Computers[0].Model);
        Assert.Equal(string.Create(System.Globalization.CultureInfo.CurrentCulture, $"{64.0:0.#} GB (25%)"), Inventory.Computers[0].FreeSpace);
        Assert.Equal("3 computers · 2 online · 1 offline", Inventory.StatusText);

        // All computers first, then OpenDeploy's folders.
        Assert.Equal("All computers", Inventory.Collections[0].Name);
        Assert.Equal(["Status", "Outdated software", "Windows", "Hardware", "Security"], Inventory.Collections.Skip(1).Select(c => c.Name));
        Assert.True(Inventory.Collections[0].IsSelected);
        // Windows releases nobody runs are left out.
        Assert.Equal(["Windows 11", "Windows 10"], Inventory.Collections.Single(c => c.Name == "Windows").Children.Select(c => c.Name));
    }

    [Fact]
    public async Task Choosing_a_collection_shows_its_computers_and_offers_its_package()
    {
        await OpenAsync();
        var outdated = Inventory.Collections.Single(c => c.Name == "Outdated software").Children.Single();
        Assert.Equal("Chrome", outdated.Name);
        Assert.Equal("1", outdated.CountText);

        outdated.IsSelected = true;

        Assert.Same(outdated, Inventory.SelectedCollection);
        Assert.Equal(["LAB-02"], Inventory.Computers.Select(c => c.Name));
        Assert.True(Inventory.CanDeployPackage);
        Assert.Equal("Deploy Chrome to these", Inventory.DeployCollectionText);
        Assert.Contains("older than 131.0", Inventory.CollectionDescription, StringComparison.Ordinal);

        DeployViewModel? deploy = null;
        _ui.OnDialog = d =>
        {
            deploy = d as DeployViewModel;
            return false;
        };
        await Inventory.DeployToCollectionCommand.ExecuteAsync();
        Assert.Equal(["Chrome"], deploy!.Selection.Names);
        Assert.Equal(["LAB-02"], deploy.Computers);
    }

    [Fact]
    public async Task Filters_by_any_column_and_shows_the_selected_computer()
    {
        await OpenAsync();
        Inventory.Filter = "jsmith";
        Assert.Equal(["LAB-02"], Inventory.Computers.Select(c => c.Name));
        Assert.Equal("1 of 3", Inventory.CountText);

        Inventory.Selected = Inventory.Computers[0];

        Assert.Equal("LAB-02", Inventory.DetailTitle);
        Assert.Equal("Google Chrome", Inventory.SoftwareRows.Single().Name);
        Assert.Equal("Everyone", Inventory.SoftwareRows.Single().For);
        Assert.Equal("KB5044284", Inventory.Hotfixes.Single().Id);
        Assert.Equal("On", Inventory.Disks.Single().BitLocker);
        Assert.Contains(Inventory.Summary, s => s.Title == "Hardware" && s.Items.Any(i => i.Label == "Type" && i.Value == "Laptop"));
        Assert.Contains("Laptops", Inventory.MemberOf, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Scanning_marks_computers_and_refreshes_when_they_finish()
    {
        await OpenAsync();
        Inventory.Computers[0].IsSelected = true;
        Inventory.Computers[1].IsSelected = true;

        await Inventory.ScanCommand.ExecuteAsync();

        Assert.Equal(["LAB-01", "LAB-02"], _server.ScanRequests.Single());
        Assert.Equal("Queued", Inventory.Computers[0].Status);
        Assert.True(Inventory.IsScanning);

        _server.FinishScans();
        await _main.TickAsync();
        Assert.Equal("Online", Inventory.Computers[0].Status);
        Assert.False(Inventory.IsScanning);
    }

    [Fact]
    public async Task Tools_act_on_the_selected_computer()
    {
        await OpenAsync();
        Inventory.Selected = Inventory.Computers[0];

        Inventory.RemoteDesktopCommand.Execute(null);
        Inventory.OpenDriveCommand.Execute(null);
        Inventory.ManageCommand.Execute(null);
        await Inventory.WakeCommand.ExecuteAsync();

        Assert.Equal(["mstsc.exe /v:LAB-01", @"compmgmt.msc /computer:\\LAB-01"], _ui.Ran);
        Assert.Equal([@"\\LAB-01\C$"], _ui.Opened);
        Assert.Equal(["LAB-01"], _server.Woken.Single());
    }

    [Fact]
    public async Task Adding_computers_from_the_dialog()
    {
        await OpenAsync();
        _ui.OnDialog = d =>
        {
            var add = (AddComputersViewModel)d;
            add.Text = "NEW-1, NEW-2\nLAB-01";
            Assert.Equal("3 computers", add.CountText);
            add.AddCommand.ExecuteAsync().GetAwaiter().GetResult();
            return false;
        };

        await Inventory.AddCommand.ExecuteAsync();

        Assert.Contains(Inventory.Computers, c => c.Name == "NEW-1" && c.Status == "Queued");
        Assert.Equal("NEW-1", Inventory.Selected?.Name);
        Assert.Equal("Added 2 computers; scanning them now.", _main.Session.StatusText);
    }

    [Fact]
    public async Task Removing_asks_first()
    {
        await OpenAsync();
        Inventory.Selected = Inventory.Computers[2];
        _ui.Answer = false;
        await Inventory.RemoveCommand.ExecuteAsync();
        Assert.Empty(_server.RemovedComputers);

        _ui.Answer = true;
        await Inventory.RemoveCommand.ExecuteAsync();
        Assert.Equal(["OFFICE-PC"], _server.RemovedComputers.Single());
        Assert.Equal(2, Inventory.Computers.Count);
        Assert.Contains("nothing changes on the computer", _ui.Questions[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Collections_are_made_with_rules_and_previewed()
    {
        await OpenAsync();
        CollectionEditorViewModel? editor = null;
        _ui.OnDialog = d =>
        {
            editor = (CollectionEditorViewModel)d;
            editor.Name = "Laptops in use";
            var rule = editor.Rules.Single();
            rule.Field = editor.Fields.Single(f => f.Name == "Chassis");
            rule.Operator = rule.Operators.Single(o => o.Name == "Equals");
            rule.Value = "Laptop";
            editor.AddRuleCommand.Execute(null);
            var app = editor.Rules[1];
            app.Field = editor.Fields.Single(f => f.Name == "Application");
            Assert.True(app.IsApplication);
            app.Value = "Google Chrome";
            app.Version = "131";
            editor.PreviewCommand.ExecuteAsync().GetAwaiter().GetResult();
            Assert.Equal(["LAB-02"], editor.PreviewComputers);
            Assert.Equal("1 computer matches now.", editor.PreviewText);
            editor.SaveCommand.ExecuteAsync().GetAwaiter().GetResult();
            return false;
        };

        await Inventory.NewCollectionCommand.ExecuteAsync();

        var saved = _server.SavedCollections.Single();
        Assert.Equal(CollectionKinds.Dynamic, saved.Kind);
        Assert.Equal("LessThan", saved.Rules[1].VersionOperator);
        Assert.Equal("131", saved.Rules[1].Version);
        Assert.Equal("Laptops in use", Inventory.SelectedCollection?.Name);
        Assert.Equal(["LAB-02"], Inventory.Computers.Select(c => c.Name));
    }

    [Fact]
    public async Task Bad_rules_are_explained_in_the_preview()
    {
        await OpenAsync();
        _ui.OnDialog = d =>
        {
            var editor = (CollectionEditorViewModel)d;
            var rule = editor.Rules.Single();
            rule.Field = editor.Fields.Single(f => f.Name == "Memory");
            rule.Operator = rule.Operators.Single(o => o.Name == "LessThan");
            rule.Value = "lots";
            editor.PreviewCommand.ExecuteAsync().GetAwaiter().GetResult();
            Assert.True(editor.HasProblems);
            Assert.Equal("Memory: 'lots' isn't a number.", editor.ProblemsText);
            Assert.Empty(editor.PreviewComputers);
            return false;
        };
        await Inventory.NewCollectionCommand.ExecuteAsync();
        Assert.Empty(_server.SavedCollections);
    }

    [Fact]
    public async Task Built_in_collections_can_be_duplicated_but_not_changed()
    {
        await OpenAsync();
        var security = Inventory.Collections.Single(c => c.Name == "Security");
        security.IsExpanded = true;
        security.Children.Single(c => c.Name == "No TPM 2.0").IsSelected = true;
        Assert.False(Inventory.EditCollectionCommand.CanExecute(null));
        Assert.False(Inventory.DeleteCollectionCommand.CanExecute(null));

        _ui.OnDialog = d =>
        {
            var editor = (CollectionEditorViewModel)d;
            Assert.Equal("No TPM 2.0 (copy)", editor.Name);
            Assert.Equal("(Top level)", editor.Parent.Label);
            Assert.True(editor.Rules[1].IsGroup);   // groups come across as they are
            Assert.Equal(2, editor.Rules[1].Children.Count);
            editor.SaveCommand.ExecuteAsync().GetAwaiter().GetResult();
            return false;
        };
        await Inventory.DuplicateCollectionCommand.ExecuteAsync();

        var copy = _server.SavedCollections.Single();
        Assert.False(copy.BuiltIn);
        Assert.Null(copy.Parent);
        Assert.Equal(CollectionRule.GroupField, copy.Rules[1].Field);
        Assert.True(Inventory.EditCollectionCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_static_collection_from_the_selected_computers()
    {
        await OpenAsync();
        Inventory.Computers[0].IsSelected = true;
        Inventory.Computers[2].IsSelected = true;
        _ui.OnDialog = d =>
        {
            var editor = (CollectionEditorViewModel)d;
            Assert.True(editor.IsStatic);
            editor.Name = "Room 12";
            editor.SaveCommand.ExecuteAsync().GetAwaiter().GetResult();
            return false;
        };

        await Inventory.NewFromSelectionCommand.ExecuteAsync();

        Assert.Equal(["LAB-01", "OFFICE-PC"], _server.SavedCollections.Single().Computers);
        Assert.Equal(["LAB-01", "OFFICE-PC"], Inventory.Computers.Select(c => c.Name));
    }

    [Fact]
    public async Task Software_across_the_inventory_and_who_has_it()
    {
        await OpenAsync();
        Inventory.TabIndex = (int)InventoryTab.Software;

        var chrome = Assert.Single(Inventory.Software);
        Assert.Equal(3, chrome.Computers);
        Inventory.SelectedSoftware = chrome;
        Assert.Equal(3, Inventory.Installs.Count);
        Assert.Equal("Computers with Google Chrome", Inventory.InstallsTitle);

        Inventory.SelectedInstall = Inventory.Installs.Single(i => i.Computer == "LAB-02");
        await Inventory.ShowSoftwareComputerCommand.ExecuteAsync();
        Assert.Equal(InventoryTab.Computers, Inventory.Tab);
        Assert.Equal("LAB-02", Inventory.Selected?.Name);
    }

    [Fact]
    public async Task Exports_the_list_as_CSV()
    {
        await OpenAsync();
        var file = Path.Combine(Path.GetTempPath(), $"od-inventory-{Guid.NewGuid():N}.csv");
        _ui.SaveTo = file;
        try
        {
            Inventory.ExportCommand.Execute(null);
            var lines = File.ReadAllLines(file);
            Assert.StartsWith("Name,Status,Windows", lines[0], StringComparison.Ordinal);
            Assert.Equal(4, lines.Length);
            Assert.StartsWith("LAB-02,Online,Windows 11 Pro 23H2,10.0.22631.4460,Dell Inc.,OptiPlex 7010,Laptop", lines[2], StringComparison.Ordinal);
            Assert.Contains(@"SCHOOL\jsmith", lines[2], StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task Settings_are_checked_before_saving()
    {
        await OpenAsync();
        _ui.OnDialog = d =>
        {
            var settings = (InventorySettingsViewModel)d;
            settings.ScanEvery = "lots";
            settings.SaveCommand.ExecuteAsync().GetAwaiter().GetResult();
            Assert.Contains("Scan each computer every must be a whole number", _ui.Messages.Last().Text, StringComparison.Ordinal);

            settings.ScanEvery = "12";
            settings.ScannerChoices.Single(s => s.Name == Scanners.Printers).IsChecked = false;
            settings.AddCustomCommand.Execute(null);
            settings.Custom[0].Type = CustomScannerTypes.PowerShell;
            settings.Custom[0].Script = "Get-Printer";
            settings.AddDirectoryCommand.Execute(null);
            settings.Directory[0].SearchBase = " OU=Labs,DC=school,DC=local ";
            settings.SaveCommand.ExecuteAsync().GetAwaiter().GetResult();
            return false;
        };

        await Inventory.SettingsCommand.ExecuteAsync();

        var saved = _server.InventorySettings;
        Assert.Equal(12, saved.ScanEveryHours);
        Assert.DoesNotContain(Scanners.Printers, saved.Scanners);
        Assert.Equal(8, saved.Scanners.Count);
        Assert.Equal(("PowerShell", "Get-Printer", null), (saved.CustomScanners[0].Type, saved.CustomScanners[0].Script, saved.CustomScanners[0].Path));
        Assert.Equal("OU=Labs,DC=school,DC=local", saved.ActiveDirectory[0].SearchBase);
    }

    [Fact]
    public async Task The_deploy_dialog_can_add_computers_from_collections()
    {
        await _main.StartAsync();
        var deploy = new DeployViewModel(_main.Session, ["7-Zip"]);
        _ui.OnDialog = d =>
        {
            var picker = (CollectionPickerViewModel)d;
            Assert.Contains(picker.All, c => c.Path == "Hardware › Laptops" && c.Count == 1);
            picker.All.Single(c => c.Path == "Hardware › Laptops").IsChecked = true;
            picker.All.Single(c => c.Path == "Status › Offline").IsChecked = true;
            picker.OkCommand.ExecuteAsync().GetAwaiter().GetResult();
            return false;
        };

        await deploy.AddFromCollectionCommand.ExecuteAsync();

        Assert.Equal(["LAB-02", "OFFICE-PC"], deploy.Computers);
    }

    [Fact]
    public async Task Shows_whether_computers_come_from_Active_Directory_by_themselves()
    {
        await OpenAsync();
        Assert.Equal("New computers aren't added from Active Directory automatically.", Inventory.DirectoryText);
        Assert.Equal("Set up...", Inventory.DirectoryButtonText);

        _ui.OnDialog = d =>
        {
            var settings = (InventorySettingsViewModel)d;
            Assert.Equal(InventorySettingsViewModel.ActiveDirectoryTab, settings.SelectedTab);   // opens where it's set up
            settings.AddDirectoryCommand.Execute(null);
            settings.Directory[0].SearchBase = "OU=Labs,DC=school,DC=local";
            settings.SaveCommand.ExecuteAsync().GetAwaiter().GetResult();
            return true;
        };
        await Inventory.SetUpDirectoryCommand.ExecuteAsync();

        Assert.Equal("New computers are added from OU=Labs,DC=school,DC=local in Active Directory every 4 hours.", Inventory.DirectoryText);
        Assert.Equal("Change...", Inventory.DirectoryButtonText);
    }

    [Fact]
    public async Task Adding_from_an_OU_or_group_can_keep_adding_new_computers()
    {
        await OpenAsync();
        _ui.OnDialog = d =>
        {
            if (d is DirectoryPickerViewModel ad)
            {
                ad.Loaded.GetAwaiter().GetResult();
                ad.Roots[0].Children.Single(c => c.Name == "Lab PCs").IsSelected = true;
                ad.AddCommand.ExecuteAsync().GetAwaiter().GetResult();
                ad.OkCommand.Execute(null);
                return false;
            }
            var add = (AddComputersViewModel)d;
            Assert.False(add.CanKeepAdding);
            add.AddFromDirectoryCommand.Execute(null);
            Assert.True(add.CanKeepAdding);
            Assert.True(add.KeepAdding);
            Assert.Equal("Keep adding new computers from the group Lab PCs automatically", add.KeepAddingText);
            add.AddCommand.ExecuteAsync().GetAwaiter().GetResult();
            return false;
        };

        await Inventory.AddCommand.ExecuteAsync();

        var sync = Assert.Single(_server.InventorySettings.ActiveDirectory);
        Assert.Equal("CN=Lab PCs,OU=Groups,DC=contoso,DC=com", sync.Group);
        Assert.EndsWith("New computers in Active Directory there will be added by themselves.", _main.Session.StatusText, StringComparison.Ordinal);
        Assert.Contains("group CN=Lab PCs", Inventory.DirectoryText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Out_of_date_software_is_shown_and_can_be_updated()
    {
        _server.AddComputer("LAB-03", software: [new SoftwareItem { Name = "Google Chrome", Version = "129.0" }, new SoftwareItem { Name = "VLC", Version = "3.0" }]);
        await OpenAsync();

        // In the list...
        Assert.Equal("1 out of date", Inventory.Computers.Single(c => c.Name == "LAB-02").Updates);
        Assert.Equal(string.Empty, Inventory.Computers.Single(c => c.Name == "LAB-01").Updates);

        // ...on the computer...
        Inventory.Selected = Inventory.Computers.Single(c => c.Name == "LAB-03");
        Assert.True(Inventory.HasUpdates);
        Assert.Equal("1 program is out of date: Google Chrome 129.0 (package has 131.0)", Inventory.UpdatesText);
        Assert.Equal("Update to 131.0 (Chrome)", Inventory.SoftwareRows.Single(r => r.Name == "Google Chrome").Update);
        Assert.Equal(string.Empty, Inventory.SoftwareRows.Single(r => r.Name == "VLC").Update);
        DeployViewModel? deploy = null;
        _ui.OnDialog = d =>
        {
            deploy = d as DeployViewModel;
            return false;
        };
        await Inventory.UpdateComputerCommand.ExecuteAsync();
        Assert.Equal(["Chrome"], deploy!.Selection.Names);
        Assert.Equal(["LAB-03"], deploy.Computers);

        // ...on the Updates tab...
        Inventory.TabIndex = (int)InventoryTab.Updates;
        var chrome = Assert.Single(Inventory.UpdatesNeeded);
        Assert.Same(chrome, Inventory.SelectedUpdate);
        Assert.Equal(["LAB-02", "LAB-03"], Inventory.UpdateComputers.Select(c => c.Computer).Order());
        Assert.Equal("2 computers with Google Chrome older than 131.0", Inventory.UpdateTitle);
        await Inventory.UpdatePackageCommand.ExecuteAsync();
        Assert.Equal(["LAB-02", "LAB-03"], deploy!.Computers.Order());

        // ...and on the Software tab.
        Inventory.TabIndex = (int)InventoryTab.Software;
        Inventory.SelectedSoftware = Inventory.Software.Single(s => s.Name == "Google Chrome");
        Assert.Equal("Update 2 computers with Chrome", Inventory.UpdateSoftwareText);
        Assert.True(Inventory.UpdateSoftwareCommand.CanExecute(null));
        Inventory.SelectedSoftware = Inventory.Software.Single(s => s.Name == "VLC");
        Assert.False(Inventory.UpdateSoftwareCommand.CanExecute(null));
    }

    [Fact]
    public async Task Update_everything_starts_a_deployment_per_package_after_asking()
    {
        _server.Packages.Add(new PackageSummary("Chrome", "131.0", 1, "winget", "Google.Chrome", "Web browser", @"C:\p\Chrome"));
        await OpenAsync();
        Inventory.TabIndex = (int)InventoryTab.Updates;

        _ui.Answer = false;
        await Inventory.UpdateEverythingCommand.ExecuteAsync();
        Assert.Empty(_server.Started);

        _ui.Answer = true;
        await Inventory.UpdateEverythingCommand.ExecuteAsync();
        var started = Assert.Single(_server.Started);
        Assert.Equal("Chrome", started.Package);
        Assert.Equal(["LAB-02"], started.Targets.Computers);
        Assert.Contains("Chrome 131.0 to 1 computer", _ui.Questions[^1], StringComparison.Ordinal);
        Assert.Equal(Screen.Deployments, _main.Screen);
    }

    [Fact]
    public async Task Updates_all_out_of_date_software_on_the_listed_computers_in_one_go()
    {
        _server.Packages.Add(new PackageSummary("Chrome", "131.0", 1, "winget", "Google.Chrome", "Web browser", @"C:\p\Chrome"));
        _server.AddComputer("LAB-03", software: [new SoftwareItem { Name = "Google Chrome", Version = "129.0" }]);
        _server.AddComputer("OFFICE-2", software: [new SoftwareItem { Name = "Google Chrome", Version = "100.0" }]);
        await OpenAsync();
        Assert.Equal("Update 3 computers...", Inventory.UpdateListedText);

        // Only what's listed: the filter narrows it.
        Inventory.Filter = "LAB";
        Assert.Equal("Update 2 computers...", Inventory.UpdateListedText);
        await Inventory.UpdateListedCommand.ExecuteAsync();

        var started = Assert.Single(_server.Started);
        Assert.Equal("Chrome", started.Package);
        Assert.Equal(["LAB-02", "LAB-03"], started.Targets.Computers!.Order());
        Assert.Contains("Chrome 131.0 to 2 computers", _ui.Questions[^1], StringComparison.Ordinal);
        Assert.Equal(Screen.Deployments, _main.Screen);
    }

    [Fact]
    public async Task Update_all_says_so_when_nothing_listed_is_out_of_date()
    {
        await OpenAsync();
        Inventory.Filter = "LAB-01";
        Assert.False(Inventory.UpdateListedCommand.CanExecute(null));
        Assert.Equal("Update all...", Inventory.UpdateListedText);
    }

    [Fact]
    public async Task Check_again_rescans_the_listed_computers_and_the_list_catches_up_when_they_finish()
    {
        _server.AddComputer("LAB-03", software: [new SoftwareItem { Name = "Google Chrome", Version = "129.0" }]);
        _server.AddComputer("OFFICE-2", software: [new SoftwareItem { Name = "Google Chrome", Version = "100.0" }], online: false);
        await OpenAsync();
        Inventory.TabIndex = (int)InventoryTab.Updates;
        Assert.Equal(3, Inventory.UpdateComputers.Count);

        await Inventory.RefreshUpdatesCommand.ExecuteAsync();
        // The online ones are rescanned; an offline one can't be.
        Assert.Equal(["LAB-02", "LAB-03"], _server.ScanRequests.Single().Order());
        Assert.Contains("Checking 2 computers again", _main.Session.StatusText, StringComparison.Ordinal);

        // Meanwhile Chrome was updated on LAB-02: when the scans finish, the tab shows it without another click.
        _server.Reports["LAB-02"].Software[0] = new SoftwareItem { Name = "Google Chrome", Version = "131.0" };
        _server.FinishScans();
        await _main.TickAsync();
        Assert.Equal(["LAB-03", "OFFICE-2"], Inventory.UpdateComputers.Select(c => c.Computer).Order());
    }
}
