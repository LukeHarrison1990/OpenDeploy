using OpenDeploy.Core.Common;

namespace OpenDeploy.Core.Tests;

public class ComputerNamesTests
{
    [Fact]
    public void Splits_sorts_and_removes_duplicates() =>
        Assert.Equal(new[] { "lab-01", "PC1", "pc2" }, ComputerNames.Parse("PC1, pc2\r\nlab-01;pc1\t PC2  "));

    [Fact]
    public void Reads_the_first_column_of_a_file() =>
        Assert.Equal(new[] { "PC1", "PC2", "PC3" },
            ComputerNames.FromFileLines(["ComputerName,OS", "\"PC1\",Windows 11", "", "# old", "PC2", "  PC3 ; extra", "name"]));
}
