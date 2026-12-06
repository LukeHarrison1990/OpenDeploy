using System.Text.Json;
using Microsoft.AspNetCore.Http;
using OpenDeploy.Client;
using OpenDeploy.Core.Import;
using OpenDeploy.Core.Packages;

namespace OpenDeploy.Server;

/// <summary>OpenDeploy's own export files (.odpack): writing them, and importing them in two steps (upload and preview, then import).</summary>
internal static class ArchiveApi
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static string Folder(ServerSettings settings) => Path.Combine(settings.Paths.Cache, "Imports");

    public static async Task Export(ExportRequest request, HttpContext context, PackageRepository packages, GroupRepository groups)
    {
        // Built in a temporary file first, so problems show as a proper error rather than a broken download.
        var temp = Path.Combine(Path.GetTempPath(), "OpenDeploy-export-" + Guid.NewGuid().ToString("N") + PackageArchive.Extension);
        try
        {
            List<string> notes;
            await using (var file = File.Create(temp))
            {
                notes = PackageArchive.Write(file, packages, groups, request.Packages, request.Groups, request.IncludeFiles);
            }
            context.Response.ContentType = "application/zip";
            context.Response.Headers[ServerClient.ExportNotesHeader] = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(notes, Json));
            await using var input = File.OpenRead(temp);
            context.Response.ContentLength = input.Length;
            await input.CopyToAsync(context.Response.Body, context.RequestAborted).ConfigureAwait(false);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    public static async Task<ArchiveUploaded> Upload(HttpContext context, ServerSettings settings, PackageRepository packages, GroupRepository groups)
    {
        if (context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = null;
        }
        var folder = Folder(settings);
        Directory.CreateDirectory(folder);
        TidyUp(folder);
        var id = Guid.NewGuid().ToString("N");
        var path = Path.Combine(folder, id + PackageArchive.Extension);
        await using (var file = File.Create(path))
        {
            await context.Request.Body.CopyToAsync(file, context.RequestAborted).ConfigureAwait(false);
        }
        ArchiveContents contents;
        try
        {
            contents = PackageArchive.Read(path);
        }
        catch (InvalidDataException ex)
        {
            File.Delete(path);
            throw new ArgumentException(ex.Message, ex);
        }
        var existingGroups = new HashSet<string>(groups.List().Select(g => g.Name), StringComparer.OrdinalIgnoreCase);
        var preview = new ImportPreview(
            [.. contents.Packages.Select(p => new ImportPreviewPackage(
                p.Name, null, [.. p.Steps.Select(PackageText.Step)], packages.Find(p.Name) is not null, [], [], OutsideFiles.Missing(p)))],
            [.. contents.Groups.Select(g => new ImportPreviewGroup(g.Name, g.Packages, existingGroups.Contains(g.Name)))],
            []);
        return new ArchiveUploaded(id, preview, contents.IncludesFiles);
    }

    public static ImportSummary Import(ArchiveImportRequest request, ServerSettings settings, PackageRepository packages, GroupRepository groups)
    {
        if (request.Id.Length != 32 || !request.Id.All(char.IsAsciiHexDigit))
        {
            throw new ArgumentException("That isn't an uploaded export.");
        }
        if (!Enum.TryParse<IfExists>(request.IfExists, ignoreCase: true, out var ifExists))
        {
            throw new ArgumentException($"IfExists should be Skip, Replace or KeepBoth, not '{request.IfExists}'.");
        }
        var path = Path.Combine(Folder(settings), request.Id + PackageArchive.Extension);
        if (!File.Exists(path))
        {
            throw new ArgumentException("The uploaded export has gone (they're kept for a day). Choose the file again.");
        }
        var unpacked = Path.Combine(Folder(settings), request.Id);
        try
        {
            var (items, newGroups) = PackageArchive.Unpack(path, unpacked);
            var outcome = PackageImport.Apply(packages, groups, items, request.MakeGroups ? newGroups : [],
                new ImportOptions { IfExists = ifExists, CopyOutsideFiles = request.CopyFiles, Only = request.Only?.ToList() });
            return new ImportSummary(outcome.Imported, outcome.Skipped, outcome.Groups, outcome.Problems);
        }
        catch (InvalidDataException ex)
        {
            throw new ArgumentException(ex.Message, ex);
        }
        finally
        {
            if (Directory.Exists(unpacked))
            {
                Directory.Delete(unpacked, recursive: true);
            }
            File.Delete(path);
        }
    }

    /// <summary>Uploads not imported within a day are thrown away.</summary>
    private static void TidyUp(string folder)
    {
        foreach (var old in Directory.EnumerateFileSystemEntries(folder).Where(p => File.GetLastWriteTimeUtc(p) < DateTime.UtcNow.AddDays(-1)))
        {
            try
            {
                if (Directory.Exists(old))
                {
                    Directory.Delete(old, recursive: true);
                }
                else
                {
                    File.Delete(old);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
