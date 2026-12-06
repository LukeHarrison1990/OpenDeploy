using OpenDeploy.Client;
using OpenDeploy.Core.Import;
using OpenDeploy.Core.Packages;

namespace OpenDeploy.Server;

/// <summary>Importing packages exported from PDQ Deploy.</summary>
internal static class PdqImportApi
{
    public static ImportPreview Preview(PdqImportRequest request, PackageRepository repo, GroupRepository groups)
    {
        var (packages, ignored) = Read(request);
        var existingGroups = new HashSet<string>(groups.List().Select(g => g.Name), StringComparer.OrdinalIgnoreCase);
        return new ImportPreview(
            [.. packages.Select(p => new ImportPreviewPackage(
                p.Definition.Name,
                p.Folder,
                [.. p.Definition.Steps.Select(PackageText.Step)],
                repo.Find(p.Definition.Name) is not null,
                p.Adjusted,
                p.Check,
                OutsideFiles.Missing(p.Definition)))],
            [.. new PdqExport(packages, ignored).Groups().Select(g => new ImportPreviewGroup(g.Name, g.Packages, existingGroups.Contains(g.Name)))],
            ignored);
    }

    public static ImportSummary Import(PdqImportRequest request, PackageRepository repo, GroupRepository groups)
    {
        var (packages, ignored) = Read(request);
        if (!Enum.TryParse<IfExists>(request.IfExists, ignoreCase: true, out var ifExists))
        {
            throw new ArgumentException($"IfExists should be Skip, Replace or KeepBoth, not '{request.IfExists}'.");
        }
        var outcome = PackageImport.Apply(repo, groups,
            [.. packages.Select(p => new ImportItem(p.Definition))],
            request.MakeGroups ? new PdqExport(packages, ignored).Groups() : [],
            new ImportOptions { IfExists = ifExists, CopyOutsideFiles = request.CopyFiles, Only = request.Only?.ToList() });
        return new ImportSummary(outcome.Imported, outcome.Skipped, outcome.Groups, outcome.Problems);
    }

    /// <summary>All the packages in all the exports (several files may hold the same package: the last wins).</summary>
    private static (List<PdqPackage> Packages, List<string> Ignored) Read(PdqImportRequest request)
    {
        if (request.Exports.Count == 0)
        {
            throw new ArgumentException("Choose at least one PDQ Deploy export (.xml).");
        }
        var repository = string.IsNullOrWhiteSpace(request.Repository) ? PdqImporter.DefaultRepository : request.Repository.Trim();
        var byName = new Dictionary<string, PdqPackage>(StringComparer.OrdinalIgnoreCase);
        var ignored = new List<string>();
        foreach (var xml in request.Exports)
        {
            PdqExport export;
            try
            {
                export = PdqImporter.Read(xml, repository);
            }
            catch (System.Xml.XmlException ex)
            {
                throw new ArgumentException($"One of the files isn't readable XML: {ex.Message}", ex);
            }
            catch (FormatException ex)
            {
                throw new ArgumentException(ex.Message, ex);
            }
            foreach (var p in export.Packages)
            {
                byName[p.Definition.Name] = p;
            }
            ignored.AddRange(export.Ignored);
        }
        return ([.. byName.Values.OrderBy(p => p.Folder ?? string.Empty, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.SortOrder)], [.. ignored.Distinct()]);
    }
}
