using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;
using OpenDeploy.Client;
using OpenDeploy.Presentation;

namespace OpenDeploy.Desktop;

/// <summary>
/// Updates from OpenDeploy's releases on GitHub. The installer is downloaded to
/// %TEMP%\OpenDeploy, checked against the hash GitHub publishes, and run with msiexec.
/// Administrators can turn automatic checks off with CheckForUpdates = 0 (a string or DWORD)
/// under HKLM\SOFTWARE\OpenDeploy, which the installer's UPDATECHECK=0 sets, or per user
/// under HKCU\SOFTWARE\OpenDeploy.
/// </summary>
internal sealed class Updater : IUpdater
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    // Generous for a slow download; the check itself has its own, shorter limit.
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(30) };

    private static string SettingsFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OpenDeploy", "updates.json");

    private readonly GitHubReleases _releases = new(Http);

    public Version Current { get; } = ReleaseVersion.Parse(
            Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion)
        ?? Assembly.GetEntryAssembly()?.GetName().Version
        ?? new Version(0, 0, 0);

    public bool AutomaticChecks => !TurnedOff(Registry.LocalMachine) && !TurnedOff(Registry.CurrentUser);

    public bool HasLocalServer
    {
        get
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\OpenDeploy");
            return key is not null;
        }
    }

    public UpdateSettings Load()
    {
        try
        {
            if (File.Exists(SettingsFile) && JsonSerializer.Deserialize<UpdateSettings>(File.ReadAllText(SettingsFile), Json) is { } saved)
            {
                return saved;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // Start again.
        }
        return new UpdateSettings();
    }

    public void Save(UpdateSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
            File.WriteAllText(SettingsFile, JsonSerializer.Serialize(settings, Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not worth bothering the user about: it only means a skipped version may be offered again.
        }
    }

    public async Task<Release?> GetLatestAsync(CancellationToken ct = default)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        return await _releases.GetLatestAsync(limit.Token).ConfigureAwait(false);
    }

    public async Task<string> DownloadAsync(Release release, IProgress<double> progress, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(release);
        var installer = release.Installer ?? throw new InvalidOperationException("This release has no installer.");
        // Only the file's own name, whatever the release calls it.
        var path = Path.Combine(Path.GetTempPath(), "OpenDeploy", Path.GetFileName(installer.Name));
        await _releases.DownloadAsync(installer, path, progress, ct).ConfigureAwait(false);
        return path;
    }

    public void InstallAndExit(string installer)
    {
        try
        {
            // The installer asks Windows for administrator rights itself when it starts installing.
            using var started = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe"), $"/i \"{installer}\"")
            {
                UseShellExecute = true,
            });
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException(ex.Message, ex);
        }
        Application.Current.Shutdown();
    }

    private static bool TurnedOff(RegistryKey hive)
    {
        try
        {
            using var key = hive.OpenSubKey(@"SOFTWARE\OpenDeploy");
            return key?.GetValue("CheckForUpdates") switch
            {
                int n => n == 0,
                string s => s.Trim() is "0" or "false" or "False" or "no",
                _ => false,
            };
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }
}
