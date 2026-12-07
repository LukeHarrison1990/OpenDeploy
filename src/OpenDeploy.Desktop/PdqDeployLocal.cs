using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using OpenDeploy.Core.Common;
using OpenDeploy.Core.Import;
using OpenDeploy.Presentation;

namespace OpenDeploy.Desktop;

/// <summary>
/// PDQ Deploy on this computer: its packages are read straight from its database, which works with
/// every edition (no Enterprise command line) and doesn't need PDQ Deploy running. If Windows won't
/// let the console read the database, it asks to copy it as an administrator (one UAC prompt).
/// </summary>
internal sealed class PdqDeployLocal : IPdqDeploy
{
    /// <summary>Command-line switch for the elevated copy: OpenDeployConsole.exe --copy-pdq-database "folder".</summary>
    public const string CopySwitch = "--copy-pdq-database";

    public bool IsInstalled => File.Exists(PdqDatabase.DefaultPath);

    public Task<PdqLocalExport> ExportAllAsync(CancellationToken ct = default) => Task.Run(() => Export(), ct);

    private static PdqLocalExport Export()
    {
        var folder = Path.Combine(Path.GetTempPath(), "OpenDeploy-PDQ-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            try
            {
                CopyDatabase(folder);
            }
            catch (UnauthorizedAccessException)
            {
                CopyElevated(folder);
            }
            using var db = new WinSqlite(Path.Combine(folder, "Database.db"));
            var (xml, repository) = PdqDatabase.Read(db.Table);
            // PDQ writes its repository as %PUBLIC%\...; the server needs a real path.
            return new PdqLocalExport([xml], repository is null ? null : Environment.ExpandEnvironmentVariables(repository));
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

    /// <summary>
    /// Copies the database (and its write-ahead log, which holds recent changes) so PDQ Deploy can
    /// keep using it while it's read. Used by the elevated copy too.
    /// </summary>
    public static void CopyDatabase(string folder)
    {
        foreach (var suffix in new[] { string.Empty, "-wal" })
        {
            var source = PdqDatabase.DefaultPath + suffix;
            if (!File.Exists(source))
            {
                continue;
            }
            // PDQ Deploy may have it open for writing, so share everything.
            using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var output = File.Create(Path.Combine(folder, "Database.db" + suffix));
            input.CopyTo(output);
        }
    }

    private static void CopyElevated(string folder)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        start.ArgumentList.Add(CopySwitch);
        start.ArgumentList.Add(folder);
        try
        {
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Couldn't start the copy.");
            process.WaitForExit();
            if (process.ExitCode != 0 || !File.Exists(Path.Combine(folder, "Database.db")))
            {
                throw new InvalidOperationException("Couldn't copy PDQ Deploy's database, even as an administrator.");
            }
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            throw new InvalidOperationException(
                "Windows only lets administrators read PDQ Deploy's database, and the request to do that as an administrator was cancelled. " +
                "Try again and choose Yes, or export from PDQ Deploy (File > Export) and choose those files instead.", ex);
        }
    }
}
