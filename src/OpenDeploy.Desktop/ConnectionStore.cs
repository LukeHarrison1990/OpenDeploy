using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using OpenDeploy.Client;
using OpenDeploy.Presentation;

namespace OpenDeploy.Desktop;

/// <summary>
/// The console's server, kept per user in %AppData%\OpenDeploy\console.json. Until one is
/// chosen, the server named by the installer (HKLM\SOFTWARE\OpenDeploy, ConsoleServer) is used,
/// or this computer's if it has one.
/// </summary>
internal sealed class ConnectionStore : IConnectionStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private static string File => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OpenDeploy", "console.json");

    public bool HasLocalServer
    {
        get
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\OpenDeploy");
            return key is not null;
        }
    }

    public ConnectionSettings Load()
    {
        try
        {
            if (System.IO.File.Exists(File) && JsonSerializer.Deserialize<ConnectionSettings>(System.IO.File.ReadAllText(File), Json) is { } saved)
            {
                return saved;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // Start again from the installer's choice.
        }
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\OpenDeploy");
        var server = key?.GetValue("ConsoleServer") as string;
        return new ConnectionSettings(string.IsNullOrWhiteSpace(server) || HasLocalServer ? null : server.Trim());
    }

    public void Save(ConnectionSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(File)!);
        System.IO.File.WriteAllText(File, JsonSerializer.Serialize(settings, Json));
    }

    public IOpenDeployServer Open(ConnectionSettings settings) =>
        settings.Server is null
            ? new ServerClient()
            : new ServerClient(ServerClient.AddressFor(settings.Server), trustedCertificate: settings.TrustedCertificate);
}
