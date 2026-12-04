using OpenDeploy.Core.Library;
using OpenDeploy.Core.Yaml;

namespace OpenDeploy.Core.Tests;

/// <summary>Installer choice against real manifests from the WinGet repository.</summary>
public class InstallerSelectionTests
{
    private static WinGetInstaller Select(string id, string arch = "x64", string prefer = "msi") =>
        InstallerSelector.Select(YamlTree.LoadMap(Fixtures.InstallerManifest(id)), new InstallerPreferences(arch, prefer));

    [Fact]
    public void Chrome_uses_the_machine_wide_x64_msi()
    {
        var i = Select("Google.Chrome");
        Assert.True(i.IsMsi);
        Assert.Equal("x64", i.Architecture);
        Assert.NotEqual("user", i.Scope);
        Assert.Matches("^[0-9A-Fa-f]{64}$", i.Sha256!);
    }

    [Fact]
    public void Seven_zip_follows_the_type_preference()
    {
        Assert.True(Select("7zip.7zip", prefer: "msi").IsMsi);
        var exe = Select("7zip.7zip", prefer: "exe");
        Assert.Equal("exe", exe.InstallerType);
        Assert.Equal("/S", InstallerCommandLine.Arguments(exe));
    }

    [Fact]
    public void Picks_the_machine_wide_installer_when_a_user_one_is_listed_too()
    {
        // Git lists user and machine installers for both x64 and arm64.
        var x64 = Select("Git.Git");
        Assert.Equal(("x64", "machine"), (x64.Architecture, x64.Scope));
        var arm = Select("Git.Git", arch: "arm64");
        Assert.Equal(("arm64", "machine"), (arm.Architecture, arm.Scope));
    }

    [Fact]
    public void Honours_the_wanted_architecture()
    {
        Assert.Equal("x86", Select("7zip.7zip", arch: "x86").Architecture);
        Assert.Throws<NoSuitableInstallerException>(() => Select("Git.Git", arch: "x86"));   // Git no longer ships 32-bit
    }

    [Fact]
    public void VC_redist_is_a_burn_bundle_with_quiet_switches()
    {
        var i = Select("Microsoft.VCRedist.2015+.x64");
        Assert.Equal("burn", i.InstallerType);
        var args = InstallerCommandLine.Arguments(i);
        Assert.Contains("/quiet", args, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("/norestart", args, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Mozilla.Firefox")]
    [InlineData("Notepad++.Notepad++")]
    [InlineData("VideoLAN.VLC")]
    [InlineData("Python.Python.3.13")]
    public void Popular_packages_have_a_suitable_installer(string id)
    {
        var i = Select(id);
        Assert.False(string.IsNullOrEmpty(i.Url));
        Assert.NotEqual("user", i.Scope);
        if (!i.IsMsi)
        {
            Assert.False(string.IsNullOrWhiteSpace(InstallerCommandLine.Arguments(i)));
        }
    }

    [Fact]
    public void Slack_has_no_machine_wide_installer()
    {
        Assert.Throws<NoSuitableInstallerException>(() => Select("SlackTechnologies.Slack"));
    }

    [Fact]
    public void Merges_top_level_defaults_and_switches()
    {
        var manifest = YamlTree.LoadMap("""
            InstallerType: inno
            Scope: machine
            InstallerSwitches:
              Custom: /MERGETASKS=!runcode
            ExpectedReturnCodes:
            - InstallerReturnCode: 1638
              ReturnResponse: alreadyInstalled
            - InstallerReturnCode: 5
              ReturnResponse: packageInUse
            Installers:
            - Architecture: x64
              InstallerUrl: https://example.com/setup.exe
              InstallerSwitches:
                Silent: /VERYSILENT /NORESTART
            """);
        var i = InstallerSelector.Select(manifest, new InstallerPreferences());
        Assert.Equal("inno", i.InstallerType);
        Assert.Equal("/VERYSILENT /NORESTART /ALLUSERS /MERGETASKS=!runcode", InstallerCommandLine.Arguments(i));
        Assert.Equal(new long[] { 0, 3010, 1641, 1638 }, InstallerCommandLine.SuccessCodes(i));
    }

    [Fact]
    public void Does_not_repeat_switches_that_appear_twice()
    {
        var manifest = YamlTree.LoadMap("""
            Installers:
            - Architecture: x64
              InstallerType: inno
              Scope: machine
              InstallerUrl: https://example.com/setup.exe
              InstallerSwitches:
                Silent: /VERYSILENT /ALLUSERS
                Custom: /ALLUSERS /NORESTART
            """);
        Assert.Equal("/VERYSILENT /ALLUSERS /NORESTART", InstallerCommandLine.Arguments(InstallerSelector.Select(manifest, new InstallerPreferences())));
    }

    [Fact]
    public void Exe_without_silent_switch_is_not_usable()
    {
        var manifest = YamlTree.LoadMap("""
            Installers:
            - Architecture: x64
              InstallerType: exe
              InstallerUrl: https://example.com/setup.exe
            """);
        Assert.Throws<NoSuitableInstallerException>(() => InstallerSelector.Select(manifest, new InstallerPreferences()));
    }

    [Theory]
    [InlineData("https://example.com/a/Firefox%20Setup%20161.0.exe", "exe", "Firefox Setup 161.0.exe")]
    [InlineData("https://example.com/download?id=5", "msi", "download.msi")]
    [InlineData("https://example.com/npp.8.9.Installer.x64.msi", "wix", "npp.8.9.Installer.x64.msi")]
    public void Installer_file_names_come_from_the_url(string url, string type, string expected)
    {
        var map = new YamlMap { ["InstallerUrl"] = url, ["InstallerType"] = type };
        Assert.Equal(expected, WinGetClient.FileNameFor(new WinGetInstaller(map)));
    }

    [Theory]
    [InlineData("Google.Chrome", "manifests/g/Google/Chrome")]
    [InlineData("Microsoft.VCRedist.2015+.x64", "manifests/m/Microsoft/VCRedist/2015+/x64")]
    [InlineData("7zip.7zip", "manifests/7/7zip/7zip")]
    public void Manifest_paths(string id, string expected)
    {
        Assert.Equal(expected, WinGetClient.ManifestPath(id));
    }

    [Theory]
    [InlineData("chrome")]
    [InlineData("Google Chrome")]
    public void Bad_ids_are_rejected(string id)
    {
        Assert.Throws<ArgumentException>(() => WinGetClient.ManifestPath(id));
    }
}
