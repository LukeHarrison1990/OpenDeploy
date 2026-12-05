namespace OpenDeploy.Core.Common;

/// <summary>
/// Where OpenDeploy keeps its data. Defaults to C:\ProgramData\OpenDeploy (the
/// same place the PowerShell prototype used), or OPENDEPLOY_ROOT if it's set.
/// </summary>
public sealed class OpenDeployPaths
{
    public OpenDeployPaths(string root)
    {
        Root = Path.GetFullPath(root);
    }

    public string Root { get; }
    public string Packages => Path.Combine(Root, "Packages");
    public string Groups => Path.Combine(Root, "Groups");
    public string History => Path.Combine(Root, "History");
    public string Cache => Path.Combine(Root, "Cache");
    public string Bin => Path.Combine(Root, "bin");

    public static OpenDeployPaths Default()
    {
        var env = Environment.GetEnvironmentVariable("OPENDEPLOY_ROOT");
        var root = !string.IsNullOrWhiteSpace(env)
            ? env
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "OpenDeploy");
        return new OpenDeployPaths(root);
    }

    public OpenDeployPaths EnsureCreated()
    {
        foreach (var dir in new[] { Packages, Groups, History, Cache, Bin })
        {
            Directory.CreateDirectory(dir);
        }
        return this;
    }
}
