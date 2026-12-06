using System.IO.Compression;
using OpenDeploy.Core.Import;
using OpenDeploy.Core.Packages;

namespace OpenDeploy.Core.Tests;

public sealed class PackageArchiveTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly PackageRepository _packages;
    private readonly GroupRepository _groups;

    public PackageArchiveTests()
    {
        _packages = new PackageRepository(_dir.Combine("from", "Packages"));
        _groups = new GroupRepository(_dir.Combine("from", "Groups"));
        Directory.CreateDirectory(_dir.Combine("share", "app"));
        File.WriteAllText(_dir.Combine("share", "app", "app.msi"), "app msi");
        File.WriteAllText(_dir.Combine("share", "app", "app.cab"), "app cab");

        var own = _packages.Create("Own");
        own.Definition.Steps.Add(new PackageStep { Name = "Install", Type = StepTypes.Install, File = "setup.exe" });
        PackageRepository.Save(own.Directory, own.Definition);
        Directory.CreateDirectory(Path.Combine(own.FilesPath, "sub"));
        File.WriteAllText(Path.Combine(own.FilesPath, "setup.exe"), "exe");
        File.WriteAllText(Path.Combine(own.FilesPath, "sub", "a.ini"), "ini");

        var share = _packages.Create("Share");
        share.Definition.Steps.Add(new PackageStep { Name = "Install", Type = StepTypes.Install, File = _dir.Combine("share", "app", "app.msi"), IncludeFolder = true });
        share.Definition.Steps.Add(new PackageStep { Name = "Then", Type = StepTypes.Nested, Package = "Own" });
        PackageRepository.Save(share.Directory, share.Definition);

        _groups.Save(new PackageGroup { Name = "Lab", Packages = ["Share"] });
    }

    public void Dispose() => _dir.Dispose();

    private string Export(bool includeFiles, out List<string> notes, params string[] groups)
    {
        var path = _dir.Combine("export.odpack");
        using var file = File.Create(path);
        notes = PackageArchive.Write(file, _packages, _groups, [], groups, includeFiles);
        return path;
    }

    [Fact]
    public void A_group_brings_its_packages_and_the_packages_they_run()
    {
        var path = Export(includeFiles: true, out var notes, "Lab");
        Assert.Empty(notes);

        var contents = PackageArchive.Read(path);
        Assert.Equal(new[] { "Share", "Own" }, contents.Packages.Select(p => p.Name));
        Assert.Equal("Lab", Assert.Single(contents.Groups).Name);
        Assert.True(contents.IncludesFiles);
        // In the export, the share's installer (and its folder) is part of the package.
        Assert.Equal("app.msi", contents.Packages[0].Steps[0].File);
        Assert.False(contents.Packages[0].Steps[0].IncludeFolder);
    }

    [Fact]
    public void Round_trips_to_another_server_with_files()
    {
        var path = Export(includeFiles: true, out _, "Lab");
        var other = new PackageRepository(_dir.Combine("to", "Packages"));
        var otherGroups = new GroupRepository(_dir.Combine("to", "Groups"));

        var (items, groups) = PackageArchive.Unpack(path, _dir.Combine("unpacked"));
        var outcome = PackageImport.Apply(other, otherGroups, items, groups, new ImportOptions());

        Assert.Equal(new[] { "Share", "Own" }, outcome.Imported);
        Assert.Equal(new[] { "Lab" }, outcome.Groups);
        var own = other.Get("Own");
        Assert.Equal("ini", File.ReadAllText(Path.Combine(own.FilesPath, "sub", "a.ini")));
        var share = other.Get("Share");
        Assert.Equal("app cab", File.ReadAllText(Path.Combine(share.FilesPath, "app.cab")));
        Assert.Empty(new PackageValidator(other).Validate(share));
    }

    [Fact]
    public void Without_files_keeps_references_to_the_share()
    {
        var path = Export(includeFiles: false, out _, "Lab");
        using (var zip = ZipFile.OpenRead(path))
        {
            Assert.DoesNotContain(zip.Entries, e => e.FullName.Contains("/files/", StringComparison.Ordinal));
        }
        var contents = PackageArchive.Read(path);
        Assert.False(contents.IncludesFiles);
        Assert.Equal(_dir.Combine("share", "app", "app.msi"), contents.Packages[0].Steps[0].File);
    }

    [Fact]
    public void Notes_installers_it_cant_read()
    {
        var p = _packages.Get("Share");
        p.Definition.Steps[0].File = _dir.Combine("share", "gone", "x.msi");
        p.Definition.Steps[0].IncludeFolder = false;
        PackageRepository.Save(p.Directory, p.Definition);

        var path = Export(includeFiles: true, out var notes, "Lab");
        Assert.Contains("x.msi", Assert.Single(notes), StringComparison.Ordinal);
        Assert.EndsWith("x.msi", PackageArchive.Read(path).Packages[0].Steps[0].File, StringComparison.Ordinal);
        Assert.NotEqual("x.msi", PackageArchive.Read(path).Packages[0].Steps[0].File);   // still the full path
    }

    [Fact]
    public void Refuses_files_that_arent_exports_and_entries_that_escape()
    {
        var notZip = _dir.Combine("not.odpack");
        File.WriteAllText(notZip, "hello");
        Assert.Throws<InvalidDataException>(() => PackageArchive.Read(notZip));

        var other = _dir.Combine("other.odpack");
        using (var zip = ZipFile.Open(other, ZipArchiveMode.Create))
        {
            zip.CreateEntry("readme.txt");
        }
        Assert.Contains("isn't an OpenDeploy export", Assert.Throws<InvalidDataException>(() => PackageArchive.Read(other)).Message, StringComparison.Ordinal);

        var path = Export(includeFiles: false, out _, "Lab");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
        {
            zip.CreateEntry("packages/../../evil.txt");
        }
        Assert.Throws<InvalidDataException>(() => PackageArchive.Unpack(path, _dir.Combine("unpacked")));
        Assert.False(File.Exists(_dir.Combine("evil.txt")));
    }
}
