using System.Text;
using OpenDeploy.Core.Packages;

namespace OpenDeploy.Core.Tests;

public sealed class PackageEditingTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly PackageRepository _repo;

    public PackageEditingTests() => _repo = new PackageRepository(_dir.Path);

    public void Dispose() => _dir.Dispose();

    private static PackageDefinition Definition(string name) => new()
    {
        Name = name,
        Version = "1.0",
        Steps = [new PackageStep { Name = "Install", Type = StepTypes.Install, File = "setup.msi" }],
    };

    private static MemoryStream Bytes(string text) => new MemoryStream(Encoding.UTF8.GetBytes(text));

    [Fact]
    public void Saves_a_new_package_and_refuses_duplicates()
    {
        var saved = _repo.SaveEdited(Definition(" Acme Tool "), null);
        Assert.Equal("Acme Tool", saved.Name);
        Assert.True(File.Exists(_dir.Combine("Acme Tool", "package.yaml")));
        Assert.True(Directory.Exists(_dir.Combine("Acme Tool", "files")));

        Assert.Contains("already a package", Assert.Throws<ArgumentException>(() => _repo.SaveEdited(Definition("acme tool"), null)).Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => _repo.SaveEdited(Definition("  "), null));
    }

    [Fact]
    public async Task Renaming_moves_the_folder_and_its_files()
    {
        var p = _repo.SaveEdited(Definition("Acme"), null);
        await p.AddFileAsync("setup.msi", Bytes("msi"));
        _repo.SaveEdited(Definition("Other"), null);

        var def = PackageYaml.Parse(File.ReadAllText(p.File));
        def.Name = "Other";
        Assert.Throws<ArgumentException>(() => _repo.SaveEdited(def, "Acme")); // taken

        def.Name = "Acme Tool";
        def.Description = "Changed";
        var renamed = _repo.SaveEdited(def, "acme");
        Assert.False(Directory.Exists(_dir.Combine("Acme")));
        Assert.Equal("msi", File.ReadAllText(_dir.Combine("Acme Tool", "files", "setup.msi")));
        Assert.Equal("Changed", _repo.Get("Acme Tool").Definition.Description);

        // Changing only the letter case works too.
        def.Name = "ACME TOOL";
        _repo.SaveEdited(def, "Acme Tool");
        Assert.Equal("ACME TOOL", Assert.Single(_repo.List(), x => x.Name.StartsWith("ACME", StringComparison.Ordinal)).Name);
        Assert.Equal("msi", File.ReadAllText(Path.Combine(_repo.Get("ACME TOOL").FilesPath, "setup.msi")));
        _ = renamed;
    }

    [Fact]
    public async Task Copies_and_deletes_packages()
    {
        var p = _repo.SaveEdited(Definition("Acme"), null);
        await p.AddFileAsync("sub/setup.msi", Bytes("msi"));

        var copy = _repo.Copy("Acme", "Acme (test)");
        Assert.Equal("Acme (test)", copy.Name);
        Assert.Equal(new[] { Path.Combine("sub", "setup.msi") }, copy.Files().Select(f => f.Path));
        Assert.Equal("Install", Assert.Single(copy.Definition.Steps).Name);

        _repo.Delete("acme");
        Assert.Null(_repo.Find("Acme"));
        Assert.NotNull(_repo.Find("Acme (test)"));
        Assert.Throws<PackageNotFoundException>(() => _repo.Delete("Acme"));
    }

    [Fact]
    public async Task Adds_replaces_lists_and_deletes_files()
    {
        var p = _repo.SaveEdited(Definition("Acme"), null);
        var added = await p.AddFileAsync("setup.msi", Bytes("version 1"));
        Assert.Equal(("setup.msi", 9L), (added.Path, added.Size));
        await p.AddFileAsync("setup.msi", Bytes("v2"));
        await p.AddFileAsync(@"config\settings.ini", Bytes("x=1"));

        Assert.Equal(new[] { (Path.Combine("config", "settings.ini"), 3L), ("setup.msi", 2L) }, p.Files().Select(f => (f.Path, f.Size)));

        p.DeleteFile("config/settings.ini");
        Assert.False(Directory.Exists(Path.Combine(p.FilesPath, "config"))); // empty folder tidied away
        Assert.Throws<FileNotFoundException>(() => p.DeleteFile("nope.exe"));
    }

    [Theory]
    [InlineData("../../evil.exe")]
    [InlineData(@"..\package.yaml")]
    [InlineData("C:/Windows/win.ini")]
    [InlineData("")]
    [InlineData("a/./b")]
    public void Refuses_paths_outside_the_files_folder(string path)
    {
        var p = _repo.SaveEdited(Definition("Acme"), null);
        Assert.Throws<ArgumentException>(() => p.FilePath(path));
    }

    [Fact]
    public void Recognises_installers()
    {
        var reader = new FakeReader();
        var msi = _dir.Combine("app.msi");
        File.WriteAllBytes(msi, [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0, 0]);
        var info = InstallerInspector.Inspect(msi, "app.msi", reader);
        Assert.Equal(("MSI", "", "Acme Tool", "2.5.1", "Acme Ltd", "{GUID}"), (info.Kind, info.Parameters, info.ProductName, info.Version, info.Publisher, info.ProductCode));

        File.WriteAllText(msi, "not really an msi");
        info = InstallerInspector.Inspect(msi, "app.msi", reader);
        Assert.Null(info.ProductName);
        Assert.Contains("doesn't look like", info.Note, StringComparison.Ordinal);

        Assert.Equal(("Inno Setup", "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-"), Exe("MZ....Inno Setup Setup Data (6.2.0)....", reader));
        Assert.Equal(("NSIS", "/S"), Exe("MZ" + new string('x', 3 << 20) + "NullsoftInst", reader)); // past the first chunk
        Assert.Equal(("WiX bundle", "/quiet /norestart"), Exe("MZ .wixburn ... Inno Setup", reader)); // a bundle wins
        Assert.Equal(("InstallShield", "/s /v\"/qn /norestart\""), Exe("MZ InstallShield ", reader));
        Assert.Equal(("EXE", ""), Exe("MZ something else", reader));

        var exe = _dir.Combine("tool.exe");
        File.WriteAllText(exe, "MZ Nullsoft Install System");
        info = InstallerInspector.Inspect(exe, "tool.exe", reader);
        Assert.Equal(("NSIS", "Tool", "1.0"), (info.Kind, info.ProductName, info.Version));
        Assert.Equal("PowerShell", InstallerInspector.Inspect(exe.Replace(".exe", ".ps1", StringComparison.Ordinal), "x.ps1", null).Kind);
    }

    [Fact]
    public void Finds_a_signature_split_across_two_reads()
    {
        var text = new string('x', (1 << 20) - 5) + "NullsoftInst";
        using var stream = new MemoryStream(Encoding.ASCII.GetBytes(text));
        Assert.Equal("NSIS", InstallerInspector.DetectExe(stream).Kind);
    }

    private static (string, string) Exe(string content, FakeReader reader)
    {
        using var s = new MemoryStream(Encoding.ASCII.GetBytes(content));
        var (kind, parameters, _) = InstallerInspector.DetectExe(s);
        return (kind, parameters);
    }

    private sealed class FakeReader : IInstallerDetailsReader
    {
        public InstallerDetails? ReadMsi(string path) => new("Acme Tool", "2.5.1", "Acme Ltd", "{GUID}");

        public InstallerDetails? ReadExe(string path) => new("Tool", "1.0", "Tools Inc");
    }
}
