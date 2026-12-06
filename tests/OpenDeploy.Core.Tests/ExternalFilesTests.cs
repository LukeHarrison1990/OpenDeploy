using OpenDeploy.Core.Packages;
using OpenDeploy.Protocol;

namespace OpenDeploy.Core.Tests;

/// <summary>Installers that stay where they are (e.g. \\dc1\netlogon\setup.msi), and Windows release conditions.</summary>
public sealed class ExternalFilesTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly PackageRepository _repo;

    public ExternalFilesTests()
    {
        _repo = new PackageRepository(_dir.Combine("Packages"));
        Directory.CreateDirectory(_dir.Combine("share", "app"));
        File.WriteAllText(_dir.Combine("share", "app", "setup.msi"), "msi");
        File.WriteAllText(_dir.Combine("share", "app", "setup.cab"), "cab");
    }

    public void Dispose() => _dir.Dispose();

    private StoredPackage Add(string name, params PackageStep[] steps)
    {
        var p = _repo.Create(name);
        p.Definition.Steps.AddRange(steps);
        return PackageRepository.Save(p.Directory, p.Definition);
    }

    [Fact]
    public void Tells_full_paths_from_package_files()
    {
        Assert.True(PackageFilePaths.IsExternal(@"\\dc1\netlogon\setup.msi"));
        Assert.True(PackageFilePaths.IsExternal(@"C:\Installers\setup.exe"));
        Assert.True(PackageFilePaths.IsExternal("//server/share/x.msi"));
        Assert.False(PackageFilePaths.IsExternal("setup.msi"));
        Assert.False(PackageFilePaths.IsExternal(@"sub\setup.msi"));
        Assert.False(PackageFilePaths.IsExternal(null));
    }

    [Fact]
    public void An_outside_installer_is_copied_on_its_own_and_run_by_name()
    {
        var msi = _dir.Combine("share", "app", "setup.msi");
        var p = Add("App",
            new PackageStep { Name = "Install", Type = StepTypes.Install, File = msi },
            new PackageStep { Name = "Again", Type = StepTypes.Install, File = msi },
            new PackageStep { Name = "Folder", Type = StepTypes.Install, File = msi, IncludeFolder = true });

        var expanded = new PackageExpander(_repo).Expand(p);

        Assert.Equal(3, expanded.FileSources.Count);   // the package's own files, the msi (once), its folder
        Assert.Equal(new FileSource(msi, SingleFile: true), expanded.FileSources[1]);
        Assert.Equal(new FileSource(_dir.Combine("share", "app")), expanded.FileSources[2]);
        Assert.Equal(new[] { 1, 1, 2 }, expanded.Steps.Select(s => s.FilesIndex));
        Assert.All(expanded.Steps, s => Assert.Equal("setup.msi", s.JobFile));
        Assert.Empty(new PackageValidator(_repo).Validate(p));
    }

    [Fact]
    public void An_outside_folder_or_file_can_be_copied()
    {
        var p = Add("Copy",
            new PackageStep { Name = "Folder", Type = StepTypes.FileCopy, Source = _dir.Combine("share", "app"), Destination = @"C:\App" },
            new PackageStep { Name = "File", Type = StepTypes.FileCopy, Source = _dir.Combine("share", "app", "setup.cab"), Destination = @"C:\App" });

        var expanded = new PackageExpander(_repo).Expand(p);

        Assert.Equal("*", expanded.Steps[0].JobSource);
        Assert.False(expanded.FileSources[expanded.Steps[0].FilesIndex].SingleFile);
        Assert.Equal("setup.cab", expanded.Steps[1].JobSource);
        Assert.True(expanded.FileSources[expanded.Steps[1].FilesIndex].SingleFile);
    }

    [Fact]
    public void A_missing_outside_file_is_a_problem()
    {
        var p = Add("Gone",
            new PackageStep { Name = "Install", Type = StepTypes.Install, File = _dir.Combine("share", "missing.msi") },
            new PackageStep { Name = "Copy", Type = StepTypes.FileCopy, Source = _dir.Combine("nowhere"), Destination = @"C:\X" });

        var issues = new PackageValidator(_repo).Validate(p);

        Assert.Equal(2, issues.Count);
        Assert.All(issues, i => Assert.Contains("can't find", i, StringComparison.Ordinal));
    }

    [Fact]
    public void Include_folder_and_releases_round_trip()
    {
        var def = new PackageDefinition
        {
            Name = "X",
            Steps = [new PackageStep { Name = "Install", Type = StepTypes.Install, File = @"\\dc1\netlogon\x.msi", IncludeFolder = true }],
            Conditions = [new Condition { Type = ConditionTypes.OS, Release = ["Windows10", "Windows11"] }],
        };
        var text = PackageYaml.Serialize(def);
        Assert.Contains("IncludeFolder: true", text, StringComparison.Ordinal);

        var back = PackageYaml.Parse(text);
        Assert.True(back.Steps[0].IncludeFolder);
        Assert.Equal(new[] { "Windows10", "Windows11" }, back.Conditions[0].Release);
        Assert.Equal("Windows: Windows 10 or Windows 11", PackageText.Condition(back.Conditions[0]));
    }

    [Fact]
    public void Unknown_release_is_a_problem()
    {
        var p = _repo.Create("R");
        p.Definition.Steps.Add(new PackageStep { Name = "Cmd", Type = StepTypes.Command, Command = "echo" });
        p.Definition.Conditions.Add(new Condition { Type = ConditionTypes.OS, Release = ["Windows12"] });
        p = PackageRepository.Save(p.Directory, p.Definition);
        Assert.Contains(new PackageValidator(_repo).Validate(p), i => i.Contains("Windows12", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("10.0.22631", "Workstation", "Windows11")]
    [InlineData("10.0.19045", "Workstation", "Windows10")]
    [InlineData("6.1.7601", "Workstation", "Windows7")]
    [InlineData("6.3.9600", "Workstation", "Windows81")]
    [InlineData("6.1.7601", "Server", "Server2008R2")]
    [InlineData("10.0.14393", "Server", "Server2016")]
    [InlineData("10.0.17763", "DomainController", "Server2019")]
    [InlineData("10.0.20348", "Server", "Server2022")]
    [InlineData("10.0.26100", "Server", "Server2025")]
    public void Recognises_each_release(string version, string productType, string expected)
    {
        var matches = WindowsReleases.All.Where(r => WindowsReleases.Matches(r, version, productType)).Select(r => r.Name);
        Assert.Equal(new[] { expected }, matches);
    }

    [Fact]
    public void Finds_releases_by_friendly_names()
    {
        Assert.Equal("Windows81", WindowsReleases.Find("Windows 8.1")?.Name);
        Assert.Equal("Server2012R2", WindowsReleases.Find("server 2012 r2")?.Name);
        Assert.Null(WindowsReleases.Find("Windows 12"));
    }
}
