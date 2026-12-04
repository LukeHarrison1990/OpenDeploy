namespace OpenDeploy.Cli;

internal static class Output
{
    public static void Help() => Console.WriteLine("""
        OpenDeploy - free, open-source software deployment for Windows

        Usage: opendeploy <command> [options]

        Packages
          package list                       List your packages
          package show <name>                Show a package's package.yaml
          package new <name> [--description <text>]
                                             Create an empty package
          package validate <name>            Check a package is ready to deploy

        Package library (WinGet community repository)
          library popular [filter]           List the curated popular packages
          library search <text>              Search the popular list
          library import <id>... [options]   Create packages from WinGet IDs
              --arch x64|x86|arm64             Installer architecture (default x64)
              --prefer msi|exe                 Installer type to prefer (default msi)
              --locale <locale>                Preferred installer language (default en-US)
              --version <version>              A specific version (default newest)
              --name <name>                    Package name (one package only)
              --no-version-check               Don't skip computers that are already up to date
              --force                          Replace an existing package of the same name
          library check                      Check library packages for newer versions
          library update <name>... | --all [--force]
                                             Update library packages to the newest version

        Other
          version                            Show the version
          help                               Show this help

        Global option
          --root <folder>                    Data folder (default C:\ProgramData\OpenDeploy,
                                             or the OPENDEPLOY_ROOT environment variable)

        Deploying to computers arrives in the next version. Until then, the PowerShell
        prototype in prototype/powershell can deploy the packages this tool creates.
        """);

    public static void Table(string[] headers, IEnumerable<string[]> rows)
    {
        var all = rows.ToList();
        var widths = headers.Select((h, i) => Math.Max(h.Length, all.Count == 0 ? 0 : all.Max(r => r[i].Length))).ToArray();
        Console.WriteLine(string.Join("  ", headers.Select((h, i) => h.PadRight(widths[i]))).TrimEnd());
        Console.WriteLine(string.Join("  ", widths.Select(w => new string('-', w))));
        foreach (var r in all)
        {
            Console.WriteLine(string.Join("  ", r.Select((c, i) => c.PadRight(widths[i]))).TrimEnd());
        }
    }

    public static void Success(string message) => Write(Console.Out, ConsoleColor.Green, message);

    public static void Warning(string message) => Write(Console.Error, ConsoleColor.Yellow, "Warning: " + message);

    public static void Error(string message) => Write(Console.Error, ConsoleColor.Red, message);

    private static void Write(TextWriter writer, ConsoleColor colour, string message)
    {
        var useColour = !Console.IsOutputRedirected;
        if (useColour)
        {
            Console.ForegroundColor = colour;
        }
        writer.WriteLine(message);
        if (useColour)
        {
            Console.ResetColor();
        }
    }
}
