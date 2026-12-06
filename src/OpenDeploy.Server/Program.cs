using System.Runtime.Versioning;
using OpenDeploy.Core.Common;
using OpenDeploy.Runner;
using OpenDeploy.Server;

// opendeploy-server.exe
//   (no arguments)             started by Windows as the OpenDeploy service
//   run [--endpoint <name>]    run in this window instead, for testing (Ctrl+C stops)
//   install [--account DOMAIN\user | user@domain] [--allow <account or group>]... [--network [port]]
//                              install and start the service (as administrator)
//   configure [--network [port] | --no-network] [--allow <account or group>]...
//                              change settings (used by the installer); restart the service after
//   allow <account or group>   let another account or group use the console
//   certificate                show the fingerprint consoles are asked to trust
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
            return Install(paths, Option("account"), AllOptions("allow"), Network());

        case "configure" when OperatingSystem.IsWindows():
        {
            // Used by the installer: a name that can't be found is reported, not fatal.
            var serviceAccount = Option("service-account") is { } given && !given.Equals("LocalSystem", StringComparison.OrdinalIgnoreCase)
                ? ServiceInstaller.ResolveAccount(given)
                : null;
            if (serviceAccount is not null)
            {
                ServiceInstaller.GrantLogonAsService(serviceAccount);
            }
            Configure(paths, AllOptions("allow"), Network(), args.Contains("--no-network", StringComparer.OrdinalIgnoreCase), strict: false, serviceAccount);
            Console.WriteLine("Settings saved. Restart the OpenDeploy service for them to take effect.");
            return 0;
        }

        case "allow" when OperatingSystem.IsWindows() && args.Length > 1:
            Configure(paths, [args[1]], null, noNetwork: false);
            Console.WriteLine($"{args[1]} can now use the OpenDeploy Console. Restart the OpenDeploy service for consoles on other computers to see the change.");
            return 0;

        case "certificate" when OperatingSystem.IsWindows():
        {
            var settings = ServerSettings.Load(paths);
            if (settings.NetworkPort is null)
            {
                Console.WriteLine("Consoles on other computers can't connect: run opendeploy-server configure --network to let them.");
                return 1;
            }
            var (certificate, _) = ServerCertificate.LoadOrCreate(settings);
            var fingerprint = OpenDeploy.Client.ServerClient.Fingerprint(certificate);
            Console.WriteLine($"Port {settings.NetworkPort}. Certificate {certificate.Subject}, valid until {certificate.NotAfter:d}.");
            Console.WriteLine("Fingerprint (SHA-256), as consoles show it:");
            Console.WriteLine(string.Join(" ", Enumerable.Range(0, fingerprint.Length / 4).Select(i => fingerprint.Substring(i * 4, 4))));
            return 0;
        }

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

// --network on its own means the usual port; --network 9000 another one.
int? Network()
{
    var i = Array.FindIndex(args, a => a.Equals("--network", StringComparison.OrdinalIgnoreCase));
    if (i < 0)
    {
        return null;
    }
    return i + 1 < args.Length && int.TryParse(args[i + 1], out var port) && port is > 0 and < 65536 ? port : ServerSettings.DefaultNetworkPort;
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
          --network lets consoles on other computers connect (HTTPS on port 8455, or
          the port given, with Windows sign-in); open that port in the firewall.
      opendeploy-server configure [--network [port] | --no-network] [--allow <account or group>]...
          Changes those settings. Restart the service afterwards.
      opendeploy-server allow <account or group>
          Lets another account or group use the console.
      opendeploy-server certificate
          Shows the fingerprint consoles on other computers are asked to trust.
      opendeploy-server uninstall
          Stops and removes the service. Packages and history are kept.
      opendeploy-server run
          Runs the server in this window instead of as a service, for testing.
    """);

[SupportedOSPlatform("windows")]
static int Install(OpenDeployPaths paths, string? account, List<string> allow, int? network)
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
    var users = Configure(paths, [.. allow, installer], network, noNetwork: false, serviceAccount: account);

    ServiceInstaller.Install(exe, account, password);
    Console.WriteLine($"The OpenDeploy service is installed and running as {account ?? "LocalSystem"}.");
    Console.WriteLine($"Console access: Administrators, {string.Join(", ", users)}. Logs: {Path.Combine(paths.Root, "Logs")}");
    if (network is { } port)
    {
        Console.WriteLine($"Consoles on other computers can connect to {System.Net.Dns.GetHostName()} on port {port}. Open TCP port {port} in the firewall.");
    }
    return 0;
}

// Saves who may connect and whether the network port is on (making its certificate now, so the
// first start is quick and the installer can report a problem). Returns everyone allowed.
[SupportedOSPlatform("windows")]
static List<string> Configure(OpenDeployPaths paths, List<string> allow, int? network, bool noNetwork, bool strict = true, string? serviceAccount = null)
{
    var resolved = new List<string>();
    foreach (var name in allow.Where(a => !string.IsNullOrWhiteSpace(a)))
    {
        try
        {
            resolved.Add(ServiceInstaller.ResolveAccount(name.Trim(), "account or group"));
        }
        catch (InvalidOperationException ex) when (!strict)
        {
            Console.Error.WriteLine($"Skipped {name}: {ex.Message}");
        }
    }
    allow = resolved;
    if (serviceAccount is not null)
    {
        // The service keeps packages, history and logs here, so its account needs to change them.
        paths.EnsureCreated();
        var root = new DirectoryInfo(paths.Root);
        var acl = root.GetAccessControl();
        acl.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
            new System.Security.Principal.NTAccount(serviceAccount),
            System.Security.AccessControl.FileSystemRights.Modify,
            System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit,
            System.Security.AccessControl.PropagationFlags.None,
            System.Security.AccessControl.AccessControlType.Allow));
        root.SetAccessControl(acl);
    }
    var settings = ServerSettings.Load(paths);
    var users = settings.AllowedUsers.Concat(allow).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    settings = settings with { AllowedUsers = users, NetworkPort = noNetwork ? null : network ?? settings.NetworkPort };
    settings.Save();
    if (settings.NetworkPort is not null)
    {
        paths.EnsureCreated();
        var (certificate, _) = ServerCertificate.LoadOrCreate(settings);
        if (serviceAccount is not null)
        {
            ServerCertificate.GrantKeyAccess(certificate, serviceAccount);
        }
    }
    return users;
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
