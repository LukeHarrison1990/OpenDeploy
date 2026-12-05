using OpenDeploy.Core.Packages;

namespace OpenDeploy.Core.Tests;

public class PackageTextTests
{
    [Theory]
    [InlineData("Install", "7z.msi", "/qn", "7z.msi /qn")]
    [InlineData("Install", null, null, "(no file chosen)")]
    [InlineData("install", "setup.exe", "/S", "setup.exe /S")]
    public void Describes_install_steps(string type, string? file, string? parameters, string expected) =>
        Assert.Equal(expected, PackageText.Step(new PackageStep { Type = type, File = file, Parameters = parameters }));

    [Fact]
    public void Describes_other_steps()
    {
        Assert.Equal("echo one  (+2 more lines)", PackageText.Step(new PackageStep { Type = "Command", Command = "echo one\r\n\r\necho two\r\necho three" }));
        Assert.Equal("Remove Java 8*, JRE*", PackageText.Step(new PackageStep { Type = "Uninstall", Application = ["Java 8*", "JRE*"] }));
        Assert.Equal("app → %ProgramData%\\App", PackageText.Step(new PackageStep { Type = "FileCopy", Source = "app", Destination = "%ProgramData%\\App" }));
        Assert.Equal("Wait 10 seconds", PackageText.Step(new PackageStep { Type = "Sleep" }));
        Assert.Equal("Run the package 'Base'", PackageText.Step(new PackageStep { Type = "Nested", Package = "Base" }));
        Assert.Equal(string.Empty, PackageText.Step(new PackageStep { Type = "Mystery" }));
    }

    [Fact]
    public void Describes_conditions()
    {
        Assert.Equal("Architecture is x64 or arm64", PackageText.Condition(new Condition { Type = "Architecture", Value = ["x64", "arm64"] }));
        Assert.Equal("Windows: Workstation, version 10.0.22000 or later",
            PackageText.Condition(new Condition { Type = "OS", ProductType = ["Workstation"], MinVersion = "10.0.22000" }));
        Assert.Equal("Windows: any", PackageText.Condition(new Condition { Type = "OS" }));
        Assert.Equal("Someone is logged on", PackageText.Condition(new Condition { Type = "LoggedOnUser", State = "LoggedOn" }));
        Assert.Equal("'7-Zip*' (+1) is missing or older than 24.09   (from the library)",
            PackageText.Condition(new Condition { Type = "Application", Name = ["7-Zip*", "7-Zip *"], State = "NotInstalledOrOlder", Version = "24.09", Managed = true }));
        Assert.Equal("File C:\\a.exe version less than 2.0",
            PackageText.Condition(new Condition { Type = "File", Path = "C:\\a.exe", State = "VersionLessThan", Version = "2.0" }));
        Assert.Equal("Registry HKLM:\\SOFTWARE\\X\\Ver equals 3",
            PackageText.Condition(new Condition { Type = "Registry", Path = "HKLM:\\SOFTWARE\\X", ValueName = "Ver", State = "Equals", CompareValue = "3" }));
        Assert.Equal("Registry HKLM:\\SOFTWARE\\X exists", PackageText.Condition(new Condition { Type = "Registry", Path = "HKLM:\\SOFTWARE\\X" }));
    }
}
