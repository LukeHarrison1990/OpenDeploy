using System.Diagnostics;
using System.IO;
using System.Xml;
using System.Xml.Linq;
using OpenDeploy.Presentation;

namespace OpenDeploy.Desktop;

/// <summary>PDQ Deploy installed on this computer: exports its packages with its own command line.</summary>
internal sealed class PdqDeployLocal : IPdqDeploy
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(5);

    public bool IsInstalled => Executable() is not null;

    private static string? Executable() =>
        new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles }
            .Select(f => Path.Combine(Environment.GetFolderPath(f), "Admin Arsenal", "PDQ Deploy", "PDQDeploy.exe"))
            .FirstOrDefault(File.Exists);

    public async Task<PdqLocalExport> ExportAllAsync(CancellationToken ct = default)
    {
        var exe = Executable() ?? throw new InvalidOperationException("PDQ Deploy isn't installed on this computer.");
        var folder = Path.Combine(Path.GetTempPath(), "OpenDeploy-PDQ-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var packages = Path.Combine(folder, "packages");
            Directory.CreateDirectory(packages);
            var (code, output) = await RunAsync(exe, ["ExportPackages", "-Name", "*", "-Path", packages, "-Overwrite"], ct).ConfigureAwait(false);
            var files = Directory.EnumerateFiles(packages, "*.xml", SearchOption.AllDirectories).ToList();
            if (files.Count == 0)
            {
                throw new InvalidOperationException(code == 3
                    ? "PDQ Deploy says it has no packages."
                    : $"PDQ Deploy couldn't export its packages (exit code {code}). {output.Trim()}{Environment.NewLine}{Environment.NewLine}" +
                      "Its command line needs a recent version of PDQ Deploy. Instead, select the packages or folders in PDQ Deploy, use File > Export, and choose the exported files here.");
            }
            var exports = new List<string>();
            foreach (var f in files)
            {
                exports.Add(await File.ReadAllTextAsync(f, ct).ConfigureAwait(false));
            }
            return new PdqLocalExport(exports, await RepositoryAsync(exe, folder, ct).ConfigureAwait(false));
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>PDQ's repository folder, from its exported settings (null if that doesn't work).</summary>
    private static async Task<string?> RepositoryAsync(string exe, string folder, CancellationToken ct)
    {
        var file = Path.Combine(folder, "settings.xml");
        try
        {
            await RunAsync(exe, ["ExportSettings", "-Path", file, "-Overwrite"], ct).ConfigureAwait(false);
            if (!File.Exists(file))
            {
                return null;
            }
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using var reader = XmlReader.Create(file, settings);
            var doc = XDocument.Load(reader);
            return doc.Descendants()
                .Where(e => !e.HasElements && e.Name.LocalName.Contains("Repository", StringComparison.OrdinalIgnoreCase))
                .Select(e => (e.Attribute("value")?.Value ?? e.Value).Trim())
                .FirstOrDefault(v => v.Length > 2 && (v.StartsWith(@"\\", StringComparison.Ordinal) || v[1] == ':'));
        }
        catch (Exception ex) when (ex is IOException or XmlException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static async Task<(int Code, string Output)> RunAsync(string exe, IReadOnlyList<string> arguments, CancellationToken ct)
    {
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in arguments)
        {
            start.ArgumentList.Add(a);
        }
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Couldn't start PDQ Deploy.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw new InvalidOperationException("PDQ Deploy took too long to export its packages.");
        }
        return (process.ExitCode, await stdout.ConfigureAwait(false) + await stderr.ConfigureAwait(false));
    }
}
