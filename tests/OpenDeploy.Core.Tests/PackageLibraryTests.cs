using System.Text;
using OpenDeploy.Core.Library;
using OpenDeploy.Core.Packages;

namespace OpenDeploy.Core.Tests;

public sealed class PackageLibraryTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeWinGet _web;
    private readonly HttpClient _http;
    private readonly PackageRepository _repo;
    private readonly PackageLibrary _library;

    public PackageLibraryTests()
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

    [Fact]
    public async Task Imports_the_newest_version_with_checked_download()
    {
        _web.AddPackage("Contoso.Tool", "1.9.0", "nullsoft", Encoding.UTF8.GetBytes("old installer"));
        _web.AddPackage("Contoso.Tool", "1.10.0", "nullsoft", Encoding.UTF8.GetBytes("new installer"));

        var p = await _library.ImportAsync("Contoso.Tool", new ImportOptions());

        Assert.Equal("Contoso Tool", p.Name);
        Assert.Equal("1.10.0", p.Definition.Version);
        Assert.Equal("Contoso.Tool", p.Definition.WinGetId);
        var step = Assert.Single(p.Definition.Steps);
        Assert.Equal("setup-1.10.0.exe", step.File);
        Assert.Equal("/S", step.Parameters);
        Assert.True(step.Managed);
        Assert.Equal("new installer", await File.ReadAllTextAsync(Path.Combine(p.FilesPath, step.File!)));
        var app = p.Definition.Conditions.Single(c => c.Type == ConditionTypes.Application);
        Assert.Equal(new[] { "Contoso Tool", "Contoso Tool *", "Contoso Tool.*" }, app.Name);
        Assert.Equal("1.10.0", app.Version);
        Assert.Empty(new PackageValidator(_repo).Validate(_repo.Get("Contoso Tool")));
    }

    [Fact]
    public async Task Rejects_a_download_whose_hash_does_not_match()
    {
        _web.AddPackage("Contoso.Tool", "1.0", "nullsoft", Encoding.UTF8.GetBytes("real"));
        _web.AddDownload("https://downloads.example.com/Contoso.Tool/1.0/setup-1.0.exe", Encoding.UTF8.GetBytes("tampered"));

        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => _library.ImportAsync("Contoso.Tool", new ImportOptions()));
        Assert.Contains("SHA256", ex.Message, StringComparison.Ordinal);
        Assert.Null(_repo.Find("Contoso Tool"));
    }

    [Fact]
    public async Task Refuses_to_replace_an_existing_package_unless_forced()
    {
        _web.AddPackage("Contoso.Tool", "1.0", "nullsoft", [1, 2, 3]);
        await _library.ImportAsync("Contoso.Tool", new ImportOptions());
        await Assert.ThrowsAsync<InvalidOperationException>(() => _library.ImportAsync("Contoso.Tool", new ImportOptions()));
        await _library.ImportAsync("Contoso.Tool", new ImportOptions { Force = true, VersionCheck = false });
        Assert.DoesNotContain(_repo.Get("Contoso Tool").Definition.Conditions, c => c.Type == ConditionTypes.Application);
    }

    [Fact]
    public async Task Update_replaces_managed_parts_and_keeps_your_own()
    {
        _web.AddPackage("Contoso.Tool", "1.0", "msi", Encoding.UTF8.GetBytes("v1"));
        var p = await _library.ImportAsync("Contoso.Tool", new ImportOptions());

        // The user adds their own step and condition.
        p.Definition.Steps.Add(new PackageStep { Name = "Configure", Type = StepTypes.Command, Command = "echo configured" });
        p.Definition.Conditions.Add(new Condition { Type = ConditionTypes.LoggedOnUser, State = "NotLoggedOn" });
        PackageRepository.Save(p.Directory, p.Definition);

        _web.AddPackage("Contoso.Tool", "2.0", "msi", Encoding.UTF8.GetBytes("v2"));
        var check = await _library.CheckAsync(_repo.Get("Contoso Tool"));
        Assert.True(check.UpdateAvailable);
        Assert.Equal("2.0", check.Latest);

        var result = await _library.UpdateAsync(_repo.Get("Contoso Tool"));
        Assert.True(result.UpdateAvailable);

        var updated = _repo.Get("Contoso Tool");
        Assert.Equal("2.0", updated.Definition.Version);
        Assert.Equal(new[] { "Install Contoso Tool 2.0", "Configure" }, updated.Definition.Steps.Select(s => s.Name));
        Assert.Contains(updated.Definition.Conditions, c => c.Type == ConditionTypes.LoggedOnUser);
        Assert.Equal("2.0", updated.Definition.Conditions.Single(c => c.Type == ConditionTypes.Application).Version);
        Assert.Equal(new[] { "setup-2.0.msi" }, Directory.GetFiles(updated.FilesPath).Select(Path.GetFileName));

        var again = await _library.UpdateAsync(_repo.Get("Contoso Tool"));
        Assert.False(again.UpdateAvailable);
    }

    [Fact]
    public async Task Unknown_package_gives_a_clear_error()
    {
        var ex = await Assert.ThrowsAsync<WinGetPackageNotFoundException>(() => _library.ImportAsync("Contoso.Missing", new ImportOptions()));
        Assert.Contains("Contoso.Missing", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Mozilla Firefox (en-US)", "Mozilla Firefox")]
    [InlineData("Microsoft Visual C++ v14 Redistributable (x64)", "Microsoft Visual C++ v14 Redistributable (x64)")]
    [InlineData("Git", "Git")]
    public void Application_patterns_drop_locale_suffixes_only(string displayName, string expectedBase)
    {
        var patterns = PackageLibrary.ApplicationPatterns(displayName);
        Assert.Equal(new[] { expectedBase, expectedBase + " *", expectedBase + ".*" }, patterns);
    }

    [Fact]
    public void Popular_list_loads()
    {
        Assert.True(PopularPackages.All.Count >= 50);
        Assert.Contains(PopularPackages.All, p => p.Id == "Google.Chrome");
        Assert.Contains(PopularPackages.Search("pdf"), p => p.Id == "Adobe.Acrobat.Reader.64-bit");
    }
}
