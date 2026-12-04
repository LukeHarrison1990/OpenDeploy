namespace OpenDeploy.Agent;

public sealed record CommandLine(string FileName, string Arguments);

/// <summary>Works out the command line for Install and Uninstall steps. Pure functions, so they're easy to test.</summary>
public static class StepCommands
{
    public static CommandLine Install(string windowsDirectory, string file, string? parameters, string logFile)
    {
        var sys32 = Path.Combine(windowsDirectory, "System32");
        var p = string.IsNullOrWhiteSpace(parameters) ? string.Empty : " " + parameters.Trim();
        return Path.GetExtension(file).ToUpperInvariant() switch
        {
            ".MSI" => new(Path.Combine(sys32, "msiexec.exe"), $"/i \"{file}\" /qn /norestart /l*v \"{logFile}\"{p}"),
            ".MSP" => new(Path.Combine(sys32, "msiexec.exe"), $"/p \"{file}\" /qn /norestart /l*v \"{logFile}\"{p}"),
            ".MSU" => new(Path.Combine(sys32, "wusa.exe"), $"\"{file}\" /quiet /norestart{p}"),
            ".PS1" => new(PowerShellPath(windowsDirectory), $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{file}\"{p}"),
            ".CMD" or ".BAT" => new(Path.Combine(sys32, "cmd.exe"), $"/c \"\"{file}\"{p}\""),
            _ => new(file, (parameters ?? string.Empty).Trim()),
        };
    }

    /// <summary>
    /// How to remove one application: MSI products silently by product code, others
    /// by their quiet uninstall command, or their uninstall command plus parameters.
    /// Returns null if the application registers no way to uninstall it.
    /// </summary>
    public static CommandLine? Uninstall(string windowsDirectory, InstalledApp app, string? parameters)
    {
        var p = string.IsNullOrWhiteSpace(parameters) ? string.Empty : " " + parameters.Trim();
        var isGuid = app.KeyName.Length == 38 && app.KeyName[0] == '{' && Guid.TryParse(app.KeyName, out _);
        if (isGuid && (app.WindowsInstaller || (app.UninstallString?.Contains("msiexec", StringComparison.OrdinalIgnoreCase) ?? false)))
        {
            return new(Path.Combine(windowsDirectory, "System32", "msiexec.exe"), $"/x {app.KeyName} /qn /norestart{p}");
        }
        var command = !string.IsNullOrWhiteSpace(app.QuietUninstallString) ? app.QuietUninstallString : app.UninstallString;
        if (string.IsNullOrWhiteSpace(command))
        {
            return null;
        }
        var (exe, args) = Split(command);
        return new(exe, (args + p).Trim());
    }

    public static string PowerShellPath(string windowsDirectory) =>
        Path.Combine(windowsDirectory, "System32", "WindowsPowerShell", "v1.0", "powershell.exe");

    /// <summary>Splits "C:\Program Files\App\uninst.exe" /S into the program and its arguments.</summary>
    public static (string FileName, string Arguments) Split(string commandLine)
    {
        var s = commandLine.Trim();
        if (s.StartsWith('"'))
        {
            var end = s.IndexOf('"', 1);
            return end < 0 ? (s.Trim('"'), string.Empty) : (s[1..end], s[(end + 1)..].Trim());
        }
        var exe = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exe > 0)
        {
            return (s[..(exe + 4)], s[(exe + 4)..].Trim());
        }
        var space = s.IndexOf(' ', StringComparison.Ordinal);
        return space < 0 ? (s, string.Empty) : (s[..space], s[(space + 1)..].Trim());
    }
}
