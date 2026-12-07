using System.Text;

namespace OpenDeploy.Core.Library;

/// <summary>
/// Installs a portable app (one WinGet ships as files to unpack and run, with no installer)
/// the way an installer would: a PowerShell step copies it into Program Files, adds Start menu
/// shortcuts for everyone, and registers it in Programs and Features, so the library's version
/// check, updates, and Uninstall steps work on it like on any other app.
/// </summary>
public static class PortableApp
{
    /// <summary>The folder in the package's files that holds the app.</summary>
    public const string Folder = "app";

    /// <summary>A Programs and Features key name for the package.</summary>
    public static string RegistryKey(string wingetId) => "OpenDeploy_" + Clean(wingetId);

    /// <param name="executables">The programs to make shortcuts to, relative to the app's folder.</param>
    public static string Script(string wingetId, string name, string version, string? publisher, IReadOnlyList<string> executables)
    {
        ArgumentNullException.ThrowIfNull(executables);
        var folder = string.IsNullOrWhiteSpace(publisher) || Clean(publisher) == Clean(name)
            ? Clean(name)
            : $"{Clean(publisher)}\\{Clean(name)}";
        var shortcuts = executables.Select(e => (
            Name: executables.Count == 1 ? Clean(name) : Clean(Path.GetFileNameWithoutExtension(e.Replace('\\', '/').Split('/')[^1])),
            File: e.Replace('/', '\\'))).ToList();

        var s = new StringBuilder();
        void L(string line = "") => s.AppendLine(line);
        L($"# Made by OpenDeploy from WinGet package {wingetId} {version}: a portable app, installed for everyone.");
        L("$ErrorActionPreference = 'Stop'");
        L($"$target = Join-Path $env:ProgramFiles {Q(folder)}");
        L($"$source = Join-Path (Get-Location) {Q(Folder)}");
        L();
        L("# Close the app if it's running from there, so its files can be replaced.");
        L("Get-CimInstance Win32_Process | Where-Object { $_.ExecutablePath -and $_.ExecutablePath.StartsWith($target + '\\', [StringComparison]::OrdinalIgnoreCase) } |");
        L("    ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }");
        L("if (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target -Recurse -Force }");
        L("New-Item -ItemType Directory -Path $target -Force | Out-Null");
        L("Copy-Item -Path (Join-Path $source '*') -Destination $target -Recurse -Force");
        L();
        L("# Start menu shortcuts, for everyone.");
        L("$menu = Join-Path $env:ProgramData 'Microsoft\\Windows\\Start Menu\\Programs'");
        L("$shell = New-Object -ComObject WScript.Shell");
        L("$shortcuts = @()");
        foreach (var (shortcut, file) in shortcuts)
        {
            L($"$link = $shell.CreateShortcut((Join-Path $menu {Q(shortcut + ".lnk")}))");
            L($"$link.TargetPath = Join-Path $target {Q(file)}");
            L("$link.WorkingDirectory = $target");
            L("$link.Save()");
            L("$shortcuts += $link.FullName");
        }
        L();
        L("# Programs and Features, so it can be checked, updated and removed like any other app.");
        L($"$key = 'HKLM:\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\{RegistryKey(wingetId)}'");
        L("function Quote([string] $text) { \"'\" + $text.Replace(\"'\", \"''\") + \"'\" }");
        L("$remove = 'Get-CimInstance Win32_Process | Where-Object { $_.ExecutablePath -and $_.ExecutablePath.StartsWith(' + (Quote ($target + '\\')) + ', [StringComparison]::OrdinalIgnoreCase) } | ' +");
        L("    'ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }; ' +");
        L("    'Remove-Item -LiteralPath ' + (Quote $target) + ' -Recurse -Force -ErrorAction SilentlyContinue; ' +");
        L("    'Remove-Item -LiteralPath ' + (($shortcuts | ForEach-Object { Quote $_ }) -join ',') + ' -Force -ErrorAction SilentlyContinue; ' +");
        L("    'Remove-Item -LiteralPath ' + (Quote $key) + ' -Recurse -Force'");
        L("$powershell = Join-Path $env:SystemRoot 'System32\\WindowsPowerShell\\v1.0\\powershell.exe'");
        L("$uninstall = '\"' + $powershell + '\" -NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"' + $remove + '\"'");
        L("New-Item -Path $key -Force | Out-Null");
        L($"New-ItemProperty -Path $key -Name DisplayName -Value {Q(name)} -Force | Out-Null");
        L($"New-ItemProperty -Path $key -Name DisplayVersion -Value {Q(version)} -Force | Out-Null");
        if (!string.IsNullOrWhiteSpace(publisher))
        {
            L($"New-ItemProperty -Path $key -Name Publisher -Value {Q(publisher)} -Force | Out-Null");
        }
        L("New-ItemProperty -Path $key -Name InstallLocation -Value $target -Force | Out-Null");
        L($"New-ItemProperty -Path $key -Name DisplayIcon -Value (Join-Path $target {Q(shortcuts[0].File)}) -Force | Out-Null");
        L("New-ItemProperty -Path $key -Name UninstallString -Value $uninstall -Force | Out-Null");
        L("New-ItemProperty -Path $key -Name QuietUninstallString -Value $uninstall -Force | Out-Null");
        L("New-ItemProperty -Path $key -Name NoModify -Value 1 -PropertyType DWord -Force | Out-Null");
        L("New-ItemProperty -Path $key -Name NoRepair -Value 1 -PropertyType DWord -Force | Out-Null");
        L("$size = (Get-ChildItem -LiteralPath $target -Recurse -File | Measure-Object -Property Length -Sum).Sum");
        L("New-ItemProperty -Path $key -Name EstimatedSize -Value ([int]($size / 1KB)) -PropertyType DWord -Force | Out-Null");
        L("Write-Output \"Installed in $target\"");
        return s.ToString();
    }

    /// <summary>A PowerShell string literal.</summary>
    private static string Q(string text) => "'" + text.Replace("'", "''", StringComparison.Ordinal) + "'";

    /// <summary>Safe as a folder or shortcut name, and inside the uninstall command's quotes.</summary>
    private static string Clean(string text)
    {
        var safe = Common.FileNames.Safe(text).Replace("'", string.Empty, StringComparison.Ordinal).Replace("\"", string.Empty, StringComparison.Ordinal);
        return safe.Length == 0 ? "App" : safe;
    }
}
