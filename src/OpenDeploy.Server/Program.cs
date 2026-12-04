using System.Runtime.Versioning;
using OpenDeploy.Core.Common;
using OpenDeploy.Runner;
using OpenDeploy.Server;

// opendeploy-server.exe
//   (no arguments)             started by Windows as the OpenDeploy service
//   run [--endpoint <name>]    run in this window instead, for testing (Ctrl+C stops)
//   install [--account DOMAIN\user | user@domain] [--allow <account or group>]...
//                              install and start the service (as administrator)
//   uninstall                  stop and remove the service

var paths = OpenDeployPaths.Default();
var command = args.Length > 0 ? args[0].ToLowerInvariant() : null;
string? Option(string name)
{
    var i = Array.FindIndex(args, a => a.Equals("--" + name, StringComparison.OrdinalIgnoreCase));
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}

try
{
    switch (command)
    {
        case null when OperatingSystem.IsWindows():
            var started = ServiceHost.TryRun(async ct =>
            {
                await using var app = ServerApp.Build(ServerSettings.Load(paths));
                await app.StartAsync(CancellationToken.None).ConfigureAwait(false);
                try
                {
                    await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // The service is stopping.
                }
                await app.StopAsync(CancellationToken.None).ConfigureAwait(false);
                return 0;
            });
            if (!started)
            {
                Usage();
                return 2;
            }
            return 0;

        case "run":
        {
            await using var app = ServerApp.Build(ServerSettings.Load(paths, Option("endpoint")), console: true);
            Console.WriteLine($"OpenDeploy Server {ServerApp.Version} running on {ServerSettings.Load(paths, Option("endpoint")).Endpoint}. Ctrl+C stops it.");
            await app.RunAsync().ConfigureAwait(false);
            return 0;
        }

        case "install" when OperatingSystem.IsWindows():
            return Install(paths, Option("account"), AllOptions("allow"));

        case "uninstall" when OperatingSystem.IsWindows():
            ServiceInstaller.Uninstall();
            Console.WriteLine("The OpenDeploy service has been removed. Packages and history are still in " + paths.Root);
            return 0;

        default:
            Usage();
            return 2;
    }
}
#pragma warning disable CA1031 // Report any failure plainly.
catch (Exception ex)
#pragma warning restore CA1031
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

List<string> AllOptions(string name) =>
    [.. args.Select((a, i) => (a, i)).Where(p => p.a.Equals("--" + name, StringComparison.OrdinalIgnoreCase) && p.i + 1 < args.Length).Select(p => args[p.i + 1])];

static void Usage() => Console.WriteLine("""
    OpenDeploy Server

      opendeploy-server install [--account DOMAIN\user] [--allow <account or group>]...
          Installs and starts the OpenDeploy service (run as administrator). The account
          needs to be a local administrator on the computers you deploy to; you'll be
          asked for its password. Without --account the service runs as LocalSystem,
          which only works if the server's computer account is an administrator on
          the targets. --allow lets other accounts or groups use the console.
      opendeploy-server uninstall
          Stops and removes the service. Packages and history are kept.
      opendeploy-server run
          Runs the server in this window instead of as a service, for testing.
    """);

[SupportedOSPlatform("windows")]
static int Install(OpenDeployPaths paths, string? account, List<string> allow)
{
    var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Can't tell where opendeploy-server.exe is.");
    // Check every name before asking for anything, so a typo doesn't half-install.
    account = account is null ? null : ServiceInstaller.ResolveAccount(account);
    for (var i = 0; i < allow.Count; i++)
    {
        allow[i] = ServiceInstaller.ResolveAccount(allow[i], "account or group");
    }

    string? password = null;
    if (account is not null)
    {
        Console.Write($"Password for {account}: ");
        password = ReadPassword();
        ServiceInstaller.CheckPassword(account, password);
    }

    // The installing administrator can always use the console, elevated or not.
    var installer = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
    var settings = ServerSettings.Load(paths) with { };
    var users = settings.AllowedUsers.Concat(allow).Append(installer).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    (settings with { AllowedUsers = users }).Save();

    ServiceInstaller.Install(exe, account, password);
    Console.WriteLine($"The OpenDeploy service is installed and running as {account ?? "LocalSystem"}.");
    Console.WriteLine($"Console access: Administrators, {string.Join(", ", users)}. Logs: {Path.Combine(paths.Root, "Logs")}");
    return 0;
}

static string ReadPassword()
{
    var chars = new List<char>();
    while (true)
    {
        var key = Console.ReadKey(intercept: true);
        if (key.Key == ConsoleKey.Enter)
        {
            Console.WriteLine();
            return new string([.. chars]);
        }
        if (key.Key == ConsoleKey.Backspace)
        {
            if (chars.Count > 0)
            {
                chars.RemoveAt(chars.Count - 1);
            }
        }
        else if (!char.IsControl(key.KeyChar))
        {
            chars.Add(key.KeyChar);
        }
    }
}
