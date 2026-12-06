using System.Text;

namespace OpenDeploy.Core.Packages;

/// <summary>What an installer file says about itself, and how to run it silently.</summary>
/// <param name="Kind">MSI, Inno Setup, NSIS, WiX bundle, InstallShield, Advanced Installer, EXE, MSP, MSU, PowerShell or Batch.</param>
/// <param name="Parameters">Suggested parameters for the Install step (MSIs need none: /qn /norestart are always added).</param>
/// <param name="Note">Anything worth telling the person, e.g. that the switches are a best guess.</param>
public sealed record InstallerInfo(
    string File,
    string Kind,
    string Parameters,
    string? ProductName,
    string? Version,
    string? Publisher,
    string? ProductCode,
    string? Note);

/// <summary>The name, version and publisher inside an installer, read with Windows' own tools.</summary>
public sealed record InstallerDetails(string? ProductName, string? Version, string? Publisher, string? ProductCode = null);

/// <summary>Reads details from MSI databases and EXE version resources (Windows only; tests use fakes).</summary>
public interface IInstallerDetailsReader
{
    InstallerDetails? ReadMsi(string path);

    InstallerDetails? ReadExe(string path);
}

/// <summary>Recognises installers and suggests how to install them silently.</summary>
public static class InstallerInspector
{
    /// <summary>How far into an EXE to look for an installer's tell-tale strings.</summary>
    private const int ScanLimit = 32 * 1024 * 1024;

    private static readonly byte[] MsiMagic = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

    // Checked in this order: a WiX bundle can contain other installers' strings.
    private static readonly (string Kind, string[] Signatures, string Parameters, string? Note)[] ExeKinds =
    [
        ("WiX bundle", [".wixburn"], "/quiet /norestart", null),
        ("Inno Setup", ["Inno Setup Setup Data", "Inno Setup"], "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-", null),
        ("NSIS", ["Nullsoft Install System", "NullsoftInst"], "/S", "NSIS installers use /S, but some vendors add their own options; check their documentation if it doesn't install."),
        ("Advanced Installer", ["Advanced Installer"], "/exenoui /qn /norestart", null),
        ("InstallShield", ["InstallShield"], "/s /v\"/qn /norestart\"",
            "InstallShield setups vary. These switches suit most MSI-based ones; older script-based ones need a recorded response file (/r then /s /f1)."),
    ];

    public static InstallerInfo Inspect(string path, string relativeName, IInstallerDetailsReader? reader)
    {
        ArgumentNullException.ThrowIfNull(path);
        var extension = Path.GetExtension(path).ToUpperInvariant();
        switch (extension)
        {
            case ".MSI":
            {
                var d = IsMsi(path) ? reader?.ReadMsi(path) : null;
                return new InstallerInfo(relativeName, "MSI", string.Empty, d?.ProductName, d?.Version, d?.Publisher, d?.ProductCode,
                    IsMsi(path)
                        ? "Installed with msiexec /qn /norestart, with a log. Add MSI properties here if the vendor needs any (e.g. ALLUSERS=1)."
                        : "This doesn't look like a Windows Installer file, so it may not install.");
            }
            case ".MSP":
                return new InstallerInfo(relativeName, "MSP", string.Empty, null, null, null, null, "Applied with msiexec /p /qn /norestart.");
            case ".MSU":
                return new InstallerInfo(relativeName, "MSU", string.Empty, null, null, null, null, "Installed with wusa /quiet /norestart.");
            case ".PS1":
                return new InstallerInfo(relativeName, "PowerShell", string.Empty, null, null, null, null, "Run with PowerShell; the parameters are passed to the script.");
            case ".CMD" or ".BAT":
                return new InstallerInfo(relativeName, "Batch", string.Empty, null, null, null, null, null);
            default:
            {
                using var stream = File.OpenRead(path);
                var (kind, parameters, note) = DetectExe(stream);
                var d = reader?.ReadExe(path);
                return new InstallerInfo(relativeName, kind, parameters, d?.ProductName, d?.Version, d?.Publisher, null, note);
            }
        }
    }

    /// <summary>True if the file starts like a Windows Installer database.</summary>
    public static bool IsMsi(string path)
    {
        Span<byte> head = stackalloc byte[8];
        using var f = File.OpenRead(path);
        return f.ReadAtLeast(head, 8, throwOnEndOfStream: false) == 8 && head.SequenceEqual(MsiMagic);
    }

    /// <summary>Which installer framework built an EXE, from the strings it carries.</summary>
    public static (string Kind, string Parameters, string? Note) DetectExe(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var found = FindSignatures(stream, ExeKinds.SelectMany(k => k.Signatures).ToArray());
        foreach (var (kind, signatures, parameters, note) in ExeKinds)
        {
            if (signatures.Any(found.Contains))
            {
                return (kind, parameters, note);
            }
        }
        return ("EXE", string.Empty,
            "Couldn't tell what made this installer, so add its silent switches yourself (the vendor's documentation, or running it with /? usually says). Try /S, /silent or /quiet.");
    }

    /// <summary>Which of the strings appear in the stream (reading at most <see cref="ScanLimit"/> bytes).</summary>
    private static HashSet<string> FindSignatures(Stream stream, string[] signatures)
    {
        var patterns = signatures.Select(s => (Text: s, Bytes: Encoding.ASCII.GetBytes(s))).ToList();
        var overlap = patterns.Max(p => p.Bytes.Length) - 1;
        var found = new HashSet<string>(StringComparer.Ordinal);
        var buffer = new byte[(1 << 20) + overlap];
        var carried = 0;
        long total = 0;
        while (total < ScanLimit && found.Count < patterns.Count)
        {
            var read = stream.Read(buffer, carried, buffer.Length - carried);
            if (read <= 0)
            {
                break;
            }
            total += read;
            var window = buffer.AsSpan(0, carried + read);
            foreach (var p in patterns)
            {
                if (!found.Contains(p.Text) && window.IndexOf(p.Bytes) >= 0)
                {
                    found.Add(p.Text);
                }
            }
            // Keep the end of this chunk, in case a string straddles two reads.
            carried = Math.Min(overlap, window.Length);
            window[^carried..].CopyTo(buffer);
        }
        return found;
    }
}
