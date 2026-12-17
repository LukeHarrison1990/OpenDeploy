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
          folder list                        List package folders, as a tree (make them in the console)
          folder show <name>                 What deploying a folder deploys, in order, and any problems

        Package library (WinGet community repository)
          library popular [filter]           List the curated popular packages
          library search <text>              Search every package in WinGet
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

        Deploying (run as an account that is a local administrator on the computers)
          deploy <package> <computer>... [options]
          deploy --folder <folder> <computer>... [options]
                                             Push a package, or everything in a folder in order,
                                             to computers over ADMIN$
              --file <path>                    Also deploy to the computers listed in a file
              --ad-ou <distinguished name>     Also computers in an OU (and its sub-OUs)
              --ad-group <name>                Also members of a group (nested groups count)
              --ad-filter <LDAP filter>        Narrow the Active Directory search, e.g. "(name=LAB-*)"
              --ad-all                         Every enabled computer in the domain
              --include-disabled               Include disabled computer accounts
              --throttle <n>                   Computers at a time (default 8)
              --timeout <minutes>              Per computer (default: the package's setting)
              --reboot-timeout <minutes>       Wait for restarts up to this long (default 20)
              --keep-files                     Leave the job folder on each computer
              --yes                            Don't ask for confirmation
              --server                         Hand the deployment to the OpenDeploy Server service
                                               (runs as its account, keeps going if you close this)
              --collection <name>              With --server: also the computers in an inventory collection
          targets [computer...] [--file, --ad-* options]
                                             Preview which computers a set of options selects
          history [--last <n>]               Recent deployments
          history <id> [<computer>]          A deployment's results, or one computer's steps

        Inventory (kept by the OpenDeploy Server)
          inventory list [--collection <name>]
                                             Computers, whether they're online, and when they were scanned
          inventory show <computer>          Everything about one computer, and what changed recently
          inventory add <computer>... [--file <path>] [--ad-ou|--ad-group|--ad-filter|--ad-all] [--no-scan]
                                             Add computers (and scan them straight away)
          inventory remove <computer>... [--yes]
          inventory scan <computer>... | --collection <name> | --all
                                             Scan now (a few at a time, in the background)
          inventory wake <computer>... | --collection <name> | --all
                                             Send Wake-on-LAN to computers scanned before
          inventory collections              Collections and how many computers are in each
          inventory software [text]          Programs across all computers, and their versions
          inventory updates                  Programs older than your packages, and which computers have them
          inventory changes [<computer>] [--days <n>]
                                             What was installed, removed or updated (default 7 days)
          inventory sync                     Add computers from Active Directory now (see the console's settings)
          inventory status                   Scans running and waiting, last checks

        Server
          server status                      Check the OpenDeploy Server service is running
          (install it with: opendeploy-server install --account DOMAIN\deployadmin)

        Other
          version                            Show the version
          help                               Show this help

        Global option
          --root <folder>                    Data folder (default C:\ProgramData\OpenDeploy,
                                             or the OPENDEPLOY_ROOT environment variable)

        To deploy as a different account:  runas /netonly /user:DOMAIN\deployadmin cmd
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
