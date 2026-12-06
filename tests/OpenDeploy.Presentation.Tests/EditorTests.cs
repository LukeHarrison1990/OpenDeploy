using OpenDeploy.Client;
using OpenDeploy.Core.Packages;
using OpenDeploy.Presentation;

namespace OpenDeploy.Presentation.Tests;

/// <summary>Making and changing packages in the console.</summary>
public sealed class EditorTests : IDisposable
{
    private readonly FakeServer _server = new();
    private readonly FakeUi _ui = new();
    private readonly MainViewModel _main;
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "od-editor-" + Guid.NewGuid().ToString("N"));

    public EditorTests()
    {
        var session = new Session(_server, _ui) { InstallerReader = new FakeReader() };
        _main = new MainViewModel(session);
        Directory.CreateDirectory(_temp);
    }

    public void Dispose() => Directory.Delete(_temp, true);

    private string Msi(string name)
    {
        var path = Path.Combine(_temp, name);
        File.WriteAllBytes(path, [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 1, 2, 3, 4]);
        return path;
    }

    private string Exe(string name, string content)
    {
        var path = Path.Combine(_temp, name);
        File.WriteAllText(path, content);
        return path;
    }

    /// <summary>Opens the editor through the Packages screen and runs the test's steps in it.</summary>
    private PackageEditorViewModel? Editing(Action<PackageEditorViewModel> work)
    {
        PackageEditorViewModel? editor = null;
        _ui.OnDialog = d =>
        {
            editor = Assert.IsType<PackageEditorViewModel>(d);
            work(editor);
            return false;
        };
        return editor;
    }

    private static PackageDefinition Saved(FakeServer server) => PackageYaml.Parse(server.Saves[^1].Yaml);

    [Fact]
    public async Task Builds_a_package_from_an_MSI()
    {
        await _main.StartAsync();
        var msi = Msi("acme-2.5.1.msi");
        _ui.File = msi;
        Editing(e =>
        {
            Assert.Equal("New package", e.Title);
            Assert.Equal(("Acme Tool", "2.5.1", "Acme Ltd"), (e.Name, e.Version, e.Publisher));
            var step = Assert.Single(e.Steps);
            // Used from where it is (like \\dc1\netlogon\acme-2.5.1.msi), not copied.
            Assert.Equal(("Install Acme Tool", msi, ""), (step.Name, step.File, step.Parameters));
            Assert.True(step.UsesOutsideFile);
            Assert.Empty(e.Files);
            var condition = Assert.Single(e.Conditions.Items);
            Assert.Equal("'Acme Tool' is missing or older than 2.5.1", condition.Summary);
            Assert.Contains("MSI, Acme Tool 2.5.1", e.InstallerNote, StringComparison.Ordinal);
            e.SaveCommand.ExecuteAsync().GetAwaiter().GetResult();
        });
        await _main.Packages.NewFromInstallerCommand.ExecuteAsync();

        var save = Assert.Single(_server.Saves);
        Assert.Null(save.OldName);
        var def = Saved(_server);
        Assert.Equal(("Acme Tool", "2.5.1", ConditionTypes.Application), (def.Name, def.Version, def.Conditions[0].Type));
        Assert.Equal(msi, def.Steps[0].File);
        Assert.False(_server.PackageFiles.TryGetValue("Acme Tool", out var files) && files.Count > 0); // nothing uploaded
        Assert.Equal("Acme Tool", _main.Packages.Selected?.Name);
    }

    [Fact]
    public async Task Copies_installers_into_the_package_when_asked()
    {
        await _main.StartAsync();
        var editor = new PackageEditorViewModel(_main.Session, []) { CopyInstallers = true };
        editor.AddLocalFile(Msi("acme-2.5.1.msi"));
        Assert.Equal("acme-2.5.1.msi", editor.Steps[0].File);
        Assert.True(Assert.Single(editor.Files).IsNew);
        Assert.False(editor.CopyIntoPackageCommand.CanExecute(null));
    }

    [Fact]
    public async Task Copies_an_outside_installer_and_its_folder_into_the_package()
    {
        await _main.StartAsync();
        var editor = new PackageEditorViewModel(_main.Session, []);
        var msi = Msi("acme-2.5.1.msi");
        Exe("data.cab", "cab");
        Directory.CreateDirectory(Path.Combine(_temp, "sub"));
        File.WriteAllText(Path.Combine(_temp, "sub", "extra.dll"), "dll");
        editor.AddLocalFile(msi);
        var step = editor.Steps[0];
        Assert.True(step.IsOutsideInstaller);
        step.IncludeFolder = true;

        Assert.True(editor.CopyIntoPackageCommand.CanExecute(null));
        editor.CopyIntoPackageCommand.Execute(null);

        Assert.Equal("acme-2.5.1.msi", step.File);
        Assert.False(step.IncludeFolder);
        Assert.False(step.UsesOutsideFile);
        Assert.Equal(new[] { "acme-2.5.1.msi", "data.cab", Path.Combine("sub", "extra.dll") }, editor.Files.Select(f => f.Path).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Points_a_step_at_an_installer_elsewhere()
    {
        await _main.StartAsync();
        var editor = new PackageEditorViewModel(_main.Session, []);
        editor.AddStep(StepTypes.Install);
        _ui.File = @"\\dc1\netlogon\Affinity\affinity.msi";
        editor.BrowseInstallerCommand.Execute(null);
        Assert.Equal(@"\\dc1\netlogon\Affinity\affinity.msi", editor.Steps[0].File);
        Assert.True(editor.Steps[0].IsOutsideInstaller);
        Assert.Contains("Server", editor.Steps[0].OutsideFileText, StringComparison.Ordinal);
    }

    [Fact]
    public void Ticks_windows_releases()
    {
        var model = new Condition { Type = ConditionTypes.OS };
        var editor = new ConditionEditor(model, () => { });
        Assert.Equal(5, editor.WorkstationReleases.Count);
        Assert.Equal(8, editor.ServerReleases.Count);
        editor.WorkstationReleases.Single(r => r.Label == "Windows 11").IsChecked = true;
        editor.ServerReleases.Single(r => r.Label == "Server 2022").IsChecked = true;
        Assert.Equal(new[] { "Windows11", "Server2022" }, model.Release);
        Assert.Equal("Windows: Windows 11 or Server 2022", editor.Summary);
        editor.WorkstationReleases.Single(r => r.Label == "Windows 11").IsChecked = false;
        Assert.Equal(new[] { "Server2022" }, model.Release);
    }

    [Fact]
    public async Task Suggests_switches_for_an_exe_and_says_when_it_cant()
    {
        await _main.StartAsync();
        var editor = new PackageEditorViewModel(_main.Session, ["7-Zip"]);
        editor.AddLocalFile(Exe("tool-setup.exe", "MZ ... Inno Setup Setup Data (6.2.2)"), copy: true);
        Assert.Equal("/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-", editor.Steps[0].Parameters);
        Assert.Equal("Tool", editor.Name); // from the EXE's version information
        Assert.Empty(editor.Conditions.Items); // no version check for EXEs: their names in Programs and Features vary

        editor.AddLocalFile(Exe("other.exe", "MZ nothing recognisable"), copy: true);
        Assert.Equal("", editor.Steps[1].Parameters);
        Assert.Contains("Couldn't tell what made this installer", editor.InstallerNote, StringComparison.Ordinal);

        // A file that isn't an installer is just added.
        editor.AddLocalFile(Exe("settings.ini", "x=1"));
        Assert.Equal(2, editor.Steps.Count);
        Assert.Equal(3, editor.Files.Count);
    }

    [Fact]
    public async Task Edits_renames_and_reorders()
    {
        await _main.StartAsync();
        _main.Packages.Selected = _main.Packages.Items.Single(i => i.Name == "7-Zip");
        Editing(e =>
        {
            Assert.Equal("Edit 7-Zip", e.Title);
            Assert.False(e.IsDirty);
            e.Name = "7-Zip 24";
            e.AddStepType = StepTypes.Command;
            e.AddStepCommand.Execute(null);
            var cmd = e.SelectedStep!;
            Assert.Equal(("Command", "2."), (cmd.Name, cmd.Number));
            cmd.Name = "Tidy start menu";
            cmd.Command = "del \"%ProgramData%\\x.lnk\"";
            cmd.ContinueOnError = true;
            cmd.TimeoutText = "abc";
            e.MoveStepUpCommand.Execute(null);
            Assert.Equal("1.", cmd.Number);
            Assert.False(e.MoveStepUpCommand.CanExecute(null));

            // A bad number is caught before anything is saved.
            e.SaveCommand.ExecuteAsync().GetAwaiter().GetResult();
            Assert.Empty(_server.Saves);
            Assert.Contains("Timeout needs to be a whole number", _ui.Messages[^1].Text, StringComparison.Ordinal);

            cmd.TimeoutText = "5";
            cmd.SuccessCodesText = "0, 1";
            e.SelectedFile = e.Files.Single(f => f.Path == "setup.msi");
            _ui.Answer = true; // yes, remove it although a step uses it
            e.RemoveFileCommand.Execute(null);
            e.AddLocalFile(Msi("setup.msi"), copy: true); // ...and replace it
            e.SaveCommand.ExecuteAsync().GetAwaiter().GetResult();
        });
        await _main.Packages.EditCommand.ExecuteAsync();

        var save = Assert.Single(_server.Saves);
        Assert.Equal("7-Zip", save.OldName);
        var def = Saved(_server);
        Assert.Equal("7-Zip 24", def.Name);
        Assert.Equal(new[] { "Tidy start menu", "Install 7-Zip" }, def.Steps.Select(s => s.Name));
        Assert.Equal((ErrorMode.Continue, (int?)5), (def.Steps[0].ErrorMode, def.Steps[0].TimeoutMinutes));
        Assert.Equal(new long[] { 0, 1 }, def.Steps[0].SuccessCodes);
        Assert.Empty(_server.DeletedFiles); // replaced, not deleted
        Assert.Equal(12, _server.PackageFiles["7-Zip 24"]["setup.msi"].Length);
        Assert.Equal("7-Zip 24", _main.Packages.Selected?.Name);
    }

    [Fact]
    public async Task Says_what_to_fix_before_saving()
    {
        await _main.StartAsync();
        var e = new PackageEditorViewModel(_main.Session, []);
        e.AddStep(StepTypes.Install);
        e.Conditions.Add(ConditionTypes.Application);
        await e.SaveCommand.ExecuteAsync();
        var text = Assert.Single(_ui.Messages).Text;
        Assert.Contains("Give the package a name.", text, StringComparison.Ordinal);
        Assert.Contains("Step 1. Install: choose the installer file.", text, StringComparison.Ordinal);
        Assert.Contains("needs an application name", text, StringComparison.Ordinal);
        Assert.Empty(_server.Saves);
    }

    [Fact]
    public async Task Saves_a_package_that_isnt_ready_and_asks_whether_to_carry_on()
    {
        await _main.StartAsync();
        _server.ProblemsAfterSave = n => n == "Draft" ? ["Step 1 needs its file."] : [];
        var e = new PackageEditorViewModel(_main.Session, []) { Name = "Draft" };
        e.AddStep(StepTypes.Command).Command = "echo hi";
        var closed = false;
        e.CloseRequested += (_, ok) => closed = ok;

        _ui.Answer = true; // keep editing
        await e.SaveCommand.ExecuteAsync();
        Assert.False(closed);
        Assert.False(e.IsDirty);
        Assert.Equal("Edit Draft", e.Title); // it exists now
        Assert.Contains("needs its file", e.ProblemsText, StringComparison.Ordinal);

        _ui.Answer = false;
        e.Description = "x";
        await e.SaveCommand.ExecuteAsync();
        Assert.True(closed);
        Assert.Equal("Draft", _server.Saves[^1].OldName); // the second save updates it
    }

    [Fact]
    public async Task Asks_before_closing_with_changes()
    {
        await _main.StartAsync();
        var e = new PackageEditorViewModel(_main.Session, []);
        Assert.True(e.ConfirmClose());
        Assert.Empty(_ui.Questions);
        e.Name = "x";
        _ui.Answer = false;
        Assert.False(e.ConfirmClose());
    }

    [Fact]
    public async Task Duplicates_then_opens_the_copy()
    {
        await _main.StartAsync();
        _main.Packages.Selected = _main.Packages.Items.Single(i => i.Name == "7-Zip");
        PackageEditorViewModel? editor = null;
        _ui.OnDialog = d => (editor = (PackageEditorViewModel)d) is null;
        await _main.Packages.DuplicateCommand.ExecuteAsync();
        Assert.Equal("Edit 7-Zip (copy)", editor?.Title);
        Assert.Contains(_server.Packages, p => p.Name == "7-Zip (copy)");

        _main.Packages.Selected = _main.Packages.Items.Single(i => i.Name == "7-Zip");
        await _main.Packages.DuplicateCommand.ExecuteAsync();
        Assert.Equal("Edit 7-Zip (copy 2)", editor?.Title);
    }

    [Fact]
    public async Task Deletes_after_warning_about_groups()
    {
        _server.GroupList.Add(new GroupView("Starter", null, ["7-Zip", "Notepad++"], true, []));
        await _main.StartAsync();
        _main.Packages.Selected = _main.Packages.Items.Single(i => i.Name == "7-Zip");
        _ui.Answer = false;
        await _main.Packages.DeleteCommand.ExecuteAsync();
        Assert.Contains("the group: Starter", Assert.Single(_ui.Questions), StringComparison.Ordinal);
        Assert.Contains(_server.Packages, p => p.Name == "7-Zip");
        _ui.Answer = true;
        await _main.Packages.DeleteCommand.ExecuteAsync();
        Assert.DoesNotContain(_server.Packages, p => p.Name == "7-Zip");
        Assert.DoesNotContain(_main.Packages.Items, i => i.Name == "7-Zip");
    }

    [Fact]
    public void Condition_fields_follow_the_type()
    {
        var models = new List<Condition>();
        var changed = 0;
        var list = new ConditionListEditor(models, () => changed++);
        var arch = list.Add(ConditionTypes.Architecture);
        Assert.True(arch.X64);
        arch.Arm64 = true;
        arch.X64 = false;
        Assert.Equal(new[] { "arm64" }, models[0].Value);

        var app = list.Add(ConditionTypes.Application);
        Assert.Equal("NotInstalledOrOlder", app.State);
        Assert.True(app.NeedsVersion);
        app.NamesText = "Java 8*\r\n\r\n  JRE* ";
        app.State = "NotInstalled";
        Assert.False(app.NeedsVersion);
        Assert.Equal(new[] { "Java 8*", "JRE*" }, models[1].Name);
        Assert.Equal("'Java 8*' (+1) is not installed", app.Summary);

        var reg = list.Add(ConditionTypes.Registry);
        Assert.False(reg.NeedsCompareValue);
        reg.State = "Equals";
        Assert.True(reg.NeedsCompareValue);

        var user = list.Add(ConditionTypes.LoggedOnUser);
        Assert.True(user.RequireNobody);
        user.RequireLoggedOn = true;
        Assert.Equal("LoggedOn", models[3].State);

        list.Selected = arch;
        list.RemoveCommand.Execute(null);
        Assert.Equal(3, models.Count);
        Assert.Same(app, list.Selected);
        Assert.True(changed > 0);
        Assert.Equal("3 conditions, all of which must be true.", list.CountText);
    }

    [Fact]
    public async Task Duplicates_and_removes_steps()
    {
        await _main.StartAsync();
        var e = new PackageEditorViewModel(_main.Session, ["7-Zip"]) { Name = "P" };
        var nested = e.AddStep(StepTypes.Nested);
        nested.Package = "7-Zip";
        nested.Conditions.Add(ConditionTypes.Architecture);
        e.DuplicateStepCommand.Execute(null);
        Assert.Equal(new[] { "Run another package", "Run another package (copy)" }, e.Steps.Select(s => s.Name));
        Assert.Equal("7-Zip", e.Steps[1].Package);
        e.Steps[1].Conditions.Items[0].X86 = true;
        Assert.Single(nested.Conditions.Items[0].Model.Value); // a real copy, not shared

        e.SelectedStep = e.Steps[0];
        e.RemoveStepCommand.Execute(null);
        Assert.Equal("1.", Assert.Single(e.Steps).Number);
    }

    private sealed class FakeReader : IInstallerDetailsReader
    {
        public InstallerDetails? ReadMsi(string path) => new("Acme Tool", "2.5.1", "Acme Ltd", "{GUID}");

        public InstallerDetails? ReadExe(string path) => new("Tool", "1.0", "Tools Inc");
    }
}
