using System.Globalization;
using System.Xml.Linq;

namespace OpenDeploy.Core.Import;

/// <summary>A table read from PDQ Deploy's database: each row maps column names to values (null, long, double or string).</summary>
public delegate IReadOnlyList<IReadOnlyDictionary<string, object?>> PdqTableReader(string table);

/// <summary>
/// Reads packages straight from PDQ Deploy's own database (Database.db, SQLite), so importing works
/// with any edition of PDQ Deploy and without running it. PDQ's tables use the same names as its
/// export files (InstallSteps has FileName, Parameters, SuccessCodes...), so the rows are turned into
/// the export format and read by <see cref="PdqImporter"/>.
/// </summary>
public static class PdqDatabase
{
    /// <summary>Where PDQ Deploy keeps its database.</summary>
    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Admin Arsenal", "PDQ Deploy", "Database.db");

    /// <summary>The tables this reads.</summary>
    public static readonly IReadOnlyList<string> Tables =
    [
        "Packages", "PackageDefinitions", "PackageSteps", "PackageStepConditions", "PackageDisplaySettings", "SystemVariables",
        "InstallSteps", "CommandSteps", "PowerShellSteps", "FileCopySteps", "RebootSteps", "SleepSteps", "MessageSteps",
        "NestedPackageSteps", "LogoffSteps", "ScanSteps",
        "PackageStepConditionOperatingSystem", "PackageStepConditionLoggedOnUser", "PackageStepConditionCollection",
        "PackageStepConditionFile", "PackageStepConditionRegistry", "PackageStepConditionPowerShellVersion",
    ];

    /// <summary>Every package in the database, as a PDQ Deploy export, and the repository folder ($(Repository)).</summary>
    public static (string Export, string? Repository) Read(PdqTableReader read)
    {
        ArgumentNullException.ThrowIfNull(read);
        var cache = new Dictionary<string, IReadOnlyList<IReadOnlyDictionary<string, object?>>>(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<IReadOnlyDictionary<string, object?>> Table(string name)
        {
            if (!cache.TryGetValue(name, out var rows))
            {
                cache[name] = rows = read(name);
            }
            return rows;
        }
        Dictionary<long, IReadOnlyDictionary<string, object?>> ById(string table, string key) =>
            Table(table).Where(r => Long(r, key) is not null).GroupBy(r => Long(r, key)!.Value).ToDictionary(g => g.Key, g => g.First());

        var definitions = ById("PackageDefinitions", "PackageDefinitionId");
        var steps = Table("PackageSteps").ToLookup(r => Long(r, "PackageDefinitionId") ?? -1);
        var conditions = Table("PackageStepConditions");
        var stepConditions = conditions.Where(c => Long(c, "PackageStepId") is not null).ToLookup(c => Long(c, "PackageStepId")!.Value);
        var packageConditions = conditions.Where(c => Long(c, "PackageStepId") is null).ToLookup(c => Long(c, "PackageDefinitionId") ?? -1);
        var sortOrder = Table("PackageDisplaySettings")
            .Where(r => Long(r, "PackageId") is not null)
            .GroupBy(r => Long(r, "PackageId")!.Value)
            .ToDictionary(g => g.Key, g => g.Min(r => Long(r, "SortOrder") ?? 0));

        XElement Condition(IReadOnlyDictionary<string, object?> c)
        {
            var type = Text(c, "TypeName") ?? string.Empty;
            var detail = ById("PackageStepCondition" + type, "PackageStepConditionId");
            var element = new XElement("PackageStepCondition");
            if (Long(c, "PackageStepConditionId") is { } id && detail.TryGetValue(id, out var row))
            {
                AddColumns(element, row, "PackageStepConditionId");
            }
            element.Add(new XElement("TypeName", type));
            return element;
        }

        var root = new XElement("AdminArsenal.Export", new XAttribute("Code", "PDQDeploy"), new XAttribute("Name", "PDQ Deploy"),
            new XAttribute("Version", "database"), new XAttribute("MinimumVersion", "0"));
        foreach (var package in Table("Packages").OrderBy(p => Text(p, "Path") ?? Text(p, "Name"), StringComparer.OrdinalIgnoreCase))
        {
            var definitionId = Long(package, "PackageDefinitionId") ?? -1;
            definitions.TryGetValue(definitionId, out var definition);
            var definitionElement = new XElement("PackageDefinition", new XAttribute("name", "Definition"));
            if (definition is not null)
            {
                AddColumns(definitionElement, definition, "PackageDefinitionId");
            }
            definitionElement.Add(new XElement("Conditions", new XAttribute("type", "list"), packageConditions[definitionId].Select(Condition)));

            var stepsElement = new XElement("Steps", new XAttribute("type", "list"));
            foreach (var step in steps[definitionId].OrderBy(s => Long(s, "Sequence") ?? 0))
            {
                var type = Text(step, "StepType") ?? "Unknown";
                var id = Long(step, "PackageStepId") ?? -1;
                var element = new XElement(type + "Step");
                AddColumns(element, step, "PackageStepId", "PackageDefinitionId", "Sequence", "StepType");
                var detailTable = type == "Nested" ? "NestedPackageSteps" : type + "Steps";
                if (ById(detailTable, "PackageStepId").TryGetValue(id, out var detail))
                {
                    AddColumns(element, detail, "PackageStepId", "PackageId", "PackageDefinitionId");
                }
                element.Add(new XElement("TypeName", type));
                element.Add(new XElement("Conditions", new XAttribute("type", "list"), stepConditions[id].Select(Condition)));
                stepsElement.Add(element);
            }
            definitionElement.Add(stepsElement);

            var packageElement = new XElement("Package",
                definitionElement,
                new XElement("Name", Text(package, "Name") ?? "Imported package"),
                new XElement("Path", Text(package, "Path") ?? Text(package, "Name") ?? string.Empty),
                new XElement("Version", Text(package, "Version") ?? string.Empty),
                new XElement("Description", Text(package, "Description") ?? string.Empty));
            if (Long(package, "PackageId") is { } packageId && sortOrder.TryGetValue(packageId, out var order))
            {
                packageElement.Add(new XElement("PackageDisplaySettings", new XElement("SortOrder", new XAttribute("value", order))));
            }
            root.Add(packageElement);
        }

        var repository = Table("SystemVariables")
            .Where(v => string.Equals(Text(v, "Name"), "Repository", StringComparison.OrdinalIgnoreCase))
            .Select(v => Text(v, "Value"))
            .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
        return (new XDocument(new XDeclaration("1.0", "utf-8", null), root).ToString(), repository);
    }

    /// <summary>Each column as a child element named after it (as in PDQ's export files).</summary>
    private static void AddColumns(XElement element, IReadOnlyDictionary<string, object?> row, params string[] skip)
    {
        foreach (var (name, value) in row)
        {
            if (skip.Contains(name, StringComparer.OrdinalIgnoreCase) || value is null || !IsXmlName(name))
            {
                continue;
            }
            element.Add(new XElement(name, Convert.ToString(value, CultureInfo.InvariantCulture)));
        }
    }

    private static bool IsXmlName(string name) =>
        name.Length > 0 && char.IsAsciiLetter(name[0]) && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    private static string? Text(IReadOnlyDictionary<string, object?> row, string column) =>
        row.TryGetValue(column, out var v) && v is not null ? Convert.ToString(v, CultureInfo.InvariantCulture) : null;

    private static long? Long(IReadOnlyDictionary<string, object?> row, string column) =>
        row.TryGetValue(column, out var v) && v is not null && long.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
            ? n
            : null;
}
