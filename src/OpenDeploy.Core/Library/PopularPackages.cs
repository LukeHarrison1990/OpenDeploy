using System.Text.Json;

namespace OpenDeploy.Core.Library;

public sealed record PopularPackage(string Id, string Name, string Category);

/// <summary>A curated list of common apps, each checked to import cleanly.</summary>
public static class PopularPackages
{
    private static readonly Lazy<IReadOnlyList<PopularPackage>> Items = new(Load);

    public static IReadOnlyList<PopularPackage> All => Items.Value;

    public static IEnumerable<PopularPackage> Search(string query) => All.Where(p =>
        p.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        p.Id.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        p.Category.Contains(query, StringComparison.OrdinalIgnoreCase));

    private static List<PopularPackage> Load()
    {
        using var stream = typeof(PopularPackages).Assembly.GetManifestResourceStream("OpenDeploy.Core.Library.popular.json")
            ?? throw new InvalidOperationException("The popular package list is missing from the build.");
        return JsonSerializer.Deserialize<List<PopularPackage>>(stream, JsonOptions) ?? [];
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
}
