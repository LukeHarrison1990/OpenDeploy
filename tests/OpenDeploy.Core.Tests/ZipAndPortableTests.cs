using System.IO.Compression;
using System.Text;
using OpenDeploy.Core.Library;
using OpenDeploy.Core.Packages;
using OpenDeploy.Core.Yaml;

namespace OpenDeploy.Core.Tests;

/// <summary>Installers inside ZIP files, and portable apps (files to unpack and run, with no installer).</summary>
public sealed class ZipAndPortableTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeWinGet _web;
    private readonly HttpClient _http;
    private readonly PackageRepository _repo;
    private readonly PackageLibrary _library;

    public ZipAndPortableTests()
    {
        _web = new FakeWinGet(_dir.Combine("winget"));
        _http = new HttpClient(_web);
        _repo = new PackageRepository(_dir.Combine("Packages"));
        _library = new PackageLibrary(_repo, new WinGetClient(_http));
    }

    public void Dispose()
    {
        _http.Dispose();
        _web.Dispose();
        _dir.Dispose();
    }

    private static byte[] Zip(params (string Name, string Content)[] files)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in files)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(content);
            }
        }
        return stream.ToArray();
    }

    private static WinGetInstaller Select(string id, string arch = "x64") =>
        InstallerSelector.Select(YamlTree.LoadMap(Fixtures.InstallerManifest(id)), new InstallerPreferences(arch));

    // ---- Choosing them, from real manifests ----

    [Fact]
    public void Caffeine_is_a_portable_app_in_a_ZIP()
    {
        var i = Select("ZhornSoftware.Caffeine");
        Assert.True(i.IsZip);
        Assert.True(i.IsPortable);
        Assert.Equal("x64", i.Architecture);
        Assert.Equal(new[] { "caffeine64.exe" }, i.NestedFiles);
        Assert.Equal("caffeine.zip", WinGetClient.FileNameFor(i));
    }

    [Fact]
    public void XYplorer_is_an_NSIS_installer_in_a_ZIP()
    {
        var i = Select("CologneCodeCompany.XYplorer");
        Assert.True(i.IsZip);
        Assert.Equal("nullsoft", i.EffectiveType);
        Assert.Equal(new[] { "XYplorer64_28.50_Install.exe" }, i.NestedFiles);
        Assert.Equal("/S", InstallerCommandLine.Arguments(i));
    }

    [Fact]
    public void Nicotine_is_an_MSI_in_a_ZIP_for_each_architecture()
    {
        var x64 = Select("Nicotine+.Nicotine+");
        Assert.True(x64.IsMsi);
        Assert.Equal(new[] { "Nicotine+-3.3.11-amd64.msi" }, x64.NestedFiles);
        Assert.Equal(string.Empty, InstallerCommandLine.Arguments(x64));
        Assert.Equal(new[] { "Nicotine+-3.3.11-arm64.msi" }, Select("Nicotine+.Nicotine+", "arm64").NestedFiles);
    }

    [Fact]
    public void RegRunCK_is_a_bare_portable_program()
    {
        var i = Select("Greatis.RegRun.RegRunCK");
        Assert.False(i.IsZip);
        Assert.True(i.IsPortable);
        Assert.Equal("x86", i.Architecture);   // the only one offered
        Assert.Equal("regrunck.exe", WinGetClient.FileNameFor(i));
    }

    [Fact]
    public void A_real_installer_beats_a_portable_copy()
    {
        var manifest = YamlTree.LoadMap("""
            PackageIdentifier: Contoso.Both
            PackageVersion: 1.0
            Installers:
            - Architecture: x64
              InstallerType: zip
              NestedInstallerType: portable
              NestedInstallerFiles:
              - RelativeFilePath: tool.exe
              InstallerUrl: https://example.com/tool.zip
              InstallerSha256: AA
            - Architecture: x64
              InstallerType: inno
              InstallerUrl: https://example.com/setup.exe
              InstallerSha256: BB
            ManifestType: installer
            """);
        Assert.Equal("inno", InstallerSelector.Select(manifest, new InstallerPreferences()).InstallerType);
    }

    [Fact]
    public void A_ZIP_must_say_which_installer_to_run()
    {
        var manifest = YamlTree.LoadMap("""
            PackageIdentifier: Contoso.Vague
            PackageVersion: 1.0
            Installers:
            - Architecture: x64
              InstallerType: zip
              NestedInstallerType: msi
              InstallerUrl: https://example.com/setup.zip
              InstallerSha256: AA
            ManifestType: installer
            """);
        Assert.Throws<NoSuitableInstallerException>(() => InstallerSelector.Select(manifest, new InstallerPreferences()));
    }

    // ---- Importing them ----

    private const string NestedMsi = "NestedInstallerType: msi\nNestedInstallerFiles:\n- RelativeFilePath: setup/contoso.msi\n";
    private const string NestedPortable = "NestedInstallerType: portable\nNestedInstallerFiles:\n- RelativeFilePath: bin/tool.exe\n";

    [Fact]
    public async Task Unpacks_a_ZIP_and_runs_the_installer_inside()
    {
        _web.AddPackage("Contoso.Tool", "1.0", "zip", Zip(("setup/contoso.msi", "msi"), ("setup/data.cab", "cab")), NestedMsi);

        var p = await _library.ImportAsync("Contoso.Tool", new ImportOptions());

        var step = Assert.Single(p.Definition.Steps);
        Assert.Equal(StepTypes.Install, step.Type);
        Assert.Equal(@"installer\setup\contoso.msi", step.File);
        Assert.Null(step.Parameters);
        Assert.Equal("msi (zip)", p.Definition.InstallerType);
        Assert.True(File.Exists(Path.Combine(p.FilesPath, "installer", "setup", "data.cab")));   // what's beside it comes too
        Assert.Empty(Directory.GetFiles(p.FilesPath));                                              // the ZIP itself is gone
        Assert.Empty(new PackageValidator(_repo).Validate(_repo.Get("Contoso Tool")));
    }

    [Fact]
    public async Task Installs_a_portable_app_into_Program_Files()
    {
        _web.AddPackage("Contoso.Tool", "1.0", "zip", Zip(("bin/tool.exe", "exe"), ("bin/readme.txt", "hello")), NestedPortable);

        var p = await _library.ImportAsync("Contoso.Tool", new ImportOptions());

        var step = Assert.Single(p.Definition.Steps);
        Assert.Equal(StepTypes.PowerShell, step.Type);
        Assert.Equal("Install Contoso Tool 1.0 (portable)", step.Name);
        Assert.True(step.Managed);
        Assert.True(File.Exists(Path.Combine(p.FilesPath, "app", "bin", "tool.exe")));
        Assert.True(File.Exists(Path.Combine(p.FilesPath, "app", "bin", "readme.txt")));
        Assert.Equal("portable (zip)", p.Definition.InstallerType);

        var script = step.Script!;
        Assert.Contains(@"$target = Join-Path $env:ProgramFiles 'Contoso\Contoso Tool'", script, StringComparison.Ordinal);
        Assert.Contains("$source = Join-Path (Get-Location) 'app'", script, StringComparison.Ordinal);
        Assert.Contains("(Join-Path $menu 'Contoso Tool.lnk')", script, StringComparison.Ordinal);
        Assert.Contains(@"$link.TargetPath = Join-Path $target 'bin\tool.exe'", script, StringComparison.Ordinal);
        Assert.Contains(@"CurrentVersion\Uninstall\OpenDeploy_Contoso.Tool'", script, StringComparison.Ordinal);
        Assert.Contains("-Name DisplayName -Value 'Contoso Tool'", script, StringComparison.Ordinal);
        Assert.Contains("-Name DisplayVersion -Value '1.0'", script, StringComparison.Ordinal);

        // The version check looks for what the script registers.
        var app = p.Definition.Conditions.Single(c => c.Type == ConditionTypes.Application);
        Assert.Equal("Contoso Tool", app.Name![0]);
        Assert.Equal("1.0", app.Version);
        Assert.Empty(new PackageValidator(_repo).Validate(_repo.Get("Contoso Tool")));
    }

    [Fact]
    public async Task Installs_a_portable_program_that_isnt_zipped()
    {
        _web.AddPackage("Contoso.Tool", "1.0", "portable", Encoding.UTF8.GetBytes("exe"));

        var p = await _library.ImportAsync("Contoso.Tool", new ImportOptions());

        Assert.True(File.Exists(Path.Combine(p.FilesPath, "app", "setup-1.0.exe")));
        Assert.Contains(@"$link.TargetPath = Join-Path $target 'setup-1.0.exe'", p.Definition.Steps[0].Script, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Updating_a_portable_app_replaces_its_files_and_keeps_your_steps()
    {
        _web.AddPackage("Contoso.Tool", "1.0", "zip", Zip(("bin/tool.exe", "v1"), ("bin/old.dll", "old")), NestedPortable);
        var p = await _library.ImportAsync("Contoso.Tool", new ImportOptions());
        p.Definition.Steps.Add(new PackageStep { Name = "Configure", Type = StepTypes.Command, Command = "echo configured" });
        PackageRepository.Save(p.Directory, p.Definition);

        _web.AddPackage("Contoso.Tool", "2.0", "zip", Zip(("bin/tool.exe", "v2")), NestedPortable);
        var check = await _library.UpdateAsync(_repo.Get("Contoso Tool"));

        Assert.True(check.UpdateAvailable);
        var updated = _repo.Get("Contoso Tool");
        Assert.Equal(new[] { "Install Contoso Tool 2.0 (portable)", "Configure" }, updated.Definition.Steps.Select(s => s.Name));
        Assert.Equal("v2", File.ReadAllText(Path.Combine(updated.FilesPath, "app", "bin", "tool.exe")));
        Assert.False(File.Exists(Path.Combine(updated.FilesPath, "app", "bin", "old.dll")));
    }

    [Fact]
    public async Task Moving_from_an_installer_to_a_ZIP_tidies_the_old_installer_away()
    {
        _web.AddPackage("Contoso.Tool", "1.0", "msi", Encoding.UTF8.GetBytes("v1"));
        await _library.ImportAsync("Contoso.Tool", new ImportOptions());

        _web.AddPackage("Contoso.Tool", "2.0", "zip", Zip(("setup/contoso.msi", "v2")), NestedMsi);
        await _library.UpdateAsync(_repo.Get("Contoso Tool"));

        var p = _repo.Get("Contoso Tool");
        Assert.Equal(@"installer\setup\contoso.msi", p.Definition.Steps[0].File);
        Assert.Empty(Directory.GetFiles(p.FilesPath));   // setup-1.0.msi has gone
    }

    [Fact]
    public async Task Refuses_a_ZIP_without_the_installer_its_manifest_names()
    {
        _web.AddPackage("Contoso.Tool", "1.0", "zip", Zip(("other.msi", "msi")), NestedMsi);
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => _library.ImportAsync("Contoso.Tool", new ImportOptions()));
        Assert.Contains(@"setup\contoso.msi", ex.Message, StringComparison.Ordinal);
        Assert.Null(_repo.Find("Contoso Tool"));
    }

    [Fact]
    public async Task Refuses_a_ZIP_that_would_write_outside_its_folder()
    {
        _web.AddPackage("Contoso.Tool", "1.0", "zip", Zip(("../../../escaped.txt", "x"), ("setup/contoso.msi", "msi")), NestedMsi);
        await Assert.ThrowsAnyAsync<IOException>(() => _library.ImportAsync("Contoso.Tool", new ImportOptions()));
        Assert.Null(_repo.Find("Contoso Tool"));
        Assert.False(File.Exists(_dir.Combine("Packages", "escaped.txt")));
    }

    [Fact]
    public async Task Says_what_importing_would_do()
    {
        _web.AddPackage("Contoso.Tool", "1.0", "zip", Zip(("bin/tool.exe", "exe")), NestedPortable);
        var portable = await _library.InspectAsync("Contoso.Tool", new InstallerPreferences());
        Assert.Equal("a portable app (ZIP) for x64, copied to Program Files with a Start menu shortcut for everyone", portable.Installer);

        _web.AddPackage("Contoso.Other", "1.0", "zip", Zip(("setup/contoso.msi", "msi")), NestedMsi);
        var zipped = await _library.InspectAsync("Contoso.Other", new InstallerPreferences());
        Assert.Equal("MSI inside a ZIP for x64, installed silently for all users", zipped.Installer);
    }
}
