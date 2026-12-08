using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using OpenDeploy.Core.Packages;
using OpenDeploy.Protocol;

namespace OpenDeploy.Core.Import;

/// <summary>A package read from a PDQ Deploy export, with what changed on the way.</summary>
/// <param name="Folder">The PDQ folder it was in (e.g. "New PC Deployment"), or null.</param>
/// <param name="Adjusted">Changes made so it works the same way here; nothing to do.</param>
/// <param name="Check">Things that couldn't be carried over exactly and need a look.</param>
public sealed record PdqPackage(PackageDefinition Definition, string? Folder, int SortOrder, IReadOnlyList<string> Adjusted, IReadOnlyList<string> Check);

/// <summary>What a PDQ Deploy export holds.</summary>
public sealed record PdqExport(IReadOnlyList<PdqPackage> Packages, IReadOnlyList<string> Ignored)
{
    /// <summary>
    /// PDQ's folders, as package folders: each with its packages in PDQ's order, and folders
    /// inside folders kept ("Office\Add-ins" becomes Add-ins inside Office). Parents come before
    /// the folders inside them. Folder names must be unique here, so a second "Drivers" elsewhere
    /// becomes "Drivers (2)".
    /// </summary>
    public IReadOnlyList<PackageGroup> Groups()
    {
        var byPath = new Dictionary<string, PackageGroup>(StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<PackageGroup>();
        PackageGroup FolderFor(string path)
        {
            if (byPath.TryGetValue(path, out var existing))
            {
                return existing;
            }
            var cut = path.LastIndexOf('\\');
            var parent = cut > 0 ? FolderFor(path[..cut]) : null;
            var name = path[(cut + 1)..].Trim();
            if (name.Length == 0)
            {
                name = "Imported";
            }
            name = names.Contains(name) ? PackageImport.FreeName(name, names) : name;
            names.Add(name);
            var folder = new PackageGroup { Name = name, Parent = parent?.Name, Description = "Imported from the PDQ Deploy folder " + path };
            byPath[path] = folder;
            result.Add(folder);
            return folder;
        }
        foreach (var path in Packages.Where(p => p.Folder is not null).Select(p => p.Folder!.Trim('\\'))
                     .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
        {
            FolderFor(path).Packages = [.. Packages.Where(p => p.Folder is not null && p.Folder.Trim('\\').Equals(path, StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => p.SortOrder).Select(p => p.Definition.Name)];
        }
        return result;
    }
}

/// <summary>
/// Reads packages exported from PDQ Deploy (File > Export, or PDQDeploy ExportPackages).
/// Install, Command, PowerShell, File Copy, Reboot, Sleep, Message and Nested steps carry
/// over, with their conditions; installers stay where they are unless copied in later.
/// </summary>
public static partial class PdqImporter
{
    /// <summary>Where PDQ Deploy keeps its repository unless it's been moved.</summary>
    public const string DefaultRepository = @"C:\Users\Public\Documents\Admin Arsenal\PDQ Deploy\Repository";

    /// <summary>True if the text looks like a PDQ Deploy export.</summary>
    public static bool IsPdqExport(string text) =>
        text.Contains("<AdminArsenal.Export", StringComparison.Ordinal) && text.Contains("PDQDeploy", StringComparison.Ordinal);

    /// <param name="repository">PDQ's repository folder, for $(Repository) in paths.</param>
    public static PdqExport Read(string xml, string? repository = DefaultRepository)
    {
        ArgumentNullException.ThrowIfNull(xml);
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
        XDocument doc;
        using (var reader = XmlReader.Create(new StringReader(xml), settings))
        {
            doc = XDocument.Load(reader);
        }
        var root = doc.Root;
        if (root is null || root.Name.LocalName != "AdminArsenal.Export")
        {
            throw new FormatException("This isn't a PDQ Deploy export (it should start with <AdminArsenal.Export>).");
        }
        if (root.Attribute("Code") is { } code && !code.Value.Equals("PDQDeploy", StringComparison.OrdinalIgnoreCase))
        {
            throw new FormatException($"This is a {root.Attribute("Name")?.Value ?? code.Value} export, not PDQ Deploy.");
        }

        var packages = new List<PdqPackage>();
        var ignored = new List<string>();
        foreach (var item in root.Elements())
        {
            Walk(item, null, repository, packages, ignored);
        }
        return new PdqExport(packages, ignored);
    }

    private static void Walk(XElement item, string? folder, string? repository, List<PdqPackage> packages, List<string> ignored)
    {
        switch (item.Name.LocalName)
        {
            case "Package":
                packages.Add(ReadPackage(item, folder, repository));
                break;
            case "Folder":
                var name = Text(item, "Path") ?? Text(item, "Name");
                foreach (var child in item.Element("Children")?.Elements() ?? [])
                {
                    Walk(child, name, repository, packages, ignored);
                }
                break;
            default:
                ignored.Add(item.Name.LocalName switch
                {
                    "TargetList" or "TargetsList" => "a target list (add the computers when you deploy instead)",
                    "Schedule" => "a schedule",
                    _ => $"a {item.Name.LocalName}",
                });
                break;
        }
    }

    private static PdqPackage ReadPackage(XElement p, string? folder, string? repository)
    {
        var adjusted = new List<string>();
        var check = new List<string>();
        var name = (Text(p, "Name") ?? "Imported package").Trim();
        // Exported one at a time, a package still knows its folder from its path ("Folder\Package").
        if (folder is null && Text(p, "Path") is { } path && path.Contains('\\', StringComparison.Ordinal))
        {
            folder = path[..path.LastIndexOf('\\')];
        }

        var def = new PackageDefinition
        {
            Name = name,
            Version = Text(p, "Version"),
            Description = Text(p, "Description"),
        };
        var pd = p.Element("PackageDefinition");
        if (pd is not null)
        {
            if (Bool(pd, "UseCustomTimeout") == true && Int(pd, "Timeout") is { } timeout)
            {
                def.Options.TimeoutMinutes = timeout;
            }
            if (Text(pd, "RunAs") is { } runAs)
            {
                check.Add($"PDQ ran this package as '{runAs}'. Here every step runs as SYSTEM.");
            }
            def.Conditions.AddRange(ReadConditions(pd, "Package", adjusted, check));
            var steps = pd.Element("Steps")?.Elements().ToList() ?? [];
            for (var i = 0; i < steps.Count; i++)
            {
                var step = ReadStep(steps[i], i + 1, name, repository, adjusted, check);
                if (step is not null)
                {
                    def.Steps.Add(step);
                }
            }
        }
        if (def.Steps.Count == 0)
        {
            check.Add("No steps could be brought across.");
        }
        var sort = p.Element("PackageDisplaySettings") is { } display ? Int(display, "SortOrder") ?? 0 : 0;
        return new PdqPackage(def, folder, sort, adjusted, check);
    }

    private static PackageStep? ReadStep(XElement s, int number, string packageName, string? repository, List<string> adjusted, List<string> check)
    {
        var type = Text(s, "TypeName") ?? s.Name.LocalName.Replace("Step", string.Empty, StringComparison.Ordinal);
        var title = Text(s, "Title");
        var where = $"Step {number}" + (title is null ? string.Empty : $" ({title})");
        var step = new PackageStep
        {
            Name = title ?? string.Empty,
            Enabled = Bool(s, "IsEnabled") ?? true,
        };

        switch (type)
        {
            case "Install":
                step.Type = StepTypes.Install;
                step.File = Resolve(Text(s, "FileName"), repository, where, check);
                step.IncludeFolder = Bool(s, "IncludeDirectory") ?? false;
                step.Parameters = Text(s, "Parameters");
                if (IsMsi(step.File))
                {
                    var cleaned = CleanMsiParameters(step.Parameters);
                    if (cleaned != step.Parameters)
                    {
                        adjusted.Add($"{where}: removed {Removed(step.Parameters, cleaned)} from the parameters: MSIs always run silently with no restart here.");
                        step.Parameters = cleaned;
                    }
                    if (Text(s, "MsiOperation") is { } op && !op.Equals("Install", StringComparison.OrdinalIgnoreCase))
                    {
                        check.Add($"{where}: PDQ ran this MSI as '{op}'; here it installs. Add an Uninstall or Command step for that.");
                    }
                }
                if (Text(s, "CustomCommandLine") is { } custom)
                {
                    check.Add($"{where}: PDQ used a custom command line ({custom}). Check the parameters, or use a Command step.");
                }
                if (Text(s, "Files") is { } extra)
                {
                    check.Add($"{where}: PDQ also copied these files with the installer: {extra}. Tick 'Also copy everything in the installer's folder' or add them to the package.");
                }
                step.Name = title ?? "Install " + packageName;
                break;
            case "Command":
                step.Type = StepTypes.Command;
                step.Command = Variables(Text(s, "Command"), repository, where, check);
                if (Text(s, "Files") is { } files)
                {
                    check.Add($"{where}: PDQ copied these files for the command: {files}. Add them to the package, or use full paths in the command.");
                }
                break;
            case "PowerShell":
                step.Type = StepTypes.PowerShell;
                step.Script = Variables(Text(s, "Script") ?? Text(s, "Command") ?? Text(s, "CommandLine"), repository, where, check);
                if (step.Script is null)
                {
                    var file = Text(s, "Files") ?? Text(s, "FileName");
                    if (file is not null)
                    {
                        step.Script = $"& '{Resolve(file, repository, where, check)}'";
                        adjusted.Add($"{where}: runs the script {file} from where it is.");
                    }
                }
                break;
            case "FileCopy":
                step.Type = StepTypes.FileCopy;
                step.Source = Resolve(Text(s, "Source"), repository, where, check);
                step.Destination = Text(s, "Target") ?? Text(s, "Destination");
                if (Text(s, "FilePatternsText") is { } patterns)
                {
                    check.Add($"{where}: PDQ only copied files matching {patterns}; here the whole source is copied.");
                }
                break;
            case "Reboot":
                step.Type = StepTypes.Reboot;
                break;
            case "Sleep":
                step.Type = StepTypes.Sleep;
                step.Seconds = Int(s, "Seconds") ?? Int(s, "Duration") ?? Int(s, "SleepSeconds");
                if (step.Seconds is null)
                {
                    step.Seconds = 30;
                    check.Add($"{where}: couldn't read how long to wait, so it's set to 30 seconds.");
                }
                break;
            case "Message":
                step.Type = StepTypes.Message;
                step.Text = Text(s, "Message") ?? Text(s, "Text");
                break;
            case "Nested":
                step.Type = StepTypes.Nested;
                step.Package = Text(s, "PackageName") ?? Text(s, "NestedPackageName") ?? Text(s, "Name");
                if (step.Package is null)
                {
                    check.Add($"{where}: couldn't tell which package this runs. Choose it in the step.");
                    step.Package = "?";
                    step.Enabled = false;
                }
                break;
            case "Scan":
                adjusted.Add($"{where}: left out a PDQ Inventory scan step.");
                return null;
            default:
                check.Add($"{where}: a PDQ '{type}' step has no equivalent here, so it was left out.");
                return null;
        }

        switch (Text(s, "ErrorMode"))
        {
            case "Continue":
                step.ErrorMode = ErrorMode.Continue;
                break;
            case "StopDeploymentSuccess":
                check.Add($"{where}: PDQ stopped the deployment here and counted it a success; here a failure stops it as failed.");
                break;
        }
        if (SuccessCodes(Text(s, "SuccessCodes")) is { } codes && !codes.SequenceEqual(PackageStep.DefaultSuccessCodes.Order()))
        {
            step.SuccessCodes = codes;
        }
        if (Text(s, "RunAs") is { } runAs && !runAs.Equals("null", StringComparison.OrdinalIgnoreCase))
        {
            check.Add($"{where}: PDQ ran this as '{runAs}'. Here it runs as SYSTEM.");
        }
        if (Bool(s, "IsPreStep") == true || Bool(s, "IsPostStep") == true)
        {
            check.Add($"{where}: was one of PDQ's pre- or post-deployment steps; here it's an ordinary step.");
        }
        step.Conditions.AddRange(ReadConditions(s, where, adjusted, check));
        return step;
    }

    private static List<Condition> ReadConditions(XElement owner, string where, List<string> adjusted, List<string> check)
    {
        var result = new List<Condition>();
        foreach (var c in owner.Element("Conditions")?.Elements() ?? [])
        {
            switch (Text(c, "TypeName"))
            {
                case "OperatingSystem":
                    var arch = Text(c, "Architecture") ?? "Both";
                    if (!arch.Equals("Both", StringComparison.OrdinalIgnoreCase))
                    {
                        result.Add(new Condition
                        {
                            Type = ConditionTypes.Architecture,
                            Value = [arch.Contains("32", StringComparison.Ordinal) || arch.Contains("86", StringComparison.Ordinal) ? "x86" : "x64"],
                        });
                    }
                    var versions = (Text(c, "Version") ?? "All").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                    if (!versions.Any(v => v.Equals("All", StringComparison.OrdinalIgnoreCase)))
                    {
                        var known = versions.Select(WindowsReleases.Find).Where(r => r is not null).Select(r => r!.Name).ToList();
                        var unknown = versions.Where(v => WindowsReleases.Find(v) is null).ToList();
                        if (unknown.Count > 0)
                        {
                            check.Add($"{where}: unrecognised Windows versions in a condition: {string.Join(", ", unknown)}.");
                        }
                        if (known.Count > 0)
                        {
                            result.Add(new Condition { Type = ConditionTypes.OS, Release = known });
                        }
                    }
                    break;
                case "LoggedOnUser":
                    var who = Text(c, "IsUserLoggedOn") ?? "AlwaysRun";
                    if (!who.Equals("AlwaysRun", StringComparison.OrdinalIgnoreCase))
                    {
                        var nobody = who.Contains("No", StringComparison.Ordinal) || who.Contains("Not", StringComparison.Ordinal);
                        result.Add(new Condition { Type = ConditionTypes.LoggedOnUser, State = nobody ? "NotLoggedOn" : "LoggedOn" });
                    }
                    break;
                case "Collection":
                    if (Text(c, "ConditionMode") is { } mode && !mode.Equals("None", StringComparison.OrdinalIgnoreCase))
                    {
                        check.Add($"{where}: had a PDQ Inventory collection condition ({Text(c, "InventoryCollectionName") ?? mode}), which was left out.");
                    }
                    break;
                case "File" when IsUnused(Text(c, "FileConditionMode")):
                case "Registry" when IsUnused(Text(c, "ConditionMode")):
                case "PowerShellVersion" when Text(c, "Version") is null or "All":
                    // PDQ keeps a switched-off condition of every kind on every step: nothing to bring across.
                    break;
                case "Registry":
                    var hive = (Text(c, "Hive") ?? "HKEY_LOCAL_MACHINE") switch
                    {
                        "HKEY_LOCAL_MACHINE" => "HKLM",
                        "HKEY_CURRENT_USER" => "HKCU",
                        "HKEY_USERS" => "HKU",
                        "HKEY_CLASSES_ROOT" => "HKCR",
                        var other => other,
                    };
                    var registryMode = Text(c, "ConditionMode") ?? string.Empty;
                    var registry = new Condition
                    {
                        Type = ConditionTypes.Registry,
                        Path = $"{hive}\\{Text(c, "Key")}".TrimEnd('\\'),
                        ValueName = Text(c, "ValueName"),
                    };
                    if (registryMode.Contains("Not", StringComparison.OrdinalIgnoreCase))
                    {
                        registry.State = "NotExists";
                    }
                    else if (registryMode.Contains("Exist", StringComparison.OrdinalIgnoreCase))
                    {
                        registry.State = "Exists";
                    }
                    else
                    {
                        registry.State = "Exists";
                        check.Add($"{where}: a registry condition compared {registry.Path}\\{registry.ValueName} ({registryMode}); it now only checks it exists. Set the comparison on the condition.");
                    }
                    result.Add(registry);
                    break;
                case "PowerShellVersion":
                    check.Add($"{where}: a condition on the PowerShell version ({Text(c, "Version")}) was left out.");
                    break;
                case "File":
                    var dir = Text(c, "Directory");
                    var file = Text(c, "Filename");
                    if (dir is null || file is null)
                    {
                        check.Add($"{where}: a file condition was missing its folder or file name, so it was left out.");
                        break;
                    }
                    var exists = !(Text(c, "FileConditionMode") ?? "Exists").Contains("Not", StringComparison.OrdinalIgnoreCase);
                    result.Add(new Condition { Type = ConditionTypes.File, Path = System.IO.Path.Join(dir, file).Replace('/', '\\'), State = exists ? "Exists" : "NotExists" });
                    if (Text(c, "FileVersion") is not null || Text(c, "ProductVersion") is not null)
                    {
                        check.Add($"{where}: the file condition also checked a version; set that on the condition.");
                    }
                    break;
                default:
                    check.Add($"{where}: a PDQ '{Text(c, "TypeName") ?? c.Name.LocalName}' condition was left out.");
                    break;
            }
        }
        return result;
    }

    private static bool IsUnused(string? mode) => mode is null || mode.Equals("None", StringComparison.OrdinalIgnoreCase);

    /// <summary>Takes out switches that every MSI gets here anyway: /q (any form), /quiet, /passive, /norestart.</summary>
    public static string? CleanMsiParameters(string? parameters)
    {
        if (string.IsNullOrWhiteSpace(parameters))
        {
            return null;
        }
        var cleaned = QuietSwitch().Replace(parameters, " ");
        cleaned = Spaces().Replace(cleaned, " ").Trim();
        return cleaned.Length == 0 ? null : cleaned;
    }

    [GeneratedRegex(@"(?<=^|\s)[/-](q[nbrf]?[+-]?|quiet|passive|norestart)(?=\s|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex QuietSwitch();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\$\((\w+)\)")]
    private static partial Regex Variable();

    private static string Removed(string? before, string? after)
    {
        var gone = (before ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Except((after ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
        return string.Join(" ", gone);
    }

    private static bool IsMsi(string? file) =>
        file is not null && System.IO.Path.GetExtension(file).Equals(".msi", StringComparison.OrdinalIgnoreCase);

    /// <summary>A file path: $(Repository) becomes the repository folder; other PDQ variables are flagged.</summary>
    private static string? Resolve(string? path, string? repository, string where, List<string> check) =>
        Variables(path, repository, where, check);

    private static string? Variables(string? text, string? repository, string where, List<string> check)
    {
        if (text is null)
        {
            return null;
        }
        return Variable().Replace(text, m =>
        {
            if (m.Groups[1].Value.Equals("Repository", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(repository))
            {
                return repository.TrimEnd('\\');
            }
            check.Add($"{where}: uses the PDQ variable {m.Value}, which means nothing here. Replace it with the real value.");
            return m.Value;
        });
    }

    private static List<long>? SuccessCodes(string? text)
    {
        if (text is null)
        {
            return null;
        }
        var codes = new List<long>();
        foreach (var part in text.Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (long.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var code))
            {
                codes.Add(code);
            }
        }
        codes.Sort();
        return codes.Count == 0 ? null : codes;
    }

    /// <summary>An element's text, or its value="" attribute; null if missing, empty or "null".</summary>
    private static string? Text(XElement parent, string name)
    {
        var e = parent.Element(name);
        if (e is null || e.HasElements)
        {
            return null;
        }
        var value = e.Attribute("value")?.Value ?? e.Value;
        return string.IsNullOrWhiteSpace(value) || value == "null" ? null : value.Trim();
    }

    /// <summary>true/false in export files; 1/0 in PDQ's database.</summary>
    private static bool? Bool(XElement parent, string name) => Text(parent, name) switch
    {
        "1" => true,
        "0" => false,
        { } v when bool.TryParse(v, out var b) => b,
        _ => null,
    };

    private static int? Int(XElement parent, string name) =>
        Text(parent, name) is { } v && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;
}
