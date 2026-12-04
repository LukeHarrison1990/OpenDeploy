using OpenDeploy.Core.Common;

namespace OpenDeploy.Core.Tests;

public class VersionComparerTests
{
    [Theory]
    [InlineData("1.10", "1.9", 1)]
    [InlineData("26.06", "26.06.00.0", 0)]
    [InlineData("158.0.8127.108", "158.0.8127.99", 1)]
    [InlineData("3.0.24", "3.0.24.0", 0)]
    [InlineData("2.56.1", "2.56.10", -1)]
    [InlineData("", "1.0", -1)]
    [InlineData(null, null, 0)]
    [InlineData("v8.9.9.1", "8.9.9", 1)]
    public void Compares_by_number_runs(string? a, string? b, int expected)
    {
        Assert.Equal(expected, Math.Sign(VersionComparer.Instance.Compare(a, b)));
    }

    [Fact]
    public void Sorts_newest_first()
    {
        var sorted = new[] { "1.2", "1.10", "1.9.5", "2.0" }.OrderByDescending(v => v, VersionComparer.Instance).ToArray();
        Assert.Equal(new[] { "2.0", "1.10", "1.9.5", "1.2" }, sorted);
    }
}

public class WildcardTests
{
    [Theory]
    [InlineData("Notepad++ (64-bit x64)", "Notepad++ *", true)]
    [InlineData("Mozilla Firefox (x64 en-US)", "Mozilla Firefox *", true)]
    [InlineData("Python 3.13.17 (64-bit)", "Python 3.13.*", true)]
    [InlineData("GitHub Desktop", "Git", false)]
    [InlineData("GitHub Desktop", "Git *", false)]
    [InlineData("GitHub Desktop", "Git.*", false)]
    [InlineData("java 8 update 451", "Java 8 Update*", true)]
    [InlineData("App[1]", "App`[1`]", true)]
    [InlineData("AppX", "App[XY]", true)]
    [InlineData("AppZ", "App[XY]", false)]
    public void Matches_like_PowerShell(string text, string pattern, bool expected)
    {
        Assert.Equal(expected, Wildcard.IsMatch(text, pattern));
    }

    [Fact]
    public void Escape_makes_text_match_only_itself()
    {
        var name = "Weird [beta] app*";
        var pattern = Wildcard.Escape(name);
        Assert.True(Wildcard.IsMatch(name, pattern));
        Assert.False(Wildcard.IsMatch("Weird b app", pattern));
        Assert.Equal(name, Wildcard.Unescape(pattern));
    }

    [Theory]
    [InlineData("Google Chrome", "Google Chrome")]
    [InlineData("A/B: test?", "A_B_ test_")]
    [InlineData("  dots... ", "dots")]
    [InlineData("???", "___")]
    public void Safe_file_names(string name, string expected)
    {
        Assert.Equal(expected, FileNames.Safe(name));
    }
}
