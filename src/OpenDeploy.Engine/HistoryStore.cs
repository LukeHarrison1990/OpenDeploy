using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenDeploy.Core.Common;

namespace OpenDeploy.Engine;

/// <summary>
/// Deployment history: one JSON file per deployment in the History folder, in the
/// same format as the PowerShell prototype, so both show each other's deployments.
/// </summary>
public sealed class HistoryStore(string directory)
{
    public HistoryStore(OpenDeployPaths paths) : this(paths.History) { }

    public string Save(DeploymentRecord record)
    {
        Directory.CreateDirectory(directory);
        var name = string.Create(CultureInfo.InvariantCulture, $"{record.Started:yyyyMMdd-HHmmss}_{record.Id[..8]}.json");
        var path = Path.Combine(directory, name);
        File.WriteAllText(path, JsonSerializer.Serialize(record, HistoryJson.Default.DeploymentRecord));
        return path;
    }

    /// <summary>Newest first. Files that can't be read are skipped.</summary>
    public IEnumerable<DeploymentRecord> List(int max = 50)
    {
        if (!Directory.Exists(directory))
        {
            yield break;
        }
        foreach (var file in Directory.EnumerateFiles(directory, "*.json").OrderDescending(StringComparer.Ordinal).Take(max))
        {
            var record = Read(file);
            if (record is not null)
            {
                yield return record;
            }
        }
    }

    /// <summary>Finds a deployment by its ID or the first eight characters of it.</summary>
    public DeploymentRecord? Find(string id)
    {
        if (!Directory.Exists(directory) || id.Length < 4)
        {
            return null;
        }
        var prefix = id.Length > 8 ? id[..8] : id;
        return Directory.EnumerateFiles(directory, $"*_{prefix}*.json")
            .Select(Read)
            .FirstOrDefault(r => r is not null && r.Id.StartsWith(id, StringComparison.OrdinalIgnoreCase));
    }

    private static DeploymentRecord? Read(string file)
    {
        try
        {
            return JsonSerializer.Deserialize(File.ReadAllText(file), HistoryJson.Default.DeploymentRecord);
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            return null;
        }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNameCaseInsensitive = true, NumberHandling = JsonNumberHandling.AllowReadingFromString)]
[JsonSerializable(typeof(DeploymentRecord))]
internal sealed partial class HistoryJson : JsonSerializerContext;
