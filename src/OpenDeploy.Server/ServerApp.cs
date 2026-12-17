using System.IO.Pipes;
using System.Reflection;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using OpenDeploy.Client;
using OpenDeploy.Core.Common;
using OpenDeploy.Core.Inventory;
using OpenDeploy.Core.Library;
using OpenDeploy.Core.Packages;
using OpenDeploy.Engine;

namespace OpenDeploy.Server;

/// <summary>Where the server keeps data and listens, and who may connect.</summary>
public sealed record ServerSettings
{
    public required OpenDeployPaths Paths { get; init; }

    /// <summary>A pipe name on Windows (default "OpenDeploy"), or a socket file path elsewhere.</summary>
    public string Endpoint { get; init; } = ServerClient.DefaultPipeName;

    /// <summary>Accounts or groups, besides Administrators and the service account, allowed to use the server.</summary>
    public IReadOnlyList<string> AllowedUsers { get; init; } = [];

    /// <summary>The TCP port for consoles on other computers (HTTPS with Windows sign-in), or null for this computer only.</summary>
    public int? NetworkPort { get; init; }

    /// <summary>The HTTPS certificate, in Local Computer > Personal.</summary>
    public string? CertificateThumbprint { get; init; }

    public const int DefaultNetworkPort = 8455;

    public const string SettingsFileName = "server.json";

    /// <summary>Reads server.json from the data folder, if there is one.</summary>
    public static ServerSettings Load(OpenDeployPaths paths, string? endpoint = null)
    {
        var file = Path.Combine(paths.Root, SettingsFileName);
        var stored = File.Exists(file) ? JsonSerializer.Deserialize<StoredSettings>(File.ReadAllText(file), JsonOptions) : null;
        return new ServerSettings
        {
            Paths = paths,
            Endpoint = endpoint ?? stored?.Endpoint ?? ServerClient.DefaultPipeName,
            AllowedUsers = stored?.AllowedUsers ?? [],
            NetworkPort = stored?.NetworkPort,
            CertificateThumbprint = stored?.CertificateThumbprint,
        };
    }

    public void Save()
    {
        Directory.CreateDirectory(Paths.Root);
        var stored = new StoredSettings(Endpoint == ServerClient.DefaultPipeName ? null : Endpoint, [.. AllowedUsers], NetworkPort, CertificateThumbprint);
        File.WriteAllText(Path.Combine(Paths.Root, SettingsFileName), JsonSerializer.Serialize(stored, JsonOptions));
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private sealed record StoredSettings(string? Endpoint, List<string>? AllowedUsers, int? NetworkPort = null, string? CertificateThumbprint = null);
}

/// <summary>Pieces tests replace: how computers are reached, the runners, Active Directory, timings and the web.</summary>
public sealed record ServerServices
{
    public Func<string, IRemoteHost>? HostFactory { get; init; }
    public RunnerFiles? Runners { get; init; }
    public IDirectoryLookup? Directory { get; init; }
    public EngineTimings? Timings { get; init; }
    public HttpMessageHandler? WebHandler { get; init; }

    /// <summary>Sends Wake-on-LAN packets (tests record them instead).</summary>
    public IWakeOnLan? Wake { get; init; }

    /// <summary>How often the inventory's background work runs (tests shorten it).</summary>
    public InventoryTimings? InventoryTimings { get; init; }

    /// <summary>The HTTPS certificate for the network port (normally from the certificate store).</summary>
    public System.Security.Cryptography.X509Certificates.X509Certificate2? Certificate { get; init; }
}

public static partial class ServerApp
{
    public static string Version =>
        typeof(ServerApp).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0] ?? "dev";

    public static WebApplication Build(ServerSettings settings, ServerServices? services = null, bool console = false)
    {
        services ??= new ServerServices();
        settings.Paths.EnsureCreated();

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = settings.Paths.Root });
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new FileLoggerProvider(Path.Combine(settings.Paths.Root, "Logs")));
        if (console)
        {
            builder.Logging.AddSimpleConsole(o => o.SingleLine = true);
        }
        builder.Logging.AddFilter("Microsoft", LogLevel.Warning);

        if (OperatingSystem.IsWindows() && ServerClient.IsPipeName(settings.Endpoint))
        {
            var security = PipeAccess(settings.AllowedUsers);
            builder.WebHost.UseNamedPipes(o =>
            {
                // Our access list decides who may connect; Kestrel's default (only the server's own account) can't be combined with one.
                o.CurrentUserOnly = false;
                o.PipeSecurity = security;
            });
            builder.WebHost.ConfigureKestrel(k => k.ListenNamedPipe(settings.Endpoint));
        }
        else
        {
            File.Delete(settings.Endpoint);
            builder.WebHost.ConfigureKestrel(k => k.ListenUnixSocket(settings.Endpoint));
        }

        if (settings.NetworkPort is { } port)
        {
            var certificate = services.Certificate;
            if (certificate is null)
            {
                if (!OperatingSystem.IsWindows())
                {
                    throw new PlatformNotSupportedException("Consoles on other computers need the server on Windows.");
                }
                (certificate, settings) = ServerCertificate.LoadOrCreate(settings);
            }
            NetworkAccess.Listen(builder, port, certificate);
        }

        var runners = services.Runners ?? RunnerFiles.Find(AppContext.BaseDirectory);
        var hostFactory = services.HostFactory ?? DefaultHostFactory();
        var directory = services.Directory ?? (OperatingSystem.IsWindows() ? new ActiveDirectoryLookup() : null);

        var repository = new PackageRepository(settings.Paths);
        builder.Services.AddSingleton(settings);
        builder.Services.AddSingleton(repository);
        var groups = new GroupRepository(settings.Paths.Groups);
        builder.Services.AddSingleton(groups);
        builder.Services.AddSingleton(new HistoryStore(settings.Paths));
        builder.Services.AddSingleton(new DeploymentEngine(hostFactory, runners ?? new RunnerFiles(string.Empty, string.Empty), services.Timings));
        builder.Services.AddSingleton<DeploymentManager>();
        var inventoryDb = InventoryDatabase.Open(settings.Paths);
        builder.Services.AddSingleton(inventoryDb);
        builder.Services.AddSingleton(sp => new InventoryService(
            inventoryDb,
            runners is null ? null : new InventoryScanner(hostFactory, runners, services.Timings),
            repository,
            directory,
            services.Wake ?? new WakeOnLan(),
            sp.GetRequiredService<ILogger<InventoryService>>(),
            timings: services.InventoryTimings));
        builder.Services.AddHostedService(sp => sp.GetRequiredService<InventoryService>());
        builder.Services.AddSingleton(_ => new LibraryService(repository,
            services.WebHandler is null ? WinGetClient.CreateHttpClient() : new HttpClient(services.WebHandler, disposeHandler: false),
            Path.Combine(settings.Paths.Cache, "WinGet")));
        builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase);

        var app = builder.Build();
        var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("OpenDeploy.Server");
        var endpoints = settings.NetworkPort is { } listening ? $"{settings.Endpoint} and port {listening} (HTTPS)" : settings.Endpoint;
        app.Lifetime.ApplicationStarted.Register(() => LogStarted(log, Version, endpoints, Environment.UserDomainName + "\\" + Environment.UserName));

        // Groups from older versions could share a package; folders keep each package in one place.
        var moved = groups.MakeFoldersExclusive();
        if (moved.Count > 0)
        {
            FolderNotes.Add(settings.Paths, moved);
            foreach (var note in moved)
            {
                LogFolderChange(log, note);
            }
        }
        app.Lifetime.ApplicationStopped.Register(() => LogStopped(log));
        app.Lifetime.ApplicationStopped.Register(inventoryDb.Dispose);
        app.Use(HandleErrors);
        if (settings.NetworkPort is { } networkPort)
        {
            NetworkAccess.Protect(app, networkPort, settings.AllowedUsers);
        }
        Api.Map(app, runners, directory);
        InventoryApi.Map(app);
        // Computers in the inventory are rescanned after a deployment, so they show what's on them now.
        var inventoryService = app.Services.GetRequiredService<InventoryService>();
        app.Services.GetRequiredService<DeploymentManager>().Completed += record =>
        {
            try
            {
                inventoryService.AfterDeployment(record);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
                // The server is stopping, or can't scan: the next scheduled scan catches up.
            }
        };
        app.Lifetime.ApplicationStopping.Register(() =>
            app.Services.GetRequiredService<DeploymentManager>().StopAllAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult());
        return app;
    }

    private static Func<string, IRemoteHost> DefaultHostFactory() => name =>
        OperatingSystem.IsWindows() ? new WindowsRemoteHost(name) : throw new PlatformNotSupportedException("Deploying needs Windows.");

    /// <summary>Who may open the pipe: Administrators, this service's account, and anyone listed in server.json.</summary>
    [SupportedOSPlatform("windows")]
    private static PipeSecurity PipeAccess(IReadOnlyList<string> allowedUsers)
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        foreach (var user in allowedUsers)
        {
            var sid = (SecurityIdentifier)new NTAccount(user).Translate(typeof(SecurityIdentifier));
            security.AddAccessRule(new PipeAccessRule(sid, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        }
        return security;
    }

    /// <summary>Turns known errors into a 4xx answer with a message people can act on.</summary>
    private static async Task HandleErrors(HttpContext context, RequestDelegate next)
    {
        try
        {
            await next(context).ConfigureAwait(false);
        }
        catch (Exception ex) when (Status(ex) is { } status && !context.Response.HasStarted)
        {
            context.Response.StatusCode = status;
            await context.Response.WriteAsJsonAsync(new ErrorView(ex.Message)).ConfigureAwait(false);
        }
    }

    private static int? Status(Exception ex) => ex switch
    {
        PackageNotFoundException or WinGetPackageNotFoundException or KeyNotFoundException or FileNotFoundException => StatusCodes.Status404NotFound,
        System.Text.Json.JsonException => StatusCodes.Status400BadRequest,
        ArgumentException or InvalidOperationException or FormatException or NoSuitableInstallerException or PlatformNotSupportedException => StatusCodes.Status400BadRequest,
        BadHttpRequestException => StatusCodes.Status400BadRequest,
        _ => null,
    };

    [LoggerMessage(Level = LogLevel.Information, Message = "OpenDeploy Server {Version} started on {Endpoint} as {Account}")]
    private static partial void LogStarted(ILogger logger, string version, string endpoint, string account);

    [LoggerMessage(Level = LogLevel.Information, Message = "Package folders: {Change}")]
    private static partial void LogFolderChange(ILogger logger, string change);

    [LoggerMessage(Level = LogLevel.Information, Message = "OpenDeploy Server stopped")]
    private static partial void LogStopped(ILogger logger);
}
